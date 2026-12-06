using System.Collections.Immutable;
using System.Diagnostics;
using ExileCore.Core.Gear;

namespace ExileCore.Core.Advisor;

public sealed record AnalysisRequest(BuildFacts Facts, AdvisorGoals Goals, AdvisorSettings Settings,
    IReadOnlyList<GearCandidate> Equipment)
{
    public IReadOnlySet<string> LockedSupports { get; init; } = ImmutableHashSet<string>.Empty;
    public IReadOnlySet<int> LockedNodes { get; init; } = ImmutableHashSet<int>.Empty;
    public IReadOnlySet<string> LockedSlots { get; init; } = ImmutableHashSet<string>.Empty;
    public IReadOnlyList<ScenarioDefinition> UserScenarios { get; init; } = [];
    public string DataVersion { get; init; } = "";
}

public sealed record AnalysisUpdate(AdvisorReport Report, AnalysisProgress Progress);

/// <summary>
/// The local, rule based advisor. It proposes changes, asks the engine to calculate each complete change and
/// ranks only calculated results. It never changes the build.
/// </summary>
public sealed class AdvisorEngine(IAdvisorEvaluator evaluator, INodeSource nodes)
{
    private const string SupportSlot = "Умения";
    private const string PassiveSlot = "Пассивы";
    private const string BundleSource = "Экипировка+Пассивы";

    private static readonly string[] KeyMetrics =
    [
        "FullDPS", "TotalEHP", "Life", "EnergyShield", "Armour", "Evasion", "FireResist", "ColdResist",
        "LightningResist", "ChaosResist", "PhysicalMaximumHitTaken", "FireMaximumHitTaken", "ColdMaximumHitTaken",
        "LightningMaximumHitTaken", "ChaosMaximumHitTaken", "ManaCost", "ManaPerSecondCost", "ManaRegenRecovery",
        "ManaUnreserved", "SpiritUnreserved", "Str", "Dex", "Int", "HitChance", "CritChance", "Speed",
        "EffectiveMovementSpeedMod"
    ];

    public async Task<AdvisorReport> RunAsync(AnalysisRequest request, IProgress<AnalysisUpdate>? progress = null,
        CancellationToken token = default)
    {
        request.Goals.Validate();
        var session = new Session(evaluator, nodes, request, progress);
        return await session.RunAsync(token).ConfigureAwait(false);
    }

    private sealed class Session
    {
        private readonly IAdvisorEvaluator _evaluator;
        private readonly INodeSource _nodes;
        private readonly AnalysisRequest _request;
        private readonly IProgress<AnalysisUpdate>? _progress;
        private readonly BuildFacts _facts;
        private readonly AdvisorGoals _goals;
        private readonly AdvisorSettings _settings;
        private readonly string _dps;
        private readonly WorkBudget _budget;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Dictionary<string, Calculation> _isolated = new();
        private AdvisorReport _report;
        private GearEvaluation _baseline = null!;
        private GearRules _rules = null!;
        private double? _firstRecommendation;
        private int _verified, _mismatches, _globalCalculations;
        private bool _exhaustive, _cancelled, _limited;
        private readonly HashSet<string> _compensate = new(StringComparer.Ordinal);
        // Which attributes each candidate item would break on its own, and the nodes that can supply them.
        private readonly Dictionary<string, List<string>> _breaks = new(StringComparer.Ordinal);
        private readonly List<(string Attribute, string Name, int Points, Modification Change)> _attributeNodes = [];

        public Session(IAdvisorEvaluator evaluator, INodeSource nodes, AnalysisRequest request,
            IProgress<AnalysisUpdate>? progress)
        {
            (_evaluator, _nodes, _request, _progress) = (evaluator, nodes, request, progress);
            (_facts, _goals, _settings) = (request.Facts, request.Goals, request.Settings);
            _dps = AdvisorRules.DpsMetric(_facts, _goals);
            Limits = new(new(0, 0, 0, 0, 0), _goals.FreePoints, _goals.FreeAscendancy, _goals.MaxRespec);
            _budget = new(_settings.Calculations, _settings.Duration);
            _report = new(_facts, _goals, _settings.Mode, DateTimeOffset.Now, HealthAnalyzer.Analyze(_facts, _goals),
                ArchetypeDetector.Detect(_facts), QualityScorer.Score(_facts, _goals));
        }

