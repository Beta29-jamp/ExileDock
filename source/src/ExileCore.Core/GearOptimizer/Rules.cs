using System.Collections.Immutable;
using System.Globalization;

namespace ExileCore.Core.Gear;

public sealed record MetricFloor(string Metric, double Minimum);
public sealed record MetricCeiling(string Metric, double Maximum);

/// <summary>The metric may drop by at most <see cref="MaxLossPercent"/> of its baseline value.</summary>
public sealed record MetricRetention(string Metric, double MaxLossPercent = 0);

/// <summary>Final equipment must contain an item whose text includes <see cref="Text"/>, optionally in one slot.</summary>
public sealed record RequiredText(string Text, string? Slot = null);

public sealed record GearConstraints(
    ImmutableArray<MetricFloor> Floors = default,
    ImmutableArray<MetricCeiling> Ceilings = default,
    ImmutableArray<MetricRetention> Retain = default,
    ImmutableArray<RequiredText> Required = default,
    ImmutableArray<string> Forbidden = default,
    bool KeepSkill = true,
    bool KeepRequirements = true,
    int? MaxReplacements = null)
{
    public static ImmutableArray<T> Safe<T>(ImmutableArray<T> values) => values.IsDefault ? ImmutableArray<T>.Empty : values;
}

/// <summary>A wish that lowers the ranking by <see cref="Penalty"/> (0..1 of the score) when it is not met.</summary>
public sealed record SoftPreference(string Metric, double Desired, double Penalty = 0.05);

public sealed record SoftConstraints(ImmutableArray<SoftPreference> Preferences = default,
    double PenaltyPerReplacement = 0, decimal PreferredReserve = 0, double ReservePenalty = 0);

public enum ObjectiveKind { Metric, Balanced, GainPerDivine, CheapestTarget }

public sealed record GearObjective(ObjectiveKind Kind = ObjectiveKind.Metric, string Metric = "CombinedDPS",
    IReadOnlyDictionary<string, double>? Weights = null, double? Target = null,
    double PriceWeight = 0, double ReplacementWeight = 0);

public sealed record SlotState(string Slot, SlotMode Mode, string CurrentName, string CurrentRaw);

/// <summary>Everything that decides whether a calculated combination is acceptable and how good it is.</summary>
public sealed record GearRules(GearBudget Budget, IReadOnlyList<SlotState> Slots, GearObjective Objective,
    GearConstraints Constraints, SoftConstraints Soft)
{
    public SlotState? Slot(string name) => Slots.FirstOrDefault(slot => slot.Slot == name);
}

public sealed record EvaluatedCombination(GearCombination Combination, GearEvaluation Evaluation,
    IReadOnlyList<string> Violations, double Shortfall, double? Score, double? RankScore,
    IReadOnlyList<string> Notes)
{
    public bool Feasible => Violations.Count == 0;
    public decimal? Cost => Combination.Cost;
    public double? Metric(string key) => Evaluation.Metric(key);
}

public static class GearJudge
{
    private const double Tolerance = 1e-8;

