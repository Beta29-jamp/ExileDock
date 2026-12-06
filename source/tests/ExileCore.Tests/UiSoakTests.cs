using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Help;
using ExileCore.App.Services;

/// <summary>
/// The program is used for a long time in one run: every section is opened again and again, the language is switched, the
/// overlay is shown and hidden. Memory, handles, window objects and threads are sampled; unhandled errors are counted.
/// </summary>
internal static class UiSoakTests
{
    private static readonly string[] Targets =
    [
        "build:overview", "build:gear", "build:skills", "build:passives", "build:configuration", "build:calcs", "build:smart-trade",
        "page:price", "page:market", "page:whispers", "tool:farm", "build:gear-optimizer", "tool:craft", "build:advisor",
        "build:library", "page:settings", "page:updates", "page:diagnostics", "page:learning", "page:glossary"
    ];

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    internal static int Run(string runtime, string output, string builds, int cycles)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        File.Copy(builds, Path.Combine(home, "hub-builds.json"));
        File.WriteAllText(Path.Combine(home, "settings.json"), "{ \"ApplicationLanguage\": \"ru-RU\", \"League\": \"Forbidden Rites\" }");
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", runtime);
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var log = new StringBuilder();
        var failed = 0;
        void Check(bool ok, string what)
        {
            if (!ok) failed++;
            log.AppendLine($"{(ok ? "PASS" : "FAIL")} {what}");
        }

        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                var errors = new List<string>();
                Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
                {
                    errors.Add(e.Exception.GetType().Name + ": " + e.Exception.Message);
                    e.Handled = true;
                };
                try
                {
                    var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.InitializeComponent();
                    var services = new AppServices();
                    LearningService.Instance.Enabled = false;
                    var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };
                    var overlay = new EvaluateOverlay(services);
                    window.Show();
                    await HelpSystemTests.Delay(1500);

                    // the interface must stay responsive: the longest time the dispatcher did not run
                    var beat = Stopwatch.StartNew();
                    var gaps = new List<double>();
                    var heartbeat = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) =>
                    {
                        gaps.Add(beat.Elapsed.TotalMilliseconds);
                        beat.Restart();
                    }, Dispatcher.CurrentDispatcher);

                    using var host = Process.GetCurrentProcess();
                    var samples = new List<(int Cycle, double Private, double Working, int Handles, uint Gdi, uint User, int Threads, double Cpu)>();
                    void Sample(int cycle)
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        host.Refresh();
                        var s = (cycle, host.PrivateMemorySize64 / 1048576.0, host.WorkingSet64 / 1048576.0, host.HandleCount,
                            GetGuiResources(host.Handle, 0), GetGuiResources(host.Handle, 1), host.Threads.Count, host.TotalProcessorTime.TotalSeconds);
                        samples.Add(s);
                        log.AppendLine($"     cycle {cycle,3}: {s.Item2,7:F1} MiB private, {s.Item3,7:F1} MiB working set, handles {s.Item4}, GDI {s.Item5}, USER {s.Item6}, threads {s.Item7}, CPU {s.Item8:F0} s");
                    }

                    var clock = Stopwatch.StartNew();
                    var visited = 0;
                    var wrongTargets = new HashSet<string>();
                    for (var cycle = 1; cycle <= cycles; cycle++)
                    {
                        foreach (var target in Targets)
                        {
                            window.OpenTarget(target);
                            await HelpSystemTests.Delay(60);
                            visited++;
                            if (window.CurrentTarget != target) wrongTargets.Add($"{target} -> {window.CurrentTarget}");
                        }
                        AppLanguage.Switch(services, cycle % 2 == 1 ? "en-US" : "ru-RU");
                        await HelpSystemTests.Delay(150);
                        overlay.ShowMessage("Soak", "Soak", false);
                        await HelpSystemTests.Delay(80);
                        overlay.HideOverlay();
                        if (cycle % 5 == 0) Sample(cycle);
                    }
                    heartbeat.Stop();
                    var children = Process.GetProcessesByName("luajit").Length;

                    log.AppendLine($"     {cycles} cycles, {visited} page openings, {cycles} language switches in {clock.Elapsed.TotalMinutes:F1} min; luajit processes now: {children}");
                    Check(errors.Count == 0, $"no unhandled interface errors ({errors.Count}){(errors.Count > 0 ? ": " + errors[0] : "")}");
                    if (wrongTargets.Count > 0) log.AppendLine("     redirected targets: " + string.Join("; ", wrongTargets));
                    gaps.Sort();
                    var p99 = gaps.Count > 0 ? gaps[(int)(gaps.Count * 0.99)] : 0;
                    log.AppendLine($"     dispatcher: median gap {gaps.ElementAtOrDefault(gaps.Count / 2):F0} ms, p99 {p99:F0} ms, longest {gaps.LastOrDefault():F0} ms");
                    Check(gaps.Count > 0 && gaps[^1] < 8000, "the interface never stops answering for 8 s");
                    if (samples.Count >= 4)
                    {
                        var middle = samples[samples.Count / 2];
                        var last = samples[^1];
                        log.AppendLine($"     second half growth: {last.Private - middle.Private:+0.0;-0.0} MiB private, {last.Handles - middle.Handles:+0;-0;0} handles, " +
                                       $"{(long)last.Gdi - middle.Gdi:+0;-0;0} GDI, {(long)last.User - middle.User:+0;-0;0} USER, {last.Threads - middle.Threads:+0;-0;0} threads");
                        Check(last.Private - middle.Private < 120, "private memory grows less than 120 MiB in the second half");
                        Check(last.Handles - middle.Handles < 200 && (long)last.Gdi - middle.Gdi < 100 && (long)last.User - middle.User < 100,
                            "handles and window objects settle");
                    }
                    else Check(false, "not enough samples: run at least 20 cycles");
                    // Settings → About: both documents open with their text, in the language shown
                    foreach (var language in new[] { "ru-RU", "en-US" })
                    {
                        AppLanguage.Switch(services, language);
                        await HelpSystemTests.Delay(200);
                        foreach (var document in new[] { ExileCore.App.Controls.LicensesWindow.Privacy, ExileCore.App.Controls.LicensesWindow.Terms })
                        {
                            var licences = new ExileCore.App.Controls.LicensesWindow();
                            licences.Open(document);
                            Check(licences.Body.Length > 500, $"[{language}] «{document}» opens from the program folder ({licences.Body.Length} characters)");
                            licences.Close();
                        }
                    }
                    window.Close();
                }
                catch (Exception ex) { Check(false, "soak failed: " + ex); }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        log.AppendLine(failed == 0 ? "UI soak: all passed." : $"UI soak: {failed} failed.");
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "ui-soak.txt"), log.ToString());
        Console.WriteLine(log);
        return failed == 0 ? 0 : 1;
    }
}