        public async Task<AdvisorReport> RunAsync(CancellationToken token)
        {
            Publish("Диагностика билда", 0, 0);
            // The unchanged build is calculated through the same path as every candidate.
            Calculation current;
            try
            {
                _budget.Take(1);
                current = await _evaluator.CalculateAsync(Modification.None, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return Finish(true); }
            if (current.Error is not null) throw new InvalidOperationException("Исходный билд не рассчитан: " + current.Error);
            _isolated[Modification.None.Key] = current;
            Limits = Limits with { Baseline = current.Points };
            _baseline = AdvisorRules.Evaluation(_goals, _dps, current);
            var slots = new[] { SupportSlot, PassiveSlot };
            _rules = AdvisorRules.Adapt(AdvisorRules.Build(_goals, _dps, slots), _baseline);
            if (_baseline.Metric(_dps) is null)
                Note($"Метрика {_dps} недоступна для этого умения: ранжирование по ней не выполняется.");

            await Stage("Боевые сценарии", ScenariosAsync, token);
            await Stage("Аудит настроек боя", ConfigurationAsync, token);
            await Stage("Чувствительность к модификаторам", SensitivityAsync, token);
            await Stage("Камни поддержки", SupportsAsync, token);
            await Stage("Пассивное дерево", PassivesAsync, token);
            await Stage("Общий поиск сочетаний", GlobalAsync, token);
            return Finish(_cancelled);
        }

        private PointLimits Limits { get; set; }

        private async Task Stage(string name, Func<CancellationToken, Task<string?>> body, CancellationToken token)
        {
            var used = _budget.Used;
            var started = _clock.Elapsed;
            StageStatus status;
            if (_cancelled || token.IsCancellationRequested)
            {
                _cancelled = true;
                status = new(name, StageState.Skipped, "Анализ отменён.", 0, 0);
            }
            else if (_budget.Exhausted)
                status = new(name, StageState.Skipped, "Исчерпан общий лимит расчётов или времени.", 0, 0);
            else
            {
                Publish(name, 0, 0);
                try
                {
                    var partial = await body(token).ConfigureAwait(false);
                    status = new(name, partial is null && !_budget.Exhausted ? StageState.Done : StageState.Partial,
                        partial ?? (_budget.Exhausted ? "Лимит расчётов исчерпан во время этапа." : null),
                        _budget.Used - used, (_clock.Elapsed - started).TotalSeconds);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    _cancelled = true;
                    status = new(name, StageState.Cancelled, "Отменено; готовые результаты сохранены.",
                        _budget.Used - used, (_clock.Elapsed - started).TotalSeconds);
                }
                catch (Exception ex)
                {
                    // One failed analyzer must not hide what the others found.
                    status = new(name, StageState.Failed, ex.Message, _budget.Used - used,
                        (_clock.Elapsed - started).TotalSeconds);
                }
            }
            _report = _report with { Stages = _report.Stages.Add(status) };
            Publish(name, 1, 1);
        }

        private async Task<Calculation?> IsolatedAsync(Modification change, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_isolated.TryGetValue(change.Key, out var known)) return known;
            if (_budget.Take(1) == 0)
            {
                _limited = true;
                return null;
            }
            var result = await _evaluator.CalculateAsync(change, token).ConfigureAwait(false);
            if (result.Error is null || result.Permanent) _isolated[change.Key] = result;
            _verified++;
            return result;
        }

        private async Task<List<(T Item, Calculation Result)>> ScreenAsync<T>(IReadOnlyList<T> items,
            Func<T, Modification> change, string stage, CancellationToken token)
        {
            var results = new List<(T, Calculation)>();
            var reserve = _settings.GlobalCalculations;
            foreach (var chunk in items.Chunk(_settings.Batch))
            {
                token.ThrowIfCancellationRequested();
                var granted = _budget.Take(Math.Min(chunk.Length, Math.Max(0, _budget.Remaining - reserve)), true);
                if (granted < chunk.Length) _limited = true;
                if (granted == 0) break;
                var batch = chunk.Take(granted).ToArray();
                var calculated = await _evaluator.ScreenAsync(batch.Select(change).ToArray(), token).ConfigureAwait(false);
                results.AddRange(batch.Zip(calculated));
                Publish(stage, results.Count, items.Count);
                if (granted < chunk.Length) break;
            }
            return results;
        }

        private async Task<string?> ScenariosAsync(CancellationToken token)
        {
            var inputs = _facts.Profile.Config ?? [];
            var conditional = inputs.Where(HealthAnalyzer.IsConditionalInput).ToArray();
            var bosses = _facts.Profile.BossChoices ?? [];
            var definitions = new List<ScenarioDefinition>
            {
                new("Текущая конфигурация", "Все настройки билда без изменений.", Modification.None),
                new("Без условных баффов", conditional.Length == 0 ? "В билде нет включённых условий." :
                        "Выключены: " + string.Join(", ", conditional.Select(c => c.Label.TrimEnd(':', '?', ' '))),
                    Modification.Configure([.. conditional.Select(c => new ConfigEdit(c.Name, Remove: true))]))
            };
            if (bosses.Contains("None"))
                definitions.Add(new("Обычные враги", "Параметр «Boss» PoB2: None.",
                    Modification.Configure(new ConfigEdit("enemyIsBoss", "None"))));
            foreach (var boss in new[] { "Boss", "Pinnacle" }.Where(bosses.Contains))
                definitions.Add(new("Длительный бой: " + boss, $"Параметр «Boss» PoB2: {boss}. Остальные настройки как в билде.",
                    Modification.Configure(new ConfigEdit("enemyIsBoss", boss))));
            definitions.AddRange(_request.UserScenarios);
            var unfinished = 0;
            foreach (var definition in definitions)
            {
                var result = await IsolatedAsync(definition.Edits, token).ConfigureAwait(false);
                if (result is null) unfinished++;
                _report = _report with { Scenarios = _report.Scenarios.Add(new(definition, result)) };
            }
            _report = _report with
            {
                Scenarios = _report.Scenarios.Add(new(new("Взрывной урон (Burst)", "Окно взрывного урона.",
                    Modification.None), null, "UNSUPPORTED: отдельной модели окна взрывного урона нет; множители не выдумываются."))
            };
            return unfinished > 0 ? $"Не рассчитано сценариев: {unfinished}." : null;
        }

