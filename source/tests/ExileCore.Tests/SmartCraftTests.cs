using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ExileCore.App.Hub;
using ExileCore.Core;

internal static partial class SmartCraftTests
{
    internal static async Task<int> Run(string runtimePath, string fixtureRoot, string output)
    {
        Directory.CreateDirectory(output);
        var log = Path.Combine(output, "craft-checks.txt");
        File.WriteAllText(log, "");
        void Record(string message)
        {
            Console.WriteLine(message);
            File.AppendAllText(log, message + Environment.NewLine);
        }
        void Check(bool mode, string label)
        {
            if (!mode) throw new InvalidOperationException(label);
            Record("PASS " + label);
        }
        try
        {
            var timer = Stopwatch.StartNew();
            var data = await CraftEngine.LoadAsync() ?? throw new InvalidOperationException(CraftEngine.DataPath);
            var catalogMs = timer.Elapsed.TotalMilliseconds;
            Check(data.Version == "0.5.5.10" && data.Hashes.Count == 5 && data.Schema == 1, "catalog is versioned");
            Check(data.Variants.Count == 8 && data.Profiles.Count > 150 && data.EssenceRules.Count > 40 && data.OmenRules.Count == 8,
                "versioned classes, profiles, essence and omen mappings are present");
            var variants = CraftEngine.Variants(data, "Кольцо");
            var ring = variants.Single(x => x.Label == "Ruby Ring");
            var item = CraftEngine.Create(data, "Кольцо", ring.Id, 80);
            var pool = CraftEngine.Pool(data, ring, item.ItemLevel);
            Check(pool.Count > 60 && pool.All(x => x.Weight > 0 && x.MinLevel <= 80) &&
                pool.Select(x => x.Id).Distinct().Count() == pool.Count, "ring pool is deduplicated and filtered by level");
            Check(CraftEngine.Pool(data, ring, 8).Count < pool.Count, "item level changes eligible tiers");
            var life = pool.First(x => x.Stats.Any(s => s.Id == "base_maximum_life"));
            var lifeTarget = new CraftTarget { Mod = life, MinLevel = life.MinLevel };
            var exact = CraftEngine.NextAffixChance(data, item, CraftAction.Transmutation, [lifeTarget]);
            Check(exact is > 0 and < 1, "published ring weights produce a nontrivial one-step model chance");
            Check(!CraftEngine.Apply(data, item, CraftAction.Exalted).Ok && item.Count == 0, "illegal rarity is rejected");
            var selected = new Random(1401);
            Check(CraftEngine.Apply(data, item, CraftAction.Transmutation, selected).Ok && item.Count == 1,
                "transmutation creates one magic modifier");
            Check(CraftEngine.Apply(data, item, CraftAction.Augmentation, selected).Ok &&
                item.Prefixes.Count == 1 && item.Suffixes.Count == 1, "augmentation respects free affix side");
            Check(CraftEngine.Apply(data, item, CraftAction.Alchemy, selected).Ok && item.Count == 4 && item.Rarity == "rare",
                "alchemy rerolls a magic input to four rare affixes");
            Check(CraftEngine.Apply(data, item, CraftAction.Chaos, selected).Ok && item.Count == 4, "chaos replaces one modifier");
            Check(CraftEngine.Apply(data, item, CraftAction.Annulment, selected).Ok && item.Count == 3, "annulment removes one modifier");
            item.Corrupted = true;
            Check(!CraftEngine.Apply(data, item, CraftAction.Exalted).Ok && item.Count == 3, "corruption is enforced");
            item.Corrupted = false;
            item.Mirrored = true;
            Check(!CraftEngine.Apply(data, item, CraftAction.Annulment).Ok && item.Count == 3, "mirroring is enforced");
            item.Mirrored = false;
            Check(!CraftEngine.Apply(data, item, CraftAction.Divine).Ok && !CraftEngine.Apply(data, item, CraftAction.Scouring).Ok,
                "unconfirmed numeric rolls and currency action are blocked");
            var omenItem = CraftEngine.Create(data, "Кольцо", ring.Id, 80);
            Check(CraftEngine.SetAffix(data, omenItem, life), "omen test keeps a known prefix");
            var suffix = data.OmenRules.Single(x => x.Action == "Exalted" && x.Side == "suffix");
            var prefixRemoval = data.OmenRules.Single(x => x.Action == "Annulment" && x.Side == "prefix");
            Check(!CraftEngine.Apply(data, omenItem, CraftAction.Regal, selected, omenId: suffix.Id).Ok &&
                omenItem.Count == 1, "incompatible currency does not use a side-specific omen");
            Check(CraftEngine.Apply(data, omenItem, CraftAction.Exalted, selected, omenId: suffix.Id).Ok &&
                omenItem.Prefixes.Count == 1 && omenItem.Suffixes.Count == 1, "Dextral Exaltation adds only a suffix");
            Check(CraftEngine.Apply(data, omenItem, CraftAction.Annulment, selected, omenId: prefixRemoval.Id).Ok &&
                omenItem.Prefixes.Count == 0 && omenItem.Suffixes.Count == 1, "Sinistral Annulment removes only a prefix");
            Check(!CraftEngine.Apply(data, omenItem, CraftAction.Annulment, selected, omenId: prefixRemoval.Id).Ok &&
                omenItem.Count == 1, "omen with an empty target side is atomic");
            var magic = CraftEngine.Create(data, "Кольцо", ring.Id, 80);
            Check(CraftEngine.Apply(data, magic, CraftAction.Transmutation, selected).Ok, "essence test base is magic");
            var essence = data.EssenceRules.Where(e => e.ItemClasses.Contains("Ring")).First(e =>
                data.Affixes[e.ModId].MinLevel <= magic.ItemLevel &&
                !magic.Prefixes.Concat(magic.Suffixes).SelectMany(a => a.Mod.Exclusions)
                    .Intersect(data.Affixes[e.ModId].Exclusions).Any());
            Check(CraftEngine.ApplyEssence(data, magic, essence.Currency).Ok && magic.Rarity == "rare" &&
                magic.Prefixes.Concat(magic.Suffixes).Any(a => a.Mod.Id == essence.ModId), "fixed essence applies the exported class-specific modifier");

            var toy = new CraftData();
            toy.Variants["sample"] = [new() { Id = "toy", Label = "toy", Profile = "xxx" }];
            var wanted = new CraftMod { Id = "want", Name = "Toy A", Group = "prefix", Weight = 1, Groups = ["A", "X"] };
            var other = new CraftMod { Id = "other", Name = "Toy B", Group = "suffix", Weight = 3, Groups = ["B", "X"] };
            toy.Profiles["xxx"] = [wanted, other];
            var sample = CraftEngine.Create(toy, "sample", "toy", 80);
            var target = new CraftTarget { Mod = wanted };
            var oneStep = new[] { CraftAction.Transmutation };
            var prices = new CraftPrices(20, new Dictionary<CraftAction, int> { [CraftAction.Transmutation] = 80 });
            Check(CraftEngine.NextAffixChance(toy, sample, oneStep[0], [target]) == .25, "synthetic exact weights 1:3 give 25%");
            Check(!CraftEngine.Apply(toy, sample, CraftAction.Alchemy, new Random(1)).Ok &&
                sample.Count == 0 && sample.Rarity == "normal" && sample.Spent == 0, "failed multipart operation rolls back");
            Check(CraftEngine.SetAffix(toy, sample, wanted) && !CraftEngine.SetAffix(toy, sample, other),
                "secondary group exclusions are enforced");
            var r = CraftPlan.Run(toy, sample, [target], oneStep, 10000, 1400, prices, 99, default);
            var two = CraftPlan.Run(toy, sample, [target], oneStep, 10000, 1400, prices, 200, default);
            Check(r.Successes == two.Successes && r.Low < .25 && r.High > .25, "seeded probability confidence interval covers exact control");
            Check(r.BudgetChance == 0 && r.BudgetResolved, "budget below one complete attempt cannot buy a fractional attempt");
            Check(Math.Abs(two.BudgetChance!.Value - .4375) < .03 && two.P50 == 300,
                "two-attempt risk and cost median match the independently derived geometric model");
            Check(CraftPrices.TryMoney("0,015", out var units) && units == 15 && !CraftPrices.TryMoney("0.0001", out _),
                "locale decimals preserve integer cost units");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                CraftPlan.Run(toy, sample, [target], oneStep, 100, 1, null, null, cancelled.Token);
                throw new InvalidOperationException("Cancellation was ignored.");
            }
            catch (OperationCanceledException) { Record("PASS cancellation"); }

            item = CraftEngine.Create(data, "Кольцо", ring.Id, 80);
            var lowTarget = pool.Where(x => x.FamilyKey == life.FamilyKey).OrderBy(x => x.MinLevel).First();
            var watch = Stopwatch.StartNew();
            var benchmark = CraftPlan.Run(data, item, [new() { Mod = lowTarget, MinLevel = lowTarget.MinLevel }],
                CraftPlan.Route("standard"), 2000, 1400, null, null, default);
            var planMs = watch.Elapsed.TotalMilliseconds;
            Check(benchmark.Successes > 0 && benchmark.Successes < benchmark.Trials, "2000-trial catalog plan observes successes and failures");

            Check(CraftEngine.SetAffix(data, item, life), "manual editor creates a valid export candidate");
            var raw = CraftItemExport.ToPob(data, item);
            await File.WriteAllTextAsync(Path.Combine(output, "example-ring.txt"), raw);
            Check(ClipboardSmartTradeProvider.ParseItem(raw).BaseType == "Ruby Ring", "export parses in Smart Trade and gear optimizer");
            var slot = "Ring 1";
            var fixture = File.ReadAllText(Path.Combine(fixtureRoot, "B-spell.xml"));
            var basis = ImmutableBuild.FromXml("stage14-control", "Fireball", fixture);
            var originalXml = basis.Xml;
            var runtime = new PobRuntime(runtimePath);
            var optimizer = new BuildComparisonService(runtime);
            {
                var row = await optimizer.CompareAsync(basis, basis, new("", "item", Slot: slot, Item: raw),
                    item.VariantLabel, new(Target: "Life"), false, true, default);
                var before = OptimizerMetric.Get(row.A.Outputs, "Life");
                var after = OptimizerMetric.Get(row.B.Outputs, "Life");
                Check(row.CanApply && before is not null && after > before && row.Candidate.Hash != basis.Hash &&
                    basis.Xml == originalXml, "real LuaJIT changes life and leaves the original build immutable");
                var control = await optimizer.RunAsync(new(row.Candidate.Xml), false, default);
                Check(OptimizerMetric.Get(control.Result.Outputs, "Life") == after, "exported candidate reproduces Life through regular PoB2 calculation");
                await File.WriteAllTextAsync(Path.Combine(output, "candidate-ring.xml"), row.Candidate.Xml);
                Record($"LuaJIT Life: {before} → {after}; immutable baseline {basis.Hash}");
                var goals = new[] { ("Амулет", "Amulet", "Amber Amulet"), ("Сапоги", "Boots", "Rough Greaves"), ("Жезл", "Weapon 1", "Withered Wand") };
                foreach (var (type, targetSlot, name) in goals)
                {
                    var baseItem = CraftEngine.Variants(data, type).First(v => v.Label == name && v.DropLevel <= 80 &&
                        !v.UnsupportedCapacity);
                    var example = CraftEngine.Create(data, type, baseItem.Id, 80);
                    if (type == "Жезл")
                        Check(!CraftEngine.Apply(data, example, CraftAction.Transmutation).Ok,
                            "dynamic wand pools refuse chance-based crafting");
                    var candidate = CraftEngine.Pool(data, baseItem, 80).First();
                    Check(CraftEngine.SetAffix(data, example, candidate), $"{type}: craft applies");
                    var itemText = CraftItemExport.ToPob(data, example);
                    await File.WriteAllTextAsync(Path.Combine(output, $"example-{targetSlot.Replace(' ', '-').ToLowerInvariant()}.txt"), itemText);
                    var entry = await optimizer.CompareAsync(basis, basis, new("", "item", Slot: targetSlot, Item: itemText),
                        example.VariantLabel, new(Target: "CombinedDPS"), false, true, default);
                    Check(entry.CanApply, $"{type}: real PoB2 accepts exported item");
                }
            }
            await File.WriteAllTextAsync(Path.Combine(output, "craft-benchmark.json"),
                JsonSerializer.Serialize(new { catalogMs, planMs, exact, synthetic = new { r.Successes, r.Trials, r.Low, r.High,
                    two.BudgetChance, two.P50 }, snapshot = new { benchmark.Successes, benchmark.Trials, benchmark.Seed } },
                    new JsonSerializerOptions { WriteIndented = true }));
            CaptureUi(output, Check);
            return 0;
        }
        catch (Exception ex)
        {
            Record("FAIL " + ex);
            return 1;
        }
    }
}
