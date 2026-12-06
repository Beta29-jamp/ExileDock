using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using ExileCore.Core.Advisor;
using ExileCore.Core.Gear;

/// <summary>A small, fully known engine: every advisor decision can be checked against its exact answer.</summary>
internal sealed class FakeEngine : IAdvisorEvaluator, INodeSource
{
    public sealed record Support(string Name, double More, double Defence = 0, double Cost = 0, bool Broken = false,
        bool Unused = false, string? Family = null);
    public sealed record Node(int Id, string Name, int Points, double More = 0, double Ehp = 0, double Str = 0,
        string Kind = "Notable");

    public List<Support> Supports { get; } = [new("Alpha", .05), new("Bravo", .02)];
    public Dictionary<(string, string), double> Synergy { get; } = new();
    public List<string> Current { get; } = ["Alpha", "Bravo"];
    public List<Node> Nodes { get; } = [];
    public List<Node> Allocated { get; } = [];
    public Dictionary<string, bool> Conditions { get; } = new();
    public double BaseStr { get; set; } = 40;
    public double RequiredStr { get; set; }
    public double FireResist { get; set; } = 75;
    public double ManaPerSecond { get; set; } = 5;
    public int Isolated, Screened;
    public Action? OnCalculate;
    /// <summary>Makes batch pre-selection disagree with the isolated calculation.</summary>
    public double ScreenBias { get; set; } = 1;

    public static string Item(params string[] lines) => "Rarity: RARE\n" + string.Join("\n", lines);

    public Calculation Compute(Modification change)
    {
        var supports = new List<string?>(Current);
        foreach (var edit in change.Gems.Where(e => !e.Remove))
        {
            var index = edit.Position - 2;
            while (supports.Count <= index) supports.Add(null);
            supports[index] = edit.Key;
        }
        foreach (var edit in change.Gems.Where(e => e.Remove)) supports[edit.Position - 2] = null;
        var active = supports.OfType<string>().Select(n => Supports.Single(s => s.Name == n)).ToArray();
        if (active.Any(s => s.Broken)) return Calculation.Failed("unsupported mechanic");
        var allocated = Allocated.Where(n => !change.RemoveNodes.Contains(n.Id))
            .Concat(change.Nodes.Select(p => Nodes.Single(n => n.Id == p.Id))).ToArray();
        double dps = 100, ehp = 1000, str = BaseStr, resist = FireResist, cost = ManaPerSecond;
        foreach (var support in active.Where(s => !s.Unused))
        {
            dps *= 1 + support.More;
            ehp += support.Defence;
            cost += support.Cost;
        }
        var names = active.Select(s => s.Name).ToHashSet();
        foreach (var ((a, b), more) in Synergy)
            if (names.Contains(a) && names.Contains(b)) dps *= 1 + more;
        foreach (var node in allocated)
        {
            dps *= 1 + node.More;
            ehp += node.Ehp;
            str += node.Str;
        }
        var itemDps = 0d;
        foreach (var equip in change.Equipment)
        foreach (var line in equip.Item.Split('\n'))
        {
            var parts = line.Split(' ');
            if (parts.Length != 2 || !double.TryParse(parts[1], CultureInfo.InvariantCulture, out var value)) continue;
            if (parts[0] == "dps") itemDps += value;
            else if (parts[0] == "ehp") ehp += value;
            else if (parts[0] == "str") str += value;
            else if (parts[0] == "fire") resist += value;
        }
        dps += itemDps;
        var removedConditions = change.Config.Where(c => c.Remove).Select(c => c.Name).ToHashSet();
        foreach (var (name, on) in Conditions)
            if (on && !removedConditions.Contains(name)) dps *= 1.5;
        if (change.Config.FirstOrDefault(c => c.Name == "customMods")?.Text is { } mods && mods.Contains("increased Damage"))
            dps *= 1.1;
        if (change.Config.Any(c => c.Name == "enemyIsBoss" && c.Text == "Pinnacle")) dps *= .5;
        var points = allocated.Sum(n => n.Points);
        var metrics = new Dictionary<string, double>
        {
            ["CombinedDPS"] = dps, ["TotalEHP"] = ehp, ["Life"] = ehp, ["Str"] = str, ["FireResist"] = Math.Min(resist, 75),
            ["MissingFireResist"] = Math.Max(0, 75 - resist), ["ManaCost"] = cost, ["ManaPerSecondCost"] = cost,
            ["ManaRegenRecovery"] = 10, ["ManaUnreserved"] = 100
        };
        var blocking = str < RequiredStr ? new[] { $"Str ≥ {RequiredStr:0}" } : [];
        var unused = change.Gems.Where(e => !e.Remove && Supports.Single(s => s.Name == e.Key).Unused)
            .Select(e => e.Key!).ToArray();
        return new(metrics, blocking, "bolt", new(points, 0, 0, 0, 0), UnusedGems: unused,
            Added: change.Nodes.Select(n => n.Id).ToArray(), Removed: change.RemoveNodes.ToArray());
    }

    public Task<Calculation> CalculateAsync(Modification change, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Increment(ref Isolated);
        OnCalculate?.Invoke();
        return Task.FromResult(Compute(change));
    }

