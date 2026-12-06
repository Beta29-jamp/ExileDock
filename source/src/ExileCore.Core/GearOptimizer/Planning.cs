using System.Collections.Immutable;

namespace ExileCore.Core.Gear;

public sealed record ParetoCriterion(string Metric, bool Maximize = true);

public static class ParetoFrontier
{
    public static readonly IReadOnlyList<ParetoCriterion> Default =
    [
        new("CombinedDPS"), new("FullDPS"), new("TotalEHP"), new("PhysicalMaximumHitTaken")
    ];

    /// <summary>
    /// A dominates B when it is no worse on cost, replacements and every metric, and better on at least one.
    /// A metric known for only one of the two makes them incomparable; it is never treated as zero.
    /// </summary>
    public static bool Dominates(EvaluatedCombination a, EvaluatedCombination b, IReadOnlyList<ParetoCriterion> criteria)
    {
        if (a.Cost is not decimal costA || b.Cost is not decimal costB) return false;
        if (costA > costB || a.Combination.Replacements > b.Combination.Replacements) return false;
        var better = costA < costB || a.Combination.Replacements < b.Combination.Replacements;
        foreach (var criterion in criteria)
        {
            var left = a.Metric(criterion.Metric);
            var right = b.Metric(criterion.Metric);
            if (left.HasValue != right.HasValue) return false;
            if (left is not double x || right is not double y) continue;
            var difference = criterion.Maximize ? x - y : y - x;
            if (difference < 0) return false;
            better |= difference > 0;
        }
        return better;
    }

    /// <summary>Non-dominated feasible solutions. A size limit never removes the extreme of any criterion.</summary>
    public static IReadOnlyList<EvaluatedCombination> Build(IEnumerable<EvaluatedCombination> results,
        IReadOnlyList<ParetoCriterion>? criteria = null, int limit = 40)
    {
        criteria ??= Default;
        var feasible = results.Where(r => r.Feasible && r.Cost.HasValue)
            .OrderBy(r => r, Comparer<EvaluatedCombination>.Create(GearJudge.Compare)).ToArray();
        var front = feasible.Where(candidate => !feasible.Any(other => Dominates(other, candidate, criteria))).ToList();
        if (front.Count <= limit) return front;
        var kept = new List<EvaluatedCombination>
        {
            front.OrderBy(r => r.Cost).First(), front.OrderBy(r => r.Combination.Replacements).First()
        };
        foreach (var criterion in criteria)
        {
            var known = front.Where(r => r.Metric(criterion.Metric).HasValue)
                .OrderBy(r => (criterion.Maximize ? -1 : 1) * r.Metric(criterion.Metric)!.Value).ToArray();
            if (known.Length > 0) kept.Add(known[0]);
        }
        kept = kept.Distinct().ToList();
        kept.AddRange(front.Where(r => !kept.Contains(r)).Take(Math.Max(0, limit - kept.Count)));
        return kept;
    }
}

public sealed record AlternativePlan(IReadOnlyList<string> Names, EvaluatedCombination Result)
{
    public string Title => string.Join(" · ", Names);
}

public sealed record BudgetPoint(decimal Budget, double? BestDps, double? BestEhp, EvaluatedCombination? DpsPlan,
    EvaluatedCombination? EhpPlan);

public static class OptimizationPlans
{
    public static string DpsMetric(EvaluatedCombination baseline) =>
        baseline.Metric("FullDPS") > 0 ? "FullDPS" : "CombinedDPS";

