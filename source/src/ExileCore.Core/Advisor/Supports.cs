using System.Collections.Immutable;
using ExileCore.Core.Gear;

namespace ExileCore.Core.Advisor;

public enum SupportStatus { Effective, NoBenefit, NotApplied, Unsupported }

public sealed record SupportTrial(SupportOption Option, SupportStatus Status, EvaluatedCombination? Result,
    string Replaces, Modification Change);

public sealed record SupportSet(IReadOnlyList<string> Names, Modification Change, EvaluatedCombination Result,
    bool Verified);

public sealed record SupportReport(string? Skill, int Group, int Sockets, IReadOnlyList<string> Current,
    IReadOnlyList<SupportTrial> Trials, IReadOnlyList<SupportSet> Sets, bool Exhaustive, int SetsChecked,
    int Compatible, IReadOnlyList<string> Notes);

/// <summary>The support sockets of the main socket group that the search may change.</summary>
public sealed class SupportSockets
{
    private readonly GroupFact _group;

    private SupportSockets(GroupFact group, IReadOnlyList<GemFact> current, int sockets)
    {
        _group = group;
        Current = current;
        Sockets = sockets;
    }

    public IReadOnlyList<GemFact> Current { get; }
    public int Sockets { get; }
    public int Group => _group.Index;
    public IReadOnlyList<string> CurrentEffects => Current.Select(g => g.EffectId!).ToArray();

    /// <summary>Locked, disabled, unknown and item-granted gems keep their places.</summary>
    public static SupportSockets? From(BuildProfile profile, int requestedSockets,
        IReadOnlySet<string>? locked = null)
    {
        if (profile.Main is not { FromItem: false } group) return null;
        var current = (group.Gems ?? []).Where(g => g is { Support: true, Enabled: true, FromItem: false, Known: true } &&
            g.EffectId is not null && locked?.Contains(g.EffectId) != true).ToArray();
        var fixedSupports = (group.Gems ?? []).Count(g => g.Support && g.Enabled) - current.Length;
        var free = requestedSockets == 0 ? current.Length : Math.Max(0, requestedSockets - fixedSupports);
        return new(group, current, free);
    }

    /// <summary>
    /// The change that leaves exactly these supports in the replaceable sockets. Supports that stay are not
    /// touched, so the same set always gives the same change.
    /// </summary>
    public Modification Change(IReadOnlyCollection<SupportOption> added, IReadOnlyCollection<string> kept)
    {
        var edits = new List<GemEdit>();
        var freed = new Queue<GemFact>(Current.Where(g => !kept.Contains(g.EffectId!)).OrderBy(g => g.Position));
        var next = (_group.Gems?.Count ?? 0) + 1;
        foreach (var option in added.OrderBy(o => o.EffectId, StringComparer.Ordinal))
        {
            var position = freed.Count > 0 ? freed.Dequeue().Position : next++;
            edits.Add(new(Group, position, option.Key, option.Level));
        }
        edits.AddRange(freed.Select(gem => new GemEdit(Group, gem.Position, null, Remove: true)));
        return Modification.Of([.. edits.OrderBy(e => e.Position)]);
    }
}