        private async Task<string?> ConfigurationAsync(CancellationToken token)
        {
            var conditional = (_facts.Profile.Config ?? []).Where(HealthAnalyzer.IsConditionalInput).ToArray();
            var results = await ScreenAsync(conditional,
                c => Modification.Configure(new ConfigEdit(c.Name, Remove: true)), "Аудит настроек боя", token);
            foreach (var (input, result) in results)
            {
                if (result.Error is not null) continue;
                double? dps = result.Metric(_dps), ehp = result.Metric("TotalEHP");
                double? Share(double? without, string key) =>
                    _baseline.Metric(key) is double now && without is double w && now != 0 ? (now - w) / Math.Abs(now) * 100 : null;
                _report = _report with
                {
                    ConfigEffects = _report.ConfigEffects.Add(new(input.Name, input.Label.TrimEnd(':', '?', ' '),
                        input.Value.ToString(), dps, ehp, Share(dps, _dps), Share(ehp, "TotalEHP")))
                };
            }
            return results.Count < conditional.Length ? $"Проверено {results.Count} из {conditional.Length} условий." : null;
        }

        private async Task<string?> SensitivityAsync(CancellationToken token)
        {
            var existing = (_facts.Profile.Config ?? []).FirstOrDefault(c => c.Name == "customMods")?.Value.ToString();
            var probes = new List<string>
            {
                "10% increased Damage",
                _facts.Profile.Type("Spell") ? "10% increased Cast Speed" : "10% increased Attack Speed",
                "20% increased Critical Hit Chance", "20% increased Critical Damage Bonus", "+50 to maximum Life",
                "10% increased maximum Life", "+50 to maximum Energy Shield", "+10% to all Elemental Resistances",
                "+20 to Strength", "+20 to Dexterity", "+20 to Intelligence", "30% increased Mana Regeneration Rate"
            };
            if (_facts.Profile.Type("Attack")) probes.Add("+100 to Accuracy Rating");
            var results = await ScreenAsync(probes, probe => Modification.Configure(new ConfigEdit("customMods",
                string.IsNullOrWhiteSpace(existing) ? probe : existing + "\n" + probe)), "Чувствительность", token);
            foreach (var (probe, result) in results)
            {
                if (result.Error is not null) continue;
                double? Percent(string key) => _baseline.Metric(key) is double before && before != 0 &&
                    result.Metric(key) is double after ? (after - before) / Math.Abs(before) * 100 : null;
                var changed = _baseline.Metrics.Any(m => result.Metric(m.Key) is double v && Math.Abs(v - m.Value) > 1e-9);
                _report = _report with
                {
                    Sensitivity = _report.Sensitivity.Add(new(probe, Percent(_dps), Percent("TotalEHP"),
                        changed ? null : "Расчёт не изменился: не влияет на этот билд или не распознано PoB2."))
                };
            }
            _report = _report with
            {
                Sensitivity = [.. _report.Sensitivity.OrderByDescending(s => (s.DpsPercent ?? 0) + (s.EhpPercent ?? 0))]
            };
            return results.Count < probes.Count ? $"Проверено {results.Count} из {probes.Count} модификаторов." : null;
        }

        private async Task<string?> SupportsAsync(CancellationToken token)
        {
            var sockets = SupportSockets.From(_facts.Profile, _goals.SupportSockets, _request.LockedSupports);
            if (sockets is null) return "Основное умение даётся предметом или не определено: камни не изменяются.";
            var optimizer = new SupportOptimizer(_evaluator, _goals, _dps, _rules, _baseline, _settings);
            var before = _budget.Used;
            // Passives keep their own share, so a long gem list cannot starve them.
            var passives = Math.Min(_settings.PassiveCandidates + _settings.RespecCandidates + _settings.Verified,
                _settings.Calculations / 5);
            var report = await optimizer.RunAsync(_facts, sockets, _budget, _settings.GlobalCalculations + passives,
                new Forward(this), token).ConfigureAwait(false);
            _verified += report.Sets.Count;
            _limited |= optimizer.Limited;
            _report = _report with { Supports = report };
            foreach (var set in report.Sets.Where(s => s.Verified && Improves(s.Result)))
            {
                var calculation = await IsolatedAsync(set.Change, token).ConfigureAwait(false);
                if (calculation is not null)
                    Add("Умения", "Камни поддержки: " + string.Join(", ", set.Names), DescribeGems(set.Change), set.Change,
                        set.Result, calculation, 0m, "Камни должны быть у вас; их цена не оценивается.");
            }
            foreach (var trial in report.Trials.Where(t => t.Result is { } r && Improves(r)).Take(_settings.Verified))
            {
                var calculation = await IsolatedAsync(trial.Change, token).ConfigureAwait(false);
                if (calculation is null) break;
                var judged = Judge(PassiveSlot, trial.Change, calculation);
                Compare(trial.Result!, judged);
                if (Improves(judged) && calculation.UnusedGems is not { Count: > 0 })
                    Add("Умения", $"Поддержка: {trial.Option.Name} вместо «{trial.Replaces}»", DescribeGems(trial.Change),
                        trial.Change, judged, calculation, 0m, "Камень должен быть у вас; его цена не оценивается.");
            }
            return _budget.Used - before == 0 && report.Trials.Count == 0 && report.Sockets > 0
                ? "Лимит расчётов исчерпан." : null;
        }

        private sealed record PassiveWork(string Name, string Kind, int Points, bool Ascendancy, bool Removal,
            Modification Change);

