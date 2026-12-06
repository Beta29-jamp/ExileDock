using System.Collections.Concurrent;
using System.Diagnostics;

namespace ExileCore.Core.Gear;

public enum SearchMode { Quick, Balanced, Deep, Exhaustive }
public enum StopReason { Completed, EvaluationLimit, TimeLimit, Cancelled }

public sealed record SearchSettings(SearchMode Mode, int MaxEvaluations, TimeSpan MaxDuration, int BeamWidth,
    int CandidatesPerSlot, int SlotOrders, int LocalStarts, bool PairSearch, int GreedyStrategies = 4)
{
    /// <summary>Defaults chosen from the quality sweep in the gear optimizer tests.</summary>
    public static SearchSettings For(SearchMode mode) => mode switch
    {
        SearchMode.Quick => new(mode, 200, TimeSpan.FromMinutes(5), 3, 6, 1, 1, false, GreedyStrategies: 2),
        SearchMode.Balanced => new(mode, 700, TimeSpan.FromMinutes(20), 12, 12, 3, 2, true, GreedyStrategies: 2),
        SearchMode.Deep => new(mode, 2000, TimeSpan.FromMinutes(60), 20, 24, 5, 4, true),
        _ => new(mode, 5000, TimeSpan.FromHours(3), 8, int.MaxValue, 1, 0, false)
    };
}

public sealed record SearchProgress(string Phase, int Evaluated, int Valid, int Rejected, int CacheHits,
    EvaluatedCombination? Best, TimeSpan Elapsed);

/// <summary>
/// Calculation results keyed by baseline and game items. Prices, rates and constraints are applied afterwards,
/// so changing them never recalculates anything. Failures are not stored.
/// </summary>
public sealed class GearEvaluationCache(int capacity = 20_000)
{
    private readonly ConcurrentDictionary<(string, string), GearEvaluation> _values = new();
    private readonly ConcurrentQueue<(string, string)> _order = new();

    public int Count => _values.Count;

    public bool TryGet(string context, GearCombination combination, out GearEvaluation value) =>
        _values.TryGetValue((context, combination.GameKey), out value!);

    public void Store(string context, GearCombination combination, GearEvaluation value)
    {
        if (value.Error is not null && !value.Permanent || !_values.TryAdd((context, combination.GameKey), value)) return;
        _order.Enqueue((context, combination.GameKey));
        while (_values.Count > capacity && _order.TryDequeue(out var old)) _values.TryRemove(old, out _);
    }
}

public sealed record SlotPriority(string Slot, string Priority, int Candidates, double? BestDpsGain,
    double? BestEhpGain, decimal? CheapestUpgrade);

public sealed record SearchResult(
    EvaluatedCombination Baseline,
    IReadOnlyList<EvaluatedCombination> Evaluated,
    IReadOnlyList<SlotPriority> Priorities,
    CandidatePools Pools,
    int Calculations, int CacheHits, int Failures, int Skipped,
    /// True only when every combination allowed by price and policy was calculated.
    bool Exhaustive,
    long? SpaceSize,
    StopReason Stop,
    TimeSpan Elapsed,
    IReadOnlyList<string> Notes,
    IReadOnlyList<double> CalculationMs)
{
    public IEnumerable<EvaluatedCombination> Feasible =>
        Evaluated.Where(e => e.Feasible).OrderBy(e => e, Comparer<EvaluatedCombination>.Create(GearJudge.Compare));
    public EvaluatedCombination? Best => Feasible.FirstOrDefault();
}

/// <summary>Multi-slot search. Every ranked combination comes from a full calculation by the evaluator.</summary>
public sealed class GearSearchEngine(IGearEvaluator evaluator, GearEvaluationCache? cache = null)
{
    private static readonly IComparer<EvaluatedCombination> Order =
        Comparer<EvaluatedCombination>.Create(GearJudge.Compare);
    private readonly GearEvaluationCache _cache = cache ?? new();