    public Task<IReadOnlyList<Calculation>> ScreenAsync(IReadOnlyList<Modification> changes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Interlocked.Add(ref Screened, changes.Count);
        OnCalculate?.Invoke();
        return Task.FromResult<IReadOnlyList<Calculation>>(changes.Select(c =>
        {
            var result = Compute(c);
            if (ScreenBias == 1 || result.Error is not null) return result;
            return result with
            {
                Metrics = result.Metrics.ToDictionary(m => m.Key, m => m.Key == "CombinedDPS" && !c.Empty ? m.Value * ScreenBias : m.Value)
            };
        }).ToArray());
    }

    public Task<IReadOnlyList<NodeOption>> NodesAsync(int pointBudget, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<NodeOption>>(Nodes.Where(n => n.Points <= pointBudget &&
                Allocated.All(a => a.Id != n.Id))
            .Select(n => new NodeOption(n.Id, n.Name, n.Kind, null, Enumerable.Range(0, n.Points).ToArray(),
                n.Kind == "Attribute" ? ["+5 to Strength", "+5 to Dexterity"] : [])).ToArray());

    public BuildFacts Facts(params ConfigFact[] extraConfig)
    {
        var current = Compute(Modification.None);
        var gems = new List<GemFact> { new(1, "Bolt", 20, 0, true, false, "bolt", true, null, false, true) };
        gems.AddRange(Current.Select((name, i) => new GemFact(i + 2, name, 1, 0, true, true, name,
            !Supports.Single(s => s.Name == name).Unused, null, false, true)));
        var config = Conditions.Select(c => new ConfigFact(c.Key, c.Key + ":", "check",
            JsonSerializer.SerializeToElement(c.Value ? "true" : "false"), true)).Concat(extraConfig).ToList();
        var profile = new BuildProfile("Sorceress", null, 60, ["spell"], ["Spell", "Projectile"], 1,
            [new(1, "Bolt", true, true, false, gems)],
            Supports.Select(s => new SupportOption(s.Name, s.Name, s.Name, "", 1, s.Family)).ToList(), config,
            ["None", "Boss", "Pinnacle"], [], Allocated.Select(n => new PassiveFact(n.Id, n.Name, n.Kind, null)).ToList(),
            [], "None", false, new(Allocated.Sum(n => n.Points), 100, 0, 8, 1));
        return new("hash-1", "runtime-1", current.Metrics, new HashSet<string> { "ManaPerSecondHasCost" }, current.Blocking,
            [], "Bolt", "bolt", 60, 80, profile, new Dictionary<string, string> { ["Helmet"] = "x" });
    }
}

internal static class AdvisorTests
{
    private static int _passes, _failures;

    private static void Check(bool condition, string label)
    {
        if (condition) _passes++; else _failures++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }

    private static Task<AdvisorReport> Analyze(FakeEngine engine, AdvisorGoals goals, AdvisorMode mode = AdvisorMode.Balanced,
        IReadOnlyList<GearCandidate>? equipment = null, Func<AnalysisRequest, AnalysisRequest>? change = null,
        CancellationToken token = default)
    {
        var request = new AnalysisRequest(engine.Facts(), goals, AdvisorSettings.For(mode), equipment ?? []);
        return new AdvisorEngine(engine, engine).RunAsync(change?.Invoke(request) ?? request, null, token);
    }

    private static GearCandidate Gear(string name, decimal? cost, string slot, params string[] lines) =>
        new(name, name, FakeEngine.Item(lines), [slot], cost, cost is null or 0m ? Ownership.Owned : Ownership.ForSale, "fixture");

    private static double Dps(Recommendation r) => r.Deltas.FirstOrDefault(d => d.Metric == "CombinedDPS")?.After ?? 0;

    internal static async Task<int> Run(string output)
    {
        Directory.CreateDirectory(output);
        Diagnostics();
        await Supports();
        await Passives();
        await Combined();
        await Session(output);
        await Quality(output);
        await GlobalQuality(output);
        Console.WriteLine($"Build advisor logic: {_passes} passed, {_failures} failed.");
        return _failures == 0 ? 0 : 1;
    }