        private async Task<string?> PassivesAsync(CancellationToken token)
        {
            var available = _goals.FreePoints + _goals.MaxRespec;
            // Without free points the nearest options are still shown, marked as needing points.
            var reach = Math.Clamp(available, 4, 10);
            var found = await _nodes.NodesAsync(reach, token).ConfigureAwait(false);
            var work = new List<PassiveWork>();
            var unmet = _report.Issues.Where(i => i.Category == IssueCategory.Attributes && i.Metric is not null)
                .Select(i => i.Metric!).ToHashSet();
            // An item may be wearable only with extra attributes: find which ones the candidates would break.
            var gear = _request.Equipment.SelectMany(item => item.Slots.Where(s => !_request.LockedSlots.Contains(s))
                .Select(slot => Modification.Equip(slot, item.Raw))).Take(24).ToArray();
            foreach (var (change, result) in await ScreenAsync(gear, m => m, "Пассивы: требования предметов", token))
            foreach (var broken in result.Blocking.Except(_report.Facts.Blocking))
            {
                var parts = broken.Split(" ≥ ");
                if (parts is not [("Str" or "Dex" or "Int"), _]) continue;
                if (!_breaks.TryGetValue(change.Key, out var attributes)) _breaks[change.Key] = attributes = [];
                attributes.Add(parts[0]);
                _compensate.Add(parts[0]);
                unmet.Add(parts[0]);
            }
            foreach (var node in found.Where(n => !_request.LockedNodes.Contains(n.Id) &&
                         (n.Kind is "Notable" or "Keystone" || n.Ascendancy is not null))
                         .OrderBy(n => n.Path.Count).ThenBy(n => n.Id).Take(_settings.PassiveCandidates))
                work.Add(new(node.Name, node.Kind, node.Path.Count, node.Ascendancy is not null, false,
                    Modification.Allocate(node.Id)));
            foreach (var attribute in unmet)
            {
                var word = attribute switch { "Str" => "Strength", "Dex" => "Dexterity", _ => "Intelligence" };
                foreach (var node in found.Where(n => n.Choices.Count > 0).OrderBy(n => n.Path.Count).ThenBy(n => n.Id).Take(6))
                {
                    var choice = node.Choices.ToList().FindIndex(c => c.Contains(word, StringComparison.OrdinalIgnoreCase)) + 1;
                    if (choice <= 0) continue;
                    var name = $"{AdvisorNames.Metric(attribute)} · узел {node.Id}";
                    var allocation = Modification.Allocate(node.Id, choice);
                    work.Add(new(name, "Attribute", node.Path.Count, false, false, allocation));
                    _attributeNodes.Add((attribute, name, node.Path.Count, allocation));
                }
            }
            var leaves = (_facts.Profile.Leaves ?? []).Where(l => !_request.LockedNodes.Contains(l.Id)).ToArray();
            if (leaves.Length > _settings.RespecCandidates)
                Note($"Крайних узлов {leaves.Length}, проверяются первые {_settings.RespecCandidates}; в режиме Deep больше.");
            foreach (var leaf in leaves.Take(_settings.RespecCandidates))
                work.Add(new(leaf.Name, leaf.Kind, -1, leaf.Ascendancy is not null, true, Modification.Deallocate(leaf.Id)));

            var screened = await ScreenAsync(work, w => w.Change, "Пассивы: отдельные узлы", token);
            var trials = screened.Select(x =>
            {
                var points = x.Item.Removal ? -Math.Max(1, x.Result.Removed?.Count ?? 1) : x.Item.Points;
                return new PassiveTrial(x.Item.Name, x.Item.Kind, points, x.Item.Ascendancy, x.Item.Removal, x.Item.Change,
                    Judge(PassiveSlot, x.Item.Change, x.Result), Limits.Violations(x.Item.Change, x.Result), false);
            }).ToList();

            // Allocations: best score per point. Removals: smallest loss first.
            double PerPoint(PassiveTrial t) => Gain(t.Result) / Math.Max(1, t.Points);
            var allocations = trials.Where(t => !t.Removal).OrderByDescending(PerPoint)
                .ThenBy(t => t.Points).ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
            var removals = trials.Where(t => t.Removal).OrderByDescending(t => Gain(t.Result))
                .ThenBy(t => t.Name, StringComparer.Ordinal).ToList();
            var ordered = allocations.Concat(removals).ToList();
            _report = _report with { Passives = [.. ordered] };

            foreach (var trial in allocations.Where(t => t.Limits.Count == 0 && Improves(t.Result)).Take(_settings.Verified))
            {
                var calculation = await IsolatedAsync(trial.Change, token).ConfigureAwait(false);
                if (calculation is null) break;
                var judged = Judge(PassiveSlot, trial.Change, calculation);
                Compare(trial.Result, judged);
                var index = ordered.IndexOf(trial);
                ordered[index] = trial with { Result = judged, Verified = true };
                if (Improves(judged))
                    Add("Пассивы", $"{(trial.Kind == "Keystone" ? "Ключевой узел" : "Узел")}: {trial.Name} (очков: {trial.Points})",
                        [$"Выделить путь до «{trial.Name}»: {calculation.Added?.Count ?? trial.Points} узл."], trial.Change, judged,
                        calculation, 0m, "Тратит свободные очки пассивов.");
            }
            _report = _report with { Passives = [.. ordered] };
            if (available + _goals.FreeAscendancy == 0)
                Note("Свободных очков и перераспределения не задано: варианты пассивов показаны только для сравнения.");
            return screened.Count < work.Count ? $"Проверено {screened.Count} из {work.Count} вариантов." : null;
        }

