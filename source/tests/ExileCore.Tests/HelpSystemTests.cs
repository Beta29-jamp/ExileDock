using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Help;
using ExileCore.App.Services;
using ExileCore.Core;
using Button = System.Windows.Controls.Button;

/// <summary>
/// Help system tests. "--help-content" checks the content repository against the real XAML (ids, anchors, sections,
/// Russian text, the "ты" form, glossary). "--help-ui" drives the real main window: contextual help, learning mode,
/// onboarding, welcome slides, tours, persistence, resize, emulated DPI, Direct3D 11 tree and isolation of the build.
/// Every check is printed as PASS/FAIL and written to a JSON report.
/// </summary>
internal static class HelpSystemTests
{
    private sealed record Check(string Group, string Name, bool Passed, string Detail);

    // ---- Content and coverage ------------------------------------------------------------------------------

    internal static int Content(string repository, string output)
    {
        Directory.CreateDirectory(output);
        var checks = new List<Check>();
        void Add(string group, string name, bool passed, string detail = "") => checks.Add(new(group, name, passed, detail));

        var app = Path.Combine(repository, "src", "ExileCore.App");
        var folder = Path.Combine(app, "Help", "Content", HelpContent.Culture);
        var content = HelpContent.LoadFolder(folder);
        var embedded = HelpContent.Load(typeof(HelpContent).Assembly);
        Add("HelpContentTests", "files are readable JSON", content.LoadErrors.Count == 0, string.Join("; ", content.LoadErrors));
        Add("HelpContentTests", "embedded content equals the source folder",
            embedded.Topics.Count == content.Topics.Count && embedded.Tutorials.Count == content.Tutorials.Count && embedded.Glossary.Count == content.Glossary.Count,
            $"source {content.Topics.Count}/{content.Tutorials.Count}/{content.Glossary.Count}, embedded {embedded.Topics.Count}/{embedded.Tutorials.Count}/{embedded.Glossary.Count}");

        // What the interface really has: anchors and «?» topics in XAML and code, navigation targets of the shell.
        var sources = Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(p => (p.EndsWith(".xaml") || p.EndsWith(".cs")) && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToDictionary(p => p, File.ReadAllText);
        var anchors = sources.Values.SelectMany(t => Regex.Matches(t, @"help:Help\.Anchor=""([^""]+)""").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var iconTopics = sources.Values.SelectMany(t => Regex.Matches(t, @"HelpIcon\b[^>]*?Topic=""([^""{]+)""").Select(m => m.Groups[1].Value))
            .Concat(sources.Values.SelectMany(t => Regex.Matches(t, @"Topic=""([^""{]+)""").Select(m => m.Groups[1].Value)))
            .Concat(Regex.Matches(sources[Path.Combine(app, "Hub", "HubBuildView.Dashboard.cs")], @"=> ""(Overview\.[A-Za-z]+)""").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        var shell = sources[Path.Combine(app, "MainWindow.Shell.cs")];
        var targets = Regex.Matches(shell, @"""((?:build|tool|page):[a-z-]+)""").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        targets.Add(TutorialHost.AppTarget);
        File.WriteAllText(Path.Combine(output, "anchors.txt"), string.Join("\n", anchors.Order()));

        var problems = content.Validate(anchors, targets);
        Add("HelpContentTests", "ids, references, steps and anchors are valid", problems.Count == 0,
            problems.Count == 0 ? $"{content.Topics.Count} topics, {content.Tutorials.Count} tutorials" : string.Join("\n", problems.Take(40)));
        Add("HelpLocalizationTests", "all user text is Russian and uses «ты»",
            !problems.Any(p => p.Contains("русского") || p.Contains("«вы»")), string.Join("\n", problems.Where(p => p.Contains("русского") || p.Contains("«вы»"))));
        var duplicates = content.Files.Values.SelectMany(f => f.Topics.Select(t => t.Id)).GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Add("HelpContentTests", "no duplicate help ids", duplicates.Count == 0, string.Join(", ", duplicates));
        var empty = content.Topics.Values.Where(t => string.IsNullOrWhiteSpace(t.What) || string.IsNullOrWhiteSpace(t.Title)).Select(t => t.Id).ToList();
        Add("HelpContentTests", "no empty instructions", empty.Count == 0, string.Join(", ", empty));

        var missingTopics = iconTopics.Where(t => !content.Topics.ContainsKey(t) && !t.StartsWith("Section.", StringComparison.Ordinal)).Order().ToList();
        Add("HelpCoverageTests", "every «?» opens an existing topic", missingTopics.Count == 0, string.Join(", ", missingTopics));
        var configKeys = content.Topics.Keys.Where(k => k.StartsWith("Config.", StringComparison.Ordinal) && char.IsLower(k[7])).ToList();
        var lua = Path.Combine(repository, "vendor", "pob2", "src", "Modules", "ConfigOptions.lua");
        var luaText = File.Exists(lua) ? File.ReadAllText(lua) : "";
        var unknownConfig = configKeys.Where(k => !luaText.Contains($"var = \"{k[7..]}\"")).ToList();
        Add("HelpCoverageTests", "Configuration topics exist in the original PoB2 schema", luaText.Length > 0 && unknownConfig.Count == 0,
            luaText.Length == 0 ? "ConfigOptions.lua not found" : $"{configKeys.Count} keys; unknown: {string.Join(", ", unknownConfig)}");

        var coverage = new List<object>();
        foreach (var target in targets.Where(t => t != TutorialHost.AppTarget).Order())
        {
            var section = content.Topic("Section." + target);
            var welcome = content.Welcome(target);
            var tours = content.Tutorials.Values.Where(t => t.Kind == TutorialKind.Tour && (t.Target == target || t.Steps.Any(s => s.Target == target))).ToList();
            var topics = content.Topics.Values.Count(t => t.Section == target);
            var withExamples = content.Topics.Values.Count(t => t.Section == target && t.Example is not null);
            var results = content.Topics.Values.Count(t => t.Section == target && t.Result is not null);
            var mistakes = content.Topics.Values.Count(t => t.Section == target && (t.Mistakes is not null || t.Warning is not null)) +
                           (welcome?.Steps.Count(s => s.Title.Contains("ошибк", StringComparison.OrdinalIgnoreCase) || s.Title == "Важно") ?? 0);
            coverage.Add(new
            {
                target, section = section is not null, welcome = welcome?.Steps.Count ?? 0, tours = tours.Select(t => t.Id).ToArray(),
                topics, withExamples, results, mistakes, replay = welcome is not null || tours.Count > 0
            });
            Add("HelpCoverageTests", $"{target}: description, welcome slides and a tour", section is not null && welcome is not null && tours.Count > 0,
                $"section {section is not null}, welcome {welcome?.Steps.Count ?? 0}, tours {tours.Count}, topics {topics}");
        }
        File.WriteAllText(Path.Combine(output, "help-coverage.json"), JsonSerializer.Serialize(coverage, new JsonSerializerOptions { WriteIndented = true }));
        var requiredTerms = new[] { "Билд", "DPS", "Combined DPS", "Full DPS", "Средний удар", "EHP", "Энергетический щит", "Броня", "Уклонение", "Блок",
            "Здоровье", "Мана", "Дух", "Сопротивление", "Атрибут", "Сила", "Ловкость", "Интеллект", "Уровень предмета", "Требуемый уровень", "Префикс",
            "Суффикс", "Модификатор", "Тир", "Камень поддержки", "Ключевой пассив", "Восхождение", "Комплект оружия", "Набор экипировки",
            "Настройки боя", "Божественная сфера", "Эссенция", "Предзнаменование", "Монте-Карло", "Средняя стоимость", "Медианная стоимость",
            "Вероятность успеха", "Риск исчерпания бюджета", "Расчётное ядро", "LuaJIT", "Direct3D 11" };
        var missingTerms = requiredTerms.Where(t => !content.Glossary.Any(g => g.Ru == t)).ToList();
        Add("HelpContentTests", "glossary has the required terms", missingTerms.Count == 0, $"{content.Glossary.Count} terms; missing: {string.Join(", ", missingTerms)}");
        Add("HelpContentTests", "glossary search works in Russian and English",
            content.SearchGlossary("сопротивл").Any(t => t.Id == "resistance") && content.SearchGlossary("Effective Hit Pool").Any(t => t.Id == "ehp") &&
            content.SearchGlossary("ilvl").Any(t => t.Id == "item-level"));
        var welcomes = content.Tutorials.Values.Where(t => t.Kind == TutorialKind.Welcome).ToList();
        Add("TutorialNavigationTests", "welcome presentations are short (2–7 slides)", welcomes.All(t => t.Steps.Count is >= 2 and <= 7),
            string.Join(", ", welcomes.Where(t => t.Steps.Count is < 2 or > 7).Select(t => $"{t.Id}={t.Steps.Count}")));
        Add("TutorialSafetyTests", "interactive steps never ask to buy, install or apply by themselves",
            !content.Tutorials.Values.SelectMany(t => t.Steps).Any(s => s.Type is StepType.Click &&
                s.Anchor is "Updates.Select" or "Updates.Download" or "Updates.InstallApp" or "Updates.Rollback" or "Gear.Apply" or "Trade.Apply" or
                    "Optimizer.Apply" or "PassiveTree.Reset" or "Library.Delete" or "Build.Delete" or "Equipment.Clear"));
        return Write(output, "help-content", checks);
    }

    // ---- Real window ---------------------------------------------------------------------------------------------

    internal static int Ui(string runtimePath, string storeJson, string output)
    {
        Directory.CreateDirectory(output);
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        // Isolated profile: the user's builds, settings and learning progress are never touched.
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", runtimePath);
        var checks = new List<Check>();
        var steps = new List<object>();
        var code = 1;
        var thread = new Thread(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                MainWindow? window = null;
                AppServices? services = null;
                try
                {
                    await RunUi(checks, steps, storeJson, home, w => window = w, s => services = s);
                    code = checks.All(c => c.Passed) ? 0 : 1;
                }
                catch (Exception ex)
                {
                    checks.Add(new("TutorialLifecycleTests", "no unhandled exception", false, ex.ToString()));
                }
                finally
                {
                    try { if (window is not null) await window.HubPageView.Builds.ShutdownAsync(); } catch { }
                    window?.Close();
                    services?.Dispose();
                    app.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(12))) checks.Add(new("TutorialLifecycleTests", "finished in time", false, "timeout"));
        File.WriteAllText(Path.Combine(output, "tutorial-walkthrough.json"), JsonSerializer.Serialize(steps, new JsonSerializerOptions { WriteIndented = true }));
        var result = Write(output, "help-ui", checks);
        return code == 0 ? result : 1;
    }

    private static async Task RunUi(List<Check> checks, List<object> walkthrough, string storeJson, string home,
        Action<MainWindow> setWindow, Action<AppServices> setServices)
    {
        void Add(string group, string name, bool passed, string detail = "")
        {
            checks.Add(new(group, name, passed, detail));
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} [{group}] {name} {detail}");
        }

        // Test D needs a brand-new profile, so the build store is copied in only after the first window.
        var learningFile = Path.Combine(AppPaths.DataDir, LearningService.FileName);
        var services = new AppServices();
        setServices(services);
        var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40, Topmost = true };
        setWindow(window);
        window.Show();
        await Idle();
        await Delay(400);
        var host = window.Tutorials!;
        Add("LearningModeTests", "learning switch sits in the title bar, right side", IsRightTop(window, window.LearningToggle),
            Bounds(window, window.LearningToggle).ToString(CultureInfo.InvariantCulture));
        Add("LearningModeTests", "learning mode is off by default", !LearningService.Instance.Enabled && window.LearningToggle.IsChecked == false);
        // Test D — first launch.
        Add("TutorialPersistenceTests", "D: first launch offers the onboarding", host.CardKind == "onboarding", host.CardKind ?? "nothing shown");
        Add("TutorialPersistenceTests", "D: the offer has Начать / Пропустить / Не показывать снова",
            FindButton(host.Card, "OnboardingStart") is not null && FindButton(host.Card, "OnboardingSkip") is not null && FindButton(host.Card, "OnboardingNever") is not null);
        Shot(window, home, "onboarding");
        Click(FindButton(host.Card, "OnboardingSkip"));
        await Idle();
        Add("TutorialPersistenceTests", "D: skipping does not block the application", !host.IsShowing && window.IsEnabled);

        // Load real builds into the open window (same store the regression uses).
        await window.HubPageView.Builds.ShutdownAsync();
        File.Copy(storeJson, Path.Combine(AppPaths.DataDir, "hub-builds.json"), true);
        window.Hide();
        await Idle();
        services.Dispose();
        services = new AppServices();
        setServices(services);
        LearningService.Reset(new LearningService(learningFile));
        window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40, Topmost = true };
        setWindow(window);
        window.Show();
        await Idle();
        host = window.Tutorials!;
        var builds = window.HubPageView.Builds;
        await Until(() => builds.LastTrace?.Parsed is not null, 90);
        await Delay(500);
        Add("TutorialPersistenceTests", "D: «Пропустить» offers the onboarding again on the next launch", host.CardKind == "onboarding", host.CardKind ?? "");
        Click(FindButton(host.Card, "OnboardingNever"));
        await Idle();
        Add("TutorialPersistenceTests", "D: «Не показывать снова» is remembered", LearningService.Instance.Onboarding == OnboardingStatus.Dismissed);
        var buildBefore = BuildJson(window);
        var calculationBefore = builds.LastTrace?.RequestId;

        // A, B, O — contextual help with learning mode off.
        window.OpenTarget("build:smart-trade");
        await Idle();
        var budgetIcon = FindIcon(window, "Trade.Budget");
        Add("HelpTooltipTests", "A: the Smart Trade budget has a «?»", budgetIcon is not null);
        if (budgetIcon is not null)
        {
            // A real hover: the system cursor is moved over the «?» (the window is kept on top for the test).
            window.Topmost = true;
            window.Activate();
            await Idle();
            MoveMouse(budgetIcon);
            await Delay(200);
            Add("HelpTooltipTests", "A: the card waits ~450 ms (not open after 200 ms)", !ContextHelp.IsOpen);
            await Delay(450);
            Add("HelpTooltipTests", "A: hover opens the right topic", ContextHelp.IsOpen && ContextHelp.OpenTopic == "Trade.Budget", ContextHelp.OpenTopic ?? "closed");
            Add("HelpTooltipTests", "B: contextual help works while learning mode is off", !LearningService.Instance.Enabled && ContextHelp.IsOpen);
            var card = ContextHelp.Card!;
            card.UpdateLayout();
            Add("HelpTooltipTests", "card width is 280–380 DIP", card.ActualWidth is >= 279 and <= 381, card.ActualWidth.ToString("0", CultureInfo.InvariantCulture));
            Add("HelpTooltipTests", "card fits the monitor work area", FitsWorkArea(card));
            Shot(window, home, "tooltip-budget");
            var other = FindIcon(window, "Trade.Slot")!;
            ContextHelp.Open(other);
            Add("HelpTooltipTests", "only one card is open at a time", ContextHelp.OpenTopic == "Trade.Slot");
            ContextHelp.Close();
            Add("HelpTooltipTests", "Escape/close hides the card", !ContextHelp.IsOpen);
            MoveMouse(window.WindowSectionText);
            await Delay(100);
            MoveMouse(budgetIcon);
            await Delay(700);
            var reopened = ContextHelp.IsOpen;
            MoveMouse(window.WindowSectionText);
            await Delay(500);
            Add("HelpTooltipTests", "leaving the «?» closes the card after a short delay", reopened && !ContextHelp.IsOpen);
        }
        var hoverClock = Stopwatch.StartNew();
        var opened = 0;
        foreach (var icon in Descendants<HelpIcon>(window).Where(i => i.IsVisible).Take(30))
        {
            ContextHelp.Open(icon);
            if (ContextHelp.IsOpen) opened++;
            ContextHelp.Close();
        }
        var perCard = hoverClock.Elapsed.TotalMilliseconds / Math.Max(1, opened);
        await Idle();
        Add("PerformanceTests", "O: opening help cards starts no PoB2 calculation", builds.LastTrace?.RequestId == calculationBefore,
            $"{opened} cards, request {calculationBefore}");
        Add("PerformanceTests", "help card opening latency (without the hover delay)", perCard < 50, $"{perCard:0.0} ms per card");

        // C — learning mode on: welcome slides for the section on screen.
        window.LearningToggle.IsChecked = true;
        await Idle();
        await Delay(200);
        Add("LearningModeTests", "C: switching learning on shows the section welcome", host.CardKind == "slide" && host.Active?.Id == "trade.welcome",
            $"{host.CardKind} {host.Active?.Id}");
        Shot(window, home, "welcome-smart-trade");
        var nextButton = FindButton(host.Card, "TutorialNext");
        var slides = host.Active?.Steps.Count ?? 0;
        for (var i = 0; i < slides && nextButton is not null; i++)
        {
            Click(nextButton);
            await Idle();
            nextButton = host.CardKind == "slide" ? FindButton(host.Card, "TutorialNext") : null;
        }
        Add("TutorialNavigationTests", "Далее walks every slide and finishes", LearningService.Instance.Status("trade.welcome") == TutorialStatus.Completed);
        Add("TutorialNavigationTests", "finishing a welcome offers the on-screen tour", host.CardKind == "completion" && FindButton(host.Card, "TutorialContinue") is not null);
        Click(FindButton(host.Card, "TutorialContinue"));
        await Idle();
        await Delay(150);
        Add("TutorialOverlayTests", "the tour highlights a real element", host.Highlighted is not null && host.Active?.Id == "trade.tour",
            host.Highlighted?.GetType().Name ?? "none");
        Shot(window, home, "tour-smart-trade-slot");
        var highlighted = host.Highlighted;
        // K — resize: the frame follows the element.
        if (highlighted is not null)
        {
            window.Width = 1100;
            window.Height = 720;
            await Idle();
            await Delay(150);
            var expected = Bounds(window.TutorialLayer, highlighted);
            var frame = FrameRect(window);
            Add("TutorialOverlayTests", "K: after resize the highlight matches the element", Math.Abs(frame.X + 4 - expected.X) < 2 && Math.Abs(frame.Width - 8 - expected.Width) < 2,
                $"frame {frame}, element {expected}");
            window.Width = 1320;
            window.Height = 820;
            await Idle();
        }
        // Interactive step: the tour waits for the user's own selection, then moves on.
        var slot = (ComboBox)window.HubPageView.Builds.SmartTradePanel.FindName("Slot");
        var stepBefore = host.StepIndex;
        slot.SelectedIndex = (slot.SelectedIndex + 1) % slot.Items.Count;
        await Delay(1000);
        Add("TutorialNavigationTests", "a Select step advances after the user's own selection", host.StepIndex == stepBefore + 1, $"{stepBefore} → {host.StepIndex}");
        // G — resume after navigation; H — no stale overlay.
        Click(FindButton(host.Card, "TutorialNext"));
        await Idle();
        var saved = host.StepIndex;
        window.OpenTarget("build:passives");
        await Idle();
        await Delay(300);
        Add("TutorialLifecycleTests", "H: switching sections hides the tour overlay", host.Active?.Id != "trade.tour" && host.Highlighted is null && host.CardKind != "step",
            $"{host.CardKind ?? "hidden"} {host.Active?.Id}");
        Add("TutorialProgressTests", "G: the unfinished step is saved", LearningService.Instance.Status("trade.tour") == TutorialStatus.InProgress &&
            LearningService.Instance.SavedStep("trade.tour") == saved, $"saved {LearningService.Instance.SavedStep("trade.tour")}, expected {saved}");
        var reread = new LearningService(learningFile);
        Add("TutorialPersistenceTests", "progress survives a restart (file re-read)", reread.Status("trade.tour") == TutorialStatus.InProgress &&
            reread.SavedStep("trade.tour") == saved && reread.Enabled);
        if (host.CardKind == "slide") Click(FindButton(host.Card, "TutorialSkip"));
        await Idle();
        window.OpenTarget("build:smart-trade");
        await Idle();
        await Delay(300);
        Add("TutorialProgressTests", "G: returning offers to resume", host.CardKind == "resume", host.CardKind ?? "nothing");
        Shot(window, home, "resume");
        Click(FindButton(host.Card, "ResumeContinue"));
        await Idle();
        await Delay(100);
        Add("TutorialProgressTests", "G: Продолжить resumes at the saved step", host.Active?.Id == "trade.tour" && host.StepIndex == saved, $"{host.StepIndex}");
        // P — learning mode off hides everything immediately.
        window.LearningToggle.IsChecked = false;
        Add("LearningModeTests", "P: turning learning off hides the tour at once", !host.IsShowing && host.Highlighted is null && host.Active is null);
        Add("LearningModeTests", "P: the progress stays", LearningService.Instance.Status("trade.tour") == TutorialStatus.InProgress);

        // I — a missing anchor and a hidden one do not throw and offer to skip.
        // The first (hidden) test window registered the same anchor; take every registration away.
        var prepare = HelpAnchors.Resolve("Trade.Prepare")!;
        var removed = new List<FrameworkElement>();
        while (HelpAnchors.Resolve("Trade.Prepare") is { } registered) { removed.Add(registered); HelpAnchors.Unregister("Trade.Prepare", registered); }
        host.Start("trade.tour", resume: false);
        await Idle();
        var tour = host.Active!;
        var prepareIndex = tour.Steps.FindIndex(s => s.Anchor == "Trade.Prepare");
        while (host.StepIndex < prepareIndex) { host.Next(); await Idle(); }
        Add("TutorialLifecycleTests", "I: a missing element shows a skippable step", host.CardKind == "step" && host.Highlighted is null &&
            TextOf(host.Card).Contains("недоступен") && FindButton(host.Card, "TutorialNext")?.Content as string == "Пропустить шаг",
            $"{host.CardKind} step {host.StepIndex}/{prepareIndex} highlighted={host.Highlighted?.Name} next={FindButton(host.Card, "TutorialNext")?.Content} text={TextOf(host.Card)[..Math.Min(160, TextOf(host.Card).Length)]}");
        foreach (var registered in removed) HelpAnchors.Register("Trade.Prepare", registered);
        prepare.Visibility = Visibility.Collapsed;
        host.Back(); await Idle(); host.Next(); await Idle();
        Add("TutorialLifecycleTests", "I: a hidden element is explained, not highlighted", host.Highlighted is null && TextOf(host.Card).Contains("скрыт"));
        prepare.Visibility = Visibility.Visible;
        host.Pause();

        // J — a tutorial whose function is not available yet explains why.
        HelpConditions.Register("build.calculated", () => false);
        host.Start("overview.tour");
        await Idle();
        Add("TutorialAvailabilityTests", "J: an unavailable function is explained first", host.CardKind == "requirement" && TextOf(host.Card).Contains("Сначала"));
        Shot(window, home, "requirement");
        host.Pause();
        builds.RegisterHelpConditions();

        // E, F — completed tutorials do not reopen by themselves; replay works.
        LearningService.Instance.Enabled = true;
        await Idle();
        if (host.IsShowing) host.Pause();
        window.OpenTarget("build:passives");
        await Idle();
        await Delay(300);
        if (host.Active?.Id == "passives.welcome")
        {
            while (host.Active is not null) { host.Next(); await Idle(); }
            if (host.IsShowing) Click(FindButton(host.Card, "TutorialLater") ?? FindButton(host.Card, "TutorialDone"));
        }
        window.OpenTarget("build:overview");
        await Idle();
        if (host.IsShowing) host.Skip();
        window.OpenTarget("build:passives");
        await Idle();
        await Delay(300);
        Add("TutorialProgressTests", "E: a completed welcome does not open again", host.Active?.Id != "passives.welcome" && host.CardKind != "slide", host.CardKind ?? "nothing");
        host.Start("passives.welcome");
        await Idle();
        Add("TutorialProgressTests", "F: replay opens the first slide again", host.Active?.Id == "passives.welcome" && host.StepIndex == 0);
        host.Skip();

        // M — Direct3D 11 tree: the tour uses WPF elements and popups around the hardware surface.
        var tree = builds.TreeView;
        await Until(() => tree.IsReady, 60);
        var gpu = tree.GpuHost;
        var traceBeforeTree = builds.LastTrace?.RequestId;
        host.Start("passives.tour");
        await Idle();
        while (host.Active is not null && host.StepIndex < host.Active.Steps.Count - 1) { host.Next(); await Idle(); await Delay(40); }
        Shot(window, home, "tour-passive-tree");
        host.Pause();
        await Idle();
        Add("Direct3DCompatibilityTests", "M: the hardware tree is used and stays the same instance", gpu is not null && ReferenceEquals(gpu, tree.GpuHost),
            gpu is null ? "WPF fallback (no D3D11 device)" : "GpuTreeHost");
        Add("Direct3DCompatibilityTests", "M: the tree tour starts no calculation", builds.LastTrace?.RequestId == traceBeforeTree);

        // Walk every tutorial by Далее only: no exception, the build stays identical (N, T, U), report each step.
        var traceBeforeWalk = builds.LastTrace?.RequestId;
        var pendingBefore = SafePending();
        foreach (var tutorial in HelpContent.Instance.Tutorials.Values.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (tutorial.Id == TutorialHost.OnboardingWelcome) continue;
            host.Start(tutorial.Id);
            await Idle();
            for (var guard = 0; host.Active?.Id == tutorial.Id && guard < 40; guard++)
            {
                if (host.CardKind == "requirement")
                {
                    walkthrough.Add(new { tutorial = tutorial.Id, step = 0, kind = "requirement", anchor = (string?)null, highlighted = false, note = TextOf(host.Card) });
                    Click(FindButton(host.Card, "TutorialAnyway"));
                    await Idle();
                    continue;
                }
                await Delay(30);
                var step = tutorial.Steps[host.StepIndex];
                walkthrough.Add(new
                {
                    tutorial = tutorial.Id, step = host.StepIndex + 1, kind = host.CardKind, anchor = step.Anchor,
                    highlighted = host.Highlighted is not null, note = TextOf(host.Card).Contains("Важно: ") ? "skippable" : ""
                });
                host.Next();
                await Idle();
            }
            if (host.IsShowing) host.Pause();
            await Idle();
        }
        Add("TutorialSafetyTests", "N: walking every tutorial leaves the build unchanged", BuildJson(window) == buildBefore);
        Add("TutorialSafetyTests", "T: the update tutorial installs and selects nothing", SafePending() == pendingBefore, pendingBefore ?? "no pending switch");
        Add("TutorialSafetyTests", "U: the craft tutorials change no build and spend nothing", BuildJson(window) == buildBefore && builds.LastTrace?.RequestId == traceBeforeWalk);
        var anchoredSteps = walkthrough.Count(w => ((dynamic)w).anchor is not null);
        var highlightedSteps = walkthrough.Count(w => ((dynamic)w).highlighted == true);
        Add("HelpAnchorTests", "R: tour steps with an anchor find a visible element", highlightedSteps >= anchoredSteps * 0.8,
            $"{highlightedSteps} of {anchoredSteps} anchored steps highlighted (others need data or a collapsed section)");

        // L — emulated DPI scaling: the spotlight still matches the element, the card stays readable.
        window.OpenTarget("build:smart-trade");
        await Idle();
        foreach (var scale in new[] { 1.25, 1.5, 2.0 })
        {
            var root = (FrameworkElement)window.Content;
            root.LayoutTransform = new ScaleTransform(scale, scale);
            window.Width = 1320 * Math.Min(scale, 1.4);
            window.Height = 820 * Math.Min(scale, 1.2);
            await Idle();
            host.Start("trade.tour");
            await Idle();
            await Delay(120);
            var element = host.Highlighted;
            var ok = element is not null && Math.Abs(FrameRect(window).Width - 8 - Bounds(window.TutorialLayer, element).Width) < 3;
            Add("HelpTooltipTests", $"L: emulated {scale * 100:0}% scaling keeps the highlight aligned", ok);
            if (scale == 1.5) Shot(window, home, "dpi-150");
            host.Pause();
            root.LayoutTransform = Transform.Identity;
        }
        window.Width = 1320;
        window.Height = 820;
        await Idle();

        // Q — memory: open and close tutorials repeatedly; anchors and handlers do not pile up.
        var anchorsBefore = HelpAnchors.LiveCount;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var heapBefore = GC.GetTotalMemory(true);
        for (var i = 0; i < 60; i++)
        {
            host.Start(i % 2 == 0 ? "trade.tour" : "trade.welcome");
            await Idle();
            host.Next();
            await Idle();
            host.Pause();
        }
        await Idle();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var heapAfter = GC.GetTotalMemory(true);
        Add("TutorialLifecycleTests", "Q: no anchors pile up after 60 tutorial runs", HelpAnchors.LiveCount <= anchorsBefore + 2, $"{anchorsBefore} → {HelpAnchors.LiveCount}");
        Add("PerformanceTests", "Q: managed heap after 60 runs grows less than 8 MB", heapAfter - heapBefore < 8 * 1048576,
            $"{(heapAfter - heapBefore) / 1048576.0:0.00} MB");

        // Tutorial opening latency and the learning centre.
        var open = Stopwatch.StartNew();
        host.Start("gear.tour");
        await Idle();
        var tutorialMs = open.Elapsed.TotalMilliseconds;
        host.Pause();
        Add("PerformanceTests", "tutorial opening latency (incl. navigation)", tutorialMs < 500, $"{tutorialMs:0} ms");
        window.OpenTarget("page:learning");
        await Idle();
        if (host.IsShowing) host.Skip();
        Shot(window, home, "settings-learning");
        Add("LearningModeTests", "Настройки → Обучение lists every tutorial of the visible sections", Descendants<ListBox>(window).Any(l => l.Name == "TutorialList" &&
            l.Items.Count == HelpContent.Instance.Tutorials.Values.Count(t => !ExileCore.App.HiddenSections.Contains(t.Target))));
        LearningService.Instance.ResetProgress();
        Add("TutorialPersistenceTests", "reset clears progress but not builds", LearningService.Instance.Status("trade.tour") == TutorialStatus.NotStarted && BuildJson(window) == buildBefore);
        window.OpenTarget("page:glossary");
        await Idle();
        if (host.IsShowing) host.Skip();
        Shot(window, home, "glossary");
        LearningService.Instance.Enabled = false;
        window.OpenTarget("build:overview");
        await Idle();
        Shot(window, home, "toggle-off");
        LearningService.Instance.Enabled = true;
        await Idle();
        if (host.IsShowing) host.Skip();
        Shot(window, home, "toggle-on");
        Add("TutorialSafetyTests", "N: the build is still identical at the end", BuildJson(window) == buildBefore);
    }

