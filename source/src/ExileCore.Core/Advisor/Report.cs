using System.Collections.Immutable;
using System.Globalization;
using ExileCore.Core.Gear;

namespace ExileCore.Core.Advisor;

/// <summary>A passive node the engine can reach, with the shortest path to it.</summary>
public sealed record NodeOption(int Id, string Name, string Kind, string? Ascendancy, IReadOnlyList<int> Path,
    IReadOnlyList<string> Choices);

public interface INodeSource
{
    Task<IReadOnlyList<NodeOption>> NodesAsync(int pointBudget, CancellationToken token);
}

public sealed record PassiveTrial(string Name, string Kind, int Points, bool Ascendancy, bool Removal,
    Modification Change, EvaluatedCombination Result, IReadOnlyList<string> Limits, bool Verified);

/// <summary>A separate configuration snapshot. <see cref="Edits"/> only touch options the engine knows.</summary>
public sealed record ScenarioDefinition(string Name, string Description, Modification Edits);

public sealed record ScenarioResult(ScenarioDefinition Scenario, Calculation? Result, string? Unsupported = null);

public sealed record ConfigEffect(string Name, string Label, string Value, double? DpsWithout, double? EhpWithout,
    double? DpsShare, double? EhpShare);

public sealed record SensitivityProbe(string Modifier, double? DpsPercent, double? EhpPercent, string? Note);

public sealed record EquipmentTrial(string Slot, string Name, decimal? Cost, Ownership Ownership,
    EvaluatedCombination Result);

public sealed record MetricDelta(string Metric, double? Before, double? After)
{
    public double? Change => After - Before;
    public double? Percent => Before is double b && b != 0 && After is double a ? (a - b) / Math.Abs(b) * 100 : null;

    public override string ToString()
    {
        static string N(double? v) => v?.ToString("#,0.##", CultureInfo.CurrentCulture) ?? "—";
        var change = Change is double c ? c.ToString("+#,0.##;-#,0.##;0", CultureInfo.CurrentCulture) : "—";
        var percent = Percent is double p ? $" ({p:+0.#;-0.#;0}%)" : "";
        return $"{AdvisorNames.Metric(Metric)}: {N(Before)} → {N(After)} · {change}{percent}";
    }
}

public sealed record Recommendation(string Id, string Category, string Title, IReadOnlyList<string> Actions,
    string Reason, Modification Change, IReadOnlyList<MetricDelta> Deltas, decimal? Cost, string CostNote,
    int Points, int AscendancyPoints, int Respec, IReadOnlyList<string> Resolves, IReadOnlyList<string> Introduces,
    IReadOnlyList<string> Violations, IReadOnlyList<string> Downsides, IReadOnlyList<string> Dependencies,
    string Risk, Verification Status, string StatusReason, string HowToVerify, string Context, string Runtime,
    string Revision, double? Score)
{
    public bool Feasible => Violations.Count == 0;
}

public sealed record RoadmapStep(int Number, string Title, decimal Cost, decimal Cumulative,
    IReadOnlyList<string> Violations, IReadOnlyList<MetricDelta> Deltas, Modification State)
{
    public bool Safe => Violations.Count == 0;
}

public sealed record Roadmap(string Name, IReadOnlyList<RoadmapStep> Steps, bool SafeEveryStep,
    IReadOnlyList<string> Warnings, Modification Total);

public enum StageState { Done, Partial, Failed, Skipped, Cancelled }

public sealed record StageStatus(string Stage, StageState State, string? Message, int Calculations, double Seconds);

public sealed record AnalysisStats(int Calculations, int Screened, int GlobalCalculations, int Verified,
    int ScreenMismatches, double Seconds, double? FirstRecommendationSeconds, bool BudgetExhausted,
    bool Cancelled, bool GlobalExhaustive);

public sealed record AdvisorReport(BuildFacts Facts, AdvisorGoals Goals, AdvisorMode Mode, DateTimeOffset Created,
    IReadOnlyList<BuildIssue> Issues, IReadOnlyList<ArchetypeTag> Archetype, QualityScore Score)
{
    public ImmutableList<ScenarioResult> Scenarios { get; init; } = [];
    public ImmutableList<ConfigEffect> ConfigEffects { get; init; } = [];
    public ImmutableList<SensitivityProbe> Sensitivity { get; init; } = [];
    public SupportReport? Supports { get; init; }
    public ImmutableList<PassiveTrial> Passives { get; init; } = [];
    public ImmutableList<EquipmentTrial> Equipment { get; init; } = [];
    public ImmutableList<Recommendation> Recommendations { get; init; } = [];
    public ImmutableList<Roadmap> Roadmaps { get; init; } = [];
    public ImmutableList<string> Notes { get; init; } = [];
    public ImmutableList<StageStatus> Stages { get; init; } = [];
    public AnalysisStats? Stats { get; init; }
}

public static class AdvisorNames
{
    private static readonly Dictionary<string, string> Metrics = new(StringComparer.Ordinal)
    {
        ["CombinedDPS"] = "Совокупный DPS", ["TotalDPS"] = "DPS от попаданий", ["FullDPS"] = "Full DPS",
        ["TotalDotDPS"] = "Периодический DPS", ["AverageHit"] = "Средний удар", ["CritChance"] = "Шанс крита",
        ["Speed"] = "Скорость применения", ["HitChance"] = "Шанс попадания", ["TotalEHP"] = "Эффективный запас здоровья",
        ["Life"] = "Здоровье", ["Mana"] = "Мана", ["EnergyShield"] = "Энергетический щит", ["Armour"] = "Броня",
        ["Evasion"] = "Уклонение", ["Str"] = "Сила", ["Dex"] = "Ловкость", ["Int"] = "Интеллект",
        ["FireResist"] = "Сопротивление огню", ["ColdResist"] = "Сопротивление холоду",
        ["LightningResist"] = "Сопротивление молнии", ["ChaosResist"] = "Сопротивление хаосу",
        ["PhysicalMaximumHitTaken"] = "Макс. физический удар", ["FireMaximumHitTaken"] = "Макс. удар огня",
        ["ColdMaximumHitTaken"] = "Макс. удар холода", ["LightningMaximumHitTaken"] = "Макс. удар молнии",
        ["ChaosMaximumHitTaken"] = "Макс. удар хаоса", ["ManaCost"] = "Стоимость в мане",
        ["ManaPerSecondCost"] = "Расход маны в секунду", ["ManaRegenRecovery"] = "Восстановление маны",
        ["ManaUnreserved"] = "Свободная мана", ["SpiritUnreserved"] = "Свободный дух",
        ["EffectiveMovementSpeedMod"] = "Скорость передвижения",
        [AdvisorRules.Health] = "Требования и цели"
    };

    public static string Metric(string key) => key.StartsWith("Minion.", StringComparison.Ordinal)
        ? "Приспешник · " + Metric(key[7..]) : Metrics.GetValueOrDefault(key, key);

    public static string Status(Verification status) => status switch
    {
        Verification.Verified => "VERIFIED · рассчитано PoB2",
        Verification.Conditional => "CONDITIONAL · зависит от условия",
        Verification.Estimated => "ESTIMATED · сравнение значений PoB2",
        Verification.Hypothetical => "HYPOTHETICAL · теоретический модификатор",
        Verification.Unsupported => "UNSUPPORTED · не поддерживается",
        _ => "UNVERIFIED · не проверено"
    };

    public static string Level(Severity severity) => severity switch
    {
        Severity.Critical => "Критично", Severity.High => "Высокий", Severity.Medium => "Средний",
        Severity.Low => "Низкий", _ => "Справка"
    };
}