    /// <param name="final">False for intermediate purchase steps: replacement requirements are not due yet.</param>
    public static EvaluatedCombination Judge(GearRules rules, GearEvaluation baseline, GearCombination combination,
        GearEvaluation evaluation, bool final = true)
    {
        var violations = new List<string>();
        var shortfall = 0d;
        var constraints = rules.Constraints;

        void Fail(string reason, double amount = 1)
        {
            violations.Add(reason);
            shortfall += amount;
        }

        if (evaluation.Error is not null) Fail("Расчёт не выполнен: " + evaluation.Error, 1000);
        if (combination.Cost is not decimal cost) Fail("Цена в божественных сферах не подтверждена.", 1000);
        else if (cost > rules.Budget.Available)
            Fail($"Стоимость {Money(cost)} выше доступных {Money(rules.Budget.Available)} бож. сф.", 1000);

        foreach (var (slot, item) in combination.Items)
        {
            var state = rules.Slot(slot);
            if (state is null || state.Mode == SlotMode.Locked) Fail($"Слот {slot} заблокирован.", 1000);
            if (item.Ownership is Ownership.Unavailable or Ownership.Reserved) Fail($"{item.Name}: недоступен.", 1000);
            if (item.Craft is not null) Fail($"{item.Name}: крафт не является гарантированной покупкой.", 1000);
            if (!rules.Budget.Allows(slot, item)) Fail($"{item.Name}: превышен лимит слота {slot}.", 1000);
        }
        if (combination.Items.Values.Select(item => item.Id).Distinct().Count() != combination.Replacements)
            Fail("Один физический предмет использован дважды.", 1000);

        var cleared = evaluation.ClearedSlots ?? [];
        foreach (var slot in cleared)
            if (rules.Slot(slot)?.Mode == SlotMode.Locked) Fail($"Замена снимает предмет из заблокированного слота {slot}.", 100);

        if (final)
        {
            foreach (var slot in rules.Slots.Where(s => s.Mode == SlotMode.RequiredReplacement))
                if (!combination.Items.ContainsKey(slot.Slot)) Fail($"Слот {slot.Slot} требует замены.");
            if (constraints.MaxReplacements is int limit && combination.Replacements > limit)
                Fail($"Замен {combination.Replacements}, разрешено {limit}.");
        }

        foreach (var required in GearConstraints.Safe(constraints.Required))
            if (!rules.Slots.Where(slot => required.Slot is null || slot.Slot == required.Slot).Any(slot =>
                    (combination.Items.TryGetValue(slot.Slot, out var item) ? item.Raw :
                        cleared.Contains(slot.Slot) ? "" : slot.CurrentRaw)
                    .Contains(required.Text, StringComparison.OrdinalIgnoreCase)))
                Fail($"Нет обязательного «{required.Text}»" + (required.Slot is null ? "." : $" в слоте {required.Slot}."));
        foreach (var text in GearConstraints.Safe(constraints.Forbidden))
            if (combination.Items.Values.Any(item => item.Raw.Contains(text, StringComparison.OrdinalIgnoreCase)))
                Fail($"Запрещённое свойство «{text}».", 1000);

        if (evaluation.Error is null)
        {
            foreach (var floor in GearConstraints.Safe(constraints.Floors))
                AtLeast(floor.Metric, floor.Minimum);
            if (rules.Objective is { Kind: ObjectiveKind.CheapestTarget, Target: double target })
                AtLeast(rules.Objective.Metric, target);
            foreach (var ceiling in GearConstraints.Safe(constraints.Ceilings))
            {
                if (evaluation.Metric(ceiling.Metric) is not double value) Fail($"{ceiling.Metric}: нет значения.");
                else if (value > ceiling.Maximum + Slack(ceiling.Maximum))
                    Fail($"{ceiling.Metric} {Number(value)} > {Number(ceiling.Maximum)}.", Relative(value - ceiling.Maximum, ceiling.Maximum));
            }
            foreach (var keep in GearConstraints.Safe(constraints.Retain))
            {
                // A metric the baseline does not have cannot be lost.
                if (baseline.Metric(keep.Metric) is not double before) continue;
                AtLeast(keep.Metric, before - Math.Abs(before) * keep.MaxLossPercent / 100);
            }
            if (constraints.KeepSkill && baseline.SkillId != evaluation.SkillId)
                Fail("Основное умение изменилось или стало недоступно.", 100);
            if (constraints.KeepRequirements)
                foreach (var blocking in evaluation.Blocking.Except(baseline.Blocking))
                    Fail("PoB2 · " + blocking);
        }

        var notes = cleared.Select(slot => $"Снимается несовместимый предмет: {slot}.").ToList();
        double? score = evaluation.Error is null ? Score(rules, baseline, combination, evaluation, notes) : null;
        var penalty = 0d;
        if (evaluation.Error is null)
        {
            foreach (var wish in GearConstraints.Safe(rules.Soft.Preferences))
                if (evaluation.Metric(wish.Metric) is not double value || value < wish.Desired - Slack(wish.Desired))
                {
                    penalty += wish.Penalty;
                    notes.Add($"Желательно {wish.Metric} ≥ {Number(wish.Desired)} (−{wish.Penalty:P0} рейтинга).");
                }
            if (rules.Soft.PenaltyPerReplacement > 0 && combination.Replacements > 0)
            {
                var value = rules.Soft.PenaltyPerReplacement * combination.Replacements;
                penalty += value;
                notes.Add($"Замены: −{value:P0} рейтинга.");
            }
            if (rules.Soft.ReservePenalty > 0 && combination.Cost is decimal spent &&
                rules.Budget.Available - spent < rules.Soft.PreferredReserve)
            {
                penalty += rules.Soft.ReservePenalty;
                notes.Add($"Остаток меньше желаемого (−{rules.Soft.ReservePenalty:P0} рейтинга).");
            }
        }
        double? rank = score is double raw && double.IsFinite(raw)
            ? raw - Math.Abs(raw) * Math.Min(penalty, 1) : score;
        return new(combination, evaluation, violations, shortfall, score, rank, notes);

        void AtLeast(string metric, double minimum)
        {
            if (evaluation.Metric(metric) is not double value) Fail($"{metric}: нет значения.");
            else if (value < minimum - Slack(minimum))
                Fail($"{metric} {Number(value)} < {Number(minimum)}.", Relative(minimum - value, minimum));
        }
    }

