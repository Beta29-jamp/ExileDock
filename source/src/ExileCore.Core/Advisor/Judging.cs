using System.Collections.Immutable;
using ExileCore.Core.Gear;

namespace ExileCore.Core.Advisor;

/// <summary>
/// Maps advisor work onto the gear optimizer, so supports, passives, equipment and their combinations are judged
/// and ranked by exactly the same rules. A "slot" is anything that can hold one change; a candidate's text is the
/// serialized change.
/// </summary>
public static class AdvisorRules
{
    /// <summary>Unmet requirements and distance to the user's goals; zero is healthy, more negative is worse.</summary>
    public const string Health = "Advisor.Health";

    /// <summary>Negative when a change needs points or respec the user does not have. Always a hard limit.</summary>
    public const string Legal = "Advisor.Legal";

    public static string DpsMetric(BuildFacts facts, AdvisorGoals goals) =>
        facts.Metric(goals.DpsMetric) is > 0 || facts.Metric("Minion." + goals.DpsMetric) is not > 0
            ? goals.DpsMetric : "Minion." + goals.DpsMetric;

    private static IEnumerable<(string Metric, double Desired)> Goals(AdvisorGoals goals, string dps)
    {
        if (goals.Dps is double d) yield return (dps, d);
        if (goals.Ehp is double ehp) yield return ("TotalEHP", ehp);
        if (goals.Life is double life) yield return ("Life", life);
        if (goals.EnergyShield is double shield) yield return ("EnergyShield", shield);
        if (goals.HitChance is double hit) yield return ("HitChance", hit);
        if (goals.ElementalResist is double resist)
            foreach (var element in AdvisorGoals.Elements) yield return (element + "Resist", resist);
        if (goals.ChaosResist is double chaos) yield return ("ChaosResist", chaos);
        if (goals.MaxHit is double max)
            foreach (var type in ArchetypeDetector.DamageTypes) yield return (type.Key + "MaximumHitTaken", max);
    }

    public static double HealthValue(AdvisorGoals goals, string dps, IReadOnlyDictionary<string, double> metrics,
        IReadOnlyList<string> blocking)
    {
        var value = 0d;
        foreach (var problem in blocking)
        {
            // An attribute that gets closer to its requirement counts, even before the requirement is met.
            var parts = problem.Split(" ≥ ");
            value -= parts.Length == 2 && metrics.TryGetValue(parts[0], out var have) &&
                double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var need) && need > 0
                    ? 0.5 + 0.5 * Math.Clamp((need - have) / need, 0, 1) : 1;
        }
        foreach (var (metric, desired) in Goals(goals, dps))
            if (metrics.TryGetValue(metric, out var actual) && actual < desired)
                value -= Math.Min(1, (desired - actual) / Math.Max(1, Math.Abs(desired)));
        return value;
    }

    public static GearEvaluation Evaluation(AdvisorGoals goals, string dps, Calculation result,
        IReadOnlyList<string>? illegal = null)
    {
        if (result.Error is not null)
            return result.Permanent ? GearEvaluation.Incompatible(result.Error) : GearEvaluation.Failed(result.Error);
        var metrics = new Dictionary<string, double>(result.Metrics, StringComparer.Ordinal)
        {
            [Health] = HealthValue(goals, dps, result.Metrics, result.Blocking),
            [Legal] = illegal is { Count: > 0 } ? -illegal.Count : 0
        };
        return new(metrics, result.Blocking, result.SkillId);
    }

    public static GearRules Build(AdvisorGoals goals, string dps, IEnumerable<string> slots)
    {
        var weights = new Dictionary<string, double>(StringComparer.Ordinal) { [Health] = 1 };
        if (goals.OffenceWeight > 0) weights[dps] = goals.OffenceWeight;
        if (goals.DefenceWeight > 0) weights["TotalEHP"] = goals.DefenceWeight;
        var soft = new SoftConstraints([.. Goals(goals, dps).Select(g => new SoftPreference(g.Metric, g.Desired, 0.02))]);
        return new(new GearBudget(goals.Budget, goals.Reserve),
            slots.Select(s => new SlotState(s, SlotMode.Optimize, "", "")).ToArray(),
            new GearObjective(ObjectiveKind.Balanced, dps, weights),
            new GearConstraints([.. GearConstraints.Safe(goals.Floors), new MetricFloor(Legal, 0)], goals.Ceilings, goals.Retain,
                KeepSkill: goals.KeepSkill, KeepRequirements: goals.KeepRequirements), soft);
    }

    /// <summary>
    /// Balanced scores skip a weighted metric the build does not have, so one missing value cannot hide every result.
    /// </summary>
    public static GearRules Adapt(GearRules rules, GearEvaluation baseline) => rules with
    {
        Objective = rules.Objective with
        {
            Weights = rules.Objective.Weights!.Where(w => baseline.Metric(w.Key) is not null)
                .ToDictionary(w => w.Key, w => w.Value, StringComparer.Ordinal)
        }
    };

    public static GearCandidate Candidate(string id, string name, Modification change, IEnumerable<string> slots,
        string source, decimal? cost = 0m, Ownership ownership = Ownership.Owned) =>
        new(id, name, change.Serialize(), [.. slots], cost, ownership, source);

    public static GearCombination Single(string slot, Modification change, string name, decimal? cost = 0m) =>
        GearCombination.Baseline.With(slot, Candidate(change.Key, name, change, [slot], "advisor", cost,
            cost == 0m ? Ownership.Owned : Ownership.ForSale));
}