        private async Task<string?> GlobalAsync(CancellationToken token)
        {
            var candidates = new List<GearCandidate>();
            var slots = new List<SlotState>();
            void Slot(string name, SlotMode mode = SlotMode.Optimize)
            {
                if (slots.All(s => s.Slot != name)) slots.Add(new(name, mode, "", ""));
            }
            Slot(PassiveSlot);
            Slot(SupportSlot);
            foreach (var set in (_report.Supports?.Sets ?? []).Where(s => s.Verified).Take(_settings.Verified))
                candidates.Add(AdvisorRules.Candidate("support:" + set.Change.Key, string.Join(", ", set.Names), set.Change,
                    [SupportSlot], "Умения"));
            // Attribute nodes that only make another candidate wearable have no gain of their own but must take part.
            var allocations = _report.Passives.Where(t => !t.Removal && Gain(t.Result) > 0).Take(14)
                .Concat(_compensate.Count == 0 ? [] : _report.Passives.Where(t => t.Kind == "Attribute").OrderBy(t => t.Points).Take(6))
                .Distinct().ToArray();
            var removals = _goals.MaxRespec > 0
                ? _report.Passives.Where(t => t.Removal && t.Result.Evaluation.Error is null).Take(8).ToArray() : [];
            foreach (var trial in allocations.Concat(removals))
            {
                // Each node is its own position, so several allocations and removals can be combined.
                var slot = (trial.Removal ? "Убрать · " : "Узел · ") + trial.Name + " #" + trial.Change.Key[..6];
                if (_goals.FreePoints + _goals.MaxRespec + _goals.FreeAscendancy == 0) continue;
                Slot(slot);
                candidates.Add(AdvisorRules.Candidate("passive:" + trial.Change.Key, (trial.Removal ? "убрать " : "") + trial.Name,
                    trial.Change, [slot], "Пассивы"));
            }
            foreach (var item in _request.Equipment)
            foreach (var slot in item.Slots)
            {
                Slot(slot, _request.LockedSlots.Contains(slot) ? SlotMode.Locked : SlotMode.Optimize);
                var equip = Modification.Equip(slot, item.Raw);
                candidates.Add(item with { Raw = equip.Serialize(), Slots = [slot] });
                // An item that needs attributes also enters together with a node that supplies them: the search would
                // otherwise have to find both halves at once.
                if (_goals.FreePoints + _goals.MaxRespec == 0 || !_breaks.TryGetValue(equip.Key, out var needed)) continue;
                foreach (var node in needed.SelectMany(a => _attributeNodes.Where(n => n.Attribute == a)
                             .OrderBy(n => n.Points).Take(2)))
                    if (equip.Merge(node.Change) is { } bundle)
                        candidates.Add(item with
                        {
                            Id = item.Id + "+" + node.Change.Key[..12], Name = item.Name + " + " + node.Name,
                            Raw = bundle.Serialize(), Slots = [slot], Source = BundleSource
                        });
            }
            if (candidates.Count == 0) return "Нет ни одного кандидата для сочетаний.";
            var rules = _rules with { Slots = slots };
            var combinations = new AdvisorCombinationEvaluator(new Counting(this), _goals, _dps, Limits);
            var allowance = Math.Min(_budget.Remaining, _settings.GlobalCalculations);
            if (allowance < 2) return "На общий поиск не осталось расчётов.";
            var mode = _settings.Mode switch
            {
                AdvisorMode.Quick => SearchMode.Quick, AdvisorMode.Balanced => SearchMode.Balanced, _ => SearchMode.Deep
            };
            var left = _settings.Duration - _budget.Elapsed;
            var search = new GearSearchEngine(combinations);
            var settings = SearchSettings.For(mode) with
            {
                MaxEvaluations = allowance, MaxDuration = left > TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1),
                CandidatesPerSlot = Math.Max(SearchSettings.For(mode).CandidatesPerSlot, _settings.Verified)
            };
            var result = await search.RunAsync(rules, candidates, _facts.BaselineHash + _facts.Runtime, settings,
                new Direct<SearchProgress>(p => Publish("Общий поиск: " + p.Phase, p.Evaluated, allowance)), token)
                .ConfigureAwait(false);
            _globalCalculations = result.Calculations;
            _exhaustive = result.Exhaustive;
            _limited |= result.Stop is StopReason.EvaluationLimit or StopReason.TimeLimit;
            if (result.Stop == StopReason.Cancelled) _cancelled = true;
            _report = _report with { Notes = _report.Notes.AddRange(result.Notes) };
            foreach (var rejected in result.Pools.Rejected.Take(20))
                Note($"Не участвует: {rejected.Item.Name} ({rejected.Slot}) — {rejected.Reason}.");

            // Equipment on its own, as calculated by the search.
            var trials = result.Evaluated.Where(e => e.Combination.Replacements == 1)
                .Select(e => (Pair: e.Combination.Items.Single(), Result: e))
                .Where(x => x.Pair.Value.Source is not ("Умения" or "Пассивы"))
                .Select(x => new EquipmentTrial(x.Pair.Key, x.Pair.Value.Name, x.Pair.Value.PurchaseCost,
                    x.Pair.Value.Ownership, x.Result))
                .OrderBy(t => t.Result, Comparer<EvaluatedCombination>.Create(GearJudge.Compare)).ToArray();
            _report = _report with { Equipment = [.. trials] };