    /// <summary>Named alternatives chosen from calculated results. Equal combinations are merged, never invented.</summary>
    public static IReadOnlyList<AlternativePlan> Alternatives(GearRules rules, SearchResult search)
    {
        var baseline = search.Baseline;
        var options = search.Feasible.Where(r => r.Combination.Replacements > 0).ToArray();
        var plans = new List<(string Name, EvaluatedCombination Result)>();
        var dps = DpsMetric(baseline);

        double? Change(EvaluatedCombination r, string metric) =>
            (r.Metric(metric) - baseline.Metric(metric)) / Math.Max(1, Math.Abs(baseline.Metric(metric) ?? 0));
        void Add(string name, Func<EvaluatedCombination, double?> value, Func<EvaluatedCombination, bool>? filter = null)
        {
            var best = options.Where(r => (filter?.Invoke(r) ?? true) && value(r) is > 0)
                .OrderByDescending(r => value(r)).ThenBy(r => r.Cost).ThenBy(r => r.Combination.Replacements)
                .ThenBy(r => r.Combination.Identity, StringComparer.Ordinal).FirstOrDefault();
            if (best is not null) plans.Add((name, best));
        }

        if (options.Length > 0 && (rules.Objective.Kind == ObjectiveKind.CheapestTarget || !baseline.Feasible ||
                options[0].RankScore > baseline.RankScore))
            plans.Add((rules.Objective.Kind == ObjectiveKind.CheapestTarget ? "Самый дешёвый до цели" : "Лучший по цели",
                options[0]));
        Add("Максимум урона", r => Change(r, dps));
        Add("Максимум защиты", r => Change(r, "TotalEHP"));
        Add("Баланс урона и защиты", r => Change(r, dps) + Change(r, "TotalEHP"));
        Add("Эффективность бюджета", r => r.Cost > 0
            ? (Change(r, dps) + Change(r, "TotalEHP")) / (double)r.Cost!.Value : null);
        var minimal = options.Where(r => !baseline.Feasible || r.RankScore > baseline.RankScore)
            .OrderBy(r => r.Combination.Replacements).ThenBy(r => r, Comparer<EvaluatedCombination>.Create(GearJudge.Compare))
            .FirstOrDefault();
        if (minimal is not null) plans.Add(("Минимум замен", minimal));

        return plans.GroupBy(p => p.Result.Combination.Identity)
            .Select(g => new AlternativePlan(g.Select(p => p.Name).Distinct().ToArray(), g.First().Result)).ToArray();
    }

    /// <summary>Best calculated result for each budget up to the searched one. Nothing is interpolated.</summary>
    public static IReadOnlyList<BudgetPoint> BudgetCurve(GearRules rules, SearchResult search)
    {
        var available = rules.Budget.Available;
        var points = new[] { 0m, 1, 2, 5, 10, 20, 30, 50, 100, 200, 500 }.Where(p => p < available)
            .Append(available).Distinct().Order();
        var dps = DpsMetric(search.Baseline);
        var feasible = search.Feasible.ToArray();
        return points.Select(budget =>
        {
            var affordable = feasible.Where(r => r.Cost <= budget).ToArray();
            EvaluatedCombination? Best(string metric) => affordable.Where(r => r.Metric(metric).HasValue)
                .OrderByDescending(r => r.Metric(metric)).ThenBy(r => r.Cost).FirstOrDefault();
            var offence = Best(dps);
            var defence = Best("TotalEHP");
            return new BudgetPoint(budget, offence?.Metric(dps), defence?.Metric("TotalEHP"), offence, defence);
        }).ToArray();
    }
}

public sealed record PurchaseStep(int Number, string Slot, string CurrentName, GearCandidate Item, decimal Cost,
    decimal Cumulative, decimal Remaining, EvaluatedCombination State);

public sealed record PurchasePlan(IReadOnlyList<PurchaseStep> Steps, bool SafeEveryStep,
    IReadOnlyList<string> Warnings, bool AllOrdersChecked);

/// <summary>Orders purchases so that the character breaks as few requirements as possible on the way.</summary>
public sealed class PurchasePlanner(IGearEvaluator evaluator, GearEvaluationCache cache)
{
    public const int ExactLimit = 6;

