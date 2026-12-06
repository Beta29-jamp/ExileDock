using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;

internal static class OptimizerTests
{
    private const string Ring = "Rarity: Rare\nOptimizer Test Ring\nGold Ring\nImplicits: 0\nAdds 100 to 200 Lightning Damage to Spells";
    private const string Staff = "Rarity: Rare\nOptimizer Test Staff\nVoltaic Staff\nImplicits: 0\n100% increased Spell Damage";
    private static readonly OptimizationProfile Profile = new(Points: 8, Limit: 36);

    internal static async Task<int> Run(string runtimePath, string fixtures, string directory, string mode)
    {
        Directory.CreateDirectory(directory);
        var log = Path.Combine(directory, "optimizer-" + mode + ".txt");
        File.WriteAllText(log, "");
        void Log(string message)
        {
            Console.WriteLine(message);
            File.AppendAllText(log, message + Environment.NewLine);
        }

        var source = await File.ReadAllTextAsync(Path.Combine(fixtures, "A-user-power-siphon.xml"));
        var attributes = await File.ReadAllTextAsync(Path.Combine(fixtures, "K-attribute-strength.xml"));
        var model = HubPob.Import(source).Build!;
        var basis = ImmutableBuild.Capture(model);
        var ranger = ImmutableBuild.Capture(HubPob.Import(attributes).Build!);
        var service = new BuildComparisonService(new PobRuntime(runtimePath));
        if (mode == "ui") return Ui(runtimePath, source, attributes, directory, Log);
        if (mode == "bench") return await Bench(service, basis, ranger, Log);

        var initial = ImmutableBuild.Digest(JsonSerializer.Serialize(model));
        var pointHash = basis.Hash;
        var timer = Stopwatch.StartNew();
        var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        var profile = Profile;
        async Task<OptimizerComparison> Compare(string name, ImmutableBuild original, OptimizerRequest request)
        {
            var result = await service.CompareAsync(original, original, request, name, profile, false, true, ct);
            SaveCase(directory, name, result.Candidate, result.B);
            Log($"{name} · DPS {Value(result.B, "CombinedDPS"):G12} · EHP {Value(result.B, "TotalEHP"):G12} · points {result.Points} · {result.ElapsedMs:F0} ms.");
            return result;
        }

        var normal = await service.RunAsync(new(basis.Xml), false, ct);
        SaveCase(directory, "00-user-baseline", basis, normal.Result);
        SaveCase(directory, "01-attribute-baseline", ranger, (await service.RunAsync(new(ranger.Xml), false, ct)).Result);
        Log($"Baseline {timer.Elapsed.TotalMilliseconds:F0} ms.");
        var slots = (await service.RunAsync(new(basis.Xml, "slots", Item: Ring), false, ct)).Result.Slots!;
        Require(slots.SequenceEqual(new[] { "Ring 1", "Ring 2" }), "Native ring slots");
        var ring = await Compare("A-ring-one", basis, new("", "item", Item: Ring, Slot: slots[0]));
        var otherRing = await Compare("H-ring-two", basis, new("", "item", Item: Ring, Slot: slots[1]));
        Require(Value(ring.B, "CombinedDPS") > Value(ring.A, "CombinedDPS") &&
            ring.Candidate.Hash != otherRing.Candidate.Hash && ring.Baseline.ConfigHash == ring.Candidate.ConfigHash,
            "Ring replacement, two original slots and unchanged configuration");
        var cached = await service.CompareAsync(basis, basis, new("", "item", Item: Ring, Slot: "Ring 1"), "cache",
            profile, false, true, ct);
        Require(cached.Candidate.Hash == ring.Candidate.Hash && service.Diagnostics.Contains("кэш"), "Cache stable");
        Log($"Warm ring repeat {cached.ElapsedMs:F2} ms.");
        var runeWeapon = model.Gear.Single(g => g.Slot == "Оружие").RawText;
        Require(runeWeapon.Contains("Rune:", StringComparison.Ordinal), "Actual main hand with runes");
        var weapon = await Compare("B-F-weapon-runes", basis, new("", "item",
            Item: runeWeapon + "\n100% increased Spell Damage\nAdds 200 to 250 Lightning Damage to Spells", Slot: "Weapon 1"));
        Require(Value(weapon.B, "CombinedDPS") > Value(weapon.A, "CombinedDPS") &&
            weapon.Candidate.Xml.Contains("Rune:", StringComparison.Ordinal), "Stronger weapon preserves rune text");

        var weaker = await Compare("C-remove-ring", basis, new("", "item", Slot: "Ring 1"));
        Require(new[] {"FireResist", "ColdResist", "LightningResist", "ChaosResist"}.Any(k => Value(weaker.B, k) <= Value(weaker.A, k)),
            "Remove ring defence comparison");
        var bad = await Compare("D-level-requirement", basis, new("", "item",
            Item: Ring.Replace("Implicits: 0", "LevelReq: 100\nImplicits: 0"), Slot: "Ring 2"));
        Require(!bad.CanApply && bad.B.Blocking.Except(bad.A.Blocking).Any(), "New original requirements block Apply");
        var heavy = await Compare("D-attribute-requirement", basis, new("", "item",
            Item: "Rarity: Normal\nGlorious Plate", Slot: "Body Armour"));
        Require(!heavy.CanApply && heavy.B.Blocking.Except(heavy.A.Blocking).Any(s => s.StartsWith("Str")),
            "Original attribute requirements block Apply");
        var twoHand = await Compare("E-two-handed", basis, new("", "item", Item: Staff, Slot: "Weapon 1"));
        Require(twoHand.Context.Any(s => s.Contains("Weapon 2", StringComparison.Ordinal)), "Native off-hand compatibility removes focus");
        var unique = model.Gear.Single(g => g.Slot == "Пояс").RawText;
        if (unique.Contains("Rarity: UNIQUE", StringComparison.OrdinalIgnoreCase))
            await Compare("G-unique-belt-to-normal", basis, new("", "item", Item: "Rarity: Normal\nUtility Belt", Slot: "Belt"));

        var current = model.Snapshot();
        Require(ImmutableBuild.Capture(current).Hash == pointHash, "Original stable hash before applying");
        ring.Candidate.ApplyTo(current);
        var applied = await service.RunAsync(new(ImmutableBuild.Capture(current).Xml), false, ct);
        Near(Value(ring.B, "CombinedDPS"), Value(applied.Result, "CombinedDPS"), "Applying the model matches exact preview");
        var differences = await service.BreakdownAsync(ring, ct);
        Require(differences.Count > 0 && differences.Any(d => d.Sources.Contains("Item:", StringComparison.Ordinal)), "Stage 9 native source diff");
        File.WriteAllText(Path.Combine(directory, "breakdown-difference.json"), JsonSerializer.Serialize(differences, new JsonSerializerOptions {WriteIndented = true}));

        var neighbor = await Compare("PA-adjacent", basis, new("", "passives", Nodes: [56703]));
        Require(neighbor.Added.Count == 1 && neighbor.Cost.Added == 1 && Value(neighbor.B, "CombinedDPS") > Value(neighbor.A, "CombinedDPS"), "Adjacent applied path");
        var condition = await service.CompareAsync(basis, basis, new("", "passives", Nodes: [56703]), "budget",
            profile with { Points = 0 }, false, true, ct);
        Require(!condition.CanApply && condition.Violations.Count > 0 && condition.Score is null, "Future path fails hard budget");
        var plan = (await service.RunAsync(new(ranger.Xml, "nodes", Budget: 5), false, ct)).Result;
        var route = plan.Nodes!.First(n => !n.Allocated && n.Paths.Count > 0 && n.Paths[0].Length is >= 2 and <= 4 &&
            n.Paths[0].Count(id => plan.Nodes!.Any(n => n.Id == id && n.Options.Count > 0)) >= 2);
        var expanded = await Compare("PB-PF-route", ranger, new("", "passives", Nodes: [route.Id], Budget: 5));
        Require(expanded.Added.Count >= 2 && expanded.Cost.Added > 1, "Full multi-node route");
        var refund = await Compare("PC-PD-dependent-removal", expanded.Candidate,
            new("", "passives", Nodes: [route.Paths[0][0]], Remove: true));
        Require(refund.Removed.Count > 1 && refund.Cost.Normal < 0, "Dependent removal uses native tree");
        var weaponPassive = await Compare("PI-weapon-passive", ranger, new("", "passives", Nodes: [15507], Mode: 2));
        Require(weaponPassive.Cost.Weapon2 > 0 && weaponPassive.Candidate.Xml.Contains("WeaponSet2", StringComparison.Ordinal), "Weapon-set allocation round trip");
        var widerPlan = (await service.RunAsync(new(ranger.Xml, "nodes", Budget: 22), false, ct)).Result;
        if (widerPlan.Nodes!.FirstOrDefault(n => !n.Allocated && n.Kind == "Keystone" && n.Paths.Count > 0) is { } keystone)
            await Compare("PG-keystone", ranger, new("", "passives", Nodes: [keystone.Id]));
        var ascPlan = (await service.RunAsync(new(basis.Xml, "nodes", Budget: 3), false, ct)).Result;
        if (ascPlan.Nodes!.FirstOrDefault(n => !n.Allocated && n.Ascendancy is not null && n.Paths.Count > 0) is { } asc)
            await Compare("PH-ascendancy", basis, new("", "passives", Nodes: [asc.Id]));
        var alternatePlan = (await service.RunAsync(new(ranger.Xml, "nodes", Nodes: [route.Id], Budget: 8, Alternatives: true), false, ct)).Result;
        if (alternatePlan.Nodes?.Single().Paths.Count > 1)
        {
            var alternative = await Compare("PE-alternative-route", ranger, new("", "passives", Nodes: [route.Id], Alternate: true));
            Require(alternative.Candidate.Hash != expanded.Candidate.Hash && alternative.Added.Contains(route.Id), "Distinct original alternate route");
        }
        else Log("Alternative root routing did not yield a second path for this fixture.");

        var dex = await Compare("AT-dexterity", ranger, new("", "passives", Nodes: [1140], Choices: [2]));
        var intellect = await Compare("AT-intelligence", dex.Candidate, new("", "passives", Nodes: [1140], Choices: [3]));
        var str = await Compare("AT-strength", intellect.Candidate, new("", "passives", Nodes: [1140], Choices: [1]));
        Require(dex.Cost.Added == 0 && Value(dex.B, "Dex") > Value(dex.A, "Dex") &&
            Value(intellect.B, "Int") > Value(intellect.A, "Int") && Value(str.B, "Str") > Value(str.A, "Str"), "Real native attribute choices");
        var alternateAttributes = (await service.RunAsync(new(expanded.Candidate.Xml, "nodes", Budget: 1), false, ct)).Result.Nodes!
            .Where(n => n.Allocated && n.Options.Count == 3).Take(2).ToList();
        Require(alternateAttributes.Count == 2, "Two allocated attribute nodes for exhaustive fixture");
        var ranking = new List<OptimizerComparison>();
        var exhaustive = Stopwatch.StartNew();
        var coordinateBasis = expanded.Candidate;
        for (var n = 1; n <= 3; n++)
        for (var m = 1; m <= 3; m++)
            ranking.Add(await service.CompareAsync(coordinateBasis, coordinateBasis,
                new("", "passives", Nodes: alternateAttributes.Select(a => a.Id).ToArray(), Choices: [n, m]), "exhaustive",
                profile, true, true, ct));
        var exact = ranking.Where(x => x.CanApply).Max(x => x.Score);
        var got = await OptimizationSearch.CoordinatesAsync(service, coordinateBasis, alternateAttributes, profile, new NoProgress(), ct);
        Near(exact ?? 0, got?.Score ?? 0, "Coordinate search vs 9 complete states on a small fixture");
        Log($"Two-attribute region: exhaustive 9, best {exact:G12}, coordinate best {got?.Score:G12}, {exhaustive.Elapsed.TotalSeconds:F2} s.");
        if (got is not null) SaveCase(directory, "AT-coordinate", got.Candidate, got.B);

        var changedContext = OptimizationSearch.ContextVariants(basis).FirstOrDefault(p => p.Label.StartsWith("Комплект оружия"));
        Require(changedContext.State is not null, "Weapon variant available");
        var builds = await service.CompareAsync(basis, changedContext.State!, new(""), "Saved context", profile with { KeepSkill = false }, false, false, ct);
        Require(builds.A.Weapon != builds.B.Weapon && builds.Context.Count > 0 && !builds.CanApply, "Whole build contexts explicit");
        SaveCase(directory, "BUILD-weapon-two", builds.Candidate, builds.B);
        try { await service.RunAsync(new(basis.Xml, "item", Item: Ring, Slot: "Helmet"), false, ct); throw new Exception("Invalid slot did not fail"); }
        catch (InvalidOperationException) { Log("Invalid native slot rejected."); }
        using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(90)))
        {
            var clock = Stopwatch.StartNew();
            try
            {
                await service.RunAsync(new(basis.Xml, "item", Item: Ring + "\n+111 to maximum Mana", Slot: "Ring 1"), true, cancel.Token);
                throw new Exception("Cancelled native request returned normally.");
            }
            catch (OperationCanceledException) { Log($"Active request cancelled in {clock.Elapsed.TotalMilliseconds:F0} ms."); }
        }
        Require(ImmutableBuild.Capture(model).Hash == pointHash &&
            ImmutableBuild.Digest(JsonSerializer.Serialize(model)) == initial, "Deep snapshot isolation including error, cancellation, skill, config, flags and item sets");
        Log(service.Diagnostics);
        Log("SNAPSHOT ISOLATION PASSED");
        return 0;
    }

    private static async Task<int> Bench(BuildComparisonService service, ImmutableBuild basis, ImmutableBuild ranger, Action<string> log)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        var ct = timeout.Token;
        var version = new OptimizationProfile(Limit: 100, Points: 7);
        async Task Batch(int count, bool background)
        {
            var stopwatch = Stopwatch.StartNew();
            var requests = Enumerable.Range(1, count).Select(i => new OptimizerRequest("", "item",
                Item: Ring + $"\n+{i + count * 10 + (background ? 90 : 0)} to maximum Mana", Slot: i % 2 == 0 ? "Ring 2" : "Ring 1")).ToArray();
            await Parallel.ForEachAsync(requests, new ParallelOptions { MaxDegreeOfParallelism = background ? 1 : 2, CancellationToken = ct },
                async (req, token) => await service.CompareAsync(basis, basis, req, "item", version, background, false, token));
            log($"Items {count}, {(background ? "sequential" : "two workers")}, {stopwatch.Elapsed.TotalSeconds:F2} s.");
        }
        await service.RunAsync(new(basis.Xml), false, ct);
        await Batch(10, true);
        await Batch(10, false);
        await Batch(50, false);
        var clock = Stopwatch.StartNew();
        var paths = await service.RunAsync(new(ranger.Xml, "nodes", Budget: 7), true, ct);
        var candidates = OptimizationSearch.Rankable(paths.Result, version, 0, null);
        var stats = new NoProgress();
        await OptimizationSearch.EvaluateAsync(service, ranger, candidates, version, stats, ct);
        log($"Passive ranking: {stats.Last?.Evaluated}/{candidates.Count}, errors {stats.Last?.Failed}, {clock.Elapsed.TotalSeconds:F2} s.");
        log(service.Diagnostics);
        return 0;
    }

    private static int Ui(string runtimePath, string basis, string second, string output, Action<string> log)
    {
        var code = 1;
        var thread = new Thread(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                HubBuildView? view = null;
                Window? window = null;
                try
                {
                    var store = new HubBuildStore(Path.Combine(output, "isolated-builds.json"));
                    store.Load();
                    store.Builds.Clear();
                    foreach (var (name, xml) in new[] { ("Power Siphon", basis), ("Атрибуты Ranger", second) })
                    {
                        var build = HubPob.Import(xml).Build!;
                        build.Name = name;
                        store.Builds.Add(build);
                    }
                    store.Save();
                    view = new HubBuildView(store, new PobRuntime(runtimePath));
                    window = new Window { Width = 1460, Height = 985, Background = Brushes.Black, Content = view,
                        Title = "ExileDock optimizer verification" };
                    window.Show();
                    var tab = (RadioButton)view.FindName("OptimizerTab");
                    tab.IsChecked = true;
                    var panel = (OptimizerView)view.FindName("OptimizerPanel");
                    await Until(() => view?.LastTrace?.Parsed is not null, "Planned build startup");
                    panel.OpenItem(Ring);
                    await panel.RunComparisonAsync();
                    Require(panel.Results.Count == 2, "WPF ring results count");
                    await Screen("optimizer-items");
                    var compareDetails = Children(panel).OfType<Button>().First(b => (string?)b.Content == "Разница расчётов");
                    compareDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var data = (DataGrid)panel.FindName("Details");
                    await Until(() => data.ItemsSource is IEnumerable<BreakdownChange>, "WPF Calcs breakdown");
                    await Screen("optimizer-breakdown");
                    panel.OpenNode(56703, 0);
                    await panel.RunComparisonAsync();
                    Require(panel.Results.Count == 1, "WPF passive comparison");
                    await Screen("optimizer-passive");
                    ((TextBox)panel.FindName("NodeText")).Text = "";
                    ((TextBox)panel.FindName("CandidateLimit")).Text = "5";
                    await panel.RunComparisonAsync();
                    Require(panel.Results.Count > 1, "WPF passive ranking");
                    await Screen("optimizer-ranking");
                    ((ComboBox)panel.FindName("ToolKind")).SelectedIndex = 3;
                    await panel.RunComparisonAsync();
                    Require(panel.Results.Count == 1, "WPF saved build comparison");
                    await Screen("optimizer-builds");
                    var picker = (ExileCore.App.Controls.ItemPicker)view.FindName("BuildPicker");
                    picker.SelectByName("Атрибуты Ranger", notify: true);
                    await Until(() => view?.LastTrace?.Parsed?.SkillName == "Punch", "Switch build");
                    ((ComboBox)panel.FindName("ToolKind")).SelectedIndex = 2;
                    ((TextBox)panel.FindName("NodeText")).Text = "1140";
                    await panel.RunComparisonAsync();
                    Require(panel.Results.Count == 3, "WPF native attribute results");
                    await Screen("optimizer-attributes");
                    log("WPF item, passive, ranking, attribute, saved-build and native Calcs comparison passed.");
                    code = 0;

                    async Task Screen(string name)
                    {
                        await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                        var image = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        image.Render(panel);
                        var bitmap = new PngBitmapEncoder();
                        bitmap.Frames.Add(BitmapFrame.Create(image));
                        using var stream = File.Create(Path.Combine(output, name + ".png"));
                        bitmap.Save(stream);
                    }
                }
                catch (Exception ex) { log(ex.ToString()); }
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
        return thread.Join(TimeSpan.FromMinutes(3)) ? code : 1;
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Children(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static async Task Until(Func<bool> done, string condition)
    {
        var timer = Stopwatch.StartNew();
        while (!done())
        {
            if (timer.ElapsedMilliseconds > 20000) throw new TimeoutException(condition);
            await Task.Delay(30);
        }
    }

    private static void SaveCase(string directory, string name, ImmutableBuild snapshot, OptimizerOutput result)
    {
        File.WriteAllText(Path.Combine(directory, name + ".xml"), snapshot.Xml);
        File.WriteAllText(Path.Combine(directory, name + ".json"), JsonSerializer.Serialize(result.Outputs));
    }

    private static double Value(OptimizerOutput result, string key) => OptimizerMetric.Get(result.Outputs, key) ?? double.NaN;
    private static void Near(double x, double y, string message) =>
        Require(double.IsFinite(x) && double.IsFinite(y) && Math.Abs(x - y) <= Math.Max(1, Math.Abs(x)) * 1e-10, message + $" ({x}/{y})");
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class NoProgress : IProgress<OptimizationProgress>
    {
        public OptimizationProgress? Last { get; private set; }
        public void Report(OptimizationProgress value) => Last = value;
    }
}
