using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;
using ExileCore.Core;
using ExileCore.Core.Gear;

/// <summary>Gear optimizer checks against the original PoB2 runtime.</summary>
internal static class GearOptimizerRuntimeTests
{
    private static int _failures;
    private static int _passes;

    private static void Check(bool condition, string label)
    {
        if (condition) _passes++; else _failures++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }

    private static string Rare(string name, string baseType, params string[] mods) =>
        $"Rarity: RARE\n{name}\n{baseType}\nImplicits: 0" + string.Concat(mods.Select(m => "\n" + m));

    private static readonly string Storm = Rare("Storm Band", "Gold Ring", "Adds 10 to 20 Lightning Damage to Spells");
    private static readonly string Grim = Rare("Grim Spiral", "Amethyst Ring", "Adds 20 to 30 Lightning Damage to Spells", "+30 to maximum Life");
    private static readonly string Scholar = Rare("Scholar Eye", "Jade Amulet", "60% increased Spell Damage");
    private static readonly string Burning = Rare("Burning Loop", "Iron Ring", "80% increased Spell Damage", "-30% to Fire Resistance");
    private static readonly string Quench = Rare("Quench Strap", "Rawhide Belt", "+30% to Fire Resistance");
    private static readonly string Helm = Rare("Iron Dome", "Soldier Greathelm", "+80 to maximum Life");
    private static readonly string Might = Rare("Might Knot", "Wide Belt", "+60 to Strength");
    private static readonly string Staff = Rare("Ember Pole", "Ashen Staff", "120% increased Spell Damage");
    private const string Focus = "Rarity: NORMAL\nTwig Focus\nImplicits: 0";

    private static HubBuild ReadBuild(string library, string name)
    {
        var model = HubPob.Import(File.ReadAllText(Path.Combine(library, name + ".xml"))).Build!;
        model.Name = name;
        return model;
    }

    private static GearCandidate Candidate(string raw, decimal cost, string slots) =>
        new(GearCandidate.Key(raw)[..12] + slots, raw.Split('\n')[1], raw, [.. slots.Split(',')], cost, Ownership.ForSale, "fixture");