            // A combination whose part reaches the same result is not offered: the rest would be spent for nothing.
            var useful = result with { Evaluated = WithoutIdleParts(result.Evaluated) };
            var improving = useful.Feasible.Where(r => r.Combination.Replacements > 0 && Improves(r)).ToArray();
            var plans = OptimizationPlans.Alternatives(rules, useful).ToList();
            var free = improving.FirstOrDefault(r => r.Cost == 0);
            if (free is not null && plans.All(p => p.Result.Combination.Identity != free.Combination.Identity))
                plans.Add(new(["Без покупок предметов"], free));
            var chosen = plans.Select(p => p.Result).Concat(improving.Take(_settings.Verified * 2))
                .DistinctBy(r => r.Combination.Identity).ToArray();
            foreach (var entry in chosen.Where(Improves))
            {
                if (AdvisorCombinationEvaluator.Merge(entry.Combination) is not { } change ||
                    combinations.Known(change) is not { } calculation) continue;
                _isolated[change.Key] = calculation;
                var names = entry.Combination.Items.Select(pair => Label(pair.Key, pair.Value)).ToArray();
                var sources = entry.Combination.Items.Values.Select(i => i.Source is "Умения" or "Пассивы" ? i.Source : "Экипировка")
                    .Distinct().ToArray();
                var category = sources.Length > 1 || entry.Combination.Items.Values.Any(i => i.Source == BundleSource)
                    ? "Комбинация" : sources[0];
                var cost = entry.Cost;
                var paid = entry.Combination.Items.Values.Where(i => i.Ownership == Ownership.ForSale).ToArray();
                var note = paid.Length > 0
                    ? $"{cost:0.########} бож. сф. по ценам объявлений на момент наблюдения."
                    : "Без покупок предметов" + (sources.Contains("Умения") ? "; камни должны быть у вас." : ".");
                var plan = plans.FirstOrDefault(p => p.Result.Combination.Identity == entry.Combination.Identity);
                Add(category, plan is null ? string.Join(" + ", names) : plan.Names[0] + ": " + string.Join(" + ", names),
                    entry.Combination.Items.SelectMany(pair => Actions(pair.Key, pair.Value)).ToArray(), change, entry,
                    calculation, cost, note);
            }

            var planner = new PurchasePlanner(combinations, new GearEvaluationCache());
            foreach (var plan in plans.Where(p => p.Result.Feasible && p.Result.Combination.Replacements > 0).Take(3))
            {
                if (_budget.Exhausted) return "Порядок шагов построен не для всех планов: исчерпан лимит.";
                var purchase = await planner.BuildAsync(rules, plan.Result.Combination, "roadmap", token).ConfigureAwait(false);
                var previous = _baseline;
                var cumulative = GearCombination.Baseline;
                var steps = new List<RoadmapStep>();
                foreach (var step in purchase.Steps)
                {
                    cumulative = cumulative.With(step.Slot, step.Item);
                    var state = AdvisorCombinationEvaluator.Merge(cumulative) ?? Modification.None;
                    steps.Add(new(step.Number, string.Join("; ", Actions(step.Slot, step.Item)), step.Cost, step.Cumulative,
                        Translate(step.State.Violations, state), Deltas(previous, step.State.Evaluation), state));
                    previous = step.State.Evaluation;
                }
                var total = AdvisorCombinationEvaluator.Merge(plan.Result.Combination) ?? Modification.None;
                _report = _report with
                {
                    Roadmaps = _report.Roadmaps.Add(new(plan.Title, steps, purchase.SafeEveryStep,
                        purchase.Warnings.Select(w => w.Replace("Купите всю группу до установки", "Выполните всю группу вместе")
                            .Replace("Advisor.Legal -1 < 0.", "не хватает очков.")).ToArray(), total))
                };
            }
            return result.Stop switch
            {
                StopReason.EvaluationLimit => "Достигнут лимит расчётов: не все сочетания проверены.",
                StopReason.TimeLimit => "Достигнут лимит времени: не все сочетания проверены.",
                StopReason.Cancelled => "Отменено.",
                _ => null
            };
        }

        private static string Label(string slot, GearCandidate item) => item.Source switch
        {
            "Умения" => "камни: " + item.Name,
            "Пассивы" => "узел " + item.Name,
            _ => slot + ": " + item.Name
        };

        private static IReadOnlyList<EvaluatedCombination> WithoutIdleParts(IReadOnlyList<EvaluatedCombination> results)
        {
            static HashSet<string> Parts(EvaluatedCombination e) =>
                e.Combination.Items.Select(p => p.Key + "=" + p.Value.Id).ToHashSet(StringComparer.Ordinal);
            var feasible = results.Where(r => r.Feasible && r.RankScore.HasValue)
                .Select(r => (Result: r, Parts: Parts(r))).ToArray();
            return results.Where(r =>
            {
                if (r.RankScore is not double score) return true;
                var own = Parts(r);
                return !feasible.Any(other => other.Parts.Count > 0 && other.Parts.IsProperSubsetOf(own) &&
                    other.Result.RankScore >= score - Slack(score));
            }).ToArray();
        }

        private static double Slack(double value) => 1e-7 * Math.Max(1, Math.Abs(value));