/// <summary>
/// Searches sets of support gems. A set is the unit of search: the same gems in another order are one candidate,
/// and every value comes from calculating the whole set.
/// </summary>
public sealed class SupportOptimizer(IAdvisorEvaluator evaluator, AdvisorGoals goals, string dps,
    GearRules rules, GearEvaluation baseline, AdvisorSettings settings)
{
    private const string Slot = "Умения";
    private readonly Dictionary<string, EvaluatedCombination> _screened = new(StringComparer.Ordinal);

    /// <summary>
    /// The supports worth calculating: by default one rank per family (the highest) and no rare Lineage gems,
    /// ordered so that gems sharing tags with the skill come first when the budget is short.
    /// </summary>
    public static IReadOnlyList<SupportOption> Candidates(BuildProfile profile, AdvisorGoals goals)
    {
        var options = (profile.Supports ?? []).GroupBy(o => o.EffectId).Select(g => g.First())
            .Where(o => goals.LineageSupports || !o.Lineage);
        if (!goals.LowerTiers)
            options = options.GroupBy(o => o.Family ?? o.EffectId)
                .Select(g => g.OrderByDescending(o => o.Tier).ThenBy(o => o.EffectId, StringComparer.Ordinal).First());
        var skill = Tags(profile.SkillTags).Concat(profile.SkillTypes ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return options.OrderByDescending(o => Tags(o.Tags).Count(skill.Contains))
            .ThenBy(o => o.Name, StringComparer.Ordinal).ToArray();

        static IEnumerable<string> Tags(string? text) => (text ?? "").Split([',', ' '],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static long Combinations(int items, int size)
    {
        if (size < 0 || size > items) return 0;
        long result = 1;
        for (var i = 1; i <= size; i++) result = result * (items - size + i) / i;
        return result;
    }

    public async Task<SupportReport> RunAsync(BuildFacts facts, SupportSockets sockets, WorkBudget budget, int reserve,
        IProgress<AnalysisProgress>? progress, CancellationToken token)
    {
        var notes = new List<string>();
        var every = (facts.Profile.Supports ?? []).GroupBy(o => o.EffectId).Select(g => g.First()).ToArray();
        var options = Candidates(facts.Profile, goals);
        var byEffect = every.ToDictionary(o => o.EffectId, StringComparer.Ordinal);
        var present = sockets.CurrentEffects.ToHashSet(StringComparer.Ordinal);
        var currentNames = sockets.Current.Select(g => g.Name).ToArray();
        var trials = new List<SupportTrial>();
        var sets = new List<SupportSet>();
        if (sockets.Sockets == 0)
            notes.Add("У основного умения нет заменяемых гнёзд поддержки. Укажите число гнёзд в настройках анализа.");
        if (sockets.Sockets > sockets.Current.Count)
            notes.Add($"Заняты не все гнёзда ({sockets.Current.Count} из {sockets.Sockets}). Наличие свободных гнёзд в игре не проверяется.");
        var elsewhere = (facts.Profile.Groups ?? []).Where(g => g.Index != sockets.Group)
            .SelectMany(g => g.Gems ?? []).Where(g => g.Support && g.EffectId is not null).Select(g => g.EffectId!).ToHashSet();
        var candidates = options.Where(o => !present.Contains(o.EffectId)).ToArray();
        string Family(string effect) => byEffect.GetValueOrDefault(effect)?.Family ?? effect;
        if (every.Length > options.Count)
            notes.Add($"Из {every.Length} совместимых камней рассчитываются {options.Count}" +
                (goals.LowerTiers ? "" : ": по одному старшему рангу семейства") +
                (goals.LineageSupports ? "." : ", без редких Lineage-камней.") + " Это меняется в настройках анализа.");
        var exhaustive = false;
        var evaluated = new Dictionary<string, (string[] Set, Modification Change)>(StringComparer.Ordinal);
        if (sockets.Sockets == 0 || candidates.Length == 0)
            return new(facts.Skill, sockets.Group, sockets.Sockets, currentNames, trials, sets, false, 0, every.Length, notes);

        // The replaceable support whose removal costs least is the one a single new gem replaces.
        var removals = sockets.Current.Select(gem => (Gem: gem, Change: sockets.Change([],
            sockets.CurrentEffects.Where(e => e != gem.EffectId).ToArray()))).ToArray();
        var removed = await ScreenAsync(removals.Select(r => r.Change).ToArray(), "Поддержки: вклад текущих камней",
            budget, reserve, progress, token);
        var weakest = removals.Where(r => removed.ContainsKey(r.Change.Key))
            .OrderBy(r => removed[r.Change.Key], Comparer<EvaluatedCombination>.Create(GearJudge.Compare))
            .Select(r => r.Gem).FirstOrDefault();
        var full = sockets.Current.Count >= sockets.Sockets;
        if (full && weakest is null) return Result();

        Modification SingleChange(SupportOption option) => sockets.Change([option],
            sockets.CurrentEffects.Where(e => !full || e != weakest!.EffectId).ToArray());

        var singles = candidates.Select(o => (Option: o, Change: SingleChange(o))).ToArray();
        var screened = await ScreenAsync(singles.Select(s => s.Change).ToArray(), "Поддержки: одиночные замены",
            budget, reserve, progress, token);
        foreach (var (option, change) in singles)
        {
            if (!screened.TryGetValue(change.Key, out var result)) continue;
            var status = result.Evaluation.Error is not null ? SupportStatus.Unsupported :
                _unused.Contains(change.Key) ? SupportStatus.NotApplied :
                Benefit(result) ? SupportStatus.Effective : SupportStatus.NoBenefit;
            trials.Add(new(option, status, result, full ? weakest!.Name : "свободное гнездо", change));
        }
        trials.Sort((a, b) => a.Status != b.Status ? a.Status.CompareTo(b.Status) : GearJudge.Compare(a.Result!, b.Result!));
        if (screened.Count < singles.Length)
            notes.Add($"Проверено {screened.Count} из {singles.Length} совместимых камней: закончился лимит расчётов.");

        // Candidates for combinations: best by the goal, by damage and by defence. A gem without benefit alone
        // can still matter next to another one, so a few of those stay too.
        var useful = trials.Where(t => t.Status is SupportStatus.Effective or SupportStatus.NoBenefit).ToArray();
        var shortlist = useful.Take(settings.SupportShortlist)
            .Concat(useful.OrderByDescending(t => t.Result!.Metric(dps) ?? 0).Take(3))
            .Concat(useful.OrderByDescending(t => t.Result!.Metric("TotalEHP") ?? 0).Take(2))
            .Concat(useful.OrderBy(t => t.Result!.Metric("ManaCost") ?? double.MaxValue).Take(1))
            .Select(t => t.Option.EffectId).Distinct().ToList();
        var universe = shortlist.Concat(present.Where(byEffect.ContainsKey)).Concat(present).Distinct().ToArray();
        var size = Math.Min(sockets.Sockets, universe.Length);
        var space = Combinations(universe.Length, size) + Combinations(universe.Length, size - 1);

        Modification SetChange(IReadOnlyCollection<string> set) => sockets.Change(
            set.Where(e => !present.Contains(e)).Select(e => byEffect[e]).ToArray(), set.Where(present.Contains).ToArray());

        var allowance = int.MaxValue;
        async Task<List<(string[] Set, EvaluatedCombination Result)>> ScoreAsync(IEnumerable<string[]> wanted, string stage)
        {
            var list = wanted.Select(s => (Set: s.Order(StringComparer.Ordinal).ToArray(), Change: SetChange(s)))
                // Two supports of one family cannot both work.
                .Where(s => s.Set.Select(Family).Distinct().Count() == s.Set.Length)
                .DistinctBy(s => s.Change.Key).ToArray();
            // Only sets that were never calculated count against the limit of this search.
            var fresh = list.Where(s => !s.Change.Empty && !_screened.ContainsKey(s.Change.Key)).Select(s => s.Change.Key)
                .ToArray();
            if (fresh.Length > allowance)
            {
                var skipped = fresh.Skip(Math.Max(0, allowance)).ToHashSet();
                list = list.Where(s => !skipped.Contains(s.Change.Key)).ToArray();
            }
            allowance -= Math.Min(fresh.Length, Math.Max(0, allowance));
            var results = await ScreenAsync(list.Select(s => s.Change).ToArray(), stage, budget, reserve, progress, token);
            var scored = new List<(string[], EvaluatedCombination)>();
            foreach (var (set, change) in list)
                if (results.TryGetValue(change.Key, out var result))
                {
                    if (!change.Empty && !_unused.Contains(change.Key)) evaluated[change.Key] = (set, change);
                    scored.Add((set, result));
                }
            return scored;
        }

        var ordering = Comparer<EvaluatedCombination>.Create(GearJudge.Compare);
        if (space <= settings.SupportSets)
        {
            var all = Subsets(universe, size).Concat(size > 0 ? Subsets(universe, size - 1) : []).ToArray();
            var scored = await ScoreAsync(all, "Поддержки: все сочетания отобранных камней");
            // Exhaustive only over the shortlist, and only when nothing was cut off by the budget.
            exhaustive = scored.Count == all.Where(s => s.Select(Family).Distinct().Count() == s.Length)
                .Select(s => SetChange(s).Key).Distinct().Count();
        }
        else
        {
            allowance = settings.SupportSets;
            // Greedy: the best addition at each step.
            string[] greedy = [];
            for (var depth = 0; depth < size && allowance > 0; depth++)
            {
                var next = await ScoreAsync(universe.Except(greedy).Select(e => greedy.Append(e).ToArray()),
                    "Поддержки: жадный подбор");
                if (next.Count == 0) break;
                greedy = next.OrderBy(x => x.Result, ordering).First().Set;
            }
            // Pairs: two gems that only work together are invisible to the greedy step.
            if (size >= 2)
            {
                var pairs = await ScoreAsync(Subsets(universe, 2), "Поддержки: пары");
                var beam = pairs.OrderBy(x => x.Result, ordering).Take(Math.Max(3, settings.SupportShortlist / 3))
                    .Select(x => x.Set).ToList();
                // Beam: the best partial sets grow one gem at a time.
                for (var depth = 2; depth < size && allowance > 0 && beam.Count > 0; depth++)
                {
                    var children = beam.SelectMany(parent => universe.Except(parent).Select(e => parent.Append(e).ToArray()))
                        .DistinctBy(s => string.Join("|", s.Order(StringComparer.Ordinal))).ToArray();
                    var scored = await ScoreAsync(children, "Поддержки: Beam Search");
                    beam = scored.OrderBy(x => x.Result, ordering).Take(Math.Max(3, settings.SupportShortlist / 3))
                        .Select(x => x.Set).ToList();
                }
            }
            // Local search: exchange one gem in the best sets while it helps.
            for (var round = 0; round < 4 && allowance > 0; round++)
            {
                var best = evaluated.Values.OrderBy(v => _screened[v.Change.Key], ordering).Take(2).ToArray();
                var swaps = best.SelectMany(v => v.Set.SelectMany(old => universe.Except(v.Set)
                        .Select(add => v.Set.Where(e => e != old).Append(add).ToArray())))
                    .Where(s => !evaluated.ContainsKey(SetChange(s).Key)).ToArray();
                if (swaps.Length == 0) break;
                await ScoreAsync(swaps, "Поддержки: локальный поиск");
            }
        }

        // The best screened sets are calculated again in isolation before they are offered.
        var top = evaluated.Values.OrderBy(v => _screened[v.Change.Key], ordering).Take(settings.Verified).ToArray();
        foreach (var (set, change) in top)
        {
            token.ThrowIfCancellationRequested();
            if (budget.Take(1) == 0)
            {
                Limited = true;
                break;
            }
            var calculation = await evaluator.CalculateAsync(change, token).ConfigureAwait(false);
            var judged = Judge(change, calculation);
            if (calculation.UnusedGems is { Count: > 0 }) continue;
            var names = set.Select(e => byEffect.GetValueOrDefault(e)?.Name ??
                sockets.Current.First(g => g.EffectId == e).Name).ToArray();
            sets.Add(new(names, change, judged, calculation.Error is null));
        }
        sets.Sort((a, b) => GearJudge.Compare(a.Result, b.Result));
        if (elsewhere.Overlaps(sets.SelectMany(s => s.Change.Gems).Select(g => every.FirstOrDefault(o => o.Key == g.Key)?.EffectId ?? "")))
            notes.Add("Часть предложенных камней уже стоит в другой группе. Ограничения игры на повторы не проверяются.");
        notes.Add("Наличие камней, их уровень и качество в игре не проверяются: новый камень считается максимального уровня без качества.");
        return Result();

        SupportReport Result() => new(facts.Skill, sockets.Group, sockets.Sockets, currentNames, trials, sets,
            exhaustive, evaluated.Count, every.Length, notes);
    }

    private readonly HashSet<string> _unused = new(StringComparer.Ordinal);

    /// <summary>True when the shared budget cut the search short.</summary>
    public bool Limited { get; private set; }

    private bool Benefit(EvaluatedCombination result)
    {
        bool Better(string metric, int direction) => result.Metric(metric) is double after &&
            baseline.Metric(metric) is double before && (after - before) * direction > Math.Max(1e-6, Math.Abs(before) * 1e-6);
        return Better(dps, 1) || Better("TotalEHP", 1) || Better("ManaCost", -1) || Better(AdvisorRules.Health, 1) ||
               Better("FullDPS", 1) || Better("Speed", 1);
    }

    private EvaluatedCombination Judge(Modification change, Calculation calculation) => GearJudge.Judge(rules, baseline,
        AdvisorRules.Single(Slot, change, "Поддержки"), AdvisorRules.Evaluation(goals, dps, calculation));

    private async Task<Dictionary<string, EvaluatedCombination>> ScreenAsync(Modification[] changes, string stage,
        WorkBudget budget, int reserve, IProgress<AnalysisProgress>? progress, CancellationToken token)
    {
        var result = new Dictionary<string, EvaluatedCombination>(StringComparer.Ordinal);
        var pending = new List<Modification>();
        foreach (var change in changes.DistinctBy(c => c.Key))
            if (change.Empty) result[change.Key] = Judge(change, new(baseline.Metrics, baseline.Blocking, baseline.SkillId, new(0, 0, 0, 0, 0)));
            else if (_screened.TryGetValue(change.Key, out var known)) result[change.Key] = known;
            else pending.Add(change);
        var done = 0;
        foreach (var chunk in pending.Chunk(settings.Batch))
        {
            token.ThrowIfCancellationRequested();
            var granted = budget.Take(Math.Min(chunk.Length, Math.Max(0, budget.Remaining - reserve)), screening: true);
            if (granted < chunk.Length) Limited = true;
            if (granted == 0) break;
            var batch = chunk.Take(granted).ToArray();
            var calculations = await evaluator.ScreenAsync(batch, token).ConfigureAwait(false);
            for (var i = 0; i < batch.Length; i++)
            {
                var judged = Judge(batch[i], calculations[i]);
                _screened[batch[i].Key] = result[batch[i].Key] = judged;
                if (calculations[i].UnusedGems is { Count: > 0 }) _unused.Add(batch[i].Key);
            }
            done += batch.Length;
            progress?.Report(new(stage, budget.Used, budget.Limit, done, pending.Count, budget.Elapsed));
            if (granted < chunk.Length) break;
        }
        return result;
    }

    public static IEnumerable<string[]> Subsets(IReadOnlyList<string> items, int size)
    {
        if (size < 0 || size > items.Count) yield break;
        var index = Enumerable.Range(0, size).ToArray();
        while (true)
        {
            yield return index.Select(i => items[i]).ToArray();
            var at = size - 1;
            while (at >= 0 && index[at] == items.Count - size + at) at--;
            if (at < 0) yield break;
            index[at]++;
            for (var next = at + 1; next < size; next++) index[next] = index[next - 1] + 1;
        }
    }
}