    private static void Diagnostics()
    {
        var engine = new FakeEngine { RequiredStr = 60, FireResist = 20, ManaPerSecond = 40 };
        engine.Conditions["conditionEnemyShocked"] = true;
        var facts = engine.Facts();
        var issues = HealthAnalyzer.Analyze(facts, new());
        var attribute = issues.Single(i => i.Id == "REQ-Str");
        Check(attribute.Severity == Severity.Critical && attribute.Status == Verification.Verified &&
              attribute.Evidence.Contains("60") && attribute.Evidence.Contains("20"),
            "A broken requirement is critical and states the shortfall");
        Check(issues.Single(i => i.Id == "DEF-RES-Fire").Severity == Severity.Medium &&
              HealthAnalyzer.Analyze(facts, new(ElementalResist: 75)).Single(i => i.Id == "DEF-RES-Fire").Severity == Severity.High,
            "B a resistance is serious only against the user's goal, otherwise a note about the maximum");
        var mana = issues.Single(i => i.Id == "RES-Mana-SUSTAIN");
        Check(mana.Status == Verification.Estimated && mana.Severity == Severity.High, "C unsustainable cost is an estimate, not a fact");
        var conditional = new FakeEngine { ManaPerSecond = 40 }.Facts() with
        {
            Metrics = new Dictionary<string, double>(facts.Metrics) { ["ManaLeechGainRate"] = 100 }
        };
        Check(HealthAnalyzer.Analyze(conditional, new()).Single(i => i.Id == "RES-Mana-SUSTAIN").Status == Verification.Conditional,
            "C cost covered only by leech and on-hit gain is conditional");
        Check(HealthAnalyzer.Analyze(facts, new(Sustain: false)).All(i => i.Category != IssueCategory.Resources),
            "C sustain check can be switched off");
        Check(issues.Any(i => i.Id == "CONFIG-conditionEnemyShocked" && i.Status == Verification.Conditional),
            "J an enabled condition is reported as conditional");
        Check(issues.All(i => i.Id != "DEF-EHP") && HealthAnalyzer.Analyze(facts, new(Ehp: 5000)).Any(i => i.Id == "DEF-EHP"),
            "No universal thresholds: a defence target exists only when set");
        var unknown = facts with { Metrics = new Dictionary<string, double> { ["Life"] = 10 } };
        Check(HealthAnalyzer.Analyze(unknown, new(Dps: 10)).Any(i => i.Id == "OFF-NODPS" && i.Status == Verification.Unsupported) &&
              HealthAnalyzer.Analyze(unknown, new(Ehp: 10)).All(i => i.Id != "DEF-EHP"),
            "Y a missing metric is unsupported, never zero");

        var tags = ArchetypeDetector.Detect(facts);
        Check(tags.Any(t => t.Name == "Заклинание") && tags.Any(t => t.Name == "Снаряды") && tags.All(t => t.Evidence.Length > 0),
            "Archetype keeps several tags, each with evidence");

        var none = QualityScorer.Score(facts, new(Sustain: false, RequirementsWeight: 0));
        var some = QualityScorer.Score(facts, new(Dps: 1, Ehp: 5000, ElementalResist: 75, Sustain: false));
        Check(none.Total is null, "Score is N/A without goals");
        Check(some.Parts.Single(p => p.Name == "Урон").Score == 100 && some.Parts.Single(p => p.Name == "Защита").Score == 0 &&
              some.Parts.Single(p => p.Name == "Ресурсы").Score is null && some.Total is > 0 and < 100,
            $"Score is the weighted share of met goals: {some.Total:0.#}");
        Check(QualityScorer.Score(facts, new(Dps: 1, Ehp: 5000, Sustain: false, DefenceWeight: 0, RequirementsWeight: 0)).Total == 100,
            "Score follows the user's weights");

        try { new AdvisorGoals(FreePoints: -1).Validate(); Check(false, "negative points rejected"); }
        catch (ArgumentException) { Check(true, "Negative limits are rejected"); }
        var merged = Modification.Of(new GemEdit(1, 2, "a")).Merge(Modification.Allocate(5));
        Check(merged is { Gems.Length: 1, Nodes.Length: 1 } &&
              Modification.Of(new GemEdit(1, 2, "a")).Merge(Modification.Of(new GemEdit(1, 2, "b"))) is null &&
              Modification.Allocate(5).Merge(Modification.Deallocate(5)) is null,
            "Changes merge only when they do not contradict each other");
        Check(Modification.Parse(merged!.Serialize()).Key == merged.Key, "A change survives serialization with the same key");
    }

    private static FakeEngine SupportLab()
    {
        var engine = new FakeEngine();
        engine.Supports.AddRange(
        [
            new("Charlie", .30), new("Delta", .28), new("Echo", .04), new("Foxtrot", .04), new("Golf", .10, Defence: 200),
            new("Hotel", 0), new("India", .5, Unused: true), new("Juliett", .4, Broken: true)
        ]);
        // Weak alone, strongest together.
        engine.Synergy[("Echo", "Foxtrot")] = 1.0;
        return engine;
    }

    private static async Task Supports()
    {
        var engine = SupportLab();
        var report = await Analyze(engine, new(DefenceWeight: 0));
        var supports = report.Supports!;
        SupportStatus Status(string name) => supports.Trials.Single(t => t.Option.Name == name).Status;
        Check(Status("Charlie") == SupportStatus.Effective && Status("India") == SupportStatus.NotApplied &&
              Status("Juliett") == SupportStatus.Unsupported, "D support statuses: effective, not applied, unsupported");
        var best = supports.Sets[0];
        Check(best.Names.Order().SequenceEqual(["Echo", "Foxtrot"]),
            "F synergy: the best pair is made of two gems that are weak alone: " + string.Join("+", best.Names));
        var greedy = supports.Trials.Where(t => t.Status == SupportStatus.Effective).Take(2).Select(t => t.Option.Name).ToArray();
        Check(!greedy.Order().SequenceEqual(best.Names.Order()),
            "E the two best single gems are not the best pair: " + string.Join("+", greedy));
        Check(supports.Sets.Select(s => string.Join("|", s.Names.Order())).Distinct().Count() == supports.Sets.Count &&
              supports.Sets.All(s => !s.Names.Contains("India") && !s.Names.Contains("Juliett")),
            "E sets are unique and use only gems the engine applies");
        Check(report.Recommendations.Any(r => r.Category is "Умения" && r.Actions.Any(a => a.Contains("Echo"))) &&
              report.Recommendations.All(r => r.Status == Verification.Conditional || r.Change.Gems.IsEmpty),
            "Gem advice is conditional on having the gems");
        var locked = await Analyze(SupportLab(), new(DefenceWeight: 0),
            change: r => r with { LockedSupports = new HashSet<string> { "Alpha" } });
        Check(locked.Recommendations.SelectMany(r => r.Change.Gems).All(e => e.Position != 2),
            "L a locked support stays in place");
        var family = SupportLab();
        family.Supports.RemoveAll(s => s.Name is "Echo" or "Foxtrot");
        family.Synergy.Clear();
        family.Supports.Add(new("Echo", .6, Family: "x"));
        family.Supports.Add(new("Foxtrot", .6, Family: "x"));
        var families = await Analyze(family, new(DefenceWeight: 0, LowerTiers: true));
        Check(families.Supports!.Sets.All(s => !(s.Names.Contains("Echo") && s.Names.Contains("Foxtrot"))),
            "Two supports of one family are never combined");
        var sockets = await Analyze(SupportLab(), new(DefenceWeight: 0, SupportSockets: 3));
        Check(sockets.Supports!.Sockets == 3 && sockets.Supports.Sets[0].Names.Count == 3 &&
              sockets.Supports.Notes.Any(n => n.Contains("не проверяется")),
            "Extra sockets are used only when the user states them, with a warning");

        var biased = SupportLab();
        biased.ScreenBias = 1.5;
        var checkedAgain = await Analyze(biased, new(DefenceWeight: 0));
        var exact = checkedAgain.Recommendations.All(r =>
            Math.Abs(Dps(r) - biased.Compute(r.Change).Metrics["CombinedDPS"]) < 1e-9 ||
            r.Deltas.All(d => d.Metric != "CombinedDPS"));
        Check(exact && checkedAgain.Stats!.ScreenMismatches > 0,
            $"Pre-selection values are never shown as results: mismatches {checkedAgain.Stats!.ScreenMismatches}");
    }

