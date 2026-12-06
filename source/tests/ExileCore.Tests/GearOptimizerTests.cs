using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using ExileCore.Core;
using ExileCore.Core.Gear;

/// <summary>Deterministic checks of the budget gear optimizer against a synthetic, deliberately nonlinear model.</summary>
internal static class GearOptimizerTests
{
    private static int _failures;
    private static int _passes;

    private static void Check(bool condition, string label)
    {
        if (condition) _passes++; else _failures++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }

    /// <summary>
    /// Item text: "name|dps=10;more=20;ehp=5;fire=-30;str=-20;syn=A;skill=x;twohand=1".
    /// DPS = (100 + flat) * (1 + more/100), doubled when both synergy halves are worn.
    /// </summary>
    private sealed class Model : IGearEvaluator
    {
        public int Calls;
        public int Delay;
        public Func<GearCombination, bool> Throws = _ => false;
        public Dictionary<string, string> Current = new() { ["Weapon 2"] = "focus|ehp=50" };

        public async Task<GearEvaluation> EvaluateAsync(GearCombination combination, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Delay > 0) await Task.Delay(Delay, token);
            if (Throws(combination)) throw new InvalidOperationException("engine failure");
            var worn = new Dictionary<string, string>(Current);
            foreach (var (slot, item) in combination.Items) worn[slot] = item.Raw;
            var cleared = new List<string>();
            if (worn.TryGetValue("Weapon 1", out var main) && Stats(main).ContainsKey("twohand") && worn.ContainsKey("Weapon 2"))
            {
                if (combination.Items.ContainsKey("Weapon 2")) return GearEvaluation.Incompatible("Weapon 2");
                worn.Remove("Weapon 2");
                cleared.Add("Weapon 2");
            }
            double flat = 0, more = 0, ehp = 1000, fire = 75, str = 100;
            var synergy = new HashSet<string>();
            var skill = "Fireball";
            foreach (var raw in worn.Values)
            {
                var stats = Stats(raw);
                double Value(string key) => stats.TryGetValue(key, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : 0;
                flat += Value("dps"); more += Value("more"); ehp += Value("ehp"); fire += Value("fire"); str += Value("str");
                if (stats.TryGetValue("syn", out var half)) synergy.Add(half);
                if (stats.TryGetValue("skill", out var other)) skill = other;
            }
            var dps = (100 + flat) * (1 + more / 100) * (synergy.Count == 2 ? 2 : 1);
            var blocking = str < 0 ? new[] { "Str ≥ " + (-str) } : [];
            return new(new Dictionary<string, double>
            {
                ["CombinedDPS"] = dps, ["TotalEHP"] = ehp, ["FireResist"] = Math.Min(fire, 75), ["Str"] = str
            }, blocking, skill, ClearedSlots: cleared);
        }

