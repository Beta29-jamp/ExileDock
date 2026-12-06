using System.Collections.Immutable;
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
using ExileCore.Core.Advisor;
using ExileCore.Core.Gear;

/// <summary>Advisor checks against the original PoB2 runtime.</summary>
internal static class AdvisorRuntimeTests
{
    private static int _passes, _failures;
    private static readonly Encoding Utf8 = new UTF8Encoding(true);

    private static void Check(bool condition, string label)
    {
        if (condition) _passes++; else _failures++;
        Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
    }

    private static string Rare(string name, string baseType, params string[] mods) =>
        $"Rarity: RARE\n{name}\n{baseType}\nImplicits: 0" + string.Concat(mods.Select(m => "\n" + m));

    private static readonly string Staff = Rare("Ember Pole", "Ashen Staff", "120% increased Spell Damage");
    private static readonly string Mind = Rare("Mind Loop", "Iron Ring", "+60 to Intelligence");
    private static readonly string Quench = Rare("Quench Strap", "Rawhide Belt", "+30% to Fire Resistance");

    private static HubBuild ReadBuild(string library, string name)
    {
        var model = HubPob.Import(File.ReadAllText(Path.Combine(library, name + ".xml"))).Build!;
        model.Name = name;
        return model;
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

    private static string[] Different(Calculation a, Calculation b) => a.Metrics.Keys.Intersect(b.Metrics.Keys)
        .Where(k => !Near(a.Metrics[k], b.Metrics[k])).ToArray();

    private static GearCandidate Item(string raw, string slot) =>
        new(GearCandidate.Key(raw)[..12], raw.Split('\n')[1], raw, [slot], 0m, Ownership.Owned, "fixture");

    private static AdvisorSettings Small(int calculations) => AdvisorSettings.For(AdvisorMode.Quick) with
        { Calculations = calculations, GlobalCalculations = calculations / 5, SupportSets = 20, PassiveCandidates = 10, RespecCandidates = 4 };

    internal static async Task<int> Core(string runtimePath, string library, string output)
    {
        Directory.CreateDirectory(output);
        var runtime = new PobRuntime(runtimePath);
        var service = new BuildComparisonService(runtime);
        var model = ReadBuild(library, "B-spell");
        var untouched = JsonSerializer.Serialize(model);
        var start = ImmutableBuild.Capture(model);
        var evaluator = new PobAdvisorEvaluator(service, start);
        var facts = await evaluator.FactsAsync(default);
        Check(facts.Skill == "Fireball" && facts.Profile.MainGroup == 1 && facts.Profile.Supports!.Count > 50 &&
              facts.Profile.Type("Spell") && facts.Profile.BossChoices!.Contains("Pinnacle") && facts.Metrics.Count > 100,
            $"profile: {facts.Skill}, {facts.Profile.Supports!.Count} compatible supports, {facts.Metrics.Count} metrics");
        Check(facts.Blocking.Any(b => b.StartsWith("Int")) &&
              HealthAnalyzer.Analyze(facts, new()).Any(i => i.Id == "REQ-Int" && i.Severity == Severity.Critical),
            "A the engine's unmet Intelligence requirement is a critical issue: " + string.Join("; ", facts.Blocking));

        // A tree with allocated nodes, for respec checks.
        var nodes = await evaluator.NodesAsync(5, default);
        var targets = nodes.Where(n => n.Kind == "Notable").OrderBy(n => n.Path.Count).ThenBy(n => n.Id).Take(2).ToArray();
        var grown = await evaluator.CalculateAsync(Modification.Allocate(targets.Select(t => t.Id).ToArray()), default);
        Check(grown.Error is null && grown.Points.Normal > 0, $"passive paths allocate through PoB2: {grown.Points.Normal} points");
        var treeBasis = ImmutableBuild.FromXml(start.BuildId, start.Name, grown.Xml!);
        var tree = new PobAdvisorEvaluator(service, treeBasis);
        var treeFacts = await tree.FactsAsync(default);
        Check(treeFacts.Profile.Leaves!.Count > 0 && treeFacts.Profile.Progress is { Used: > 0 },
            $"profile of an allocated tree: {treeFacts.Profile.Leaves!.Count} removable end nodes, used {treeFacts.Profile.Progress!.Used}");

        var support = Supports.Candidates(treeFacts.Profile);
        var next = (await tree.NodesAsync(4, default)).Where(n => n.Kind == "Notable").OrderBy(n => n.Path.Count).ThenBy(n => n.Id).First();
        var group = treeFacts.Profile.MainGroup;
        var gems = Modification.Of(new GemEdit(group, 2, support[0].Key, support[0].Level), new GemEdit(group, 3, support[1].Key, support[1].Level));
        var changes = new (string Name, Modification Change)[]
        {
            ("baseline", Modification.None), ("supports", gems), ("passive", Modification.Allocate(next.Id)),
            ("respec", Modification.Deallocate(treeFacts.Profile.Leaves[0].Id)),
            ("equipment", Modification.Equip("Weapon 1", Staff)),
            ("config", Modification.Configure(new ConfigEdit("enemyIsBoss", "None"))),
            ("probe", Modification.Configure(new ConfigEdit("customMods", "10% increased Damage"))),
            ("combined", gems.Merge(Modification.Allocate(next.Id))!.Merge(Modification.Equip("Ring 1", Mind))!)
        };
        var isolated = new Dictionary<string, Calculation>();
        foreach (var (name, change) in changes) isolated[name] = await tree.CalculateAsync(change, default);
        Check(isolated.Values.All(c => c.Error is null), "all change kinds calculate: " +
            string.Join(" | ", isolated.Where(c => c.Value.Error is not null).Select(c => c.Key + ": " + c.Value.Error)));
        var screened = await tree.ScreenAsync(changes.Skip(1).Select(c => c.Change).ToArray(), default);
        var mismatched = changes.Skip(1).Select((c, i) => (c.Name, Keys: Different(isolated[c.Name], screened[i]),
            Blocking: !isolated[c.Name].Blocking.SequenceEqual(screened[i].Blocking), screened[i].Error))
            .Where(x => x.Keys.Length > 0 || x.Blocking || x.Error is not null).ToArray();
        Check(mismatched.Length == 0 && screened.All(s => s.Metrics.Count >= 30),
            "C batch pre-selection equals the isolated calculation for every change kind: " +
            string.Join(" | ", mismatched.Select(m => m.Name + " " + string.Join(",", m.Keys.Take(4)) + m.Error)));
        var baseDps = isolated["baseline"].Metric("CombinedDPS")!.Value;
        Check(isolated["supports"].Metric("CombinedDPS") != baseDps && isolated["equipment"].Metric("CombinedDPS") > baseDps &&
              isolated["config"].Metric("CombinedDPS") != baseDps && isolated["probe"].Metric("CombinedDPS") > baseDps,
            $"changes really act: supports {isolated["supports"].Metric("CombinedDPS"):0.##}, staff {isolated["equipment"].Metric("CombinedDPS"):0.##}, base {baseDps:0.##}");
        Check(isolated["respec"].Points.Normal < isolated["baseline"].Points.Normal && isolated["respec"].Removed!.Count > 0,
            $"respec removes nodes: {isolated["baseline"].Points.Normal} → {isolated["respec"].Points.Normal}");
        Check(isolated["combined"].Blocking.All(b => !b.StartsWith("Int") || isolated["baseline"].Blocking.Contains(b)) ||
              isolated["combined"].Metric("Int") > isolated["baseline"].Metric("Int"), "I an item with Intelligence raises the attribute in the combined change");

        // Support applicability is the engine's own answer.
        var other = await new PobAdvisorEvaluator(service, ImmutableBuild.Capture(ReadBuild(library, "L-melee"))).FactsAsync(default);
        var foreign = other.Profile.Supports!.FirstOrDefault(s => facts.Profile.Supports!.All(x => x.EffectId != s.EffectId));
        if (foreign is null) Check(false, "no support exclusive to the melee build was found");
        else
        {
            var wrong = await evaluator.CalculateAsync(Modification.Of(new GemEdit(group, 2, foreign.Key, foreign.Level)), default);
            Check(wrong.Error is not null || wrong.UnusedGems!.Count > 0,
                $"D an incompatible support ({foreign.Name}) is reported as not applied");
        }
        var right = await tree.CalculateAsync(Modification.Of(new GemEdit(group, 2, support[0].Key, support[0].Level)), default);
        Check(right.UnusedGems!.Count == 0, $"D a compatible support ({support[0].Name}) is applied to the main skill");

        // Preview isolation, apply equals preview, saved variant.
        var again = await new PobAdvisorEvaluator(new BuildComparisonService(runtime), treeBasis).CalculateAsync(Modification.None, default);
        Check(Different(again, isolated["baseline"]).Length == 0 && JsonSerializer.Serialize(model) == untouched &&
              ImmutableBuild.Capture(model).Hash == start.Hash, "R previews leave the baseline and the stored build unchanged");

        var parity = Path.Combine(output, "parity-fixtures");
        Directory.CreateDirectory(parity);
        var expected = new Dictionary<string, IReadOnlyDictionary<string, double>>();
        void Parity(string name, string xml, IReadOnlyDictionary<string, double> metrics)
        {
            File.WriteAllText(Path.Combine(parity, name + ".xml"), xml);
            expected[name] = PobGearEvaluator.Metrics.Where(metrics.ContainsKey).ToDictionary(k => k, k => metrics[k]);
        }
        foreach (var name in new[] { "supports", "passive", "respec", "equipment", "combined" })
        {
            var change = changes.Single(c => c.Name == name).Change;
            var preview = await service.CompareAsync(treeBasis, treeBasis, PobAdvisorEvaluator.Request(treeBasis.Xml, change),
                name, new OptimizationProfile(Points: 1000), false, true, default);
            Parity(name, preview.Candidate.Xml, isolated[name].Metrics);
            var reloaded = await new PobAdvisorEvaluator(service, preview.Candidate).CalculateAsync(Modification.None, default);
            Check(Different(isolated[name], reloaded).Length == 0, $"E {name}: PoB2 recalculates the saved candidate identically");
            var state = AdvisorApply.State(treeBasis, preview, !change.Equipment.IsEmpty, "Advisor " + name);
            var differences = await AdvisorApply.MismatchesAsync(service, state, preview.B, null, default);
            Check(differences.Count == 0, $"W {name}: applied build equals the preview " + string.Join(",", differences.Take(6)));
            var file = Path.Combine(output, $"variant-{name}.json");
            File.Delete(file);
            var store = new HubBuildStore(file);
            var variant = HubBuildStore.NewBuild();
            preview.Candidate.ApplyTo(variant);
            store.Builds.Add(variant);
            store.Save();
            store.Load();
            var saved = await new PobAdvisorEvaluator(service, ImmutableBuild.Capture(store.Builds[^1]))
                .CalculateAsync(Modification.None, default);
            var drift = new[] { "CombinedDPS", "TotalEHP", "Life", "Str", "Int", "FireResist" }
                .Where(k => !Near(saved.Metric(k) ?? double.NaN, isolated[name].Metric(k) ?? double.NaN)).ToArray();
            Check(drift.Length == 0, $"X {name}: saved variant survives reload " + string.Join(",", drift));
            if (name == "equipment")
            {
                var restored = HubBuildStore.NewBuild();
                state.ApplyTo(restored);
                Check(HubPob.ItemSets(restored).Count >= 2, "equipment advice keeps the previous item set");
            }
        }
        Parity("baseline", treeBasis.Xml, isolated["baseline"].Metrics);
        File.WriteAllText(Path.Combine(output, "parity-expected.json"), JsonSerializer.Serialize(expected));

        // A full analysis: every advised value must come back from a fresh, independent calculation.
        var goals = new AdvisorGoals(FreePoints: 3, MaxRespec: 2, SupportSockets: 3, ElementalResist: 0);
        var request = new AnalysisRequest(treeFacts, goals, AdvisorSettings.For(AdvisorMode.Quick),
            [Item(Staff, "Weapon 1"), Item(Mind, "Ring 1"), Item(Quench, "Belt")]);
        var report = await new AdvisorEngine(tree, tree).RunAsync(request);
        Check(report.Stages.All(s => s.State is StageState.Done or StageState.Partial) && report.Recommendations.Count > 0,
            "full analysis: " + string.Join(" · ", report.Stages.Select(s => $"{s.Stage} {s.State}")));
        var fresh = new PobAdvisorEvaluator(new BuildComparisonService(runtime), treeBasis);
        var wrongValues = new List<string>();
        foreach (var advice in report.Recommendations.Take(8))
        {
            var recalculated = await fresh.CalculateAsync(advice.Change, default);
            wrongValues.AddRange(advice.Deltas.Where(d => d.After is double v && !d.Metric.StartsWith("Advisor.") &&
                !Near(v, recalculated.Metric(d.Metric) ?? double.NaN)).Select(d => advice.Id + " " + d.Metric));
        }
        Check(wrongValues.Count == 0, "C advised values equal fresh independent calculations " + string.Join(", ", wrongValues.Take(5)));
        var feasible = report.Recommendations.Where(r => r.Feasible).ToArray();
        Check(feasible.Length > 0 && feasible.All(r => r.Points <= 3 && r.Respec <= 2 && r.Change.Config.IsEmpty),
            $"G H feasible advice stays inside the limits: {feasible.Length} of {report.Recommendations.Count}");
        Check(report.Supports is { Sets.Count: > 0 } && report.Supports.Sets[0].Result.Metric("CombinedDPS") > baseDps,
            "E F support sets improve the real skill: " + string.Join(", ", report.Supports?.Sets.FirstOrDefault()?.Names ?? []));
        Check(report.Recommendations.Any(r => r.Change.Equipment.Length > 0 && (r.Change.Gems.Length > 0 || r.Change.Nodes.Length > 0)),
            "J2 K cross-system advice combines equipment with gems or passives");
        Check(report.Roadmaps.Count > 0, "P a step by step plan is built: " +
            string.Join(" | ", report.Roadmaps.Select(p => $"{p.Name}: {p.Steps.Count}{(p.SafeEveryStep ? "" : " !")}")));
        if (feasible.FirstOrDefault() is { } top)
        {
            var preview = await service.CompareAsync(treeBasis, treeBasis, PobAdvisorEvaluator.Request(treeBasis.Xml, top.Change),
                top.Id, new OptimizationProfile(Points: 1000), false, true, default);
            var state = AdvisorApply.State(treeBasis, preview, !top.Change.Equipment.IsEmpty, top.Title);
            var differences = await AdvisorApply.MismatchesAsync(service, state, preview.B, null, default);
            Check(differences.Count == 0 && preview.CanApply, "W the best recommendation can be applied exactly " +
                string.Join(",", differences.Take(6)));
        }
        var examples = Path.Combine(output, "examples");
        Directory.CreateDirectory(examples);
        void Export(string name, AdvisorReport result, ImmutableBuild basis)
        {
            var record = AdvisorRecord.From(result, basis.BuildId, name, PobAdvisorEvaluator.DataVersion);
            File.WriteAllText(Path.Combine(examples, name + ".md"), AdvisorExport.Write(record, "md"), Utf8);
        }
        Export("B-spell-with-tree", report, treeBasis);

        // Other archetypes with a small limit: no analyzer may fail.
        foreach (var name in new[] { "A-attack", "C-critical", "E-dot", "F-minion", "H-full-dps", "I-defences", "K-bow", "L-melee", "M-poison", "P-enemy", "R-config-set" })
        {
            var basis = ImmutableBuild.Capture(ReadBuild(library, name));
            var engine = new PobAdvisorEvaluator(service, basis);
            try
            {
                var known = await engine.FactsAsync(default);
                var result = await new AdvisorEngine(engine, engine).RunAsync(new(known,
                    new AdvisorGoals(FreePoints: 2, DpsMetric: name == "H-full-dps" ? "FullDPS" : "CombinedDPS"), Small(70), []));
                var failed = result.Stages.Where(s => s.State == StageState.Failed).ToArray();
                Check(failed.Length == 0 && result.Archetype.Count > 0,
                    $"{name}: {known.Skill} · {string.Join(", ", result.Archetype.Take(4).Select(t => t.Name))} · " +
                    $"conditions {result.ConfigEffects.Count} · advice {result.Recommendations.Count} " +
                    string.Join(" | ", failed.Select(f => f.Stage + ": " + f.Message)));
                Export(name, result, basis);
            }
            catch (Exception ex) { Check(false, name + ": " + ex.Message); }
        }

        // A real configuration condition.
        var conditional = ReadBuild(library, "B-spell");
        var conditionXml = (await evaluator.CalculateAsync(Modification.Configure(
            new ConfigEdit("conditionEnemyShocked", Flag: true)), default)).Xml!;
        var shocked = ImmutableBuild.FromXml(conditional.Id, "shocked", conditionXml);
        var audit = new PobAdvisorEvaluator(service, shocked);
        var audited = await new AdvisorEngine(audit, audit).RunAsync(new(await audit.FactsAsync(default), new(), Small(60), []));
        var effect = audited.ConfigEffects.FirstOrDefault(c => c.Name == "conditionEnemyShocked");
        Check(effect is { DpsShare: > 0 } && audited.Recommendations.All(r => r.Status != Verification.Verified && r.Change.Config.IsEmpty),
            $"J Z the audit measures a real condition: shocked enemy contributes {effect?.DpsShare:0.#}% and is never advised");
        var scenarios = audited.Scenarios.Where(s => s.Result is not null).ToDictionary(s => s.Scenario.Name, s => s.Result!.Metric("CombinedDPS"));
        Check(scenarios["Без условных баффов"] < scenarios["Текущая конфигурация"] && scenarios.Values.Distinct().Count() >= 3,
            "K real scenarios differ and are calculated separately: " + string.Join(", ", scenarios.Select(s => $"{s.Key} {s.Value:0.#}")));

        // Cancellation releases engine processes.
        await Task.Delay(300);
        var before = Process.GetProcessesByName("luajit").Length;
        using (var cancel = new CancellationTokenSource())
        {
            var engine = new PobAdvisorEvaluator(new BuildComparisonService(runtime), treeBasis);
            var running = new AdvisorEngine(engine, engine).RunAsync(request with { Settings = AdvisorSettings.For(AdvisorMode.Deep) }, null, cancel.Token);
            cancel.CancelAfter(6000);
            var watch = Stopwatch.StartNew();
            var stopped = await running;
            var latency = watch.ElapsedMilliseconds - 6000;
            await Task.Delay(500);
            Check(stopped.Stats!.Cancelled && latency < 3000 && Process.GetProcessesByName("luajit").Length <= before &&
                  stopped.Issues.Count > 0, $"T cancellation: latency {latency} ms, {stopped.Stats.Calculations} calculations kept, no LuaJIT left");
        }
        Check(JsonSerializer.Serialize(model) == untouched, "the source build is unchanged after every analysis");

        Console.WriteLine($"Build advisor runtime: {_passes} passed, {_failures} failed.");
        File.WriteAllText(Path.Combine(output, "runtime-summary.txt"), $"{_passes} passed, {_failures} failed\n{service.Diagnostics}\n", Utf8);
        return _failures == 0 ? 0 : 1;
    }

    private static class Supports
    {
        public static IReadOnlyList<SupportOption> Candidates(BuildProfile profile)
        {
            var found = SupportOptimizer.Candidates(profile, new());
            string[] preferred = ["Fire Penetration II", "Extraction"];
            var chosen = preferred.Select(n => found.FirstOrDefault(s => s.Name == n)).OfType<SupportOption>().ToList();
            return chosen.Count == 2 ? chosen : found.Take(2).ToArray();
        }
    }

    /// <summary>The desktop and direct LuaJIT observations must equal what the advisor reported.</summary>
    internal static int Parity(string work, string expectedFile, string report)
    {
        var expected = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, double>>>(File.ReadAllText(expectedFile))!;
        var text = new StringBuilder("# Паритет Build Advisor\n\nA — оригинальный PoB2 Desktop 0.23.1, B — прямой LuaJIT, " +
            "C — расчёт кандидата советником (операция modify), D — Preview, E — применённый и сохранённый билд. " +
            "D и E сравниваются с C в тестах `AdvisorRuntime` (проверки E, W, X).\n\n" +
            "| Изменение | A: Desktop = C | B: LuaJIT = C |\n|---|---|---|\n");
        var references = new[] { "desktop", "direct" }.Where(r => Directory.Exists(Path.Combine(work, r))).ToArray();
        Check(references.Contains("direct"), "direct LuaJIT reference is present");
        if (!references.Contains("desktop")) text.AppendLine("\nDesktop-эталон отсутствует: проверка ограничена.\n");
        foreach (var (name, metrics) in expected.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var cells = new List<string>();
            foreach (var reference in new[] { "desktop", "direct" })
            {
                var file = Path.Combine(work, reference, name + ".json");
                if (!File.Exists(file))
                {
                    if (references.Contains(reference)) Check(false, $"{reference} result for {name} is missing");
                    cells.Add("N/A");
                    continue;
                }
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var outputs = json.RootElement.GetProperty("Main").GetProperty("Player").GetProperty("Outputs");
                var matched = 0;
                var mismatched = new List<string>();
                foreach (var (key, value) in metrics.Where(m => !m.Key.StartsWith("Minion.", StringComparison.Ordinal)))
                    if (outputs.TryGetProperty(key, out var actual) && actual.ValueKind == JsonValueKind.Number && Near(actual.GetDouble(), value)) matched++;
                    else mismatched.Add(key);
                Check(mismatched.Count == 0 && matched >= 20, $"{reference} parity {name}: {matched} metrics, mismatched [{string.Join(", ", mismatched)}]");
                cells.Add(mismatched.Count == 0 ? $"{matched} из {matched}" : $"расхождения: {string.Join(", ", mismatched)}");
            }
            text.AppendLine($"| {name} | {cells[0]} | {cells[1]} |");
        }
        File.WriteAllText(report, text.ToString(), Utf8);
        Console.WriteLine($"Advisor parity: {_passes} passed, {_failures} failed.");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Real timings of the modes on one build with an allocated tree.</summary>
    internal static async Task<int> Bench(string runtimePath, string library, string output, string modes)
    {
        Directory.CreateDirectory(output);
        var runtime = new PobRuntime(runtimePath);
        var text = new StringBuilder("# Производительность Build Advisor\n\nFireball с выделенными узлами, 3 гнезда поддержки, " +
            "3 свободных очка, перераспределение 2, три своих предмета. Один фоновый worker планировщика.\n\n" +
            "| Режим | Лимит | Расчётов | Пакетных | Общий поиск | Время | Первая рекомендация | Расхождения пакет/отдельно | Рекомендаций | CPU ExileDock |\n" +
            "|---|---|---|---|---|---|---|---|---|---|\n");
        var details = new StringBuilder();
        foreach (var mode in modes.Split(',').Select(m => Enum.Parse<AdvisorMode>(m, true)))
        {
            var service = new BuildComparisonService(runtime);
            var start = ImmutableBuild.Capture(ReadBuild(library, "B-spell"));
            var seed = new PobAdvisorEvaluator(service, start);
            var targets = (await seed.NodesAsync(5, default)).Where(n => n.Kind == "Notable")
                .OrderBy(n => n.Path.Count).ThenBy(n => n.Id).Take(2).Select(n => n.Id).ToArray();
            var basis = ImmutableBuild.FromXml(start.BuildId, start.Name,
                (await seed.CalculateAsync(Modification.Allocate(targets), default)).Xml!);
            var evaluator = new PobAdvisorEvaluator(new BuildComparisonService(runtime), basis);
            var facts = await evaluator.FactsAsync(default);
            var settings = AdvisorSettings.For(mode);
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            var report = await new AdvisorEngine(evaluator, evaluator).RunAsync(new(facts,
                new(FreePoints: 3, MaxRespec: 2, SupportSockets: 3), settings,
                [Item(Staff, "Weapon 1"), Item(Mind, "Ring 1"), Item(Quench, "Belt")]));
            var own = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds;
            var s = report.Stats!;
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {mode} | {settings.Calculations} | {s.Calculations} | {s.Screened} | {s.GlobalCalculations} | {s.Seconds:0} с | {s.FirstRecommendationSeconds:0} с | {s.ScreenMismatches} | {report.Recommendations.Count} | {own:0.0} с |"));
            details.AppendLine($"\n## {mode}\n");
            foreach (var stage in report.Stages)
                details.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"- {stage.Stage}: {stage.State}, расчётов {stage.Calculations}, {stage.Seconds:0.0} с"));
            if (report.Recommendations.FirstOrDefault() is { } top)
                details.AppendLine($"- Лучшая рекомендация: {top.Title}");
            Check(report.Stages.All(x => x.State != StageState.Failed), $"benchmark {mode}: {s.Calculations} calculations in {s.Seconds:0} s");
        }
        text.Append(details);
        text.AppendLine("\nИзмерения одного компьютера и одной задачи. Расчёт «пакетный» — несколько кандидатов в одном процессе LuaJIT; " +
            "каждая показанная рекомендация дополнительно рассчитана отдельным процессом.");
        File.WriteAllText(Path.Combine(output, "Advisor-Performance.md"), text.ToString(), Utf8);
        Console.WriteLine(text);
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>Imported user builds from an isolated copy of a build store.</summary>
    internal static async Task<int> Imported(string runtimePath, string storeFile, string output)
    {
        Directory.CreateDirectory(output);
        var service = new BuildComparisonService(new PobRuntime(runtimePath));
        var store = new HubBuildStore(storeFile);
        store.Load();
        var index = 0;
        var tree = await HubTreeService.LoadAsync();
        var summary = new StringBuilder("# Импортированные билды\n\n| № | Умение | Метрик | Совместимых камней | Рекомендаций | Расхождения | Этапы с ошибкой | Время |\n|---|---|---|---|---|---|---|---|\n");
        foreach (var build in store.Builds.Where(b => !string.IsNullOrWhiteSpace(b.PobSourceXml)).Take(4))
        {
            index++;
            try
            {
                var original = JsonSerializer.Serialize(build);
                var basis = ImmutableBuild.Capture(build, tree);
                var evaluator = new PobAdvisorEvaluator(service, basis);
                var facts = await evaluator.FactsAsync(default);
                var report = await new AdvisorEngine(evaluator, evaluator).RunAsync(new(facts,
                    new AdvisorGoals(FreePoints: 2, MaxRespec: 2), Small(110), []));
                var failed = report.Stages.Count(s => s.State == StageState.Failed);
                Check(failed == 0 && JsonSerializer.Serialize(build) == original,
                    $"imported build {index}: {facts.Skill}, {report.Recommendations.Count} recommendations, build unchanged " +
                    string.Join(" | ", report.Stages.Where(s => s.State == StageState.Failed).Select(s => s.Stage + ": " + s.Message)));
                if (report.Recommendations.FirstOrDefault(r => r.Feasible) is { } top)
                {
                    var preview = await service.CompareAsync(basis, basis, PobAdvisorEvaluator.Request(basis.Xml, top.Change),
                        top.Id, new OptimizationProfile(Points: 1000), false, true, default);
                    var state = AdvisorApply.State(basis, preview, !top.Change.Equipment.IsEmpty, top.Title);
                    var differences = await AdvisorApply.MismatchesAsync(service, state, preview.B, tree, default);
                    Check(differences.Count == 0, $"imported build {index}: applying the best advice reproduces the preview " +
                        string.Join(",", differences.Take(8)));
                }
                summary.AppendLine($"| {index} | {facts.Skill} | {facts.Metrics.Count} | {facts.Profile.Supports?.Count} | {report.Recommendations.Count} | " +
                    $"{report.Stats!.ScreenMismatches} | {failed} | {report.Stats.Seconds:0} с |");
            }
            catch (Exception ex) { Check(false, $"imported build {index}: {ex.Message}"); }
        }
        File.WriteAllText(Path.Combine(output, "Advisor-Imported-Builds.md"), summary.ToString(), Utf8);
        Console.WriteLine($"Build advisor imported: {_passes} passed, {_failures} failed.");
        return _failures == 0 && index > 0 ? 0 : 1;
    }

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
                    view = new HubBuildView(store, new PobRuntime(runtime))
                        { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0B, 0x0F, 0x16)) };
                    window = new Window { Title = "Build Advisor verification", Width = 1330, Height = 1000, Content = view, Background = Brushes.Black };
                    window.Show();
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Fireball", 30);
                    ((RadioButton)view.FindName("AdvisorTab")).IsChecked = true;
                    var panel = (AdvisorView)view.FindName("AdvisorPanel");
                    panel.HistoryFile = Path.Combine(output, "advisor-history.json");
                    File.Delete(panel.HistoryFile);
                    T Control<T>(string name) => (T)(object)panel.FindName(name);
                    await Until(() => Control<Button>("RunButton").IsEnabled, 20);
                    Check(((FrameworkElement)panel).IsVisible, "UI advisor tab opens with the current build");
                    Control<TextBox>("FreePoints").Text = "3";
                    Control<TextBox>("Sockets").Text = "3";
                    Control<TextBox>("GoalResist").Text = "bad";
                    await panel.RunAsync();
                    Check(panel.Record is null && Control<TextBlock>("Status").Text.Contains("Не число"), "UI a wrong goal is explained, nothing runs");
                    Control<TextBox>("GoalResist").Text = "";
                    var responsive = 0;
                    var gap = TimeSpan.Zero;
                    var clock = Stopwatch.StartNew();
                    var last = clock.Elapsed;
                    var pulse = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
                    pulse.Tick += (_, _) => { responsive++; if (clock.Elapsed - last > gap) gap = clock.Elapsed - last; last = clock.Elapsed; };
                    var original = ImmutableBuild.Capture(store.Builds[0]).Hash;
                    pulse.Start();
                    var running = panel.RunAsync();
                    await Until(() => panel.Record is { Scenarios.Count: > 0 } && panel.Busy, 90);
                    Check(Control<TextBlock>("Status").Text.Contains("Расчётов") && Control<Button>("CancelButton").IsEnabled,
                        "UI shows partial results with real counters while running");
                    await running;
                    pulse.Stop();
                    var record = panel.Record!;
                    Check(panel.LastError is null && record.Recommendations.Count > 0, "UI analysis finishes: " + Control<TextBlock>("Status").Text.Replace("\n", " "));
                    Check(responsive > 20 && gap < TimeSpan.FromSeconds(2), $"UI stays responsive during the analysis (max dispatcher gap {gap.TotalMilliseconds:F0} ms)");
                    Check(ImmutableBuild.Capture(store.Builds[0]).Hash == original, "UI analysis does not change the build");
                    foreach (var section in new[] { "overview", "problems", "offence", "defence", "skills", "passives", "equipment", "config", "plan", "history" })
                    {
                        panel.Show(section);
                        await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                        Check(panel.RowCount > 0, $"UI section {section}: {panel.RowCount} rows");
                        if (section is "overview" or "problems" or "skills" or "plan")
                        {
                            panel.SelectRow((_, tag) => section == "problems" ? tag is BuildIssue : tag is TrackedRecommendation);
                            await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                            Save(view, Path.Combine(output, $"Advisor-{section}.png"));
                        }
                    }
                    panel.Show("overview");
                    Check(panel.SelectRow((_, tag) => tag is TrackedRecommendation { Recommendation.Feasible: true }), "UI a recommendation can be selected");
                    var chosen = record.Recommendations.First(t => t.Recommendation.Feasible).Recommendation;
                    var detail = Control<TextBox>("Detail").Text;
                    Check(detail.Contains("Что сделать") && detail.Contains("Почему") && detail.Contains("Как проверить") && detail.Contains("Зависимости") == chosen.Dependencies.Count > 0,
                        "UI the detail panel explains the recommendation");
                    Button? Action(string label) => Control<WrapPanel>("Actions").Children.OfType<Button>().FirstOrDefault(b => (string)b.Content == label);
                    Check(Action("Предпросмотр") is { IsEnabled: true } && Action("Применить…") is { IsEnabled: false },
                        "UI applying needs a preview first");
                    await panel.PreviewAsync(chosen.Change, chosen.Id);
                    await Until(() => !panel.PreviewBusy, 60);
                    Check(panel.Comparison is not null && Control<TextBox>("Detail").Text.Contains("ПРЕДПРОСМОТР") &&
                          Control<TextBox>("Detail").Text.Contains("Расчёты:") && Action("Применить…") is { IsEnabled: true },
                        "UI preview shows the whole change and the Calcs differences: " + Control<TextBlock>("Status").Text);
                    Check(ImmutableBuild.Capture(store.Builds[0]).Hash == original, "UI preview does not change the build");
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Check(Control<WrapPanel>("Actions").Children.OfType<Button>().Count(b => b.IsVisible && b.ActualWidth > 20) >= 5,
                        "UI the actions of a previewed recommendation are on screen");
                    Save(view, Path.Combine(output, "Advisor-preview.png"));
                    var count = store.Builds.Count;
                    panel.SaveVariant!(panel.Comparison!);
                    Check(store.Builds.Count == count + 1 && ImmutableBuild.Capture(store.Builds[0]).Hash == original,
                        "UI save as variant adds a build and keeps the original");
                    panel.Track(chosen.Id, TrackingState.Planned);
                    panel.Show("plan");
                    Check(panel.RowTitles.Any(t => t == "Ваш план"), "UI the plan lists the chosen recommendation");

                    var asked = 0;
                    view.ConfirmAdvisor = _ => { asked++; return false; };
                    panel.Show("overview");
                    panel.SelectRow((_, tag) => tag is TrackedRecommendation t && t.Recommendation.Id == chosen.Id);
                    await panel.ApplyAsync(chosen.Change, chosen.Id);
                    Check(asked == 1 && ImmutableBuild.Capture(store.Builds[0]).Hash == original,
                        "UI declining the confirmation changes nothing: " + Control<TextBlock>("Status").Text);
                    view.ConfirmAdvisor = _ => true;
                    count = store.Builds.Count;
                    var expectedDps = chosen.Deltas.FirstOrDefault(d => d.Metric == "CombinedDPS")?.After;
                    await panel.ApplyAsync(chosen.Change, chosen.Id);
                    Check(Control<TextBlock>("Status").Text.StartsWith("Изменение применено") && store.Builds.Count == count + 1 &&
                          store.Builds[^1].Name.Contains("до советника") && ImmutableBuild.Capture(store.Builds[0]).Hash != original,
                        "UI confirmed apply keeps a copy and changes the build: " + Control<TextBlock>("Status").Text);
                    if (expectedDps is double dps)
                    {
                        await Until(() => view.LastTrace?.Parsed is not null && Control<Button>("RunButton").IsEnabled, 40);
                        var after = await new PobAdvisorEvaluator(new BuildComparisonService(new PobRuntime(runtime)),
                            ImmutableBuild.Capture(store.Builds[0])).CalculateAsync(Modification.None, default);
                        Check(Near(after.Metric("CombinedDPS")!.Value, dps), $"W applied DPS equals the advised value {dps:0.###}");
                    }
                    await Until(() => view.LastTrace?.Parsed is not null && Control<Border>("StaleBanner").IsVisible, 40);
                    panel.Show("overview");
                    panel.SelectRow((_, tag) => tag is TrackedRecommendation);
                    Check(Action("Предпросмотр") is { IsEnabled: false }, "S after applying, the old analysis is marked stale and cannot be used");
                    var history = AdvisorHistory.Read(panel.HistoryFile);
                    Check(history.Count == 1 && history[0].Recommendations.Any(t => t.State == TrackingState.Done), "UI history records the applied step");
                    panel.Duplicate(history[0]);
                    Check(AdvisorHistory.Read(panel.HistoryFile).Count == 2, "UI history duplicate");
                    foreach (var format in AdvisorExport.Formats) panel.Export(history[0], Path.Combine(output, "export." + format));
                    Check(AdvisorExport.Formats.All(f => new FileInfo(Path.Combine(output, "export." + f)).Length > 200), "UI export writes all five formats");
                    panel.Open(AdvisorHistory.Read(panel.HistoryFile).Last());
                    Check(panel.Record!.Recommendations.Count > 0 && Control<Border>("StaleBanner").Visibility == Visibility.Visible,
                        "UI a saved analysis opens and says it is stale");
                    panel.Show("history");
                    Save(view, Path.Combine(output, "Advisor-history.png"));
                    var recalculating = panel.Recalculate(history[0]);
                    await Task.Delay(2500);
                    panel.Stop();
                    await recalculating;
                    Check(!panel.Busy && Control<TextBox>("FreePoints").Text == "3" && Control<TextBlock>("Status").Text.Contains("тмен"),
                        "UI recalculation restores the goals and can be cancelled: " + Control<TextBlock>("Status").Text.Replace("\n", " "));
                    panel.Delete(AdvisorHistory.Read(panel.HistoryFile)[0]);
                    panel.OpenTab!("smart-trade");
                    Check(((RadioButton)view.FindName("SmartTradeTab")).IsChecked == true, "UI opens Smart Trade from the advisor");
                    ((RadioButton)view.FindName("AdvisorTab")).IsChecked = true;
                    var picker = (ExileCore.App.Controls.ItemPicker)view.FindName("BuildPicker");
                    picker.SelectByName("K-bow", notify: true);
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Lightning Arrow" && Control<Button>("RunButton").IsEnabled, 40);
                    Check(panel.Record is null, "switching builds clears the shown analysis");
                    window.Width = 1100;
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Save(view, Path.Combine(output, "Advisor-narrow.png"));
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
        var finished = thread.Join(TimeSpan.FromMinutes(8));
        Console.WriteLine($"Build advisor UI: {_passes} passed, {_failures} failed.");
        return finished ? exit : 1;
    }


    private static void Save(FrameworkElement view, string file)
    {
        var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(file);
        encoder.Save(stream);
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