    private static double? Score(GearRules rules, GearEvaluation baseline, GearCombination combination,
        GearEvaluation evaluation, List<string> notes)
    {
        var objective = rules.Objective;
        switch (objective.Kind)
        {
            case ObjectiveKind.Metric:
                return evaluation.Metric(objective.Metric);
            case ObjectiveKind.GainPerDivine:
            {
                if (evaluation.Metric(objective.Metric) - baseline.Metric(objective.Metric) is not double gain ||
                    combination.Cost is not decimal cost) return null;
                // A free gain beats every paid one; a free non-gain is worth its own value.
                return cost > 0 ? gain / (double)cost : gain > 0 ? double.MaxValue : gain;
            }
            case ObjectiveKind.CheapestTarget:
                return combination.Cost is decimal price ? -(double)price : null;
            default:
            {
                var weights = objective.Weights;
                if (weights is null || weights.Count == 0) return null;
                var total = 0d;
                var sum = 0d;
                var parts = new List<string>();
                foreach (var (metric, weight) in weights.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (weight == 0) continue;
                    if (evaluation.Metric(metric) is not double after || baseline.Metric(metric) is not double before)
                        return null;
                    // Percent change; a zero baseline is measured against 1 to stay finite.
                    var part = weight * (after - before) / Math.Max(Math.Abs(before), 1) * 100;
                    total += part;
                    sum += Math.Abs(weight);
                    parts.Add($"{metric} {part:+0.##;-0.##;0}");
                }
                if (objective.PriceWeight > 0)
                {
                    if (combination.Cost is not decimal spent) return null;
                    var part = rules.Budget.Available > 0
                        ? -objective.PriceWeight * (double)(spent / rules.Budget.Available) * 100 : 0;
                    total += part;
                    sum += objective.PriceWeight;
                    parts.Add($"цена {part:+0.##;-0.##;0}");
                }
                if (objective.ReplacementWeight > 0)
                {
                    var part = -objective.ReplacementWeight * combination.Replacements /
                        (double)Math.Max(1, rules.Slots.Count) * 100;
                    total += part;
                    sum += objective.ReplacementWeight;
                    parts.Add($"замены {part:+0.##;-0.##;0}");
                }
                if (sum == 0) return null;
                notes.Add("Вклад в баланс: " + string.Join(" · ", parts));
                return total / sum;
            }
        }
    }