/// <summary>
/// Applies the points the user really has. A change that needs more is calculated but marked as blocked.
/// </summary>
public sealed record PointLimits(PointUse Baseline, int FreeNormal, int FreeAscendancy, int MaxRespec)
{
    public IReadOnlyList<string> Violations(Modification change, Calculation calculation)
    {
        var problems = new List<string>();
        if (change.Nodes.IsEmpty && change.RemoveNodes.IsEmpty || calculation.Error is not null) return problems;
        var result = calculation.Points;
        var normal = result.Normal - Baseline.Normal;
        if (normal > FreeNormal) problems.Add($"Не хватает очков пассивов: нужно {normal}, свободно {FreeNormal}.");
        var ascendancy = result.Ascendancy - Baseline.Ascendancy;
        if (ascendancy > FreeAscendancy)
            problems.Add($"Не хватает очков восхождения: нужно {ascendancy}, свободно {FreeAscendancy}.");
        if (result.Secondary > Baseline.Secondary) problems.Add("Требуются вторичные очки восхождения.");
        if (result.Weapon1 > Baseline.Weapon1 || result.Weapon2 > Baseline.Weapon2)
            problems.Add("Требуются очки набора оружия.");
        // Dependent nodes removed together with the requested one count against the limit too.
        var removed = Math.Max(change.RemoveNodes.Length, calculation.Removed?.Count ?? 0);
        if (!change.RemoveNodes.IsEmpty && removed > MaxRespec)
            problems.Add($"Перераспределение {removed} узлов выше вашего лимита {MaxRespec}.");
        return problems;
    }
}

/// <summary>Evaluates combinations for the shared gear search by merging their changes into one calculation.</summary>
public sealed class AdvisorCombinationEvaluator(IAdvisorEvaluator evaluator, AdvisorGoals goals, string dps,
    PointLimits limits) : IGearEvaluator
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Calculation> _calculations = new();

    public static Modification? Merge(GearCombination combination)
    {
        var total = Modification.None;
        foreach (var item in combination.Items.Values)
        {
            if (total.Merge(Modification.Parse(item.Raw)) is not { } next) return null;
            total = next;
        }
        return total;
    }

    public Calculation? Known(Modification change) => _calculations.GetValueOrDefault(change.Key);

    public async Task<Calculation> CalculateAsync(Modification change, CancellationToken token)
    {
        if (_calculations.TryGetValue(change.Key, out var known)) return known;
        var result = await evaluator.CalculateAsync(change, token).ConfigureAwait(false);
        if (result.Error is null || result.Permanent) _calculations[change.Key] = result;
        return result;
    }

    public async Task<GearEvaluation> EvaluateAsync(GearCombination combination, CancellationToken token)
    {
        if (Merge(combination) is not { } change) return GearEvaluation.Incompatible("изменения противоречат друг другу");
        var result = await CalculateAsync(change, token).ConfigureAwait(false);
        return AdvisorRules.Evaluation(goals, dps, result, limits.Violations(change, result));
    }
}
