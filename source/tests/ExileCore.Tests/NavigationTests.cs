using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Help;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;
using Path = System.IO.Path;
using RadioButton = System.Windows.Controls.RadioButton;

/// <summary>
/// The Trade tabs of the real main window with «Экономика» hidden: what is on screen, the tab remembered from an
/// earlier run, keyboard moves, lessons, the currency rates other tools use, and that showing the tab again is one line.
/// </summary>
internal static class NavigationTests
{
    private static readonly string[] Expected = ["Умный поиск", "Прайс-чек", "Рынок и валюта", "Сообщения", "Фарм"];

    internal static int Run(string runtime, string output)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        // As an earlier version leaves it: Trade is the open section and «Экономика» its last tab, with a lesson half done.
        File.WriteAllText(Path.Combine(home, "ui-state.json"), """{"Section":"trade","Segments":{"trade":"tool:economy"},"SidebarCollapsed":false,"Diagnostics":false}""");
        File.WriteAllText(Path.Combine(home, LearningService.FileName),
            """{"Schema":1,"Enabled":true,"Onboarding":"Completed","UpdateNoticeShown":true,"ShowWelcome":false,"Current":"economy.tour","Tutorials":{"economy.tour":{"Status":"InProgress","Step":1,"Version":1}}}""");
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", runtime);
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var log = new StringBuilder();
        var failed = 0;
        var passed = 0;
        void Check(bool ok, string what, string? detail = null)
        {
            if (ok) passed++; else failed++;
            log.AppendLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail is null ? "" : " :: " + detail)}");
        }
        var code = 1;
        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                var services = new AppServices();
                var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };
                try
                {
                    window.Show();
                    await HelpSystemTests.Delay(800);
                    List<RadioButton> Tabs() => window.SegmentBar.Children.OfType<RadioButton>().ToList();
                    List<RadioButton> Shown() => Tabs().Where(t => t.IsVisible).ToList();
                    string Names() => string.Join(", ", Shown().Select(t => t.Content));
                    var economy = Tabs().Single(t => Equals(t.Tag, "tool:economy"));

                    Check(window.CurrentTarget == "build:smart-trade" && Shown().Single(t => t.IsChecked == true).Content.ToString() == "Умный поиск",
                        "Последней была «Экономика» — открылась Smart Trade", window.CurrentTarget);
                    Check(File.ReadAllText(Path.Combine(home, "ui-state.json")).Contains("\"trade\":\"build:smart-trade\""), "Новая последняя вкладка сохранена");
                    Check(Shown().Select(t => (string)t.Content).SequenceEqual(Expected), "Видны пять вкладок в прежнем порядке", Names());
                    Check(economy.Visibility == Visibility.Collapsed && !economy.IsVisible && economy.ActualWidth == 0, "Вкладка «Экономика» скрыта (Collapsed)");
                    var edges = Shown().Select(t => (Left: t.TranslatePoint(new System.Windows.Point(0, 0), window.SegmentBar).X, t.ActualWidth)).ToList();
                    var gaps = edges.Skip(1).Select((e, i) => Math.Round(e.Left - (edges[i].Left + edges[i].ActualWidth), 1)).ToList();
                    Check(gaps.Count == 4 && gaps.All(g => g == 4), "На месте скрытой вкладки нет пустого пространства", string.Join(", ", gaps));
                    Check(!ResumeShown(window), "Незаконченный урок скрытой вкладки не предлагается продолжить", window.Tutorials!.CardKind);
                    Capture(window, output, "trade-tabs");

                    // Keyboard: arrows go from «Сообщения» straight to «Фарм» and never stop on the hidden tab.
                    var whispers = Shown().Single(t => (string)t.Content == "Сообщения");
                    window.Activate();
                    whispers.Focus();
                    whispers.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    var next = Keyboard.FocusedElement as RadioButton;
                    next?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                    var back = Keyboard.FocusedElement as RadioButton;
                    Check(!economy.Focus() && next is not null && (string)next.Content == "Фарм" && back == whispers, "С клавиатуры скрытая вкладка недостижима",
                        $"{next?.Content} ← {back?.Content}");

                    // Every remaining tab opens its own page.
                    foreach (var tab in Shown())
                    {
                        tab.IsChecked = true;
                        await HelpSystemTests.Delay(350);
                        if (window.Tutorials is { IsShowing: true } tours) tours.Pause();
                        var target = (string)tab.Tag;
                        var onScreen = target switch
                        {
                            "page:price" => window.PricePage.IsVisible, "page:market" => window.MarketPage.IsVisible, "page:whispers" => window.TradePage.IsVisible,
                            _ => window.HubPageView.IsVisible
                        };
                        Check(window.CurrentTarget == target && onScreen && Shown().Count == 5, $"Вкладка «{tab.Content}» открывается");
                    }

                    window.OpenTarget("tool:economy");
                    await HelpSystemTests.Delay(300);
                    Check(window.CurrentTarget == "build:smart-trade" && !Descendants<HubEconomyView>(window).Any(),
                        "Прямой переход к «Экономике» ведёт в Smart Trade, страница не создаётся", window.CurrentTarget);
                    window.OpenTarget("page:price");
                    window.OpenTarget("build:overview");
                    window.OpenTarget("page:market");
                    await HelpSystemTests.Delay(200);
                    Check(Shown().Count == 5 && window.CurrentTarget == "page:market", "Переходы между разделами не возвращают вкладку", Names());

                    // Lessons: kept in the content, not offered.
                    var host = window.Tutorials!;
                    host.Pause();
                    host.Start("economy.tour");
                    host.Start("economy.welcome");
                    await HelpSystemTests.Delay(250);
                    Check(host.Active is null && window.CurrentTarget == "page:market", "Уроки скрытой вкладки не запускаются", host.Active?.Id);
                    var content = HelpContent.Instance;
                    Check(content.Tutorial("economy.tour") is { Steps.Count: > 0 } && content.Tutorial("economy.welcome") is not null &&
                          content.Topic("Section.tool:economy") is not null, "Материалы обучения сохранены");
                    var (_, total) = LearningService.Instance.Completion(content);
                    Check(total == content.Tutorials.Count - 2, "В прогрессе обучения два скрытых урока не считаются", $"{total} из {content.Tutorials.Count}");
                    window.OpenTarget("page:learning");
                    await HelpSystemTests.Delay(400);
                    if (host.IsShowing) host.Pause();
                    var list = Descendants<System.Windows.Controls.ListBox>(window).First(l => l.Name == "TutorialList");
                    Check(list.Items.Count == total && list.Items.Cast<object>().All(row => !row.ToString()!.Contains("economy.")),
                        "Список обучения не содержит уроков «Экономики»", $"{list.Items.Count}");

                    // The rates the hidden page showed still serve the other tools.
                    var rates = await services.Ninja.GetCurrencyAsync(services.LeagueOrDefault());
                    Check(rates.ChaosPerDivine > 0 && rates.ExaltedPerDivine > 0 && rates.CurrencyToDivine("exalted", rates.ExaltedPerDivine ?? 0) is { } one &&
                          Math.Abs(one - 1) < 1e-6, "Курсы и конвертация валют работают",
                        $"1 div = {rates.ChaosPerDivine:0.##} chaos = {rates.ExaltedPerDivine:0.#} ex{(rates.IsFallback ? " (резерв)" : "")}");

                    // Reversible: without the entry in the list the tab and its page are back.
                    LearningService.Instance.Enabled = false;
                    HiddenSections.Targets.Remove("tool:economy");
                    window.OpenTarget("tool:economy");
                    await HelpSystemTests.Delay(400);
                    Check(window.CurrentTarget == "tool:economy" && Shown().Count == 6 && (string)Shown()[4].Content == "Экономика" &&
                          Descendants<HubEconomyView>(window).Any(), "Если убрать запись из списка, вкладка и её страница возвращаются", Names());
                    HiddenSections.Targets.Add("tool:economy");
                    code = failed == 0 ? 0 : 1;
                }
                catch (Exception ex)
                {
                    log.AppendLine("FAIL exception " + ex);
                    code = 1;
                }
                finally
                {
                    try { await window.HubPageView.Builds.ShutdownAsync(); } catch (Exception ex) { log.AppendLine("shutdown: " + ex.Message); }
                    window.Hide();
                    services.Dispose();
                    log.AppendLine($"TOTAL {passed} passed, {failed} failed");
                    File.WriteAllText(Path.Combine(output, "navigation-tests.txt"), log.ToString());
                    Console.Write(log.ToString());
                    app.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromMinutes(4)) ? code : 1;
    }

    private static bool ResumeShown(MainWindow window) => window.Tutorials is { IsShowing: true, CardKind: "resume" };

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    private static void Capture(Window window, string folder, string name)
    {
        var target = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(target);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(target.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(target.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(target);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