    public async Task<PurchasePlan> BuildAsync(GearRules rules, GearCombination plan, string contextKey,
        CancellationToken token = default)
    {
        if (plan.Cost is not decimal total || total > rules.Budget.Available)
            throw new InvalidOperationException("План вне подтверждённого бюджета.");
        var changes = plan.Items.ToArray();
        var baseline = await CalculateAsync(GearCombination.Baseline);
        if (baseline.Error is not null) throw new InvalidOperationException(baseline.Error);

        async Task<GearEvaluation> CalculateAsync(GearCombination combination)
        {
            token.ThrowIfCancellationRequested();
            if (cache.TryGet(contextKey, combination, out var known)) return known;
            var value = await evaluator.EvaluateAsync(combination, token).ConfigureAwait(false);
            cache.Store(contextKey, combination, value);
            return value;
        }

        async Task<EvaluatedCombination> StateAsync(int mask)
        {
            var combination = GearCombination.Baseline;
            for (var i = 0; i < changes.Length; i++)
                if ((mask & 1 << i) != 0) combination = combination.With(changes[i].Key, changes[i].Value);
            GearEvaluation evaluation;
            try { evaluation = await CalculateAsync(combination).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { evaluation = GearEvaluation.Failed(ex.Message); }
            return GearJudge.Judge(rules, baseline, combination, evaluation, final: combination.Replacements == changes.Length);
        }

        if (changes.Length > 30) throw new InvalidOperationException("Слишком много замен для плана покупок.");
        var exact = changes.Length <= ExactLimit;
        var order = new List<(int Index, EvaluatedCombination State)>();
        if (exact)
        {
            var full = (1 << changes.Length) - 1;
            var states = new EvaluatedCombination[full + 1];
            for (var mask = 0; mask <= full; mask++) states[mask] = await StateAsync(mask);
            // Shortest path over subsets: fewest unsafe states, then smallest shortfall, then the best progress.
            var cost = new (int Unsafe, double Shortfall, double Progress, int Previous)[full + 1];
            Array.Fill(cost, (int.MaxValue, 0, 0, -1));
            cost[0] = (0, 0, 0, -1);
            for (var mask = 0; mask < full; mask++)
            for (var i = 0; i < changes.Length; i++)
            {
                if ((mask & 1 << i) != 0) continue;
                var next = mask | 1 << i;
                var step = (Unsafe: cost[mask].Unsafe + (states[next].Feasible ? 0 : 1),
                    Shortfall: cost[mask].Shortfall + states[next].Shortfall,
                    Progress: cost[mask].Progress - Finite(states[next].RankScore), Previous: mask);
                if ((step.Unsafe, step.Shortfall, step.Progress).CompareTo(
                        (cost[next].Unsafe, cost[next].Shortfall, cost[next].Progress)) < 0) cost[next] = step;
            }
            for (var mask = full; mask != 0; mask = cost[mask].Previous)
                order.Insert(0, (System.Numerics.BitOperations.Log2((uint)(mask ^ cost[mask].Previous)), states[mask]));
        }
        else
        {
            var mask = 0;
            while (order.Count < changes.Length)
            {
                (int Index, EvaluatedCombination State)? best = null;
                for (var i = 0; i < changes.Length; i++)
                {
                    if ((mask & 1 << i) != 0) continue;
                    var state = await StateAsync(mask | 1 << i);
                    if (best is null || GearJudge.Compare(state, best.Value.State) < 0) best = (i, state);
                }
                order.Add(best!.Value);
                mask |= 1 << best.Value.Index;
            }
        }

        var spent = 0m;
        var steps = order.Select((entry, number) =>
        {
            var (slot, item) = changes[entry.Index];
            var price = item.PurchaseCost!.Value;
            spent += price;
            return new PurchaseStep(number + 1, slot, rules.Slot(slot)?.CurrentName ?? "", item, price, spent,
                rules.Budget.Available - spent, entry.State);
        }).ToArray();
        var warnings = new List<string>();
        for (var i = 0; i < steps.Length; i++)
        {
            if (steps[i].State.Feasible) continue;
            var end = i;
            while (end < steps.Length - 1 && !steps[end].State.Feasible) end++;
            var group = string.Join(", ", steps[i..(end + 1)].Select(s => $"{s.Slot}: {s.Item.Name}"));
            warnings.Add(steps[end].State.Feasible
                ? $"Шаги {i + 1}–{end + 1} зависят друг от друга ({group}). Купите всю группу до установки; " +
                  $"по очереди персонаж временно нарушит: {string.Join(" ", steps[i].State.Violations)}"
                : $"Итоговое состояние нарушает ограничения: {string.Join(" ", steps[end].State.Violations)}");
            i = end;
        }
        if (!exact) warnings.Add($"Замен больше {ExactLimit}: порядок подобран пошагово, не все последовательности проверены.");
        return new(steps, steps.All(s => s.State.Feasible), warnings, exact);

        static double Finite(double? value) => value is double v && double.IsFinite(v) ? v : 0;
    }
}

public enum PurchaseStatus { Planned, Purchased, Owned, Applied, Unavailable, Replaced, Skipped }

public sealed record TrackedPurchase(string Slot, string ItemId, string Name, decimal? PlannedDivine,
    PurchaseStatus Status = PurchaseStatus.Planned, decimal? PaidDivine = null);

public sealed record ReoptimizationInput(GearBudget Budget, IReadOnlyList<GearCandidate> Candidates,
    IReadOnlyList<string> Warnings);

public static class Reoptimization
{
    /// <summary>Bought items become owned and are paid once; unavailable and skipped offers leave the search.</summary>
    public static ReoptimizationInput Apply(GearBudget budget, IReadOnlyList<GearCandidate> candidates,
        IEnumerable<TrackedPurchase> tracked)
    {
        var states = tracked.ToDictionary(t => t.ItemId, StringComparer.Ordinal);
        var warnings = new List<string>();
        var paid = 0m;
        foreach (var entry in states.Values.Where(t => t.Status is PurchaseStatus.Purchased or PurchaseStatus.Applied))
        {
            var amount = entry.PaidDivine ?? entry.PlannedDivine ??
                throw new InvalidOperationException($"{entry.Name}: укажите фактическую цену покупки.");
            if (amount < 0) throw new InvalidOperationException($"{entry.Name}: цена не может быть отрицательной.");
            paid += amount;
        }
        var total = budget.Total - paid;
        if (total < budget.Reserve) warnings.Add("Покупки затронули резерв: на новые предметы бюджета не осталось.");
        total = Math.Max(0, total);
        var updated = candidates.Select(item => !states.TryGetValue(item.Id, out var entry) ? item : entry.Status switch
        {
            PurchaseStatus.Purchased or PurchaseStatus.Applied or PurchaseStatus.Owned => item with { Ownership = Ownership.Owned },
            PurchaseStatus.Unavailable or PurchaseStatus.Skipped => item with { Ownership = Ownership.Unavailable },
            _ => item
        }).ToArray();
        return new(budget with { Total = total, Reserve = Math.Min(budget.Reserve, total) }, updated, warnings);
    }
}

public sealed record SavedPlanItem(string Slot, string ItemId, string Name, string Raw, decimal? CostDivine,
    Ownership Ownership, string Source, SmartTradePrice? OriginalPrice);

public sealed record SavedPlan(string Name, IReadOnlyList<SavedPlanItem> Items, decimal? CostDivine,
    IReadOnlyDictionary<string, double> Metrics);

public sealed record GearSessionRecord(string Id, string BuildId, string BuildName, string BaselineHash,
    string Runtime, DateTimeOffset Created, string League, decimal Budget, decimal Reserve, string Objective,
    IReadOnlyList<string> Constraints, IReadOnlyList<string> Sources, string Mode, int Calculations, string Stop,
    bool Exhaustive, IReadOnlyList<SavedPlan> Plans, IReadOnlyList<TrackedPurchase> Tracking,
    IReadOnlyList<string> SavedItemSets)
{
    /// <summary>Old results are only current for the same build state and engine, with fresh prices.</summary>
    public IReadOnlyList<string> Staleness(string baselineHash, string runtime, DateTimeOffset now)
    {
        var reasons = new List<string>();
        if (baselineHash != BaselineHash) reasons.Add("Билд изменился после расчёта.");
        if (runtime != Runtime) reasons.Add("Расчёт сделан другой версией PoB2.");
        if (now - Created > TimeSpan.FromHours(24)) reasons.Add("Цены старше 24 ч.");
        return reasons;
    }
}