    private static GearRules Rules(ImmutableBuild basis, decimal budget = 20, GearConstraints? constraints = null,
        GearObjective? objective = null, Func<string, SlotMode>? modes = null)
    {
        var items = PobXml.Parse(basis.Xml).Element("Items");
        var worn = items is null ? [] : GearOptimizerSources.Worn(items, (string?)items.Attribute("activeItemSet") ?? "1");
        var slots = new[] { "Weapon 1", "Weapon 2", "Helmet", "Body Armour", "Gloves", "Boots", "Amulet", "Ring 1", "Ring 2", "Belt" };
        return new(new(budget), slots.Select(s => new SlotState(s, modes?.Invoke(s) ?? SlotMode.Optimize,
                worn.GetValueOrDefault(s, "empty"), worn.GetValueOrDefault(s, ""))).ToArray(),
            objective ?? new(), constraints ?? new(), new());
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= Math.Max(1e-8, 1e-8 * Math.Max(Math.Abs(a), Math.Abs(b)));

    private static async Task<GearEvaluation> Evaluate(PobGearEvaluator evaluator, params (string Slot, string Raw)[] items)
    {
        var combination = items.Aggregate(GearCombination.Baseline, (c, i) => c.With(i.Slot, Candidate(i.Raw, 1, i.Slot)));
        return await evaluator.EvaluateAsync(combination, CancellationToken.None);
    }

    internal static async Task<int> Core(string runtimePath, string library, string output)
    {
        Directory.CreateDirectory(output);
        var runtime = new PobRuntime(runtimePath);
        var service = new BuildComparisonService(runtime);
        var model = ReadBuild(library, "B-spell");
        model.Gear.Single(g => g.Slot == "Щит / фокус").RawText = Focus;
        model.Gear.Single(g => g.Slot == "Щит / фокус").Name = "Twig Focus";
        model.Gear.Single(g => g.Slot == "Щит / фокус").BaseType = "Twig Focus";
        var untouched = JsonSerializer.Serialize(model);
        var basis = ImmutableBuild.Capture(model);
        var evaluator = new PobGearEvaluator(service, basis);
        var baseline = await evaluator.EvaluateAsync(GearCombination.Baseline, default);
        Check(baseline.Error is null && baseline.Metric("CombinedDPS") > 0, "runtime baseline: " + baseline.Metric("CombinedDPS"));

        var inspected = await evaluator.InspectAsync([Storm, Staff, Focus, "not an item"], default);
        Check(inspected[0].Slots.SequenceEqual(["Ring 1", "Ring 2"]) && inspected[1].Slots.Contains("Weapon 1") &&
              !inspected[1].Slots.Contains("Weapon 2") && inspected[2].Slots.Contains("Weapon 2") && inspected[3].Error is not null,
            "PoB2 decides item slots and rejects unreadable text: " +
            string.Join(" | ", inspected.Select(i => i.Error ?? string.Join(",", i.Slots))));

        // Test A: one slot equals the Smart Trade comparison.
        var trade = new SmartTradeAnalysis(service);
        var provider = new ClipboardSmartTradeProvider();
        var query = new SmartTradeRequest("Standard", "Ring 1", TradeSearchMode.Manual, "CombinedDPS", null, null, false);
        var compared = new List<(string Raw, double Dps)>();
        foreach (var raw in new[] { Storm, Grim })
            compared.Add((raw, (await trade.EvaluateAsync(basis, query, provider.Import(raw, new(1, "divine"), null), [], default))
                .After("CombinedDPS")!.Value));
        var rules = Rules(basis);
        var single = await new GearSearchEngine(evaluator).RunAsync(rules,
            [Candidate(Storm, 1, "Ring 1"), Candidate(Grim, 1, "Ring 1")], evaluator.ContextKey, SearchSettings.For(SearchMode.Balanced));
        Check(single.Exhaustive && single.Best!.Combination.Items["Ring 1"].Raw == compared.MaxBy(c => c.Dps).Raw &&
              Near(single.Best.Metric("CombinedDPS")!.Value, compared.Max(c => c.Dps)),
            $"A single slot matches Smart Trade: {single.Best?.Metric("CombinedDPS")}");

        // Test B and H: several slots, compared with an independent chain of single-item engine edits.
        var candidates = new[]
        {
            Candidate(Storm, 2, "Ring 1,Ring 2"), Candidate(Grim, 3, "Ring 1,Ring 2"), Candidate(Scholar, 4, "Amulet"),
            Candidate(Staff, 5, "Weapon 1")
        };
        var multi = await new GearSearchEngine(evaluator).RunAsync(rules, candidates, evaluator.ContextKey,
            SearchSettings.For(SearchMode.Exhaustive));
        var best = multi.Best!;
        Check(multi.Exhaustive && best.Combination.Replacements >= 3, $"B multi-slot optimum replaces {best.Combination.Replacements} slots, DPS {best.Metric("CombinedDPS")}");
        var chain = basis;
        foreach (var (slot, item) in best.Combination.Items.OrderBy(p => p.Key.StartsWith("Weapon") ? 0 : 1))
            chain = (await service.CompareAsync(chain, chain, new("", "item", Item: item.Raw, Slot: slot), slot,
                new OptimizationProfile(), true, true, default)).Candidate;
        var chained = await new PobGearEvaluator(service, chain).EvaluateAsync(GearCombination.Baseline, default);
        var different = PobGearEvaluator.Metrics.Where(k => best.Metric(k).HasValue != chained.Metric(k).HasValue ||
            best.Metric(k) is double x && !Near(x, chained.Metric(k)!.Value)).ToArray();
        Check(different.Length == 0, "B combined operation equals one engine edit per slot: " + string.Join(",", different));
        var summed = baseline.Metric("CombinedDPS")!.Value + best.Combination.Items.Sum(p => multi.Evaluated.Single(r =>
            r.Combination.Replacements == 1 && r.Combination.Items.TryGetValue(p.Key, out var i) && i.Id == p.Value.Id)
            .Metric("CombinedDPS")!.Value - baseline.Metric("CombinedDPS")!.Value);
        Check(Math.Abs(summed - best.Metric("CombinedDPS")!.Value) > 1,
            $"H nonlinear synergy: summed single deltas {summed:F3} differ from the calculated {best.Metric("CombinedDPS"):F3}");

        // Test F: resistance compensation.
        var resist = Rules(basis, constraints: new(Retain: [new("FireResist")]));
        var compensation = await new GearSearchEngine(evaluator).RunAsync(resist,
            [Candidate(Burning, 2, "Ring 1"), Candidate(Quench, 2, "Belt")], evaluator.ContextKey, SearchSettings.For(SearchMode.Balanced));
        var alone = compensation.Evaluated.Single(r => r.Combination.Replacements == 1 && r.Combination.Items.ContainsKey("Ring 1"));
        Check(!alone.Feasible && compensation.Best!.Combination.Replacements == 2,
            $"F resistance compensation: fire {baseline.Metric("FireResist")} → {alone.Metric("FireResist")} → {compensation.Best?.Metric("FireResist")}");

        // Test G: attribute compensation.
        var heavy = await Evaluate(evaluator, ("Helmet", Helm));
        var both = await Evaluate(evaluator, ("Helmet", Helm), ("Belt", Might));
        Check(heavy.Blocking.Except(baseline.Blocking).Any(b => b.StartsWith("Str")) && !both.Blocking.Except(baseline.Blocking).Any(),
            $"G attribute compensation: [{string.Join("; ", heavy.Blocking.Except(baseline.Blocking))}] is repaired by Strength");
        var strength = await new GearSearchEngine(evaluator).RunAsync(Rules(basis, objective: new(ObjectiveKind.Metric, "Life")),
            [Candidate(Helm, 2, "Helmet"), Candidate(Might, 2, "Belt")], evaluator.ContextKey, SearchSettings.For(SearchMode.Balanced));
        Check(strength.Best!.Combination.Replacements == 2, "G search keeps the pair that satisfies requirements");

        // Tests K and L.
        var twoHanded = await Evaluate(evaluator, ("Weapon 1", Staff));
        Check(twoHanded.ClearedSlots!.Contains("Weapon 2"), "K two-handed weapon reports the removed off-hand");
        var clash = await Evaluate(evaluator, ("Weapon 1", Staff), ("Weapon 2", Focus + "\n+1 to maximum Mana"));
        Check(clash.Permanent && clash.Error!.Contains("Несовместимая"), "K two-handed weapon with an off-hand is incompatible");
        var guarded = GearJudge.Judge(Rules(basis, modes: s => s == "Weapon 2" ? SlotMode.Locked : SlotMode.Optimize), baseline,
            GearCombination.Baseline.With("Weapon 1", Candidate(Staff, 1, "Weapon 1")), twoHanded);
        Check(!guarded.Feasible, "K locked off-hand blocks the two-handed weapon");
        Check(twoHanded.SkillId == baseline.SkillId, "L main skill identity is compared and preserved: " + twoHanded.SkillId);
        Check(JsonSerializer.Serialize(model) == untouched && ImmutableBuild.Capture(model).Hash == basis.Hash,
            "snapshot isolation: the source build is unchanged after all searches");

        // Tests O and P.
        var store = new HubBuildStore(Path.Combine(output, "gear-builds.json"));
        store.Builds.Add(ReadBuild(library, "B-spell"));
        store.Builds[0].Gear = model.Snapshot().Gear;
        store.Save();
        var preview = await evaluator.OutputAsync(best.Combination, false, default);
        var (saved, savedId) = GearItemSets.Add(basis, preview.Xml!, "Optimized", activate: false);
        saved.ApplyTo(store.Builds[0]);
        store.Save();
        store.Load();
        var reopened = store.Builds[0];
        var sets = HubPob.ItemSets(reopened);
        var inactive = await new PobGearEvaluator(service, ImmutableBuild.Capture(reopened)).EvaluateAsync(GearCombination.Baseline, default);
        Check(sets.Any(s => s.Id == savedId && s.Title == "Optimized") && Near(inactive.Metric("CombinedDPS")!.Value, baseline.Metric("CombinedDPS")!.Value),
            "O saved item set persists and the original set stays active");
        HubPob.SwitchItemSet(reopened, savedId);
        var switchedXml = HubPob.Export(reopened);
        var switched = await runtime.CalculateDetailedAsync(switchedXml, default);
        double Stat(PobCalculation c, string name) => double.Parse(c.Stats!.Single(s => s.Name == name).Value, CultureInfo.InvariantCulture);
        Check(Math.Abs(Stat(switched, "CombinedDPS") - best.Metric("CombinedDPS")!.Value) < 1e-5,
            $"O reopened set calculates like the preview: {Stat(switched, "CombinedDPS")}");
        HubPob.SwitchItemSet(reopened, "1");
        var restored = await runtime.CalculateDetailedAsync(HubPob.Export(reopened), default);
        Check(Math.Abs(Stat(restored, "CombinedDPS") - baseline.Metric("CombinedDPS")!.Value) < 1e-5, "O switching back restores the original result");
        var applied = ReadBuild(library, "B-spell");
        applied.Gear = model.Snapshot().Gear;
        GearItemSets.Add(basis, preview.Xml!, "Applied", activate: true).State.ApplyTo(applied);
        var appliedXml = HubPob.Export(applied);
        var actual = await runtime.CalculateDetailedAsync(appliedXml, default);
        Check(new[] { "CombinedDPS", "Life", "Mana", "EnergyShield", "FireResist", "Str" }.All(k =>
                Math.Abs(Stat(actual, k) - best.Metric(k)!.Value) < 1e-5),
            "P applied plan equals the preview in the ordinary recalculation");

        // A build without any equipment section gets the new set and keeps an empty one.
        var bare = ReadBuild(library, "B-spell");
        var bareBasis = ImmutableBuild.Capture(bare);
        var bareEvaluator = new PobGearEvaluator(service, bareBasis);
        var oneRing = GearCombination.Baseline.With("Ring 1", Candidate(Grim, 1, "Ring 1"));
        var bareOutput = await bareEvaluator.OutputAsync(oneRing, false, default);
        var (bareState, bareId) = GearItemSets.Add(bareBasis, bareOutput.Xml!, "First items", activate: true);
        bareState.ApplyTo(bare);
        var bareActual = await runtime.CalculateDetailedAsync(HubPob.Export(bare), default);
        Check(HubPob.ItemSets(bare).Count == 2 && Math.Abs(Stat(bareActual, "CombinedDPS") -
              (await bareEvaluator.EvaluateAsync(oneRing, default)).Metric("CombinedDPS")!.Value) < 1e-5,
            "O build without equipment: new set " + bareId + " applies and an empty set remains");
        HubPob.SwitchItemSet(bare, "1");
        var bareRestored = await runtime.CalculateDetailedAsync(HubPob.Export(bare), default);
        Check(Math.Abs(Stat(bareRestored, "CombinedDPS") -
              (await bareEvaluator.EvaluateAsync(GearCombination.Baseline, default)).Metric("CombinedDPS")!.Value) < 1e-5,
            "O empty set restores the unequipped result");

        // Parity inputs for the original desktop and direct LuaJIT references.
        var parity = Path.Combine(output, "parity-fixtures");
        Directory.CreateDirectory(parity);
        var expected = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        var exportIndex = 0;
        foreach (var (name, state) in new[] { ("baseline", GearCombination.Baseline), ("best", best.Combination),
            ("compensation", compensation.Best!.Combination), ("attributes", strength.Best.Combination),
            ("two-handed", GearCombination.Baseline.With("Weapon 1", Candidate(Staff, 1, "Weapon 1"))) })
        {
            var calculated = await evaluator.EvaluateAsync(state, default);
            var xml = (await evaluator.OutputAsync(state, false, default)).Xml ?? basis.Xml;
            File.WriteAllText(Path.Combine(parity, name + ".xml"), xml);
            expected[name] = calculated.Metrics;
            exportIndex++;
        }
        File.WriteAllText(Path.Combine(parity, "applied-saved.xml"), appliedXml);
        expected["applied-saved"] = best.Evaluation.Metrics;
        File.WriteAllText(Path.Combine(output, "parity-expected.json"), JsonSerializer.Serialize(expected));

        // Test M: cancellation releases LuaJIT processes.
        await Task.Delay(200);
        var before = Process.GetProcessesByName("luajit").Length;
        using (var cancel = new CancellationTokenSource())
        {
            var many = Enumerable.Range(1, 12).Select(i => Candidate(Rare("Loop " + i, "Iron Ring", $"{i}% increased Spell Damage"), 1, "Ring 1")).ToArray();
            var running = new GearSearchEngine(new PobGearEvaluator(new BuildComparisonService(runtime), basis))
                .RunAsync(rules, many, "cancel", SearchSettings.For(SearchMode.Balanced), null, cancel.Token);
            cancel.CancelAfter(3000);
            var watch = Stopwatch.StartNew();
            var result = await running;
            var latency = watch.ElapsedMilliseconds - 3000;
            await Task.Delay(300);
            Check(result.Stop == StopReason.Cancelled && result.Evaluated.Count >= 1 && latency < 2000 &&
                  Process.GetProcessesByName("luajit").Length <= before,
                $"M cancellation: {result.Evaluated.Count} confirmed results kept, latency {latency} ms, no remaining LuaJIT process");
        }
        Check(ImmutableBuild.Capture(model).Hash == basis.Hash, "M cancellation leaves the build unchanged");

        // Purchase order with real calculations.
        var plan = await new PurchasePlanner(evaluator, new GearEvaluationCache())
            .BuildAsync(resist, compensation.Best.Combination, evaluator.ContextKey);
        Check(plan.SafeEveryStep && plan.Steps[0].Slot == "Belt", "T real purchase order buys fire resistance first");

        Console.WriteLine($"Gear optimizer runtime: {_passes} passed, {_failures} failed.");
        File.WriteAllText(Path.Combine(output, "runtime-summary.txt"), $"{_passes} passed, {_failures} failed\n{service.Diagnostics}\n");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>The desktop and direct LuaJIT observations must equal what the optimizer reported.</summary>
    internal static int Parity(string work, string expectedFile, string report)
    {
        var expected = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(File.ReadAllText(expectedFile))!;
        var text = new StringBuilder("# Паритет комбинаций Gear Optimizer\n\nA — оригинальный PoB2 Desktop 0.23.1, B — прямой LuaJIT, " +
            "C/D — результат оптимизатора и Preview, E — расчёт после сохранения и активации набора (`applied-saved`).\n\n" +
            "| Комбинация | Desktop = оптимизатор | LuaJIT = оптимизатор |\n|---|---|---|\n");
        var references = new[] { "desktop", "direct" }.Where(r => Directory.Exists(Path.Combine(work, r))).ToArray();
        Check(references.Contains("direct"), "direct LuaJIT reference is present");
        if (!references.Contains("desktop")) text.AppendLine("\nDesktop-эталон отсутствует: проверка ограничена.\n");
        foreach (var (name, metrics) in expected.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var cells = new List<string>();
            foreach (var reference in new[] { "desktop", "direct" })
            {
                var file = Path.Combine(work, reference, name + ".json");
                if (!File.Exists(file)) { cells.Add("N/A"); continue; }
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var outputs = json.RootElement.GetProperty("Main").GetProperty("Player").GetProperty("Outputs");
                int matched = 0;
                var mismatched = new List<string>();
                foreach (var (key, value) in metrics.Where(m => !m.Key.StartsWith("Minion.", StringComparison.Ordinal)))
                    if (outputs.TryGetProperty(key, out var actual) && actual.ValueKind == JsonValueKind.Number && Near(actual.GetDouble(), value)) matched++;
                    else mismatched.Add(key);
                Check(mismatched.Count == 0 && matched >= 20, $"{reference} parity {name}: {matched} metrics, mismatched [{string.Join(", ", mismatched)}]");
                cells.Add(mismatched.Count == 0 ? $"{matched} из {matched}" : $"расхождения: {string.Join(", ", mismatched)}");
            }
            text.AppendLine($"| {name} | {cells[0]} | {cells[1]} |");
        }
        File.WriteAllText(report, text.ToString());
        Console.WriteLine($"Gear parity: {_passes} passed, {_failures} failed.");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Remembers answers so every algorithm can be counted against the same real calculations.</summary>
    private sealed class Memo(IGearEvaluator inner) : IGearEvaluator
    {
        private readonly Dictionary<string, GearEvaluation> _known = new();
        public List<(double Ms, double Elapsed)> Real { get; } = [];
        private readonly Stopwatch _clock = new();

        public async Task<GearEvaluation> EvaluateAsync(GearCombination combination, CancellationToken token)
        {
            if (_known.TryGetValue(combination.GameKey, out var value)) return value;
            _clock.Start();
            var watch = Stopwatch.StartNew();
            value = await inner.EvaluateAsync(combination, token);
            Real.Add((watch.Elapsed.TotalMilliseconds, _clock.Elapsed.TotalMilliseconds));
            return _known[combination.GameKey] = value;
        }
    }

    /// <summary>Constant-cost evaluator that isolates the search engine's own overhead.</summary>
    private sealed class Instant : IGearEvaluator
    {
        public Task<GearEvaluation> EvaluateAsync(GearCombination combination, CancellationToken token) =>
            Task.FromResult(new GearEvaluation(new Dictionary<string, double>
            {
                ["CombinedDPS"] = 100 + combination.Items.Values.Sum(i => (double)(i.Cost ?? 0)), ["TotalEHP"] = 100
            }, [], "skill"));
    }

    /// <summary>4 slots × 5 choices (keep + 4 items) = 625 real combinations: quality and runtime performance.</summary>
    internal static async Task<int> Quality(string runtimePath, string library, string output)
    {
        Directory.CreateDirectory(output);
        var service = new BuildComparisonService(new PobRuntime(runtimePath));
        var basis = ImmutableBuild.Capture(ReadBuild(library, "B-spell"));
        var items = new List<GearCandidate>();
        // Mixed damage, defence, attributes and resistance trade-offs at different prices.
        void Add(string slot, string baseType, decimal cost, params string[] mods) =>
            items.Add(Candidate(Rare($"Item {items.Count + 1}", baseType, mods), cost, slot));
        Add("Ring 1", "Gold Ring", 2, "Adds 10 to 20 Lightning Damage to Spells");
        Add("Ring 1", "Iron Ring", 5, "90% increased Spell Damage", "-30% to Fire Resistance");
        Add("Ring 1", "Amethyst Ring", 3, "+60 to maximum Life", "20% increased Spell Damage");
        Add("Ring 1", "Ruby Ring", 4, "+40% to Fire Resistance", "Adds 8 to 14 Fire Damage to Spells");
        Add("Ring 2", "Topaz Ring", 3, "Adds 2 to 40 Lightning Damage to Spells");
        Add("Ring 2", "Sapphire Ring", 2, "30% increased Spell Damage", "+20% to Cold Resistance");
        Add("Ring 2", "Gold Ring", 6, "Adds 20 to 30 Lightning Damage to Spells", "+20 to maximum Life");
        Add("Ring 2", "Iron Ring", 1, "+30% to Fire Resistance");
        Add("Amulet", "Jade Amulet", 4, "60% increased Spell Damage");
        Add("Amulet", "Crimson Amulet", 6, "+1 to Level of all Spell Skills");
        Add("Amulet", "Azure Amulet", 2, "+80 to maximum Mana", "15% increased Cast Speed");
        Add("Amulet", "Amber Amulet", 7, "100% increased Spell Damage", "-25 to Strength");
        Add("Belt", "Rawhide Belt", 2, "+90 to maximum Life");
        Add("Belt", "Wide Belt", 4, "+30% to Fire Resistance", "+30 to Strength");
        Add("Belt", "Linen Belt", 3, "40% increased Spell Damage");
        Add("Belt", "Golden Obi", 5, "+60 to maximum Energy Shield");
        var rules = Rules(basis, budget: 14, constraints: new(Retain: [new("FireResist")]));
        var memo = new Memo(new PobGearEvaluator(service, basis));
        var settings = SearchSettings.For(SearchMode.Exhaustive) with { MaxDuration = TimeSpan.FromHours(1) };
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        var exact = await new GearSearchEngine(memo).RunAsync(rules, items, "quality", settings,
            new Progress<SearchProgress>(p => { }));
        var appCpu = Process.GetCurrentProcess().TotalProcessorTime - cpu;
        var optimum = exact.Best!.Metric("CombinedDPS")!.Value;
        var baseline = exact.Baseline.Metric("CombinedDPS")!.Value;
        Check(exact.Exhaustive && exact.Failures == 0, $"exhaustive real search: {exact.Calculations} calculations, space {exact.SpaceSize}");

        var text = new StringBuilder("# Качество поиска на настоящем PoB2\n\n" +
            $"Fireball, 4 слота по 4 предмета и вариант «оставить» ({exact.SpaceSize} комбинаций), бюджет 14 Divine, " +
            $"огненное сопротивление не снижается. Расчётов после отсева по цене: {exact.Calculations}. " +
            $"Базовый DPS {baseline:F3}, точный оптимум {optimum:F3} за {exact.Best.Cost} Divine.\n\n" +
            "| Алгоритм | Лучший DPS | Разрыв | Цена | Ограничения | Расчётов | Оценка времени |\n|---|---|---|---|---|---|---|\n");
        var median = memo.Real.Select(r => r.Ms).Order().ElementAt(memo.Real.Count / 2);
        void Row(string name, SearchResult result, double seconds)
        {
            var value = result.Best?.Metric("CombinedDPS");
            var gap = value is double v ? ((optimum - v) / optimum * 100).ToString("F2", CultureInfo.InvariantCulture) + "%" : "—";
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {name} | {value:F3} | {gap} | {result.Best?.Cost} | {(result.Best?.Feasible == true ? "выполнены" : "нет решения")} | {result.Calculations} | {seconds:F0} с |"));
        }
        Row("Exhaustive", exact, exact.Elapsed.TotalSeconds);
        foreach (var (name, mode) in new[]
        {
            ("Greedy", SearchSettings.For(SearchMode.Quick) with { SlotOrders = 0, LocalStarts = 0, MaxEvaluations = 600 }),
            ("Quick", SearchSettings.For(SearchMode.Quick)),
            ("Beam без локального", SearchSettings.For(SearchMode.Balanced) with { LocalStarts = 0, MaxEvaluations = 600 }),
            // The limit is below the space size so that the heuristic path is really exercised.
            ("Beam + локальный", SearchSettings.For(SearchMode.Balanced) with { MaxEvaluations = 400 })
        })
        {
            var found = await new GearSearchEngine(memo).RunAsync(rules, items, "quality", mode);
            Check(found.Best is not null && found.Feasible.All(r => r.Cost <= 14), name + " returns a budget-valid solution");
            Row(name, found, found.Calculations * median / 1000);
        }
        text.AppendLine("\nВремя эвристик оценено как число расчётов × медиана настоящего расчёта: ответы брались из уже посчитанных. " +
            "Это одна задача: результат не доказывает оптимальность на других билдах.");
        File.WriteAllText(Path.Combine(output, "Optimization-Quality-PoB2.md"), text.ToString());

        var performance = new StringBuilder("# Производительность\n\nПоследовательные расчёты через общий планировщик (один фоновый worker).\n\n" +
            "| Комбинаций | Время | Расчётов/с | Медиана | P95 |\n|---|---|---|---|---|\n");
        foreach (var count in new[] { 100, 250, 500, memo.Real.Count }.Where(c => c <= memo.Real.Count).Distinct())
        {
            var part = memo.Real.Take(count).ToArray();
            var sorted = part.Select(r => r.Ms).Order().ToArray();
            var total = part[^1].Elapsed / 1000;
            performance.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {count} | {total:F1} с | {count / total:F2} | {sorted[count / 2]:F0} мс | {sorted[(int)Math.Ceiling(count * .95) - 1]:F0} мс |"));
        }
        performance.AppendLine($"\nCPU процесса ExileDock за перебор: {appCpu.TotalSeconds:F1} с (без процессов LuaJIT).\n");
        performance.AppendLine("Планировщик: " + service.Diagnostics.Replace("\n", " · "));
        performance.AppendLine("\n## Накладные расходы поискового движка\n\nМгновенный расчёт вместо PoB2: измеряется только генерация, проверка и ранжирование.\n\n| Комбинаций | Время | Память .NET после |\n|---|---|---|");
        foreach (var perSlot in new[] { 3, 4, 6, 9 })
        {
            var slots = new[] { "Amulet", "Ring 1", "Ring 2", "Belt", "Helmet" };
            var take = perSlot == 9 ? 4 : 5;
            var synthetic = slots.Take(take).SelectMany(s => Enumerable.Range(1, perSlot).Select(i =>
                new GearCandidate(s + i, s + i, s + i, [s], i / 100m, Ownership.ForSale, "bench"))).ToArray();
            var watch = Stopwatch.StartNew();
            var result = await new GearSearchEngine(new Instant()).RunAsync(Rules(basis), synthetic, "bench",
                SearchSettings.For(SearchMode.Exhaustive) with { MaxEvaluations = 20_000 });
            performance.AppendLine($"| {result.Evaluated.Count} | {watch.ElapsedMilliseconds} мс | {GC.GetTotalMemory(false) / 1048576} МиБ |");
        }
        File.WriteAllText(Path.Combine(output, "Performance-Benchmark.md"), performance.ToString());
        Console.WriteLine(text);
        Console.WriteLine(performance);
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Drives the real tab: candidates, search, plan, purchase order, saving and staleness.</summary>
    internal static int Ui(string runtime, string library, string output)
    {
        Directory.CreateDirectory(output);
        var exit = 1;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                Window? window = null;
                HubBuildView? view = null;
                try
                {
                    var store = new HubBuildStore(Path.Combine(output, "isolated.json"));
                    store.Builds.Add(ReadBuild(library, "B-spell"));
                    store.Builds.Add(ReadBuild(library, "K-bow"));
                    store.Save();
                    view = new HubBuildView(store, new PobRuntime(runtime));
                    window = new Window { Title = "Gear Optimizer verification", Width = 1330, Height = 1000, Content = view, Background = Brushes.Black };
                    window.Show();
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Fireball", 30);
                    ((RadioButton)view.FindName("GearOptimizerTab")).IsChecked = true;
                    var panel = (GearOptimizerView)view.FindName("GearOptimizerPanel");
                    var find = (Button)panel.FindName("Find");
                    await Until(() => find.IsEnabled, 20);
                    T Control<T>(string name) => (T)(object)panel.FindName(name);
                    await CheckLeagueSelectors(view, panel, output, dispatcher);
                    // The rate below belongs to Standard, so that league is chosen explicitly.
                    Control<ComboBox>("League").Text = "Standard";
                    panel.SaveRate!("Standard", "exalted", 0.01m);
                    Check(panel.Rates!().Any(r => r.Currency == "exalted"), "UI rate is shared with Smart Trade");
                    panel.AddOffers([
                        GearOptimizerSources.FromText(Storm, "вручную", Ownership.ForSale, new(200, "exalted")),
                        GearOptimizerSources.FromText(Grim, "вручную", Ownership.ForSale, new(3, "divine")),
                        GearOptimizerSources.FromText(Burning, "вручную", Ownership.ForSale, new(2, "divine")),
                        GearOptimizerSources.FromText(Quench, "вручную", Ownership.ForSale, new(2, "divine")),
                        GearOptimizerSources.FromText(Scholar, "вручную", Ownership.ForSale, null)
                    ]);
                    Control<TextBox>("Budget").Text = "12";
                    var responsive = 0;
                    var gap = TimeSpan.Zero;
                    var clock = Stopwatch.StartNew();
                    var last = clock.Elapsed;
                    var pulse = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
                    pulse.Tick += (_, _) => { responsive++; if (clock.Elapsed - last > gap) gap = clock.Elapsed - last; last = clock.Elapsed; };
                    pulse.Start();
                    await panel.FindAsync();
                    pulse.Stop();
                    var result = panel.Result!;
                    Check(result.Best is { } best && best.Cost <= 12 && best.Combination.Items.ContainsKey("Belt") && best.Combination.Items.ContainsKey("Ring 1"),
                        "UI search finds a compensated multi-slot plan: " + Control<TextBlock>("Status").Text);
                    Check(result.Pools.Rejected.Any(r => r.Reason.Contains("цены")), "UI unpriced candidate is excluded and listed");
                    Check(responsive > 10 && gap < TimeSpan.FromSeconds(2), $"UI stays responsive during the search (max dispatcher gap {gap.TotalMilliseconds:F0} ms)");
                    Check(store.Builds[0].Gear.All(g => g.IsEmpty), "UI search does not change the build");
                    Check(Control<ListBox>("Plans").Items.Count > 0 && Control<ListBox>("Comparison").Items.Count > 10 &&
                          Control<ListBox>("Priorities").Items.Count > 0 && Control<ListBox>("Curve").Items.Count > 1, "UI shows plans, comparison, priorities and curve");
                    await panel.ShopAsync();
                    Check(panel.Purchase is { Steps.Count: > 0 } && Control<ListBox>("Steps").Items.Count == panel.Purchase.Steps.Count, "UI shopping plan");
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(view);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var stream = File.Create(Path.Combine(output, "Gear-Optimizer.png"))) encoder.Save(stream);

                    var setsBefore = HubPob.ItemSets(store.Builds[0]).Count;
                    await panel.CommitAsync(false);
                    Check(HubPob.ItemSets(store.Builds[0]).Count == setsBefore + 1 && store.Builds[0].Gear.All(g => g.IsEmpty),
                        "UI saves a new item set without changing the active one: " + Control<TextBlock>("Status").Text);
                    await Until(() => find.IsEnabled && ((Button)panel.FindName("Apply")).IsEnabled, 30);
                    Check(true, "UI saved state is still current for applying the same plan");
                    var history = GearHistory.Read(GearHistory.File);
                    Check(history.Count == 1 && history[0].SavedItemSets.Count == 1 && history[0].Plans.Count > 0, "UI history records the session");
                    var reloaded = new HubBuildStore(Path.Combine(output, "isolated.json"));
                    reloaded.Load();
                    Check(HubPob.ItemSets(reloaded.Builds[0]).Count == setsBefore + 1, "UI saved set survives reload");

                    void Invoke(string handler) => typeof(GearOptimizerView).GetMethod(handler,
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                        .Invoke(panel, [panel, new RoutedEventArgs()]);
                    // Reoptimization after one purchase at a different price.
                    await panel.ShopAsync();
                    var steps = Control<ListBox>("Steps").Items.Cast<GearOptimizerView.StepRow>().ToArray();
                    var bought = steps[0].Step.Item.Id;
                    steps[0].Status = (int)PurchaseStatus.Purchased;
                    steps[0].Paid = "2,5";
                    await panel.ReoptimizeAsync();
                    var rows = Control<ListBox>("Candidates").Items.Cast<GearOptimizerView.CandidateRow>().ToArray();
                    Check(Control<TextBox>("Budget").Text == "9.5" && rows.Single(r => r.Offer.Id == bought).Owner == (int)Ownership.Owned &&
                          panel.Result!.Best!.Combination.Items.Values.Where(i => i.Id == bought).All(i => i.PurchaseCost == 0) &&
                          panel.Result.Best.Cost <= 9.5m, "UI reoptimization pays the purchase once and keeps the item as owned");
                    // History actions.
                    var count = GearHistory.Read(GearHistory.File).Count;
                    Control<TextBox>("PlanName").Text = "Мой план";
                    Invoke("Rename_Click");
                    Check(GearHistory.Read(GearHistory.File).Any(r => r.Plans.Any(p => p.Name == "Мой план")), "UI history rename");
                    Invoke("Duplicate_Click");
                    Check(GearHistory.Read(GearHistory.File).Count == count + 1, "UI history duplicate");
                    Control<Button>("Find").Focus();
                    Invoke("Restore_Click");
                    Check(panel.Result is null && Control<ListBox>("Plans").Items.Count > 0 &&
                          !Control<Button>("Apply").IsEnabled && !Control<Button>("SaveSet").IsEnabled,
                        "UI restored history is read-only until recalculated: " + Control<TextBlock>("Status").Text);

                    // A restored session has no live result; search again before checking staleness.
                    await panel.FindAsync();
                    var level = (TextBox)view.FindName("LevelBox");
                    level.Text = "66";
                    view.GetType().GetMethod("SaveCurrent", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(view, null);
                    await Until(() => find.IsEnabled && Control<TextBlock>("Status").Text.StartsWith("УСТАРЕЛО"), 30);
                    Check(!((Button)panel.FindName("Apply")).IsEnabled && !((Button)panel.FindName("SaveSet")).IsEnabled,
                        "N changed build marks the session stale and disables storing");

                    var searching = panel.FindAsync();
                    await Task.Delay(1500);
                    panel.Stop();
                    await searching;
                    Check(!panel.Busy, "M UI search can be stopped");
                    var picker = (ExileCore.App.Controls.ItemPicker)view.FindName("BuildPicker");
                    picker.SelectByName("K-bow", notify: true);
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Lightning Arrow" && find.IsEnabled, 30);
                    Check(panel.Result is null && Control<ListBox>("Candidates").Items.Count == 0, "switching builds clears results and candidates");
                    exit = _failures == 0 ? 0 : 1;
                }
                catch (Exception ex) { Console.WriteLine("FAIL " + ex); }
                finally
                {
                    if (view is not null) await view.ShutdownAsync();
                    window?.Close();
                    app.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var finished = thread.Join(TimeSpan.FromMinutes(6));
        Console.WriteLine($"Gear optimizer UI: {_passes} passed, {_failures} failed.");
        return finished ? exit : 1;
    }

    private static async Task CheckLeagueSelectors(HubBuildView view, GearOptimizerView panel, string output, Dispatcher dispatcher)
    {
        var options = typeof(HubBuildView).Assembly.GetType("ExileCore.App.Services.LeagueOptions", true)!;
        void Publish(string[] names, string current) => options.GetMethod("Update",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, [names, current]);
        // Let the application's own startup publish its list first, so it cannot overwrite the check later.
        await Task.Delay(8000);
        var gear = (ComboBox)panel.FindName("League");
        var trade = (ComboBox)((SmartTradeView)view.FindName("SmartTradePanel")).FindName("League");
        Publish(["Test League", "HC Test League", "Standard", "Hardcore"], "Test League");
        Check(gear.Text == "Test League" && trade.Text == "Test League" && gear.Items.Count >= 4 && trade.Items.Count >= 4,
            $"UI both selectors follow the league of the settings: {gear.Text} / {trade.Text}, {gear.Items.Count} entries");
        gear.ApplyTemplate();
        var editor = (TextBox)gear.Template.FindName("PART_EditableTextBox", gear);
        editor.Text = "My Private League";
        Check(gear.Text == "My Private League", "UI a league name can be typed");
        Publish(["Next League", "Standard", "Hardcore"], "Next League");
        Check(gear.Text == "My Private League" && trade.Text == "Next League", "UI a typed league is not overwritten");
        gear.SelectedItem = "Hardcore";
        Check(gear.Text == "Hardcore", "UI a league can be picked from the list");
        gear.IsDropDownOpen = true;
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var popup = (System.Windows.Controls.Primitives.Popup)gear.Template.FindName("PART_Popup", gear);
        var list = (System.Windows.Controls.Border)popup.Child;
        var entry = (ComboBoxItem)gear.ItemContainerGenerator.ContainerFromIndex(0);
        var label = Descendants<TextBlock>(entry).First();
        static double Light(Brush brush)
        {
            var c = ((SolidColorBrush)brush).Color;
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        }
        Check(label.Text == "Next League" && Light(label.Foreground) - Light(list.Background) > 0.6,
            $"UI list entries are readable: text {Light(label.Foreground):F2} on {Light(list.Background):F2}");
        var image = new RenderTargetBitmap((int)Math.Ceiling(list.ActualWidth), (int)Math.Ceiling(list.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(list);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(Path.Combine(output, "League-List.png"))) encoder.Save(stream);
        gear.IsDropDownOpen = false;
        gear.Text = "";
        Publish(["Next League", "Standard", "Hardcore"], "Next League");
        Check(gear.Text == "Next League", "UI clearing the field returns to the league of the settings");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static async Task Until(Func<bool> predicate, int seconds)
    {
        var start = Stopwatch.StartNew();
        while (!predicate())
        {
            if (start.Elapsed.TotalSeconds > seconds) throw new TimeoutException("UI condition was not reached.");
            await Task.Delay(40);
        }
    }
}