    // ---- Documentation screenshots ------------------------------------------------------------------------------------

    /// <summary>Real-window screenshots of help cards, welcome slides and tour steps in the main sections.</summary>
    internal static int Screens(string runtimePath, string storeJson, string output)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        File.Copy(storeJson, Path.Combine(home, "hub-builds.json"));
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", runtimePath);
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var code = 1;
        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                var services = new AppServices();
                var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40, Topmost = true };
                try
                {
                    window.Show();
                    await Idle();
                    var builds = window.HubPageView.Builds;
                    await Until(() => builds.LastTrace?.Parsed is not null, 90);
                    var host = window.Tutorials!;
                    async Task Tip(string target, string topic, string name)
                    {
                        window.OpenTarget(target);
                        await Delay(300);
                        if (host.IsShowing) host.Pause();
                        var icon = FindIcon(window, topic);
                        if (icon is null) { Console.WriteLine("no icon " + topic); return; }
                        icon.BringIntoView();
                        await Delay(100);
                        MoveMouse(window.WindowSectionText);
                        await Delay(80);
                        MoveMouse(icon);
                        await Delay(800);
                        Shot(window, home, name);
                        MoveMouse(window.WindowSectionText);
                        ContextHelp.Close();
                        await Delay(100);
                    }
                    async Task Step(string tutorial, int step, string name)
                    {
                        host.Start(tutorial);
                        await Delay(200);
                        if (host.CardKind == "requirement") { Click(FindButton(host.Card, "TutorialAnyway")); await Delay(150); }
                        while (host.Active is not null && host.StepIndex < step) { host.Next(); await Delay(120); }
                        await Delay(250);
                        Shot(window, home, name);
                        host.Pause();
                        await Delay(100);
                    }
                    LearningService.Instance.Enabled = false;
                    await Tip("build:overview", "Overview.EHP", "tip-overview-ehp");
                    await Tip("build:overview", "Overview.Resistances", "tip-overview-resistances");
                    await Tip("build:gear-optimizer", "Gear.Budget", "tip-gear-budget");
                    await Tip("build:gear-optimizer", "Gear.Slots", "tip-gear-slots");
                    await Tip("tool:craft", "Craft.ItemLevel", "tip-craft-item-level");
                    await Tip("build:optimizer", "Optimizer.Points", "tip-optimizer-points");
                    await Tip("build:configuration", "Config.Section", "tip-configuration");
                    await Tip("page:updates", "Updates.Channel", "tip-updates-channel");
                    LearningService.Instance.Enabled = true;
                    await Delay(200);
                    if (host.IsShowing) host.Pause();
                    await Step("overview.welcome", 0, "welcome-overview");
                    DumpWindows("after overview welcome");
                    await Step("craft.welcome", 0, "welcome-craft");
                    await Step("gear.welcome", 2, "welcome-gear-optimizer");
                    await Step("advisor.welcome", 4, "welcome-advisor");
                    await Step("onboarding.welcome", 4, "welcome-onboarding-learning");
                    await Step("onboarding.first-steps", 2, "tour-import-paste-code");
                    await Step("equipment.tour", 2, "tour-equipment-compare");
                    await Step("configuration.tour", 0, "tour-configuration-search");
                    await Step("gear.tour", 2, "tour-gear-lock-slots");
                    await Step("craft.simulator", 4, "tour-craft-currency");
                    await Step("advisor.tour", 0, "tour-advisor-goals");
                    await Step("updates.tour", 1, "tour-updates-check");
                    await Step("passives.tour", 2, "tour-passives-search");
                    window.OpenTarget("build:smart-trade");
                    await Delay(300);
                    if (host.IsShowing) host.Pause();
                    Shot(window, home, "inline-hints-smart-trade");
                    code = 0;
                }
                catch (Exception ex) { Console.WriteLine("FAIL " + ex); }
                finally
                {
                    try { await window.HubPageView.Builds.ShutdownAsync(); } catch { }
                    window.Hide();
                    services.Dispose();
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

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    private static void DumpWindows(string label)
    {
        var pid = Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var owner);
            if (owner == pid && IsWindowVisible(h) && System.Windows.Interop.HwndSource.FromHwnd(h) is { RootVisual: { } root })
                Console.WriteLine($"{label}: {root.GetType().Name} {(root as FrameworkElement)?.ActualWidth:0}x{(root as FrameworkElement)?.ActualHeight:0} text={TextOf(root)[..Math.Min(60, TextOf(root).Length)]}");
            return true;
        }, IntPtr.Zero);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------------

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    internal static void MoveMouse(FrameworkElement element)
    {
        var center = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        SetCursorPos((int)center.X, (int)center.Y);
    }

    private static void ContextHelpHover(HelpIcon icon) =>
        typeof(ContextHelp).GetMethod("HoverStarted", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [icon]);

    private static string BuildJson(MainWindow window) =>
        JsonSerializer.Serialize(window.HubPageView.Builds.CurrentBuild?.Snapshot(), new JsonSerializerOptions { IncludeFields = false });

    private static string? SafePending()
    {
        try { return RuntimeUpdates.Store.Read().Pending?.ToString(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static bool IsRightTop(Window window, FrameworkElement element)
    {
        var bounds = Bounds(window, element);
        return bounds.Top < 40 && bounds.Left > window.ActualWidth * 0.6;
    }

    private static Rect Bounds(Visual root, FrameworkElement element) =>
        element.TransformToVisual(root).TransformBounds(new Rect(element.RenderSize));

    private static Rect FrameRect(MainWindow window)
    {
        var frame = window.TutorialLayer.Children.OfType<Border>().First();
        return new Rect(Canvas.GetLeft(frame), Canvas.GetTop(frame), frame.Width, frame.Height);
    }

    private static bool FitsWorkArea(FrameworkElement card)
    {
        if (PresentationSource.FromVisual(card) is null) return false;
        var topLeft = card.PointToScreen(new Point(0, 0));
        var bottomRight = card.PointToScreen(new Point(card.ActualWidth, card.ActualHeight));
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)topLeft.X, (int)topLeft.Y)).WorkingArea;
        return topLeft.X >= screen.Left - 1 && topLeft.Y >= screen.Top - 1 && bottomRight.X <= screen.Right + 1 && bottomRight.Y <= screen.Bottom + 1;
    }

    internal static HelpIcon? FindIcon(DependencyObject root, string topic) =>
        Descendants<HelpIcon>(root).FirstOrDefault(i => i.Topic == topic && i.IsVisible);

    private static Button? FindButton(DependencyObject root, string id) =>
        Descendants<Button>(root).FirstOrDefault(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);

    private static void Click(Button? button) =>
        button?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static string TextOf(DependencyObject root) => string.Join(" ", Descendants<TextBlock>(root).Select(t => t.Text));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>([root]);
        var seen = new HashSet<DependencyObject>();
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current)) continue;
            if (current is T match) yield return match;
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++) queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            foreach (var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>()) queue.Enqueue(child);
        }
    }

    internal static void Shot(Window window, string home, string name)
    {
        try
        {
            var folder = Path.Combine(Path.GetDirectoryName(home)!, "screens");
            Directory.CreateDirectory(folder);
            // Screen capture includes the popups (help cards, tutorial cards) that a visual render would miss.
            var topLeft = window.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(window);
            var width = (int)(window.ActualWidth * dpi.DpiScaleX);
            var height = (int)(window.ActualHeight * dpi.DpiScaleY);
            using var bitmap = new System.Drawing.Bitmap(width, height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.CopyFromScreen((int)topLeft.X, (int)topLeft.Y, 0, 0, new System.Drawing.Size(width, height));
            bitmap.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception ex) { Console.WriteLine("screenshot " + name + ": " + ex.Message); }
    }

    internal static async Task Idle()
    {
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    internal static async Task Delay(int ms)
    {
        await Task.Delay(ms);
        await Idle();
    }

    internal static async Task Until(Func<bool> condition, int seconds)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            if (limit.Elapsed.TotalSeconds > seconds) throw new TimeoutException("waiting for a condition");
            await Task.Delay(50);
        }
    }

    private static int Write(string output, string name, List<Check> checks)
    {
        File.WriteAllText(Path.Combine(output, name + ".json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }));
        foreach (var check in checks) Console.WriteLine($"{(check.Passed ? "PASS" : "FAIL")} [{check.Group}] {check.Name} {check.Detail}");
        Console.WriteLine($"{checks.Count(c => c.Passed)}/{checks.Count} passed");
        return checks.All(c => c.Passed) ? 0 : 1;
    }
}
