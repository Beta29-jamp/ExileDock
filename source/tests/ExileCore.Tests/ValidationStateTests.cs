using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExileCore.App.Controls;
using ExileCore.App.Hub;

internal static class ValidationStateTests
{
    private const string Ring = "Rarity: Rare\nValidation Ring\nGold Ring\nImplicits: 0\nAdds 10 to 20 Lightning Damage to Spells";

    internal static async Task<int> State(string runtimePath, string library, string output, bool stability)
    {
        Directory.CreateDirectory(output);
        var runtime = new PobRuntime(runtimePath);
        var model = Read("B-spell");
        var source = ImmutableBuild.Capture(model);
        var original = JsonSerializer.Serialize(model);
        using var limits = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = limits.Token;
        var service = new BuildComparisonService(runtime);
        var profile = new OptimizationProfile(Points: 8);
        var ring = new OptimizerRequest("", "item", Item: Ring, Slot: "Ring 1");
        var ordinary = await Main(source.Xml);
        var candidate = await service.CompareAsync(source, source, ring, "Ring", profile, false, true, ct);
        Require(candidate.CanApply && ResultDps(candidate) > ordinary, "Ring preview not beneficial.");
        Require(JsonSerializer.Serialize(model) == original && ImmutableBuild.Capture(model).Hash == source.Hash,
            "Preview changed the saved model.");
        var warm = await service.CompareAsync(source, source, ring, "Ring cached", profile, false, true, ct);
        Require(warm.Candidate.Hash == candidate.Candidate.Hash, "Cached preview differs.");
        var different = ImmutableBuild.Capture(Read("P-enemy"));
        var other = await service.CompareAsync(different, different, ring, "Different config", profile, false, true, ct);
        Require(other.Candidate.Hash != candidate.Candidate.Hash && other.Baseline.ConfigHash != candidate.Baseline.ConfigHash,
            "Cache crossed configurations.");

        var applied = HubBuildStore.NewBuild();
        candidate.Candidate.ApplyTo(applied);
        var isolatedPath = Path.Combine(output, "fixture-hub-builds.json");
        var store = new HubBuildStore(isolatedPath);
        store.Builds.Add(applied);
        store.Save();
        store.Load();
        var saved = ImmutableBuild.Capture(store.Builds.Single());
        var actual = await Main(saved.Xml);
        Near(ResultDps(candidate), actual, "Predicted DPS vs real recalculation after saved apply");
        Require(actual > ordinary, "Applied result did not improve.");
        var ranger = ImmutableBuild.Capture(Read("J-attributes"));
        var allocated = await service.CompareAsync(ranger, ranger,
            new("", "passives", Nodes: [1140], Choices: [2]), "Attribute", profile, false, true, ct);
        var modelChoice = HubBuildStore.NewBuild();
        allocated.Candidate.ApplyTo(modelChoice);
        Near(ResultDps(allocated), await Main(HubPob.Export(modelChoice)), "Native attribute preview vs apply");

        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var outstanding = runtime.CalculateCalcsAsync(source.Xml, cancel.Token, () => running.TrySetResult());
        await running.Task.WaitAsync(ct);
        var watch = Stopwatch.StartNew();
        cancel.Cancel();
        try { await outstanding; throw new InvalidOperationException("Cancelled request returned a result."); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        var cancellationMs = watch.Elapsed.TotalMilliseconds;
        try { await runtime.CalculateDetailedAsync("<invalid/>", ct); throw new Exception("Expected malformed input rejection."); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Expected PoB2 XML", StringComparison.Ordinal)) { }
        Require(!HubPob.Import("<PathOfBuilding2><Build></PathOfBuilding2>").Ok, "Broken XML accepted.");
        Require(!HubPob.Import("<!DOCTYPE PathOfBuilding2 [<!ENTITY s 'sample'>]><PathOfBuilding2/>").Ok, "DTD accepted.");
        Near(ordinary, await Main(source.Xml), "Recovery after malformed XML and cancellation");
        Require(JsonSerializer.Serialize(model) == original, "Isolation failed after errors or save.");
        Console.WriteLine($"PASS Preview -> apply -> save -> reopen: {ordinary:F6} -> {actual:F6}; cancellation {cancellationMs:F0} ms.");

        if (stability)
        {
            var durations = new List<double>();
            var samples = new List<object>();
            using var self = Process.GetCurrentProcess();
            var timer = Stopwatch.StartNew();
            for (var i = 0; i < 100; i++)
            {
                _ = await service.CompareAsync(source, source, ring, "Repeat", profile, false, true, ct);
                if (i % 10 != 0) continue;
                var iteration = Stopwatch.StartNew();
                Near(ordinary, await Main(source.Xml), $"Repeated native computation {i}");
                durations.Add(iteration.Elapsed.TotalMilliseconds);
                self.Refresh();
                samples.Add(new { Iteration = i, self.WorkingSet64, self.PrivateMemorySize64, self.HandleCount, Threads = self.Threads.Count });
            }
            File.WriteAllText(Path.Combine(output, "stability-samples.json"), JsonSerializer.Serialize(new
            {
                DurationMs = timer.Elapsed.TotalMilliseconds, WarmPreviews = 100, NativeCalculations = durations,
                Samples = samples, service.Diagnostics,
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"100 warm previews and 10 repeated native runs in {timer.Elapsed.TotalSeconds:F2} s.");
        }
        return 0;

        HubBuild Read(string id) => HubPob.Import(File.ReadAllText(Path.Combine(library, id + ".xml"))).Build
            ?? throw new InvalidDataException(id);
        async Task<double> Main(string xml) => double.Parse((await runtime.CalculateDetailedAsync(xml, ct)).Stats!
            .Single(x => x.Name == "CombinedDPS").Value, CultureInfo.InvariantCulture);
    }

    internal static int Ui(string runtimePath, string library, string output)
    {
        Directory.CreateDirectory(output);
        var exit = 1;
        var thread = new Thread(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                Window? window = null;
                HubBuildView? view = null;
                var durations = new List<object>();
                var largestGap = 0d;
                var tick = Stopwatch.StartNew();
                var pulse = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
                pulse.Tick += (_, _) => { largestGap = Math.Max(largestGap, tick.Elapsed.TotalMilliseconds); tick.Restart(); };
                try
                {
                    var store = new HubBuildStore(Path.Combine(output, "fixture-ui-builds.json"));
                    var files = Directory.GetFiles(library, "*.xml").Order().ToArray();
                    foreach (var path in files)
                    {
                        var build = HubPob.Import(File.ReadAllText(path)).Build!;
                        build.Name = Path.GetFileNameWithoutExtension(path);
                        store.Builds.Add(build);
                    }
                    store.Save();
                    view = new HubBuildView(store, new PobRuntime(runtimePath));
                    window = new Window { Title = "ExileDock Stage 11 validation", Width = 1330, Height = 965, Content = view };
                    pulse.Start();
                    window.Show();
                    var picker = (ItemPicker)view.FindName("BuildPicker");
                    var overviewTab = (RadioButton)view.FindName("OverviewTab");
                    var calcsTab = (RadioButton)view.FindName("CalcsTab");
                    var skillsTab = (RadioButton)view.FindName("SkillsTab");
                    var optimizerTab = (RadioButton)view.FindName("OptimizerTab");
                    var panel = (OptimizerView)view.FindName("OptimizerPanel");
                    var calcs = (CalcsView)view.FindName("CalcsPanel");
                    await Until(() => view.LastTrace?.Parsed is not null, "Initial calculation");
                    var old = view.LastTrace!.Revision;
                    foreach (var file in files)
                    {
                        var id = Path.GetFileNameWithoutExtension(file);
                        if (id != store.Builds[0].Name)
                        {
                            picker.SelectByName(id, notify: true);
                            await Until(() => view.LastTrace is { Parsed: not null } current && current.Revision > old, id + " MAIN");
                        }
                        var main = view.LastTrace!;
                        old = main.Revision;
                        var parsed = main.Parsed!.Stats!.SingleOrDefault(x => x.Name == "CombinedDPS")?.Value;
                        Require(parsed == main.Displayed!.GetValueOrDefault("CombinedDPS"), $"{id}: rendered DPS inconsistent.");
                        calcsTab.IsChecked = true;
                        var timer = Stopwatch.StartNew();
                        await Until(() => calcs.Snapshot?.BuildRevision == main.Revision, id + " CALCS");
                        Require(calcs.Snapshot!.Result.Actors[0].Sections.Count > 0, $"{id}: CALCS sections missing.");
                        durations.Add(new { Fixture = id, PoB2MainMs = main.Milliseconds, CalcsOpenMs = timer.Elapsed.TotalMilliseconds });
                        overviewTab.IsChecked = true;
                    }

                    picker.SelectByName("B-spell", notify: true);
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Fireball", "Optimization baseline");
                    optimizerTab.IsChecked = true;
                    panel.OpenItem(Ring);
                    var pending = panel.RunComparisonAsync();
                    await Task.Delay(70);
                    Require(!pending.IsCompleted, "Search did not overlap the build change.");
                    picker.SelectByName("E-dot", notify: true);
                    await pending.WaitAsync(TimeSpan.FromSeconds(12));
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Contagion", "Build change while searching");
                    Require(panel.Results.Count == 0, "Stale results remained after the build change.");
                    for (var i = 0; i < 100; i++)
                    {
                        overviewTab.IsChecked = true;
                        skillsTab.IsChecked = true;
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    }
                    File.WriteAllText(Path.Combine(output, "ui-timings.json"), JsonSerializer.Serialize(new
                    {
                        Fixtures = durations, TabSwitchCycles = 100, MaxDispatcherGapMs = largestGap, StaleResultsAfterSwitch = panel.Results.Count,
                    }, new JsonSerializerOptions { WriteIndented = true }));
                    Console.WriteLine($"PASS {durations.Count} actual WPF Overview/Calcs builds, cancellation on build change, 100 tab switches. Dispatcher gap max {largestGap:F0} ms.");
                    exit = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally
                {
                    pulse.Stop();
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
        return thread.Join(TimeSpan.FromMinutes(4)) ? exit : 1;
    }

    private static async Task Until(Func<bool> predicate, string condition)
    {
        var start = Stopwatch.StartNew();
        while (!predicate())
        {
            if (start.Elapsed > TimeSpan.FromSeconds(25)) throw new TimeoutException(condition);
            await Task.Delay(25);
        }
    }

    private static double ResultDps(OptimizerComparison result) =>
        OptimizerMetric.Get(result.B.Outputs, "CombinedDPS") ?? double.NaN;

    private static void Near(double expected, double actual, string label) =>
        Require(double.IsFinite(expected) && Math.Abs(expected - actual) <= 1e-8 * Math.Max(1, Math.Abs(expected)), $"{label}: {expected}/{actual}");

    private static void Require(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
    }
}