        /// <summary>
        /// Removes advice that adds nothing: a larger change that is no better than a part of it, and a node that
        /// reaches the same result for more points.
        /// </summary>
        public static ImmutableList<Recommendation> Prune(ImmutableList<Recommendation> all)
        {
            static HashSet<string> Parts(Modification m) =>
            [
                .. m.Gems.Select(g => $"g{g.Group}:{g.Position}:{g.Key}:{g.Remove}"), .. m.Nodes.Select(n => $"n{n.Id}:{n.Choice}"),
                .. m.RemoveNodes.Select(n => "r" + n), .. m.Equipment.Select(e => $"e{e.Slot}:{e.Item}"),
                .. m.Config.Select(c => "c" + c.Name)
            ];
            bool Covers(Recommendation b, Recommendation a) => b.Score is double better && a.Score is double score &&
                better >= score - Slack(score) && b.Feasible && a.Resolves.All(b.Resolves.Contains);
            return all.Where(a => !all.Any(b => b.Id != a.Id && Covers(b, a) &&
                (Parts(b.Change).IsProperSubsetOf(Parts(a.Change)) ||
                 b.Category == a.Category && a.Category == "Пассивы" && b.Points + b.AscendancyPoints < a.Points + a.AscendancyPoints &&
                 Math.Abs(b.Score!.Value - a.Score!.Value) <= Slack(a.Score!.Value)))).ToImmutableList();
        }

        private IEnumerable<string> Actions(string slot, GearCandidate item) => item.Source switch
        {
            "Умения" => DescribeGems(Modification.Parse(item.Raw)),
            "Пассивы" => [slot.StartsWith("Убрать", StringComparison.Ordinal)
                ? "Снять узел «" + item.Name.Replace("убрать ", "") + "»" : "Выделить путь до «" + item.Name + "»"],
            BundleSource => item.Name.Split(" + ", 2) is [var worn, var node]
                ? [$"{slot}: надеть «{worn}»", $"Выделить путь до «{node}» — без него предмет не надеть"]
                : [$"{slot}: надеть «{item.Name}»"],
            _ => [$"{slot}: надеть «{item.Name}»" + (item.Ownership == Ownership.ForSale ? " (купить)" : " (ваш предмет)")]
        };

        private IReadOnlyList<string> DescribeGems(Modification change)
        {
            var group = _facts.Profile.Main;
            return change.Gems.Select(edit =>
            {
                var old = group?.Gems?.FirstOrDefault(g => g.Position == edit.Position)?.Name;
                var name = _facts.Profile.Supports?.FirstOrDefault(s => s.Key == edit.Key)?.Name ?? edit.Key;
                return edit.Remove ? $"Убрать поддержку «{old}»" :
                    old is null ? $"Добавить поддержку «{name}»" : $"Заменить «{old}» на «{name}»";
            }).ToArray();
        }

        private EvaluatedCombination Judge(string slot, Modification change, Calculation calculation) =>
            GearJudge.Judge(_rules, _baseline, AdvisorRules.Single(slot, change, slot),
                AdvisorRules.Evaluation(_goals, _dps, calculation, Limits.Violations(change, calculation)));

        private double Gain(EvaluatedCombination result) =>
            result.Evaluation.Error is null ? result.RankScore ?? 0 : double.MinValue;

        private bool Improves(EvaluatedCombination result) => result.Feasible && result.RankScore > 1e-6;

        private void Compare(EvaluatedCombination screened, EvaluatedCombination isolated)
        {
            if (Math.Abs((screened.RankScore ?? 0) - (isolated.RankScore ?? 0)) >
                1e-6 * Math.Max(1, Math.Abs(isolated.RankScore ?? 0))) _mismatches++;
        }

        private IReadOnlyList<MetricDelta> Deltas(GearEvaluation before, GearEvaluation after) =>
            KeyMetrics.Prepend(_dps).Distinct()
                .Select(key => new MetricDelta(key, before.Metric(key), after.Metric(key)))
                .Where(d => d.Before != d.After && (d.Change is null || Math.Abs(d.Change.Value) > 1e-9)).ToArray();

        private IReadOnlyList<string> Translate(IReadOnlyList<string> violations, Modification change)
        {
            var calculation = _isolated.GetValueOrDefault(change.Key);
            return violations.SelectMany(v => v.StartsWith(AdvisorRules.Legal, StringComparison.Ordinal)
                ? calculation is null ? ["Не хватает очков или лимита перераспределения."] : Limits.Violations(change, calculation)
                : (IEnumerable<string>)[v]).ToArray();
        }

