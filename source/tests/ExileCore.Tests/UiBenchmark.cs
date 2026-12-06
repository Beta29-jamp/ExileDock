using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ExileCore.App.Hub;

/// <summary>
/// UI 2.0 before/after measurement of the build workspace. It opens the same imported builds in a real window, waits for
/// the first PoB2 calculation, then switches every section several times and records how long the dispatcher needs to
/// become idle again and how many visual elements each section creates. It uses only the section names that exist both in
/// 2.12.0 and in UI 2.0, so the same file runs against both versions.
/// </summary>
internal static class UiBenchmark
{
    private static readonly string[] Sections =
        ["overview", "gear", "skills", "passives", "configuration", "calcs", "smart-trade", "optimizer", "gear-optimizer", "advisor", "import"];

    internal static int Run(string runtimePath, string storeJson, string output, string label)
    {
        Directory.CreateDirectory(output);
        var code = 1;
        var report = new Dictionary<string, object?> { ["label"] = label };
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
                try
                {
                    var path = Path.Combine(output, label + "-builds.json");
                    File.Copy(storeJson, path, true);
                    var store = new HubBuildStore(path);
                    var runtime = new PobRuntime(runtimePath);
                    if (Environment.GetEnvironmentVariable("EXILECORE_UI_LEARNING") == "1")
                    {
                        // Learning mode on: inline hints are shown in every section during the measurement.
                        ExileCore.App.Help.LearningService.Reset(new ExileCore.App.Help.LearningService(Path.Combine(output, label + "-learning.json")));
                        ExileCore.App.Help.LearningService.Instance.Enabled = true;
                    }
                    var created = Stopwatch.StartNew();
                    view = new HubBuildView(store, runtime);
                    window = new Window { Width = 1320, Height = 820, Content = view, Title = "ExileDock UI benchmark" };
                    window.Show();
                    await Idle();
                    report["first_idle_ms"] = created.Elapsed.TotalMilliseconds;
                    await Until(() => view.LastTrace?.Parsed is not null, 60);
                    report["first_calculation_ms"] = created.Elapsed.TotalMilliseconds;
                    report["visuals_after_start"] = Count(window);

                    var timings = new Dictionary<string, List<double>>();
                    var visuals = new Dictionary<string, int>();
                    for (var round = 0; round < 6; round++)
                    {
                        foreach (var section in Sections)
                        {
                            if (view.FindName(Tab(section)) is not RadioButton tab) continue;
                            var clock = Stopwatch.StartNew();
                            tab.IsChecked = true;
                            await Idle();
                            var elapsed = clock.Elapsed.TotalMilliseconds;
                            // The first round includes creating each section; later rounds are the cached switch.
                            (timings.TryGetValue(section, out var list) ? list : timings[section] = []).Add(elapsed);
                            if (round == 0) visuals[section] = Count(window);
                        }
                    }
                    report["first_switch_ms"] = timings.ToDictionary(t => t.Key, t => t.Value[0]);
                    report["repeat_switch_median_ms"] = timings.ToDictionary(t => t.Key, t => Median(t.Value.Skip(1)));
                    report["visuals_after_first_open"] = visuals;
                    report["visuals_after_all_sections"] = Count(window);
                    if (Environment.GetEnvironmentVariable("EXILECORE_UI_SOAK") is { Length: > 0 } soakText && int.TryParse(soakText, out var soakRounds))
                    {
                        // Long session: every section again and again, memory and handles after each round.
                        var samples = new List<object>();
                        using var self = Process.GetCurrentProcess();
                        for (var round = 0; round < soakRounds; round++)
                        {
                            foreach (var section in Sections)
                            {
                                if (view.FindName(Tab(section)) is RadioButton tab) tab.IsChecked = true;
                                await Idle();
                            }
                            self.Refresh();
                            samples.Add(new
                            {
                                round, managedMb = GC.GetTotalMemory(false) / 1048576.0, workingMb = self.WorkingSet64 / 1048576.0,
                                privateMb = self.PrivateMemorySize64 / 1048576.0, handles = self.HandleCount, threads = self.Threads.Count,
                                visuals = Count(window)
                            });
                        }
                        report["soak"] = samples;
                    }
                    var cycle = Stopwatch.StartNew();
                    foreach (var section in Sections)
                    {
                        if (view.FindName(Tab(section)) is RadioButton tab) tab.IsChecked = true;
                        await Idle();
                    }
                    report["full_cycle_ms"] = cycle.Elapsed.TotalMilliseconds;
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    report["managed_heap_mb"] = GC.GetTotalMemory(true) / 1048576.0;
                    using var process = Process.GetCurrentProcess();
                    report["working_set_mb"] = process.WorkingSet64 / 1048576.0;
                    report["private_mb"] = process.PrivateMemorySize64 / 1048576.0;
                    await File.WriteAllTextAsync(Path.Combine(output, label + "-ui-benchmark.json"),
                        JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                    Console.WriteLine(JsonSerializer.Serialize(report));
                    code = 0;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL " + ex);
                }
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
        return thread.Join(TimeSpan.FromMinutes(6)) ? code : 1;
    }

    private static string Tab(string section) => section switch
    {
        "overview" => "OverviewTab", "gear" => "GearTab", "skills" => "SkillsTab", "passives" => "PassivesTab",
        "configuration" => "ConfigurationTab", "calcs" => "CalcsTab", "smart-trade" => "SmartTradeTab",
        "optimizer" => "OptimizerTab", "gear-optimizer" => "GearOptimizerTab", "advisor" => "AdvisorTab", _ => "ImportTab"
    };

    private static async Task Idle()
    {
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];
    }

    private static int Count(DependencyObject root)
    {
        var total = 1;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) total += Count(VisualTreeHelper.GetChild(root, i));
        return total;
    }

    private static async Task Until(Func<bool> condition, int seconds)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            if (limit.Elapsed.TotalSeconds > seconds) throw new TimeoutException("waiting for the first calculation");
            await Task.Delay(25);
        }
    }
}