        private static Dictionary<string, string> Stats(string raw) => raw.Split('|', 2) is [_, var body]
            ? body.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1])
            : [];
    }

    private static readonly string[] Slots = ["Weapon 1", "Weapon 2", "Amulet", "Ring 1", "Ring 2", "Belt"];

    private static GearCandidate Item(string name, string stats, decimal? cost, string slots,
        Ownership ownership = Ownership.ForSale, string? id = null, bool unique = false) =>
        new(id ?? name, name, name + "|" + stats, [.. slots.Split(',')], cost, ownership, "fixture", Unique: unique);

    private static GearRules Rules(decimal budget = 10, GearConstraints? constraints = null, GearObjective? objective = null,
        Func<string, SlotMode>? modes = null, decimal reserve = 0, Dictionary<string, decimal>? caps = null,
        SoftConstraints? soft = null) =>
        new(new(budget, reserve, caps), Slots.Select(s => new SlotState(s, modes?.Invoke(s) ?? SlotMode.Optimize,
                s == "Weapon 2" ? "focus" : "empty", s == "Weapon 2" ? "focus|ehp=50" : "")).ToArray(),
            objective ?? new(), constraints ?? new(), soft ?? new());

    private static Task<SearchResult> Search(GearRules rules, IEnumerable<GearCandidate> items, SearchMode mode = SearchMode.Balanced,
        Model? model = null, GearEvaluationCache? cache = null, CancellationToken token = default,
        Func<SearchSettings, SearchSettings>? tune = null)
    {
        var settings = SearchSettings.For(mode);
        return new GearSearchEngine(model ?? new Model(), cache).RunAsync(rules, items, "ctx",
            tune?.Invoke(settings) ?? settings, null, token);
    }

    internal static async Task<int> Run(string output)
    {
        Directory.CreateDirectory(output);
        await Leagues();
        await BudgetAndPools();
        await PoliciesAndConstraints();
        await Algorithms();
        await FrontierAndRanking();
        await Shopping();
        await CacheCancellationHistory();
        var quality = await Quality();
        File.WriteAllText(Path.Combine(output, "Optimization-Quality-Synthetic.md"), quality);
        Console.WriteLine($"Gear optimizer logic: {_passes} passed, {_failures} failed.");
        return _failures == 0 ? 0 : 1;
    }

    private static async Task Leagues()
    {
        const string answer = """
            {"economyLeagues":[{"name":"Forbidden Rites","hardcore":false},{"name":"Runes of Aldur","hardcore":false},
             {"name":"HC Forbidden Rites","hardcore":true},{"name":"Standard","hardcore":false},{"name":""},{"url":"x"},
             {"name":"Runes of Aldur"}],"buildLeagues":[{"name":"Private (PL1)"}]}
            """;
        var fresh = LeagueCatalog.ParseNinja(answer);
        Check(fresh.Select(l => l.Text).SequenceEqual(["Forbidden Rites", "Runes of Aldur", "HC Forbidden Rites", "Standard"]),
            "leagues: economy leagues in source order without duplicates or private build leagues");
        Check(LeagueCatalog.ParseNinja("[]").Count == 0 && LeagueCatalog.ParseNinja("{\"economyLeagues\":1}").Count == 0,
            "leagues: unexpected shapes give an empty list");
        var cached = new List<TradeLeague> { new() { Id = "Old League", Text = "Old League" } };
        var merged = LeagueCatalog.Merge(fresh, cached);
        Check(merged.Select(l => l.Text).SequenceEqual(["Forbidden Rites", "Runes of Aldur", "HC Forbidden Rites", "Standard", "Hardcore"]),
            "leagues: a fresh list replaces the old cache and keeps permanent leagues");
        Check(LeagueCatalog.Merge([], cached).Select(l => l.Text).SequenceEqual(["Old League", "Standard", "Hardcore"]) &&
              LeagueCatalog.Merge([], []).Count == 0, "leagues: the old cache is the offline fallback");
        Check(LeagueCatalog.CurrentSoftcore(merged) == "Forbidden Rites" &&
              LeagueCatalog.CurrentSoftcore([new() { Text = "HC New" }, new() { Text = "Standard" }]) is null,
            "leagues: the current softcore league is the first temporary one");
        // Offline: the client answers from its last saved copy.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "leagues-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "ninja-leagues.json"), answer);
            using var ninja = new NinjaClient(folder);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Check(await ThrowsAsync<OperationCanceledException>(() => ninja.GetLeaguesAsync(cancelled.Token)),
                "leagues: cancellation is not swallowed");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static async Task BudgetAndPools()
    {
        var ring = Item("ring", "dps=10", 3, "Ring 1,Ring 2");
        Check(new GearBudget(50, 5).Available == 45, "budget: reserve reduces the available amount");
        Check(Throws<ArgumentException>(() => new GearBudget(5, 6).Validate()), "budget: reserve above total is rejected");
        Check(Throws<ArgumentException>(() => new GearBudget(-1).Validate()), "budget: negative total is rejected");
        var exact = GearCombination.Baseline.With("Ring 1", Item("a", "dps=1", 0.1m, "Ring 1"))
            .With("Ring 2", Item("b", "dps=1", 0.2m, "Ring 2"));
        Check(new GearBudget(0.3m).Allows(exact) && !new GearBudget(0.29999999m).Allows(exact), "budget: decimal limits are exact");

        // Test E: no feasible plan above budget, on random pools.
        var random = new Random(13);
        var ok = true;
        for (var trial = 0; trial < 40; trial++)
        {
            var items = Enumerable.Range(0, 14).Select(i => Item("i" + i,
                $"dps={random.Next(0, 60)};ehp={random.Next(0, 300)}", random.Next(1, 90) / 10m, Slots[2 + i % 4])).ToArray();
            var budget = random.Next(1, 150) / 10m;
            var result = await Search(Rules(budget, reserve: Math.Min(budget, 0.5m)), items, SearchMode.Quick);
            ok &= result.Feasible.All(r => r.Cost <= budget - Math.Min(budget, 0.5m));
        }
        Check(ok, "E strict budget: 40 random searches never return a plan above the available budget");

        var capped = Rules(10, caps: new() { ["Ring 1"] = 2 });
        var pools = CandidatePools.Build(capped, [ring, Item("unknown", "dps=99", null, "Amulet"),
            Item("rich", "dps=99", 11, "Amulet"), Item("sold", "dps=1", 1, "Belt", Ownership.Unavailable),
            Item("worse", "dps=-50;ehp=-100;fire=-60", 1, "Belt"), Item("copy", "dps=10", 3, "Ring 1,Ring 2", id: "ring")]);
        Check(pools.Slots.ContainsKey("Ring 2") && !pools.Slots.ContainsKey("Ring 1"), "candidate pool: slot cap applies per slot");
        Check(pools.Rejected.Any(r => r.Item.Name == "unknown" && r.Reason.Contains("цены")), "R missing rate: unknown Divine price is excluded");
        Check(!pools.Slots.ContainsKey("Amulet"), "candidate pool: items above the whole budget are excluded");
        Check(pools.Slots["Belt"].Single().Name == "worse", "candidate pool: individually harmful items stay as possible compensation");
        Check(pools.Rejected.Any(r => r.Reason == "дубликат"), "candidate pool: the same physical id is deduplicated");
        var twins = CandidatePools.Build(Rules(), [Item("twin", "dps=5", 1, "Ring 1,Ring 2", id: "t1"),
            Item("twin", "dps=5", 1, "Ring 1,Ring 2", id: "t2")]);
        Check(twins.Slots["Ring 1"].Count == 2, "candidate pool: two physical copies stay separate");

        var crafted = Item("planned craft", "dps=999", 1, "Amulet") with { Craft = new(1, 0.5, "Jade Amulet", null) };
        Check(CandidatePools.Build(Rules(), [crafted]).Rejected.Single().Reason.Contains("крафт"),
            "crafted candidate is never treated as a guaranteed listing");

        // Currency.
        var now = DateTimeOffset.UtcNow;
        var rate = new SmartTradeRate("Standard", "exalted", 0.01m, now.AddHours(-1), "manual");
        Check(SmartTradeCurrency.Normalize(new(150, "ex"), "Standard", [rate], now).Divine == 1.5m, "currency: league rate converts to Divine");
        Check(SmartTradeCurrency.Normalize(new(150, "ex"), "Hardcore", [rate], now).Divine is null, "currency: rates never cross leagues");

        // Test I: owned items cost nothing.
        var owned = await Search(Rules(0), [Item("mine", "dps=50", 40, "Amulet", Ownership.Owned),
            Item("shop", "dps=500", 1, "Belt")]);
        Check(owned.Best is { Cost: 0 } best && best.Combination.Items.ContainsKey("Amulet") && best.Combination.Replacements == 1,
            "I owned item: used at zero purchase cost");

        // Test J: one physical copy cannot fill two slots.
        var single = await Search(Rules(), [Item("only", "dps=40", 1, "Ring 1,Ring 2")], SearchMode.Exhaustive);
        Check(single.Evaluated.All(r => r.Combination.Replacements <= 1) && single.Exhaustive, "J duplicate physical item is never worn twice");
        var pair = await Search(Rules(), [Item("p", "dps=40", 1, "Ring 1,Ring 2", id: "p1"), Item("p", "dps=40", 1, "Ring 1,Ring 2", id: "p2")]);
        Check(pair.Best!.Combination.Replacements == 2, "J two owned copies can fill both rings");
    }

    private static async Task PoliciesAndConstraints()
    {
        var items = new[] { Item("amulet", "dps=80", 2, "Amulet"), Item("belt", "dps=10", 1, "Belt"),
            Item("owned belt", "dps=5", null, "Belt", Ownership.Owned) };
        // Test C: locked slot.
        var locked = await Search(Rules(modes: s => s == "Amulet" ? SlotMode.Locked : SlotMode.Optimize), items);
        Check(locked.Evaluated.All(r => !r.Combination.Items.ContainsKey("Amulet")), "C locked slot is never changed");
        Check(locked.Priorities.Single(p => p.Slot == "Amulet").Priority == "Заблокирован", "slot priority marks locked slots");
        Check(!GearJudge.Judge(Rules(modes: _ => SlotMode.Locked), locked.Baseline.Evaluation,
            GearCombination.Baseline.With("Amulet", items[0]), locked.Baseline.Evaluation).Feasible, "C locked slot is also refused by the judge");

        var onlyOwned = await Search(Rules(modes: _ => SlotMode.OwnedOnly), items);
        Check(onlyOwned.Evaluated.SelectMany(r => r.Combination.Items.Values).All(i => i.Ownership == Ownership.Owned), "slot policy: owned only");
        var onlyTrade = await Search(Rules(modes: _ => SlotMode.TradeOnly), items);
        Check(onlyTrade.Evaluated.SelectMany(r => r.Combination.Items.Values).All(i => i.Ownership == Ownership.ForSale), "slot policy: trade only");
        var forced = await Search(Rules(modes: s => s == "Belt" ? SlotMode.RequiredReplacement : SlotMode.Optimize), items);
        Check(forced.Feasible.All(r => r.Combination.Items.ContainsKey("Belt")), "slot policy: required replacement");

        // Test D: required unique stays, even when something stronger exists.
        var required = new GearConstraints(Required: [new("focus", "Weapon 2")]);
        var unique = await Search(Rules(constraints: required), [Item("big shield", "dps=500", 1, "Weapon 2"),
            Item("belt", "dps=10", 1, "Belt")]);
        Check(unique.Best is { } kept && !kept.Combination.Items.ContainsKey("Weapon 2"), "D required unique item is preserved");
        var twoHand = await Search(Rules(constraints: required), [Item("greatstaff", "dps=900;twohand=1", 1, "Weapon 1")]);
        Check(twoHand.Evaluated.Where(r => r.Combination.Replacements > 0).All(r => !r.Feasible), "D losing the required off-hand through a weapon change is detected");
        var lockedOff = await Search(Rules(modes: s => s == "Weapon 2" ? SlotMode.Locked : SlotMode.Optimize),
            [Item("greatstaff", "dps=900;twohand=1", 1, "Weapon 1")]);
        Check(lockedOff.Best!.Combination.Replacements == 0, "K a weapon that would strip a locked off-hand is rejected");

        // Test L: main skill.
        var skill = await Search(Rules(), [Item("trap", "dps=900;skill=Spark", 1, "Amulet")]);
        Check(skill.Best!.Combination.Replacements == 0, "L a combination changing the main skill is not recommended");

        // Forbidden text and maximum replacements.
        var forbidden = await Search(Rules(constraints: new(Forbidden: ["dps=80"])), items);
        Check(forbidden.Evaluated.All(r => !r.Combination.Items.Values.Any(i => i.Name == "amulet")), "constraint: forbidden property");
        var one = await Search(Rules(constraints: new(MaxReplacements: 1)), items);
        Check(one.Feasible.All(r => r.Combination.Replacements <= 1), "constraint: maximum replacements");

        // Floors, ceilings, retention, missing metrics.
        var floor = await Search(Rules(constraints: new(Floors: [new("CombinedDPS", 180)])), items);
        Check(floor.Feasible.Any() && floor.Feasible.All(r => r.Metric("CombinedDPS") >= 180), "constraint: floor");
        var retain = await Search(Rules(constraints: new(Retain: [new("TotalEHP", 5)])), [Item("glass", "dps=500;ehp=-200", 1, "Amulet")]);
        Check(retain.Best!.Combination.Replacements == 0, "constraint: relative loss limit");
        var missing = await Search(Rules(constraints: new(Floors: [new("Life", 1)])), items);
        Check(!missing.Feasible.Any(), "constraint: a missing metric is not treated as satisfied or as zero");

        // Test Q.
        var none = await Search(Rules(constraints: new(Floors: [new("CombinedDPS", 1e9)])), items);
        Check(none.Best is null && none.Evaluated.All(r => r.Violations.Count > 0), "Q no feasible solution is reported with reasons");

        // Soft constraints rank but never excuse hard constraints.
        var soft = await Search(Rules(soft: new([new("TotalEHP", 1300, 0.9)])),
            [Item("fragile", "dps=60", 1, "Amulet"), Item("sturdy", "dps=40;ehp=300", 1, "Amulet")]);
        Check(soft.Best!.Combination.Items["Amulet"].Name == "sturdy" && soft.Best.Score < soft.Best.Metric("CombinedDPS") + 1,
            "soft constraint changes the ranking and keeps the raw score");
        var hard = await Search(Rules(constraints: new(Floors: [new("TotalEHP", 5000)]), soft: new([new("CombinedDPS", 1, 0)])), items);
        Check(hard.Best is null, "soft constraints do not replace hard constraints");

        // Rule text.
        var parsed = GearRuleText.Parse("FullDPS >= 2 000 000\nfireresist ≥ 75\nManaCost <= 12,5\nTotalEHP -5%\nLife ~ 4000",
            ["FullDPS", "FireResist", "ManaCost", "TotalEHP", "Life"]);
        Check(parsed.Floors.Count == 2 && parsed.Floors[0].Minimum == 2_000_000 && parsed.Ceilings[0].Maximum == 12.5 &&
              parsed.Retain[0].MaxLossPercent == 5 && parsed.Wishes[0].Desired == 4000, "constraint text parses all four forms");
        Check(Throws<FormatException>(() => GearRuleText.Parse("Foo >= 1", ["Life"])) &&
              Throws<FormatException>(() => GearRuleText.Parse("Life = 1", ["Life"])), "constraint text rejects unknown input");
    }

    private static async Task Algorithms()
    {
        // Test F: resistance compensation. Each item alone violates or is useless.
        var resist = new GearConstraints(Retain: [new("FireResist")]);
        var items = new[] { Item("hot ring", "dps=100;fire=-40", 2, "Ring 1"), Item("cold belt", "fire=40;dps=-5", 2, "Belt") }
            .Concat(Enumerable.Range(1, 4).Select(i => Item("filler" + i, "dps=" + i, 1, "Amulet")))
            .Concat(Enumerable.Range(1, 3).Select(i => Item("other" + i, "ehp=" + i, 1, "Ring 2"))).ToArray();
        foreach (var mode in new[] { SearchMode.Quick, SearchMode.Balanced })
        {
            var result = await Search(Rules(constraints: resist), items, mode, tune: s => s with { MaxEvaluations = 70 });
            Check(!result.Exhaustive && result.Best is { } b && b.Combination.Items.ContainsKey("Ring 1") &&
                  b.Combination.Items.ContainsKey("Belt"), $"F resistance compensation is found by {mode} heuristic search");
        }
        // Test G: attribute compensation.
        var attribute = await Search(Rules(), [Item("heavy", "dps=100;str=-130", 2, "Amulet"),
            Item("strength", "str=60;dps=-1", 2, "Belt")], tune: s => s with { MaxEvaluations = 3 + 1 });
        Check(attribute.Best!.Combination.Replacements == 2, "G attribute compensation is found");

        // Test H + synergy: both halves are individually harmful, together they double the damage.
        var synergy = new[] { Item("left", "dps=-20;syn=A", 1, "Ring 1"), Item("right", "dps=-20;syn=B", 1, "Ring 2"),
            Item("a", "dps=10", 1, "Amulet"), Item("b", "dps=8", 1, "Belt"), Item("c", "dps=6", 1, "Ring 1"),
            Item("d", "dps=5", 1, "Ring 2"), Item("e", "dps=4", 1, "Amulet"), Item("f", "dps=3", 1, "Belt") };
        var found = await Search(Rules(), synergy, SearchMode.Balanced, tune: s => s with { MaxEvaluations = 60 });
        Check(!found.Exhaustive && found.Best!.Combination.Items.Values.Count(i => i.Name is "left" or "right") == 2,
            "synergy: two individually worse items are combined");
        var model = new Model();
        var whole = await Search(Rules(), synergy, SearchMode.Exhaustive, model);
        var best = whole.Best!;
        var sum = best.Combination.Items.Sum(pair => whole.Evaluated.Single(r => r.Combination.Replacements == 1 &&
            r.Combination.Items.TryGetValue(pair.Key, out var i) && i.Id == pair.Value.Id).Metric("CombinedDPS")!.Value - 100);
        var direct = (await model.EvaluateAsync(best.Combination, default)).Metrics["CombinedDPS"];
        Check(best.Metric("CombinedDPS") == direct && Math.Abs(best.Metric("CombinedDPS")!.Value - 100 - sum) > 50,
            "H combination value comes from a full calculation, not from summed single deltas");
        Check(whole.Exhaustive && whole.Calculations == 81 && whole.SpaceSize == 81, "exhaustive search covers all 81 combinations");

        // Local search: downgrade one expensive item to afford two better ones.
        var reallocate = new[] { Item("big weapon", "dps=100", 9, "Weapon 1"), Item("small weapon", "dps=80", 5, "Weapon 1"),
            Item("amulet", "dps=40", 3, "Amulet"), Item("ring", "dps=30", 2, "Ring 1") };
        var local = await Search(Rules(10), reallocate, SearchMode.Balanced, tune: s => s with { MaxEvaluations = 17 });
        Check(local.Best!.Metric("CombinedDPS") == 250, "budget reallocation: a cheaper weapon frees currency for two upgrades");

        var limited = await Search(Rules(), synergy, SearchMode.Balanced, tune: s => s with { MaxEvaluations = 10 });
        Check(limited.Stop == StopReason.EvaluationLimit && limited.Calculations == 10 && !limited.Exhaustive, "evaluation limit is exact and reported");
        var fallback = await Search(Rules(), synergy, SearchMode.Exhaustive, tune: s => s with { MaxEvaluations = 30 });
        Check(!fallback.Exhaustive && fallback.Notes.Any(n => n.Contains("эвристический")), "oversized exhaustive search switches to heuristic with a notice");
        var slow = new Model { Delay = 15 };
        var timed = await Search(Rules(), synergy, model: slow, tune: s => s with { MaxDuration = TimeSpan.FromMilliseconds(120) });
        Check(timed.Stop == StopReason.TimeLimit && !timed.Exhaustive, "time limit stops the search with partial results");
        var first = await Search(Rules(), synergy, tune: s => s with { MaxEvaluations = 50 });
        var second = await Search(Rules(), synergy.Reverse().ToArray(), tune: s => s with { MaxEvaluations = 50 });
        Check(first.Evaluated.Select(r => r.Combination.Identity).SequenceEqual(second.Evaluated.Select(r => r.Combination.Identity)),
            "determinism: input order does not change explored combinations or ranking");
        var failing = new Model { Throws = c => c.Items.Values.Any(i => i.Name == "a") };
        var partial = await Search(Rules(), synergy, SearchMode.Exhaustive, failing);
        Check(partial.Failures > 0 && partial.Best is not null && !partial.Exhaustive, "one failing candidate does not stop the search or claim completeness");
        var diverse = await Search(Rules(100), Enumerable.Range(0, 30).Select(i => Item("a" + i, $"dps={i};ehp={(29 - i) * 10}", 1, "Amulet"))
            .Append(Item("odd unique", "dps=-1", 1, "Amulet", unique: true))
            .Concat(Enumerable.Range(0, 30).Select(i => Item("b" + i, $"dps={i}", 1, "Belt"))).ToArray(),
            SearchMode.Quick, tune: s => s with { MaxEvaluations = 200 });
        Check(diverse.Notes.Any(n => n.StartsWith("Amulet")) && diverse.Evaluated.Any(r => r.Combination.Replacements == 2 &&
            r.Combination.Items.Values.Any(i => i.Name == "odd unique")), "candidate diversity keeps unique items beyond the individual ranking");
    }

    private static async Task FrontierAndRanking()
    {
        var items = new[] { Item("glass", "dps=100;ehp=-100", 5, "Amulet"), Item("stone", "ehp=500", 5, "Belt"),
            Item("cheap", "dps=20;ehp=20", 1, "Ring 1"), Item("waste", "dps=1", 9, "Ring 2") };
        var result = await Search(Rules(11), items, SearchMode.Exhaustive);
        var front = ParetoFrontier.Build(result.Evaluated);
        Check(front.All(a => !result.Feasible.Any(b => ParetoFrontier.Dominates(b, a, ParetoFrontier.Default))), "Pareto: no member is dominated");
        Check(result.Feasible.Where(r => !front.Contains(r)).All(r => result.Feasible.Any(o => ParetoFrontier.Dominates(o, r, ParetoFrontier.Default))),
            "Pareto: everything left out is dominated");
        var small = ParetoFrontier.Build(result.Evaluated, limit: 3);
        Check(small.Any(r => r.Metric("CombinedDPS") == front.Max(f => f.Metric("CombinedDPS"))) &&
              small.Any(r => r.Metric("TotalEHP") == front.Max(f => f.Metric("TotalEHP"))) &&
              small.Any(r => r.Cost == front.Min(f => f.Cost)), "Pareto: a size limit keeps the extremes");
        var a = result.Baseline with { Evaluation = result.Baseline.Evaluation with { Metrics = new Dictionary<string, double> { ["CombinedDPS"] = 1000 } } };
        Check(!ParetoFrontier.Dominates(a, result.Baseline, ParetoFrontier.Default), "Pareto: a missing metric is not compared as zero");

        var alternatives = OptimizationPlans.Alternatives(Rules(11), result);
        Check(alternatives.Select(p => p.Result.Combination.Identity).Distinct().Count() == alternatives.Count, "alternatives are distinct combinations");
        Check(alternatives.Any(p => p.Names.Contains("Максимум урона")) && alternatives.Any(p => p.Names.Contains("Максимум защиты")) &&
              alternatives.Any(p => p.Names.Contains("Эффективность бюджета")) && alternatives.Any(p => p.Names.Contains("Минимум замен")),
            "alternatives: damage, defence, efficiency and minimal replacement");
        var curve = OptimizationPlans.BudgetCurve(Rules(11), result);
        Check(curve.Zip(curve.Skip(1)).All(p => p.First.BestDps <= p.Second.BestDps) &&
              curve.All(p => p.DpsPlan is null || p.DpsPlan.Cost <= p.Budget && result.Evaluated.Contains(p.DpsPlan)),
            "budget curve uses only calculated, affordable combinations");

        var cheapest = await Search(Rules(11, objective: new(ObjectiveKind.CheapestTarget, "CombinedDPS", Target: 119)), items, SearchMode.Exhaustive);
        Check(cheapest.Best!.Cost == 1, "cheapest target: lowest confirmed price reaching the target");
        var efficiency = await Search(Rules(11, objective: new(ObjectiveKind.GainPerDivine, "CombinedDPS")), items, SearchMode.Exhaustive);
        Check(efficiency.Best!.Combination.Items.Values.Select(i => i.Name).SequenceEqual(["cheap"]), "gain per Divine objective");
        var balanced = await Search(Rules(11, objective: new(ObjectiveKind.Balanced,
            Weights: new Dictionary<string, double> { ["CombinedDPS"] = 1, ["TotalEHP"] = 1 })), items, SearchMode.Exhaustive);
        Check(balanced.Best!.Notes.Any(n => n.StartsWith("Вклад в баланс")), "balanced objective explains every contribution");
        var priced = await Search(Rules(11, objective: new(ObjectiveKind.Balanced,
            Weights: new Dictionary<string, double> { ["CombinedDPS"] = 1 }, PriceWeight: 100)), items, SearchMode.Exhaustive);
        Check(priced.Best!.Cost == 0, "price weight can prefer keeping the equipment");
    }

    private static async Task Shopping()
    {
        // Test T: the compensating item must come first.
        var rules = Rules(constraints: new(Retain: [new("FireResist")]));
        var plan = GearCombination.Baseline.With("Ring 1", Item("hot ring", "dps=100;fire=-40", 2, "Ring 1"))
            .With("Belt", Item("cold belt", "fire=40", 3, "Belt"));
        var planner = new PurchasePlanner(new Model(), new GearEvaluationCache());
        var safe = await planner.BuildAsync(rules, plan, "ctx");
        // The belt only adds overcapped resistance first, so the order is safe.
        Check(safe.SafeEveryStep && safe.Steps[0].Slot == "Belt" && safe.Steps[1].Cumulative == 5 && safe.Steps[1].Remaining == 5,
            "T safe purchase sequence buys the compensation first");
        var mutual = GearCombination.Baseline.With("Ring 1", Item("a", "dps=100;fire=-40;str=40", 2, "Ring 1"))
            .With("Belt", Item("b", "dps=5;fire=40;str=-130", 3, "Belt"));
        var grouped = await new PurchasePlanner(new Model(), new GearEvaluationCache()).BuildAsync(rules, mutual, "ctx");
        Check(!grouped.SafeEveryStep && grouped.Warnings.Any(w => w.Contains("Купите всю группу")) && grouped.Steps[^1].State.Feasible,
            "T interdependent items are reported as a group, violations are not hidden");
        var many = Enumerable.Range(0, 6).Aggregate(GearCombination.Baseline, (c, i) => c.With(Slots[i],
            Item("m" + i, "dps=" + i, 1, Slots[i])));
        var counted = new Model();
        var six = await new PurchasePlanner(counted, new GearEvaluationCache()).BuildAsync(Rules(), many, "ctx");
        Check(six.AllOrdersChecked && counted.Calls == 64, "six replacements check every order with 64 calculations");
        var seven = await new PurchasePlanner(new Model(), new GearEvaluationCache()).BuildAsync(
            Rules() with { Slots = [.. Rules().Slots, new("Gloves", SlotMode.Optimize, "empty", "")] },
            many.With("Gloves", Item("g", "dps=1", 1, "Gloves")), "ctx");
        Check(!seven.AllOrdersChecked && seven.Steps.Count == 7 && seven.Warnings.Any(w => w.Contains("не все последовательности")),
            "long plans disclose the heuristic order");
        Check(await ThrowsAsync<InvalidOperationException>(() => planner.BuildAsync(Rules(4), plan, "ctx")), "shopping plan refuses a plan over budget");

        // Tracking and reoptimization.
        var candidates = new[] { Item("hot ring", "dps=100", 2, "Ring 1"), Item("cold belt", "fire=40", 3, "Belt"), Item("alt", "dps=50", 2, "Amulet") };
        var next = Reoptimization.Apply(new(10, 1), candidates,
        [
            new("Ring 1", "hot ring", "hot ring", 2, PurchaseStatus.Purchased, 2.5m),
            new("Belt", "cold belt", "cold belt", 3, PurchaseStatus.Unavailable)
        ]);
        Check(next.Budget.Total == 7.5m && next.Candidates[0].Ownership == Ownership.Owned && next.Candidates[0].PurchaseCost == 0,
            "reoptimization: actual price is paid once and the item becomes owned");
        var again = await Search(Rules(next.Budget.Total, reserve: next.Budget.Reserve), next.Candidates);
        Check(again.Best!.Cost == 2 && again.Evaluated.All(r => !r.Combination.Items.Values.Any(i => i.Id == "cold belt")),
            "reoptimization: sold items disappear and owned items are free");
        var over = Reoptimization.Apply(new(2, 1), candidates, [new("Ring 1", "hot ring", "hot ring", 2, PurchaseStatus.Applied, 3m)]);
        Check(over.Budget.Total == 0 && over.Budget.Reserve == 0 && over.Warnings.Count == 1, "reoptimization: overspending is disclosed");
    }

    private static async Task CacheCancellationHistory()
    {
        var items = new[] { Item("a", "dps=10", 2, "Amulet"), Item("b", "dps=20", 3, "Belt") };
        var model = new Model();
        var cache = new GearEvaluationCache();
        await Search(Rules(), items, model: model, cache: cache);
        var calls = model.Calls;
        var repriced = items.Select(i => i with { Cost = i.Cost + 1 }).ToArray();
        var again = await Search(Rules(constraints: new(Floors: [new("CombinedDPS", 115)])), repriced, model: model, cache: cache);
        Check(model.Calls == calls && again.Calculations == 0 && again.CacheHits == 4 && again.Best!.Cost == 7,
            "cache: new prices and constraints reuse calculations and recompute costs");
        await new GearSearchEngine(model, cache).RunAsync(Rules(), items, "other configuration", SearchSettings.For(SearchMode.Balanced));
        Check(model.Calls == calls + 4, "cache: another build context calculates again");
        var sameGame = GearCombination.Baseline.With("Ring 1", Item("x", "dps=1", 1, "Ring 1", id: "1"));
        var otherSlot = GearCombination.Baseline.With("Ring 2", Item("x", "dps=1", 1, "Ring 2", id: "1"));
        Check(sameGame.GameKey != otherSlot.GameKey, "dedup: ring slots are different states");
        var left = GearCombination.Baseline.With("Belt", items[1]).With("Amulet", items[0]);
        var right = GearCombination.Baseline.With("Amulet", items[0]).With("Belt", items[1]);
        Check(left.GameKey == right.GameKey && left.Identity == right.Identity, "dedup: replacement order does not matter");
        Check(sameGame.With("Ring 1", Item("x", "dps=1", 9, "Ring 1", id: "2")) is { } listing &&
              listing.GameKey == sameGame.GameKey && listing.Identity != sameGame.Identity,
            "dedup: equal items at other prices share a calculation but stay separate offers");
        var immutable = left.Without("Belt");
        Check(left.Replacements == 2 && immutable.Replacements == 1, "combinations are immutable");

        var reports = new List<SearchProgress>();
        var reported = await new GearSearchEngine(new Model()).RunAsync(Rules(), items, "progress",
            SearchSettings.For(SearchMode.Balanced), new Collect(reports.Add));
        Check(reports.Count >= 2 && reports[^1].Evaluated == reported.Calculations && reports[^1].Best is not null &&
              reports[^1].Valid + reports[^1].Rejected == reported.Evaluated.Count, "progress reports measured counts from the first calculation on");

        // Test M: cancellation keeps confirmed results.
        using var cancel = new CancellationTokenSource();
        var slow = new Model { Delay = 20 };
        var many = Enumerable.Range(0, 20).Select(i => Item("c" + i, "dps=" + i, 1, Slots[2 + i % 4])).ToArray();
        cancel.CancelAfter(250);
        var watch = Stopwatch.StartNew();
        var cancelled = await Search(Rules(), many, model: slow, token: cancel.Token);
        Check(cancelled.Stop == StopReason.Cancelled && cancelled.Evaluated.Count > 1 && !cancelled.Exhaustive && watch.ElapsedMilliseconds < 3000,
            "M cancellation returns confirmed results quickly");
        var after = slow.Calls;
        await Task.Delay(120);
        Check(slow.Calls == after, "M no calculation continues after cancellation");

        // Test S: local optimization needs no trade provider.
        using var trade = new TradeClient(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N")), live: false);
        Check(await ThrowsAsync<TradeApiException>(() => trade.SearchAsync("Standard", new())) && (await Search(Rules(), items)).Best is not null,
            "S optimization works while the trade provider is unavailable");

        // Test N: stale sessions.
        var now = DateTimeOffset.UtcNow;
        var record = new GearSessionRecord("id", "b", "build", "hash", "runtime", now, "Standard", 10, 0, "o", [], [], "Quick", 1,
            "Completed", true, [], [], []);
        Check(record.Staleness("hash", "runtime", now).Count == 0 && record.Staleness("changed", "runtime", now).Count == 1 &&
              record.Staleness("hash", "new", now.AddDays(2)).Count == 2, "N stale build, runtime and prices are reported");
        var file = Path.Combine(Path.GetTempPath(), "gear-history-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var saved = record with { Plans = [new("p", [new("Belt", "b", "b", "raw", 2.5m, Ownership.ForSale, "s", new(250, "exalted"))], 2.5m,
                new Dictionary<string, double> { ["Life"] = 5 })] };
            SmartTradeJournal.Write(file, new[] { saved });
            var read = SmartTradeJournal.Read<GearSessionRecord>(file).Single();
            Check(read.Plans[0].Items[0].OriginalPrice == new SmartTradePrice(250, "exalted") && read.Plans[0].CostDivine == 2.5m &&
                  read.Plans[0].Metrics["Life"] == 5, "history round-trips plans with original prices");
        }
        finally { File.Delete(file); }
    }

    /// <summary>Heuristic search against exact answers on random nonlinear spaces. Numbers are measured, not assumed.</summary>
    private static async Task<string> Quality()
    {
        const int instances = 60;
        var report = new StringBuilder("# Качество поиска на синтетических пространствах\n\n" +
            $"{instances} случайных задач, 5 слотов по 5 кандидатов (7776 комбинаций), нелинейный урон, синергия двух половин, " +
            "ограничение на сопротивление и бюджет. Эталон — полный перебор. Модель синтетическая: это не замер PoB2.\n\n" +
            "| Режим | Решение найдено | Точный оптимум | Средний разрыв | Худший разрыв | Среднее число расчётов |\n|---|---|---|---|---|---|\n");
        var modes = new (string Name, SearchSettings Settings)[]
        {
            ("Greedy (только)", SearchSettings.For(SearchMode.Quick) with { SlotOrders = 0, LocalStarts = 0, MaxEvaluations = 7000 }),
            ("Quick", SearchSettings.For(SearchMode.Quick)),
            ("Beam без локального", SearchSettings.For(SearchMode.Balanced) with { LocalStarts = 0 }),
            ("Balanced", SearchSettings.For(SearchMode.Balanced)),
            ("Deep", SearchSettings.For(SearchMode.Deep))
        };
        var stats = modes.Select(_ => (Found: 0, Optimal: 0, Gap: 0d, Worst: 0d, Calls: 0)).ToArray();
        var solvable = 0;
        var random = new Random(1313);
        var rules = Rules(14, new(Retain: [new("FireResist")]));
        var slots = new[] { "Weapon 1", "Amulet", "Ring 1", "Ring 2", "Belt" };
        for (var n = 0; n < instances; n++)
        {
            var items = slots.SelectMany((slot, s) => Enumerable.Range(0, 5).Select(i => Item($"q{n}-{s}-{i}",
                $"dps={random.Next(-10, 60)};more={random.Next(0, 25)};ehp={random.Next(-50, 100)};fire={random.Next(-30, 25)}" +
                (random.Next(9) == 0 ? ";syn=" + (random.Next(2) == 0 ? "A" : "B") : ""), random.Next(1, 80) / 10m, slot))).ToArray();
            var exact = await Search(rules, items, SearchMode.Exhaustive, tune: s => s with { MaxEvaluations = 8000 });
            if (!exact.Exhaustive || exact.Best is null) continue;
            solvable++;
            var optimum = exact.Best.Metric("CombinedDPS")!.Value;
            for (var m = 0; m < modes.Length; m++)
            {
                var found = await new GearSearchEngine(new Model()).RunAsync(rules, items, "q", modes[m].Settings);
                var value = found.Best?.Metric("CombinedDPS");
                if (value is null) { stats[m].Calls += found.Calculations; continue; }
                var gap = (optimum - value.Value) / optimum * 100;
                stats[m] = (stats[m].Found + 1, stats[m].Optimal + (gap < 1e-9 ? 1 : 0), stats[m].Gap + gap,
                    Math.Max(stats[m].Worst, gap), stats[m].Calls + found.Calculations);
            }
        }
        for (var m = 0; m < modes.Length; m++)
            report.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {modes[m].Name} | {stats[m].Found}/{solvable} | {stats[m].Optimal}/{solvable} | " +
                $"{stats[m].Gap / Math.Max(1, stats[m].Found):0.00}% | {stats[m].Worst:0.00}% | {stats[m].Calls / Math.Max(1, solvable)} |"));
        Console.WriteLine(report.ToString());
        Check(solvable > instances / 2, "quality: most synthetic instances have an exact answer");
        Check(stats[4].Gap <= stats[1].Gap + 1e-9, "quality: Deep is on average no worse than Quick");
        return report.ToString();
    }

    /// <summary>Synchronous progress receiver, so assertions see every report.</summary>
    private sealed class Collect(Action<SearchProgress> add) : IProgress<SearchProgress>
    {
        public void Report(SearchProgress value) => add(value);
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    private static async Task<bool> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); return false; }
        catch (T) { return true; }
    }
}