    public async Task<SearchResult> RunAsync(GearRules rules, IEnumerable<GearCandidate> candidates,
        string contextKey, SearchSettings settings, IProgress<SearchProgress>? progress = null,
        CancellationToken token = default)
    {
        rules.Budget.Validate();
        var pools = CandidatePools.Build(rules, candidates);
        var run = new Run(evaluator, _cache, rules, contextKey, settings, progress, token);
        var notes = new List<string>();
        var priorities = new List<SlotPriority>();
        var exhaustive = false;
        var stop = StopReason.Completed;
        long? space = null;
        EvaluatedCombination? baseline = null;
        try
        {
            run.Phase = "Расчёт исходной экипировки";
            baseline = await run.BaselineAsync();
            var slots = pools.Slots.Keys.Order(StringComparer.Ordinal).ToArray();
            space = SpaceSize(slots, pools);
            if (slots.Length == 0) notes.Add("Нет ни одного допустимого кандидата: проверьте цены, слоты и бюджет.");

            if (settings.Mode == SearchMode.Exhaustive || space <= settings.MaxEvaluations)
            {
                var combinations = Enumerate(rules, slots, pools, settings.MaxEvaluations + 1);
                if (combinations is not null)
                {
                    run.Phase = "Полный перебор";
                    foreach (var combination in combinations) await run.JudgeAsync(combination);
                    exhaustive = run.Failures == 0;
                    priorities = Priorities(rules, baseline, pools, run);
                    if (run.Failures > 0) notes.Add("Часть расчётов не выполнена, поэтому перебор неполный.");
                }
                else notes.Add("Пространство больше лимита расчётов: выполнен эвристический поиск.");
            }

            if (!exhaustive && priorities.Count == 0)
            {
                var heuristic = settings.Mode == SearchMode.Exhaustive ? SearchSettings.For(SearchMode.Deep) with
                    { MaxEvaluations = settings.MaxEvaluations, MaxDuration = settings.MaxDuration } : settings;
                run.Phase = "Одиночные замены";
                foreach (var slot in slots)
                foreach (var item in pools.Slots[slot])
                    await run.JudgeAsync(GearCombination.Baseline.With(slot, item));
                priorities = Priorities(rules, baseline, pools, run);
                var selected = Diverse(baseline, pools, run, heuristic.CandidatesPerSlot, notes);

                run.Phase = "Жадный поиск";
                await GreedyAsync(run, selected, heuristic.GreedyStrategies);
                run.Phase = "Beam Search";
                await BeamAsync(run, selected, priorities, heuristic);
                if (heuristic.LocalStarts > 0)
                {
                    run.Phase = "Локальный поиск";
                    await LocalAsync(run, selected, heuristic);
                }
            }
        }
        catch (LimitReached limit) { stop = limit.Reason; exhaustive = false; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { stop = StopReason.Cancelled; exhaustive = false; }

        if (baseline is null) throw new OperationCanceledException("Поиск остановлен до расчёта исходной экипировки.", token);
        run.Report(true);
        return new(baseline, run.Results.Values.OrderBy(e => e, Order).ToArray(), priorities, pools,
            run.Calculations, run.CacheHits, run.Failures, run.Skipped, exhaustive, space, stop,
            run.Clock.Elapsed, notes, run.Durations);
    }

    private static long SpaceSize(string[] slots, CandidatePools pools)
    {
        long size = 1;
        foreach (var slot in slots)
        {
            var choices = pools.Slots[slot].Count + 1L;
            if (size > long.MaxValue / choices) return long.MaxValue;
            size *= choices;
        }
        return size;
    }

    /// <summary>All affordable combinations, or null when there are more than the limit.</summary>
    private static List<GearCombination>? Enumerate(GearRules rules, string[] slots, CandidatePools pools, int limit)
    {
        var result = new List<GearCombination>();
        var visited = 0L;
        return Walk(0, GearCombination.Baseline) ? result : null;

        bool Walk(int depth, GearCombination current)
        {
            if (++visited > limit * 20L) return false;
            if (depth == slots.Length)
            {
                result.Add(current);
                return result.Count <= limit;
            }
            var slot = slots[depth];
            if (!Walk(depth + 1, current)) return false;
            foreach (var item in pools.Slots[slot])
            {
                if (!current.CanAdd(slot, item)) continue;
                var next = current.With(slot, item);
                // Prices are never negative, so an unaffordable prefix cannot become affordable.
                if (next.Cost > rules.Budget.Available) continue;
                if (!Walk(depth + 1, next)) return false;
            }
            return true;
        }
    }

    private static List<SlotPriority> Priorities(GearRules rules, EvaluatedCombination baseline, CandidatePools pools, Run run)
    {
        var rows = new List<(SlotState Slot, int Count, double? Dps, double? Ehp, decimal? Cheapest, double Weight)>();
        foreach (var slot in rules.Slots)
        {
            var count = pools.Slots.TryGetValue(slot.Slot, out var pool) ? pool.Count : 0;
            var singles = run.Results.Values.Where(r => r.Combination.Replacements == 1 &&
                r.Combination.Items.ContainsKey(slot.Slot) && r.Evaluation.Error is null).ToArray();
            double? Gain(string metric) => singles.Select(s => s.Metric(metric) - baseline.Metric(metric)).Max();
            double Share(string metric) => Gain(metric) is double gain && gain > 0
                ? gain / Math.Max(1, Math.Abs(baseline.Metric(metric) ?? 0)) : 0;
            var upgrades = singles.Where(s => s.Metric("CombinedDPS") > baseline.Metric("CombinedDPS") ||
                s.Metric("TotalEHP") > baseline.Metric("TotalEHP"));
            rows.Add((slot, count, Gain("CombinedDPS"), Gain("TotalEHP"), upgrades.Min(s => s.Cost),
                Share("CombinedDPS") + Share("TotalEHP")));
        }
        var top = rows.Select(r => r.Weight).DefaultIfEmpty().Max();
        return rows.OrderByDescending(r => r.Weight).ThenBy(r => r.Slot.Slot, StringComparer.Ordinal).Select(r =>
            new SlotPriority(r.Slot.Slot,
                r.Slot.Mode == SlotMode.Locked ? "Заблокирован" :
                r.Count == 0 ? "Нет кандидатов" :
                top > 0 && r.Weight >= top * 0.6 ? "Высокий" :
                top > 0 && r.Weight >= top * 0.2 ? "Средний" : "Низкий",
                r.Count, r.Dps, r.Ehp, r.Cheapest)).ToList();
    }

    /// <summary>Limits each pool while keeping the strongest item for many different purposes and every unique.</summary>
    private static Dictionary<string, GearCandidate[]> Diverse(EvaluatedCombination baseline, CandidatePools pools,
        Run run, int limit, List<string> notes)
    {
        var result = new Dictionary<string, GearCandidate[]>(StringComparer.Ordinal);
        foreach (var (slot, pool) in pools.Slots)
        {
            if (pool.Count <= limit) { result[slot] = pool.ToArray(); continue; }
            var known = pool.Select(item => (Item: item, Result: run.Known(GearCombination.Baseline.With(slot, item))))
                .Where(x => x.Result is not null).ToArray();
            double Value(EvaluatedCombination e, params string[] keys) => keys.Sum(k => e.Metric(k) ?? 0);
            var rankings = new List<IEnumerable<GearCandidate>>
            {
                Rank(x => Value(x, "CombinedDPS")), Rank(x => Value(x, "TotalEHP")),
                known.OrderBy(x => x.Item.PurchaseCost).ThenBy(x => x.Item.Id, StringComparer.Ordinal).Select(x => x.Item),
                Rank(x => Value(x, "FireResist", "ColdResist", "LightningResist", "ChaosResist")),
                Rank(x => Value(x, "Str", "Dex", "Int")), Rank(x => Value(x, "EnergyShield")), Rank(x => Value(x, "Life")),
                Rank(x => (Value(x, "CombinedDPS") - Value(baseline, "CombinedDPS")) / (double)((x.Cost ?? 0) + 0.01m))
            };
            var chosen = pool.Where(item => item.Unique).ToList();
            var lists = rankings.Select(r => r.ToArray()).ToArray();
            for (var round = 0; chosen.Count < limit && round < pool.Count; round++)
                foreach (var list in lists)
                    if (chosen.Count < limit && round < list.Length && !chosen.Contains(list[round])) chosen.Add(list[round]);
            result[slot] = chosen.ToArray();
            notes.Add($"{slot}: в комбинациях {chosen.Count} из {pool.Count} кандидатов (отбор по разным показателям).");

            IEnumerable<GearCandidate> Rank(Func<EvaluatedCombination, double> value) =>
                known.OrderByDescending(x => value(x.Result!)).ThenBy(x => x.Item.Id, StringComparer.Ordinal).Select(x => x.Item);
        }
        return result;
    }

    private static IEnumerable<GearCombination> Neighbours(GearCombination state, Dictionary<string, GearCandidate[]> pools,
        string slot)
    {
        foreach (var item in pools[slot])
            if (state.CanAdd(slot, item) && !(state.Items.TryGetValue(slot, out var current) && current.Id == item.Id))
                yield return state.With(slot, item);
        if (state.Items.ContainsKey(slot)) yield return state.Without(slot);
    }

    private static async Task GreedyAsync(Run run, Dictionary<string, GearCandidate[]> pools, int count)
    {
        var strategies = new Func<EvaluatedCombination, EvaluatedCombination, double>[]
        {
            // Absolute gain, gain per currency, balanced and defensive.
            (a, b) => (b.RankScore ?? double.MinValue) - (a.RankScore ?? double.MinValue),
            (a, b) => ((b.RankScore ?? double.MinValue) - (a.RankScore ?? double.MinValue)) /
                (double)(Math.Max(0, (b.Cost ?? 0) - (a.Cost ?? 0)) + 0.01m),
            (a, b) => Percent(a, b, "CombinedDPS") + Percent(a, b, "TotalEHP"),
            (a, b) => Percent(a, b, "TotalEHP")
        };
        foreach (var strategy in strategies.Take(count))
        {
            var state = run.Start!;
            for (var step = 0; step < pools.Count * 2; step++)
            {
                EvaluatedCombination? best = null;
                var bestGain = 0d;
                foreach (var slot in pools.Keys.Order(StringComparer.Ordinal))
                foreach (var combination in Neighbours(state.Combination, pools, slot))
                {
                    var next = await run.JudgeAsync(combination);
                    if (next is null) continue;
                    // Repairing a violation comes first; otherwise the strategy needs a real gain.
                    var repaired = state.Shortfall - next.Shortfall;
                    var gain = repaired > 1e-9 ? 1e12 + repaired :
                        repaired < -1e-9 ? 0 : strategy(state, next);
                    if (gain > bestGain || best is not null && gain == bestGain && GearJudge.Compare(next, best) < 0)
                    {
                        best = next;
                        bestGain = gain;
                    }
                }
                if (best is null) break;
                state = best;
            }
        }

        static double Percent(EvaluatedCombination a, EvaluatedCombination b, string key) =>
            (b.Metric(key) - a.Metric(key)) / Math.Max(1, Math.Abs(a.Metric(key) ?? 0)) ?? 0;
    }

    private static async Task BeamAsync(Run run, Dictionary<string, GearCandidate[]> pools,
        IReadOnlyList<SlotPriority> priorities, SearchSettings settings)
    {
        var byPriority = priorities.Select(p => p.Slot).Where(pools.ContainsKey).ToArray();
        var orders = new[]
        {
            byPriority,
            pools.Keys.OrderBy(s => pools[s].Min(i => i.PurchaseCost)).ThenBy(s => s, StringComparer.Ordinal).ToArray(),
            byPriority.Reverse().ToArray(),
            pools.Keys.OrderByDescending(s => priorities.First(p => p.Slot == s).BestEhpGain ?? 0)
                .ThenBy(s => s, StringComparer.Ordinal).ToArray(),
            pools.Keys.OrderBy(s => s.StartsWith("Weapon", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(s => s, StringComparer.Ordinal).ToArray()
        };
        foreach (var order in orders.DistinctBy(o => string.Join(",", o)).Take(settings.SlotOrders))
        {
            var beam = new List<EvaluatedCombination> { run.Start! };
            foreach (var slot in order)
            {
                var children = new List<EvaluatedCombination>(beam);
                foreach (var parent in beam)
                foreach (var combination in Neighbours(parent.Combination, pools, slot))
                    if (await run.JudgeAsync(combination) is { } child) children.Add(child);
                beam = Select(children.DistinctBy(c => c.Combination.Identity).ToArray(), settings.BeamWidth);
            }
        }
    }

    /// <summary>
    /// Keeps good and also promising states: a state that breaks a constraint now may be repaired by a later slot.
    /// </summary>
    private static List<EvaluatedCombination> Select(EvaluatedCombination[] states, int width)
    {
        var usable = states.Where(s => s.Evaluation.Error is null && s.Cost.HasValue).ToArray();
        var lists = new[]
        {
            usable.OrderBy(s => s, Order).ToArray(),
            usable.OrderByDescending(s => s.RankScore ?? double.MinValue).ThenBy(s => s, Order).ToArray(),
            usable.OrderByDescending(s => s.Metric("TotalEHP") ?? double.MinValue).ThenBy(s => s, Order).ToArray(),
            usable.OrderBy(s => s.Cost).ThenBy(s => s.Shortfall).ThenBy(s => s, Order).ToArray()
        };
        var chosen = new List<EvaluatedCombination>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; chosen.Count < width && round < usable.Length; round++)
            foreach (var list in lists)
                if (chosen.Count < width && round < list.Length && seen.Add(list[round].Combination.Identity))
                    chosen.Add(list[round]);
        return chosen;
    }

    private static async Task LocalAsync(Run run, Dictionary<string, GearCandidate[]> pools, SearchSettings settings)
    {
        var slots = pools.Keys.Order(StringComparer.Ordinal).ToArray();
        var expanded = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var best = run.Results.Values.Where(r => r.Evaluation.Error is null).OrderBy(r => r, Order)
                .Take(settings.LocalStarts).ToList();
            // The unchanged equipment is also a start: some pairs only help together.
            if (settings.PairSearch) best.Add(run.Start!);
            var start = best.FirstOrDefault(s => !expanded.Contains(s.Combination.Identity));
            if (start is null) return;
            expanded.Add(start.Combination.Identity);
            foreach (var slot in slots)
            foreach (var single in Neighbours(start.Combination, pools, slot))
                await run.JudgeAsync(single);
            if (!settings.PairSearch) continue;
            // Two-slot moves include downgrading one expensive item to afford an upgrade elsewhere.
            for (var i = 0; i < slots.Length; i++)
            for (var j = i + 1; j < slots.Length; j++)
            foreach (var first in Neighbours(start.Combination, pools, slots[i]))
            foreach (var second in Neighbours(first, pools, slots[j]))
                await run.JudgeAsync(second);
        }
    }

    private sealed class LimitReached(StopReason reason) : Exception
    {
        public StopReason Reason { get; } = reason;
    }

    private sealed class Run(IGearEvaluator evaluator, GearEvaluationCache cache, GearRules rules, string context,
        SearchSettings settings, IProgress<SearchProgress>? progress, CancellationToken token)
    {
        private GearEvaluation? _baseline;
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public Dictionary<string, EvaluatedCombination> Results { get; } = new(StringComparer.Ordinal);
        public List<double> Durations { get; } = [];
        public EvaluatedCombination? Start { get; private set; }
        public string Phase { get; set; } = "";
        public int Calculations { get; private set; }
        public int CacheHits { get; private set; }
        public int Failures { get; private set; }
        public int Skipped { get; private set; }

        public async Task<EvaluatedCombination> BaselineAsync()
        {
            var evaluation = await CalculateAsync(GearCombination.Baseline);
            if (evaluation.Error is not null)
                throw new InvalidOperationException("Исходный билд не рассчитан: " + evaluation.Error);
            _baseline = evaluation;
            return Start = Record(GearCombination.Baseline, evaluation);
        }

        public EvaluatedCombination? Known(GearCombination combination) => Results.GetValueOrDefault(combination.Identity);

        /// <summary>Null when the combination is impossible to buy or wear, so it is not calculated at all.</summary>
        public async Task<EvaluatedCombination?> JudgeAsync(GearCombination combination)
        {
            if (Results.TryGetValue(combination.Identity, out var known)) return known;
            if (combination.Cost is not decimal cost || cost > rules.Budget.Available ||
                combination.Items.Values.Select(i => i.Id).Distinct().Count() != combination.Replacements)
            {
                Skipped++;
                return null;
            }
            return Record(combination, await CalculateAsync(combination));
        }

        private EvaluatedCombination Record(GearCombination combination, GearEvaluation evaluation)
        {
            var judged = GearJudge.Judge(rules, _baseline!, combination, evaluation);
            Results[combination.Identity] = judged;
            Report(false);
            return judged;
        }

        private async Task<GearEvaluation> CalculateAsync(GearCombination combination)
        {
            token.ThrowIfCancellationRequested();
            if (cache.TryGet(context, combination, out var cached))
            {
                CacheHits++;
                return cached;
            }
            if (Calculations >= settings.MaxEvaluations) throw new LimitReached(StopReason.EvaluationLimit);
            if (Clock.Elapsed >= settings.MaxDuration) throw new LimitReached(StopReason.TimeLimit);
            Calculations++;
            var timer = Stopwatch.StartNew();
            GearEvaluation result;
            try { result = await evaluator.EvaluateAsync(combination, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // One broken candidate must not stop the whole search.
                result = GearEvaluation.Failed(ex.Message);
            }
            Durations.Add(timer.Elapsed.TotalMilliseconds);
            if (result.Error is not null && !result.Permanent) Failures++;
            cache.Store(context, combination, result);
            return result;
        }

        private TimeSpan? _reported;

        public void Report(bool force)
        {
            if (progress is null || !force && Clock.Elapsed - _reported < TimeSpan.FromMilliseconds(200)) return;
            _reported = Clock.Elapsed;
            var valid = Results.Values.Count(r => r.Feasible);
            progress.Report(new(Phase, Calculations, valid, Results.Count - valid, CacheHits,
                Results.Values.Where(r => r.Feasible).OrderBy(r => r, Order).FirstOrDefault(), Clock.Elapsed));
        }
    }
}
