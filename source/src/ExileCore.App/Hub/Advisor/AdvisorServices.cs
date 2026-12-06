using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using ExileCore.Core;
using ExileCore.Core.Advisor;
using ExileCore.Core.Gear;

namespace ExileCore.App.Hub;

/// <summary>
/// Connects the advisor to the original PoB2 runtime through the shared scheduler. Analysis runs at background
/// priority, so the second worker stays free for what the user is doing.
/// </summary>
internal sealed class PobAdvisorEvaluator(BuildComparisonService service, ImmutableBuild baseline,
    IEnumerable<string>? constraintMetrics = null) : IAdvisorEvaluator, INodeSource
{
    internal const string Runtime = PobGearEvaluator.Runtime;

    /// <summary>The adapter, game data and tree these results depend on.</summary>
    internal static string DataVersion => "PoB2 data 0.23.1 · tree " + PassiveAttributes.TreeVersion + " · advisor adapter 1";

    internal static IReadOnlyList<string> KnownMetrics => [.. PobGearEvaluator.Metrics.Concat(Extra).Distinct()];

    private static readonly string[] Extra =
    [
        "MissingFireResist", "MissingColdResist", "MissingLightningResist", "MissingChaosResist",
        "PhysicalStoredCombinedAvg", "FireStoredCombinedAvg", "ColdStoredCombinedAvg", "LightningStoredCombinedAvg",
        "ChaosStoredCombinedAvg", "IgniteDPS", "PoisonDPS", "BleedDPS", "TotalDot", "FullDotDPS",
        "ManaPerSecondCost", "ManaRegenRecovery", "NetManaRegen", "ManaLeechGainRate", "LifePerSecondCost",
        "LifeRegenRecovery", "NetLifeRegen", "LifeLeechGainRate", "ESPerSecondCost", "EnergyShieldRegenRecovery",
        "NetEnergyShieldRegen", "EnergyShieldLeechGainRate", "ExtraPoints"
    ];

    private readonly string[] _metrics =
    [
        .. PobGearEvaluator.Metrics.Concat(Extra).Concat(constraintMetrics ?? [])
            .Distinct(StringComparer.Ordinal)
    ];

    internal ImmutableBuild Baseline => baseline;

    private async Task<OptimizerOutput> RunAsync(OptimizerRequest request, CancellationToken token) =>
        (await service.RunAsync(request, true, token).ConfigureAwait(false)).Result;

    /// <summary>Engine facts of the unchanged build.</summary>
    internal async Task<BuildFacts> FactsAsync(CancellationToken token)
    {
        var output = await RunAsync(new(baseline.Xml, "profile"), token).ConfigureAwait(false);
        var profile = output.Profile ?? throw new InvalidOperationException("PoB2 не вернул описание билда.");
        var flags = output.Outputs.Where(o => o.Value.ValueKind == JsonValueKind.True).Select(o => o.Key)
            .ToHashSet(StringComparer.Ordinal);
        var items = PobXml.Parse(baseline.Xml).Element("Items");
        var worn = items is null ? new Dictionary<string, string>()
            : GearOptimizerSources.Worn(items, (string?)items.Attribute("activeItemSet") ?? "1");
        return new(baseline.Hash, Runtime, Numbers(output.Outputs), flags, output.Blocking ?? [], output.Warnings ?? [],
            output.Skill, output.SkillId, output.BuildLevel, output.EnemyLevel, profile, worn);
    }

    private static Dictionary<string, double> Numbers(Dictionary<string, JsonElement>? outputs)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in outputs?.Keys ?? Enumerable.Empty<string>())
            if (OptimizerMetric.Get(outputs!, key) is double value) values[key] = value;
        return values;
    }

    private static PointUse Points(PassiveCosts? p) =>
        p is null ? new(0, 0, 0, 0, 0) : new(p.Normal, p.Ascendancy, p.Secondary, p.Weapon1, p.Weapon2);

    internal static OptimizerRequest Request(string xml, Modification change) =>
        change.Empty ? new(xml) : new(xml, "modify", Changes: change);

    internal Task<OptimizerOutput> OutputAsync(Modification change, CancellationToken token) =>
        RunAsync(Request(baseline.Xml, change), token);

    public async Task<Calculation> CalculateAsync(Modification change, CancellationToken token) =>
        ToCalculation(change, await OutputAsync(change, token).ConfigureAwait(false));

    internal static Calculation ToCalculation(Modification change, OptimizerOutput output)
    {
        if (output.Incompatible is { } reason) return Calculation.Failed("PoB2 отклонил изменение: " + reason, true);
        var unused = (output.GemChecks ?? []).Where(c => !c.Applied)
            .Select(c => $"{c.Group}:{c.Position}" + (c.Message is null ? "" : " " + c.Message)).ToArray();
        return new(Numbers(output.Outputs), output.Blocking ?? [], output.SkillId, Points(output.Points),
            UnusedGems: unused, Xml: output.Xml, Added: output.Added, Removed: output.Removed);
    }

    public async Task<IReadOnlyList<Calculation>> ScreenAsync(IReadOnlyList<Modification> changes, CancellationToken token)
    {
        if (changes.Count == 0) return [];
        try
        {
            var output = await RunAsync(new(baseline.Xml, "screen", Items: _metrics, Candidates: [.. changes]), token)
                .ConfigureAwait(false);
            var results = output.Screened ?? throw new InvalidOperationException("PoB2 не вернул пакетный расчёт.");
            if (results.Count != changes.Count) throw new InvalidOperationException("PoB2 вернул неполный пакет.");
            return results.Select(r => r.Incompatible is { } reason
                ? Calculation.Failed("PoB2 отклонил изменение: " + reason, true)
                : r.Error is { } error ? Calculation.Failed(error)
                : new Calculation(Numbers(r.Outputs), r.Blocking ?? [], r.SkillId, Points(r.Points),
                    UnusedGems: r.Applied ? [] : ["не действует"], Added: r.Added, Removed: r.Removed)).ToArray();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (changes.Count > 1)
        {
            // One candidate can crash the engine process; calculating them apart isolates it.
            AppPaths.Log("advisor batch failed, calculating one by one: " + ex.Message);
            var results = new List<Calculation>();
            foreach (var change in changes)
            {
                try { results.Add(await CalculateAsync(change, token).ConfigureAwait(false)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception single) { results.Add(Calculation.Failed(single.Message)); }
            }
            return results;
        }
    }

    public async Task<IReadOnlyList<NodeOption>> NodesAsync(int pointBudget, CancellationToken token)
    {
        var output = await RunAsync(new(baseline.Xml, "nodes", Budget: pointBudget), token).ConfigureAwait(false);
        return (output.Nodes ?? []).Where(n => !n.Allocated && n.Paths.Count > 0)
            .Select(n => new NodeOption(n.Id, n.Name, n.Kind, n.Ascendancy, n.Paths[0], n.Options ?? [])).ToArray();
    }
}

/// <summary>A change the user asked to apply, with the preview it must reproduce.</summary>
internal sealed record AdvisorCommit(ImmutableBuild Basis, OptimizerComparison Preview, bool Equipment, string Title,
    bool KeepCopy);

internal static class AdvisorApply
{
    private static readonly string[] Compared =
    [
        "CombinedDPS", "FullDPS", "TotalDPS", "TotalEHP", "Life", "EnergyShield", "Mana", "ManaCost", "Armour", "Evasion",
        "FireResist", "ColdResist", "LightningResist", "ChaosResist", "Str", "Dex", "Int", "SpiritUnreserved"
    ];

    /// <summary>The state to store. New equipment goes into an additional item set, so the old set survives.</summary>
    internal static ImmutableBuild State(ImmutableBuild basis, OptimizerComparison preview, bool equipment, string title)
    {
        if (!equipment) return preview.Candidate;
        var merged = GearItemSets.Add(basis, preview.Candidate.Xml, title, true).State;
        var root = PobXml.Parse(preview.Candidate.Xml);
        var items = PobXml.Parse(merged.Xml).Element("Items")
            ?? throw new InvalidOperationException("Не удалось сохранить набор предметов.");
        root.Elements("Items").Remove();
        root.Add(items);
        return ImmutableBuild.FromXml(basis.BuildId, basis.Name, PobXml.Write(root));
    }

    /// <summary>
    /// Stores the state in a detached build model, exports it again and recalculates. Applying is allowed only when
    /// the stored build calculates exactly like the preview.
    /// </summary>
    internal static async Task<IReadOnlyList<string>> MismatchesAsync(BuildComparisonService service,
        ImmutableBuild state, OptimizerOutput preview, HubTreeData? tree, CancellationToken token)
    {
        var model = HubBuildStore.NewBuild();
        state.ApplyTo(model);
        var stored = ImmutableBuild.Capture(model, tree);
        var output = (await service.RunAsync(new(stored.Xml), false, token).ConfigureAwait(false)).Result;
        var differences = Compared.Where(key =>
        {
            var a = OptimizerMetric.Get(preview.Outputs, key);
            var b = OptimizerMetric.Get(output.Outputs, key);
            return a.HasValue != b.HasValue || a is double x && Math.Abs(x - b!.Value) > 1e-6 * Math.Max(1, Math.Abs(x));
        }).ToList();
        if (!(preview.Blocking ?? []).ToHashSet().SetEquals(output.Blocking ?? [])) differences.Add("Требования");
        if (preview.SkillId != output.SkillId) differences.Add("Основное умение");
        return differences;
    }
}

/// <summary>Saved analyses. The newest 30 are kept, in a file separate from the builds.</summary>
internal static class AdvisorHistory
{
    internal static string File => Path.Combine(AppPaths.DataDir, "advisor-history.json");

    internal static List<AdvisorRecord> Read(string file) => SmartTradeJournal.Read<AdvisorRecord>(file).ToList();

    internal static void Save(string file, AdvisorRecord record) =>
        SmartTradeJournal.Write(file, Read(file).Where(r => r.Id != record.Id).Prepend(record));

    internal static void Delete(string file, string id) =>
        SmartTradeJournal.Write(file, Read(file).Where(r => r.Id != id));
}