    private static FakeEngine PassiveLab()
    {
        var engine = new FakeEngine();
        engine.Nodes.AddRange(
        [
            new(1, "Sharp", 2, More: .20), new(2, "Tough", 2, Ehp: 400), new(3, "Huge", 5, More: .35),
            new(4, "Muscle", 1, Str: 30, Kind: "Attribute")
        ]);
        engine.Allocated.AddRange([new(100, "Idle", 2), new(101, "Useful", 2, More: .15)]);
        engine.Nodes.AddRange(engine.Allocated);
        return engine;
    }

    private static async Task Passives()
    {
        var free = await Analyze(PassiveLab(), new(FreePoints: 2, DefenceWeight: 0));
        Check(free.Recommendations.Any(r => r.Change.Nodes.Any(n => n.Id == 1)) &&
              free.Recommendations.Where(r => r.Feasible).All(r => r.Points <= 2),
            "G passive advice stays within the free points");
        Check(free.Recommendations.All(r => !r.Change.Nodes.Any(n => n.Id == 3) || !r.Feasible),
            "G a path longer than the free points is not feasible");
        var none = await Analyze(PassiveLab(), new(DefenceWeight: 0));
        Check(none.Recommendations.All(r => r.Change.Nodes.IsEmpty && r.Change.RemoveNodes.IsEmpty) &&
              none.Passives.Count > 0 && none.Notes.Any(n => n.Contains("только для сравнения")),
            "G without free points and respec nothing is recommended, options are only listed");
        var respec = await Analyze(PassiveLab(), new(MaxRespec: 2, DefenceWeight: 0));
        var swap = respec.Recommendations.FirstOrDefault(r => r.Feasible && r.Change.RemoveNodes.Contains(100) &&
            r.Change.Nodes.Any(n => n.Id == 1));
        Check(swap is { Respec: 1, Points: 0 } && swap.Dependencies.Any(d => d.Contains("неизвестна")),
            "H respec moves points from the idle node and says the gold cost is unknown");
        Check(respec.Recommendations.All(r => !r.Feasible || !(r.Change.RemoveNodes.Contains(101) && r.Change.Nodes.IsEmpty)),
            "H a useful node is never removed without a better replacement");
        var locked = await Analyze(PassiveLab(), new(MaxRespec: 2, DefenceWeight: 0),
            change: r => r with { LockedNodes = new HashSet<int> { 100 } });
        Check(locked.Recommendations.All(r => !r.Change.RemoveNodes.Contains(100)), "L a locked node is never removed");
        var limit = await Analyze(PassiveLab(), new(MaxRespec: 1, DefenceWeight: 0));
        Check(limit.Recommendations.Where(r => r.Feasible).All(r => r.Respec <= 1), "H the respec limit is hard");

        var order = swap is null ? null : respec.Roadmaps.FirstOrDefault(p => p.Total.Key == swap.Change.Key);
        Check(respec.Roadmaps.Any(p => p.Steps.Count >= 2) && respec.Roadmaps.All(p => p.SafeEveryStep ||
                  p.Warnings.Count > 0) && respec.Roadmaps.Where(p => p.Total.RemoveNodes.Contains(100) && p.Steps.Count > 1)
                  .All(p => p.Steps[0].State.RemoveNodes.Contains(100) || p.Steps[0].State.Nodes.IsEmpty),
            "P the plan frees points before spending them" + (order is null ? "" : $" ({order.Steps.Count} steps)"));

        var strength = PassiveLab();
        strength.RequiredStr = 60;
        var compensation = await Analyze(strength, new(FreePoints: 3, DefenceWeight: 0));
        var fix = compensation.Recommendations.FirstOrDefault(r => r.Resolves.Count > 0);
        Check(fix is not null && fix.Change.Nodes.Any(n => n.Id == 4 && n.Choice == 1) && compensation.Recommendations[0].Resolves.Count > 0,
            "I the attribute node with the right choice resolves the requirement and ranks first");
    }