    /// <summary>Deterministic order: feasible first, then rank score, cost, replacements and identity.</summary>
    public static int Compare(EvaluatedCombination a, EvaluatedCombination b)
    {
        var order = b.Feasible.CompareTo(a.Feasible);
        if (order == 0 && !a.Feasible) order = a.Shortfall.CompareTo(b.Shortfall);
        if (order == 0) order = (b.RankScore ?? double.NegativeInfinity).CompareTo(a.RankScore ?? double.NegativeInfinity);
        if (order == 0) order = (a.Cost ?? decimal.MaxValue).CompareTo(b.Cost ?? decimal.MaxValue);
        if (order == 0) order = a.Combination.Replacements.CompareTo(b.Combination.Replacements);
        return order != 0 ? order : string.CompareOrdinal(a.Combination.Identity, b.Combination.Identity);
    }

    private static double Slack(double reference) => Tolerance * Math.Max(1, Math.Abs(reference));
    private static double Relative(double gap, double reference) => Math.Abs(gap) / Math.Max(1, Math.Abs(reference));
    private static string Number(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    private static string Money(decimal value) => value.ToString("0.########", CultureInfo.CurrentCulture);
}

public sealed record RejectedCandidate(string Slot, GearCandidate Item, string Reason);

public sealed record CandidatePools(IReadOnlyDictionary<string, IReadOnlyList<GearCandidate>> Slots,
    IReadOnlyList<RejectedCandidate> Rejected)
{
    public int Count => Slots.Values.Sum(pool => pool.Count);

    /// <summary>
    /// Removes only what no other item could repair: price, slot policy, source, forbidden text and duplicates.
    /// Lower DPS, lost resistances or missing attributes never exclude a candidate.
    /// </summary>
    public static CandidatePools Build(GearRules rules, IEnumerable<GearCandidate> candidates)
    {
        var pools = new Dictionary<string, List<GearCandidate>>(StringComparer.Ordinal);
        var rejected = new List<RejectedCandidate>();
        var ids = new HashSet<(string, string)>();
        foreach (var item in candidates.OrderBy(c => c.Id, StringComparer.Ordinal))
        foreach (var slot in item.Slots)
        {
            if (rules.Slot(slot) is not { } state) continue;
            string? reason =
                state.Mode == SlotMode.Locked ? "слот заблокирован" :
                item.Ownership is Ownership.Unavailable or Ownership.Reserved ? "предмет недоступен" :
                item.Craft is not null ? "крафтовый кандидат без гарантированной цены" :
                state.Mode == SlotMode.OwnedOnly && item.Ownership != Ownership.Owned ? "слот принимает только свои предметы" :
                state.Mode == SlotMode.TradeOnly && item.Ownership != Ownership.ForSale ? "слот принимает только покупки" :
                item.PurchaseCost is null ? "нет подтверждённой цены в божественных сферах" :
                !rules.Budget.Allows(slot, item) ? "дороже бюджета или лимита слота" :
                GearConstraints.Safe(rules.Constraints.Forbidden)
                    .Any(text => item.Raw.Contains(text, StringComparison.OrdinalIgnoreCase)) ? "запрещённое свойство" :
                item.ItemKey == GearCandidate.Key(state.CurrentRaw) ? "уже надет в этом слоте" :
                // Equal items under different ids are separate physical copies and stay.
                !ids.Add((slot, item.Id)) ? "дубликат" : null;
            if (reason is not null) rejected.Add(new(slot, item, reason));
            else
            {
                if (!pools.TryGetValue(slot, out var pool)) pools[slot] = pool = [];
                pool.Add(item);
            }
        }
        return new(pools.ToDictionary(p => p.Key, p => (IReadOnlyList<GearCandidate>)p.Value, StringComparer.Ordinal), rejected);
    }
}