        private void Add(string category, string title, IReadOnlyList<string> actions, Modification change,
            EvaluatedCombination judged, Calculation calculation, decimal? cost, string costNote)
        {
            if (change.Empty || _report.Recommendations.Any(r => r.Change.Key == change.Key)) return;
            _isolated.TryAdd(change.Key, calculation);
            var evaluation = judged.Evaluation;
            var deltas = Deltas(_baseline, evaluation);
            var after = _facts with
            {
                Metrics = calculation.Metrics, Blocking = calculation.Blocking, Warnings = []
            };
            static bool Real(BuildIssue i) => i.Severity != Severity.Info &&
                i.Category is not (IssueCategory.Skills or IssueCategory.Configuration or IssueCategory.Data or IssueCategory.Equipment);
            var beforeIssues = _report.Issues.Where(Real).ToArray();
            var afterIssues = HealthAnalyzer.Analyze(after, _goals).Where(Real).ToArray();
            var resolves = beforeIssues.Where(b => afterIssues.All(a => a.Id != b.Id)).Select(i => i.Title).ToArray();
            var introduces = afterIssues.Where(a => beforeIssues.All(b => b.Id != a.Id)).Select(i => i.Title).ToArray();
            var downsides = deltas.Where(d => d.Change is double c && c * (d.Metric.EndsWith("Cost", StringComparison.Ordinal) ? -1 : 1) < 0)
                .Select(d => d.ToString()).ToArray();
            var points = calculation.Points.Normal - Limits.Baseline.Normal;
            var ascendancy = calculation.Points.Ascendancy - Limits.Baseline.Ascendancy;
            var respec = change.RemoveNodes.IsEmpty ? 0 : Math.Max(change.RemoveNodes.Length, calculation.Removed?.Count ?? 0);
            var dependencies = new List<string>();
            if (!change.Nodes.IsEmpty) dependencies.Add($"Путь: {calculation.Added?.Count ?? change.Nodes.Length} узл.; очки должны быть свободны.");
            if (respec > 0) dependencies.Add($"Перераспределение {respec} узл.; стоимость в золоте неизвестна.");
            if (!change.Gems.IsEmpty) dependencies.Add("Камни поддержки должны быть у вас, гнёзда — доступны.");
            if (!change.Equipment.IsEmpty) dependencies.Add("Предметы должны быть у вас или всё ещё продаваться.");
            var improved = deltas.Where(d => d.Change is double c && c * (d.Metric.EndsWith("Cost", StringComparison.Ordinal) ? -1 : 1) > 0)
                .Take(3).Select(d => d.ToString()).ToArray();
            var reason = (resolves.Length > 0 ? "Устраняет: " + string.Join("; ", resolves) + ". " : "") +
                (improved.Length > 0 ? "Растёт: " + string.Join("; ", improved) + "." : "Улучшает оценку по вашим весам.");
            var risk = judged.Violations.Count > 0 ? "Нарушает ограничения" :
                introduces.Length > 0 ? "Появляются новые проблемы: " + string.Join("; ", introduces) :
                downsides.Length > 0 ? $"Ухудшаются метрики: {downsides.Length}" : "Ухудшений ключевых метрик нет";
            var conditions = (_facts.Profile.Config ?? []).Count(HealthAnalyzer.IsConditionalInput);
            var availability = !change.Gems.IsEmpty || change.Equipment.Length > 0 && cost > 0;
            var status = availability || conditions > 0 ? Verification.Conditional : Verification.Verified;
            var statusReason = "Значения рассчитаны PoB2 для всего изменения целиком." +
                (availability ? " Наличие камней или предметов не подтверждено." : "") +
                (conditions > 0 ? $" Расчёт использует включённые настройки боя ({conditions})." : "");
            var recommendation = new Recommendation($"R{_report.Recommendations.Count + 1:000}", category, title, actions, reason,
                change, deltas, cost, costNote, Math.Max(0, points), Math.Max(0, ascendancy), respec, resolves, introduces,
                Translate(judged.Violations, change), downsides, dependencies, risk, status, statusReason,
                "Нажмите «Предпросмотр»: изменение рассчитывается заново целиком. Разбор значения — на вкладке Calcs сохранённой копии.",
                $"Текущая конфигурация · уровень противника {_facts.EnemyLevel} · «{_facts.Skill}»", _facts.Runtime,
                _facts.BaselineHash, judged.RankScore);
            _firstRecommendation ??= _clock.Elapsed.TotalSeconds;
            _report = _report with
            {
                Recommendations = [.. _report.Recommendations.Add(recommendation)
                    .OrderByDescending(r => r.Feasible).ThenByDescending(r => r.Resolves.Count > 0 && r.Introduces.Count == 0)
                    .ThenByDescending(r => r.Score ?? double.MinValue).ThenBy(r => r.Cost ?? decimal.MaxValue)
                    .ThenBy(r => r.Actions.Count).ThenBy(r => r.Change.Key, StringComparer.Ordinal)]
            };
        }

        private void Note(string text)
        {
            if (!_report.Notes.Contains(text)) _report = _report with { Notes = _report.Notes.Add(text) };
        }

        private void Publish(string stage, int done, int total) => _progress?.Report(new(_report,
            new(stage, _budget.Used, _budget.Limit, done, total, _clock.Elapsed)));

        private AdvisorReport Finish(bool cancelled)
        {
            _report = _report with
            {
                Recommendations = Prune(_report.Recommendations),
                Stats = new(_budget.Used, _budget.Screened, _globalCalculations, _verified, _mismatches,
                    _clock.Elapsed.TotalSeconds, _firstRecommendation, _limited || _budget.Exhausted, cancelled, _exhaustive)
            };
            Publish(cancelled ? "Отменено" : "Готово", 1, 1);
            return _report;
        }

        private sealed class Forward(Session session) : IProgress<AnalysisProgress>
        {
            public void Report(AnalysisProgress value) => session._progress?.Report(new(session._report, value));
        }

        private sealed class Direct<T>(Action<T> report) : IProgress<T>
        {
            public void Report(T value) => report(value);
        }

        /// <summary>Charges the shared session budget for every calculation of the combination search.</summary>
        private sealed class Counting(Session session) : IAdvisorEvaluator
        {
            public async Task<Calculation> CalculateAsync(Modification change, CancellationToken token)
            {
                if (session._isolated.TryGetValue(change.Key, out var known)) return known;
                if (session._budget.Take(1) == 0) return Calculation.Failed("Исчерпан общий лимит расчётов сессии.");
                var result = await session._evaluator.CalculateAsync(change, token).ConfigureAwait(false);
                if (result.Error is null || result.Permanent) session._isolated[change.Key] = result;
                return result;
            }

            public Task<IReadOnlyList<Calculation>> ScreenAsync(IReadOnlyList<Modification> changes, CancellationToken token) =>
                session._evaluator.ScreenAsync(changes, token);
        }
    }
}