    private static async Task Combined()
    {
        var engine = PassiveLab();
        engine.RequiredStr = 0;
        var belt = Gear("Heavy Helm", 0, "Helmet", "dps 80", "str -30");
        engine.RequiredStr = 30;
        var together = await Analyze(engine, new(FreePoints: 1, DefenceWeight: 0), equipment: [belt]);
        var pair = together.Recommendations.FirstOrDefault(r => r.Feasible && r.Change.Equipment.Length == 1 &&
            r.Change.Nodes.Any(n => n.Id == 4));
        Check(pair is not null, "J2 equipment plus passive: the item is only legal together with the attribute node");
        Check(together.Equipment.Any(t => !t.Result.Feasible), "J2 the item alone breaks the requirement");

        var mana = SupportLab();
        mana.Supports.Add(new("Kilo", .9, Cost: 20));
        var wand = Gear("Thrifty Wand", 0, "Weapon 1", "dps 50");
        var synergy = await Analyze(mana, new(DefenceWeight: 0), equipment: [wand]);
        Check(synergy.Recommendations.Any(r => r.Feasible && r.Change.Equipment.Length == 1 && r.Change.Gems.Length > 0),
            "K equipment plus support gems are calculated as one change");
        var mixed = synergy.Recommendations.First(r => r.Change.Equipment.Length == 1 && r.Change.Gems.Length > 0);
        Check(Math.Abs(Dps(mixed) - mana.Compute(mixed.Change).Metrics["CombinedDPS"]) < 1e-9,
            "K the combined value is the engine value, not a sum of single gains");

        var shop = new[]
        {
            Gear("Cheap", 2, "Ring 1", "dps 20"), Gear("Pricey", 50, "Ring 1", "dps 500"),
            Gear("Free", 0, "Ring 2", "dps 10")
        };
        var budget = await Analyze(new FakeEngine(), new(Budget: 5, DefenceWeight: 0), equipment: shop);
        Check(budget.Recommendations.All(r => r.Cost is null || r.Cost <= 5) &&
              budget.Recommendations.All(r => r.Change.Equipment.All(e => !e.Item.Contains("500"))),
            "M nothing above the budget is advised");
        Check(budget.Recommendations.Any(r => r.Cost == 0 && r.Change.Equipment.Length == 1) &&
              budget.Recommendations.Where(r => r.Change.Equipment.Any(e => e.Item.Contains("dps 20")))
                  .All(r => r.Cost == 2 && r.CostNote.Contains("бож. сф.") && r.Status == Verification.Conditional),
            "O free and paid improvements are labelled differently");
        var slots = await Analyze(new FakeEngine(), new(Budget: 5, DefenceWeight: 0), equipment: shop,
            change: r => r with { LockedSlots = new HashSet<string> { "Ring 1" } });
        Check(slots.Recommendations.All(r => r.Change.Equipment.All(e => e.Slot != "Ring 1")), "L a locked slot is never replaced");
        var craft = Gear("Planned craft", 1, "Amulet", "dps 900") with { Craft = new(1, 0.5, "Amulet", null) };
        var crafted = await Analyze(new FakeEngine(), new(Budget: 5, DefenceWeight: 0), equipment: [shop[0], craft]);
        Check(crafted.Recommendations.All(r => r.Change.Equipment.All(e => !e.Item.Contains("900"))) &&
              crafted.Notes.Any(n => n.Contains("крафт")), "N a craft plan is not treated as a purchasable item");

        var impossible = await Analyze(PassiveLab(), new(DefenceWeight: 0, FreePoints: 2,
            Floors: [new MetricFloor("CombinedDPS", 1e9)]), equipment: shop);
        Check(impossible.Recommendations.All(r => !r.Feasible) && impossible.Roadmaps.IsEmpty,
            "Q no feasible solution: nothing is offered and the hard limit is not relaxed");

        var condition = new FakeEngine();
        condition.Conditions["conditionEnemyShocked"] = true;
        condition.Conditions["conditionFullLife"] = false;
        var audit = await Analyze(condition, new());
        var effect = audit.ConfigEffects.Single(e => e.Name == "conditionEnemyShocked");
        Check(Math.Abs(effect.DpsShare!.Value - 100d / 3) < 1e-6 && audit.ConfigEffects.Count == 1,
            $"J the audit measures what the enabled condition contributes: {effect.DpsShare:0.##}%");
        Check(audit.Recommendations.All(r => r.Change.Config.IsEmpty) && audit.Recommendations.All(r => r.Status != Verification.Verified),
            "Z a configuration switch is never advice, and results depending on it are conditional");
        var boss = audit.Scenarios.Single(s => s.Scenario.Name.Contains("Pinnacle"));
        var plain = audit.Scenarios.Single(s => s.Scenario.Name == "Без условных баффов");
        var now = audit.Scenarios.Single(s => s.Scenario.Name == "Текущая конфигурация");
        Check(boss.Result!.Metric("CombinedDPS") < now.Result!.Metric("CombinedDPS") &&
              Math.Abs(plain.Result!.Metric("CombinedDPS")!.Value - now.Result.Metric("CombinedDPS")!.Value / 1.5) < 1e-9 &&
              audit.Scenarios.Any(s => s.Unsupported is not null) && audit.Facts.Metrics["CombinedDPS"] == now.Result.Metric("CombinedDPS"),
            "K scenarios are independent snapshots and burst is reported unsupported");
        var user = await Analyze(condition, new(), change: r => r with
        {
            UserScenarios = [new("Свой сценарий", "тест", Modification.Configure(new ConfigEdit("enemyIsBoss", "Pinnacle")))]
        });
        Check(user.Scenarios.Any(s => s.Scenario.Name == "Свой сценарий" && s.Result is not null), "K a user scenario is calculated");
        Check(audit.Sensitivity.Any(s => s.Modifier == "10% increased Damage" && s.DpsPercent > 0 && s.Note is null) &&
              audit.Sensitivity.Any(s => s.Note is not null), "Sensitivity is theoretical and says when nothing changed");
    }

    private static async Task Session(string output)
    {
        var settings = AdvisorSettings.For(AdvisorMode.Quick) with { Calculations = 25, GlobalCalculations = 5 };
        var engine = SupportLab();
        var tiny = await new AdvisorEngine(engine, engine).RunAsync(new(engine.Facts(), new(), settings, []));
        Check(engine.Isolated + engine.Screened <= 25 && tiny.Stats!.Calculations <= 25 && tiny.Stats.BudgetExhausted &&
              tiny.Stages.Any(s => s.State is StageState.Partial or StageState.Skipped),
            $"M one calculation budget for the whole session: {engine.Isolated} + {engine.Screened}");

        var cancelling = SupportLab();
        using var cancel = new CancellationTokenSource();
        var calls = 0;
        cancelling.OnCalculate = () => { if (++calls == 12) cancel.Cancel(); };
        var stopped = await Analyze(cancelling, new(), token: cancel.Token);
        var after = cancelling.Isolated + cancelling.Screened;
        await Task.Delay(50);
        Check(stopped.Stats!.Cancelled && stopped.Issues.Count >= 0 && stopped.Stages.Any(s => s.State == StageState.Cancelled) &&
              cancelling.Isolated + cancelling.Screened == after && stopped.Scenarios.Count > 0,
            "T cancellation stops the whole session and keeps finished results");

        var failing = SupportLab();
        var broken = await new AdvisorEngine(failing, new BrokenNodes()).RunAsync(
            new(failing.Facts(), new(FreePoints: 2), AdvisorSettings.For(AdvisorMode.Quick), []));
        Check(broken.Stages.Single(s => s.Stage == "Пассивное дерево").State == StageState.Failed &&
              broken.Supports!.Sets.Count > 0 && broken.Recommendations.Count > 0,
            "A failing analyzer gives partial results instead of none");

        var lab = PassiveLab();
        lab.RequiredStr = 60;
        var report = await Analyze(lab, new(FreePoints: 3, MaxRespec: 2, Floors: [new MetricFloor("Life", 1)]));
        var record = AdvisorRecord.From(report, "build", "Тест <b>&", "data-1");
        var file = Path.Combine(output, "history.json");
        File.Delete(file);
        ExileCore.App.Hub.AdvisorHistory.Save(file, record);
        var read = ExileCore.App.Hub.AdvisorHistory.Read(file).Single();
        Check(read.Recommendations.Count == record.Recommendations.Count && read.Trials.Count == record.Trials.Count &&
              read.Recommendations[0].Recommendation.Change.Key == record.Recommendations[0].Recommendation.Change.Key,
            "V an analysis survives saving and reading");
        ExileCore.App.Hub.AdvisorHistory.Save(file, read with { Id = "second" });
        ExileCore.App.Hub.AdvisorHistory.Delete(file, read.Id);
        Check(ExileCore.App.Hub.AdvisorHistory.Read(file).Single().Id == "second", "History duplicates and deletes entries");
        Check(read.Staleness("hash-1", "runtime-1", "data-1", read.Created).Count == 0 &&
              read.Staleness("hash-2", "runtime-1", "data-1", read.Created).Count == 1 &&
              read.Staleness("hash-1", "runtime-2", "data-2", read.Created).Count == 2,
            "S a changed build, engine or data makes the analysis stale");
        var paid = read with
        {
            Recommendations = [read.Recommendations[0] with { Recommendation = read.Recommendations[0].Recommendation with { Cost = 3 } }]
        };
        Check(paid.Staleness("hash-1", "runtime-1", "data-1", read.Created.AddHours(25)).Single().Contains("24"),
            "S old prices make paid advice stale");

        foreach (var format in AdvisorExport.Formats)
            File.WriteAllText(Path.Combine(output, "sample." + format), AdvisorExport.Write(record, format), new UTF8Encoding(true));
        var html = AdvisorExport.Write(record, "html");
        Check(!html.Contains("<b>&") && html.Contains("&lt;b&gt;") && html.Contains("Content-Security-Policy"),
            "HTML export encodes names and runs no code");
        var evil = record with
        {
            Recommendations = [record.Recommendations[0] with { Recommendation = record.Recommendations[0].Recommendation with { Title = "=cmd()" } }]
        };
        Check(AdvisorExport.Write(evil, "csv").Contains("\"'=cmd()\""), "CSV export neutralises formulas");
        Check(JsonSerializer.Serialize(record).Length > 100 && AdvisorExport.Write(record, "json").Contains("BaselineHash") &&
              !AdvisorExport.Write(record, "json").Contains("POESESSID", StringComparison.OrdinalIgnoreCase),
            "JSON export is complete and holds no session secrets");
        Check(record.Recommendations.All(t => t.Recommendation is
            {
                Actions.Count: > 0, Reason.Length: > 0, CostNote.Length: > 0, HowToVerify.Length: > 0, Revision: "hash-1",
                Runtime: "runtime-1", Context.Length: > 0
            }), "Every recommendation explains action, reason, cost, verification, context and versions");

        var repeat = await Analyze(PassiveLab(), new(FreePoints: 3, MaxRespec: 2));
        var again = await Analyze(PassiveLab(), new(FreePoints: 3, MaxRespec: 2));
        Check(repeat.Recommendations.Select(r => r.Change.Key).SequenceEqual(again.Recommendations.Select(r => r.Change.Key)),
            "The same input gives the same ranking");
    }

    private sealed class BrokenNodes : INodeSource
    {
        public Task<IReadOnlyList<NodeOption>> NodesAsync(int pointBudget, CancellationToken token) =>
            throw new InvalidOperationException("tree unavailable");
    }

    /// <summary>
    /// The whole advisor (support search, passives, then the shared combination search) against the exact answer on
    /// random cross-system instances.
    /// </summary>
    private static async Task GlobalQuality(string output)
    {
        var report = new StringBuilder("# Build Advisor: общий поиск против полного перебора\n\n" +
            "Искусственный движок: 6 камней поддержки (2 гнезда, 3 парные синергии), 4 пассивных узла при 3 свободных очках, " +
            "3 слота по 2 своих предмета (часть требует характеристик). Эталон — все допустимые сочетания.\n\n" +
            "| Режим | Задач | Найден оптимум | Средний разрыв оценки | Худший разрыв | Расчётов в среднем | Сочетаний в пространстве |\n" +
            "|---|---|---|---|---|---|---|\n");
        var results = new Dictionary<AdvisorMode, (int Exact, double Mean, int Count)>();
        foreach (var mode in new[] { AdvisorMode.Quick, AdvisorMode.Balanced })
        {
            int exact = 0, count = 25;
            double total = 0, worst = 0, calculations = 0;
            long space = 0;
            for (var seed = 1; seed <= count; seed++)
            {
                var random = new Random(seed);
                var engine = new FakeEngine { RequiredStr = 40 };
                engine.Supports.Clear();
                engine.Current.Clear();
                for (var i = 0; i < 6; i++) engine.Supports.Add(new("S" + i, random.NextDouble() * 0.3 - 0.05, random.Next(0, 3) * 50));
                for (var i = 0; i < 3; i++)
                {
                    var a = random.Next(6);
                    var b = (a + 1 + random.Next(5)) % 6;
                    engine.Synergy[("S" + a, "S" + b)] = random.NextDouble() * 0.5;
                }
                for (var id = 1; id <= 3; id++)
                    engine.Nodes.Add(new(id, "N" + id, 1 + random.Next(3), random.NextDouble() * 0.25, random.Next(0, 4) * 80));
                engine.Nodes.Add(new(4, "Strength", 1, Str: 25, Kind: "Attribute"));
                var items = new List<GearCandidate>();
                foreach (var slot in new[] { "Helmet", "Belt", "Ring 1" })
                    for (var i = 0; i < 2; i++)
                        items.Add(Gear($"{slot} {i}", 0, slot, $"dps {random.Next(-10, 60)}", $"ehp {random.Next(-100, 300)}",
                            $"str {(random.Next(3) == 0 ? -20 : 0)}"));
                var goals = new AdvisorGoals(SupportSockets: 2, FreePoints: 3, Sustain: false);
                var report_ = await new AdvisorEngine(engine, engine).RunAsync(new(engine.Facts(), goals,
                    AdvisorSettings.For(mode), items));
                var found = report_.Recommendations.Where(r => r.Feasible).Select(r => r.Score!.Value).DefaultIfEmpty(0).Max();

                var current = engine.Compute(Modification.None);
                var baseline = AdvisorRules.Evaluation(goals, "CombinedDPS", current);
                var rules = AdvisorRules.Adapt(AdvisorRules.Build(goals, "CombinedDPS", ["Пассивы"]), baseline);
                var limits = new PointLimits(current.Points, 3, 0, 0);
                var names = engine.Supports.Select(s => s.Name).ToArray();
                var gemSets = new[] { 0, 1, 2 }.SelectMany(size => SupportOptimizer.Subsets(names, size))
                    .Select(set => Modification.Of(set.Select((name, i) => new GemEdit(1, 2 + i, name)).ToArray())).ToArray();
                var nodeSets = Enumerable.Range(0, 16).Select(mask => Modification.None with
                {
                    Nodes = [.. Enumerable.Range(1, 4).Where(id => (mask & 1 << (id - 1)) != 0)
                        .Select(id => new NodePick(id, id == 4 ? 1 : 0))]
                }).ToArray();
                var gearSets = new List<Modification> { Modification.None };
                foreach (var slot in items.GroupBy(i => i.Slots[0]))
                    gearSets = gearSets.SelectMany(set => slot.Select(item => set.Merge(Modification.Equip(slot.Key, item.Raw))!)
                        .Prepend(set)).ToList();
                var optimum = 0d;
                space = (long)gemSets.Length * nodeSets.Length * gearSets.Count;
                foreach (var gems in gemSets)
                foreach (var passive in nodeSets)
                foreach (var gear in gearSets)
                {
                    var change = gems.Merge(passive)!.Merge(gear)!;
                    if (change.Empty) continue;
                    var calculation = engine.Compute(change);
                    var judged = GearJudge.Judge(rules, baseline, AdvisorRules.Single("Пассивы", change, "x"),
                        AdvisorRules.Evaluation(goals, "CombinedDPS", calculation, limits.Violations(change, calculation)));
                    if (judged.Feasible && judged.RankScore > optimum) optimum = judged.RankScore.Value;
                }
                var gap = optimum > 0 ? Math.Max(0, (optimum - found) / optimum * 100) : 0;
                if (gap < 1e-6) exact++;
                total += gap;
                worst = Math.Max(worst, gap);
                calculations += report_.Stats!.Calculations;
            }
            results[mode] = (exact, total / count, count);
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {mode} | {count} | {exact} | {total / count:0.###} % | {worst:0.###} % | {calculations / count:0} | {space} |"));
        }
        report.AppendLine("\nЭвристика не гарантирует оптимум: советник называет перебор полным только когда рассчитаны все сочетания. " +
            "Это искусственные задачи; на настоящих билдах разрыв не измерялся.");
        File.WriteAllText(Path.Combine(output, "Advisor-Global-Quality.md"), report.ToString(), new UTF8Encoding(true));
        Console.WriteLine(report);
        Check(results[AdvisorMode.Balanced].Mean <= 5 && results[AdvisorMode.Balanced].Exact * 10 >= results[AdvisorMode.Balanced].Count * 7,
            $"quality: the Balanced advisor is close to the exact answer ({results[AdvisorMode.Balanced].Exact}/25, mean gap {results[AdvisorMode.Balanced].Mean:0.##}%)");
        Check(results[AdvisorMode.Quick].Mean <= 12,
            $"quality: the Quick advisor stays close on average ({results[AdvisorMode.Quick].Mean:0.##}%)");
    }

    /// <summary>Compares the heuristic support search with the exact answer on random instances.</summary>
    private static async Task Quality(string output)
    {
        var report = new StringBuilder("# Build Advisor: качество поиска наборов поддержек\n\n" +
            "Искусственный движок, 10 камней, 3 гнезда, случайные силы и 4 парные синергии. Эталон — полный перебор 176 наборов.\n\n" +
            "| Лимит наборов | Задач | Найден оптимум | Средний разрыв | Худший разрыв | Расчётов в среднем |\n|---|---|---|---|---|---|\n");
        var results = new Dictionary<int, (int Exact, double Worst, double Mean)>();
        foreach (var limit in new[] { 20, 40, 60, 80, 250, 400 })
        {
            int exact = 0, count = 40;
            double worst = 0, total = 0, calculations = 0;
            for (var seed = 1; seed <= count; seed++)
            {
                var random = new Random(seed);
                var engine = new FakeEngine();
                engine.Supports.Clear();
                engine.Current.Clear();
                for (var i = 0; i < 10; i++) engine.Supports.Add(new("S" + i, random.NextDouble() * 0.4 - 0.05));
                for (var i = 0; i < 4; i++)
                {
                    var a = random.Next(10);
                    var b = (a + 1 + random.Next(9)) % 10;
                    engine.Synergy[("S" + a, "S" + b)] = random.NextDouble() * 0.8;
                }
                var goals = new AdvisorGoals(SupportSockets: 3, DefenceWeight: 0, Sustain: false);
                var facts = engine.Facts();
                var baseline = AdvisorRules.Evaluation(goals, "CombinedDPS", engine.Compute(Modification.None));
                var rules = AdvisorRules.Adapt(AdvisorRules.Build(goals, "CombinedDPS", ["Умения"]), baseline);
                var settings = AdvisorSettings.For(AdvisorMode.Balanced) with { SupportSets = limit };
                var sockets = SupportSockets.From(facts.Profile, 3)!;
                var optimizer = new SupportOptimizer(engine, goals, "CombinedDPS", rules, baseline, settings);
                var found = await optimizer.RunAsync(facts, sockets, new(100_000, TimeSpan.FromMinutes(1)), 0, null, default);
                var optimum = new[] { 1, 2, 3 }.SelectMany(size => SupportOptimizer.Subsets(engine.Supports.Select(s => s.Name).ToArray(), size))
                    .Max(set => engine.Compute(Modification.Of(set.Select((name, i) => new GemEdit(1, 2 + i, name)).ToArray()))
                        .Metrics["CombinedDPS"]);
                var got = found.Sets.Max(s => s.Result.Metric("CombinedDPS")!.Value);
                var gap = (optimum - got) / optimum * 100;
                if (gap < 1e-9) exact++;
                worst = Math.Max(worst, gap);
                total += gap;
                calculations += engine.Screened + engine.Isolated;
            }
            results[limit] = (exact, worst, total / count);
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {limit} | {count} | {exact} | {total / count:0.###} % | {worst:0.###} % | {calculations / count:0} |"));
        }
        report.AppendLine("\nЛимит 400 превышает число наборов: выполняется полный перебор отобранных камней. " +
            "При меньших лимитах работают жадный, beam и локальный поиск; их результат не называется оптимальным.");
        File.WriteAllText(Path.Combine(output, "Advisor-Search-Quality.md"), report.ToString(), new UTF8Encoding(true));
        Console.WriteLine(report);
        Check(results[400].Exact >= 36, $"quality: the large limit is almost always exact ({results[400].Exact}/40)");
        Check(results[80].Mean <= results[20].Mean + 1e-9 && results[80].Exact >= 32,
            $"quality: the Balanced limit finds the optimum in most instances ({results[80].Exact}/40)");
        Check(results[60].Exact >= 24, $"quality: the Quick limit finds the optimum in most instances ({results[60].Exact}/40)");
    }
}
