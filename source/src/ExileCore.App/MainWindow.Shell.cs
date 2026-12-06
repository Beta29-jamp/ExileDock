using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ExileCore.App.Controls;
using ExileCore.App.Services;
using ExileCore.Core;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ExileCore.App;

/// <summary>
/// The UI 2.0 shell: one sidebar for every section, a page header with sub-sections, and a status bar.
/// A section is either a part of the build workspace, one of the hub tools, or a page of this window.
/// </summary>
public partial class MainWindow
{
    private sealed record Segment(string Label, string Target);
    private sealed record Section(string Title, Segment[] Segments);
    private sealed class ShellState
    {
        public string Section { get; set; } = "overview";
        public Dictionary<string, string> Segments { get; set; } = new();
        public bool SidebarCollapsed { get; set; }
        public bool Diagnostics { get; set; }
    }

    // Target forms: build:<tag> (build workspace), tool:<name> (hub tool), page:<name> (window page).
    private static readonly Dictionary<string, Section> Sections = new()
    {
        ["overview"] = new("Обзор", [new("", "build:overview")]),
        ["equipment"] = new("Экипировка", [new("", "build:gear")]),
        ["skills"] = new("Умения", [new("", "build:skills")]),
        ["passives"] = new("Пассивки", [new("", "build:passives")]),
        ["configuration"] = new("Настройки боя", [new("", "build:configuration")]),
        ["calcs"] = new("Расчёты", [new("", "build:calcs")]),
        ["trade"] = new("Торговля", [new("Умный поиск", "build:smart-trade"), new("Прайс-чек", "page:price"),
            new("Рынок и валюта", "page:market"), new("Сообщения", "page:whispers"), new("Экономика", "tool:economy"),
            new("Фарм", "tool:farm")]),
        ["optimization"] = new("Оптимизация", [new("Экипировка", "build:gear-optimizer"), new("Пассивки и атрибуты", "build:optimizer")]),
        ["craft"] = new("Крафт", [new("", "tool:craft")]),
        ["advisor"] = new("Советник", [new("", "build:advisor")]),
        ["builds"] = new("Мои билды", [new("Сохранённые", "build:library"), new("Импорт и экспорт", "build:import"),
            new("Каталог билдов", "tool:catalog")]),
        ["settings"] = new("Настройки", [new("Общие", "page:settings"), new("Обучение", "page:learning"),
            new("Справочник терминов", "page:glossary"), new("Диагностика", "page:diagnostics")]),
        ["updates"] = new("Обновления", [new("", "page:updates")])
    };

    private ShellState _shell = new();
    private string _section = "overview";
    private bool _syncingNavigation;
    private bool _treeFocus;
    private DispatcherTimer? _diagnosticsTimer;
    private TimeSpan _lastCpu;
    private DateTime _lastSample;

    private static string ShellFile => Path.Combine(AppPaths.DataDir, "ui-state.json");

    /// <summary>Called once from the constructor, after InitializeComponent.</summary>
    private void InitializeShell()
    {
        try
        {
            if (File.Exists(ShellFile))
                _shell = JsonSerializer.Deserialize<ShellState>(File.ReadAllText(ShellFile)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppPaths.Log("shell state: " + ex.Message);
        }
        if (!Sections.ContainsKey(_shell.Section)) _shell.Section = "overview";
        InitializeLearning();

        var builds = HubPageView.Builds;
        builds.SectionShown += OnBuildSectionShown;
        builds.StatusChanged += text => CalculationStatusText.Text = text;
        HubPageView.ToolRequested += tool => SyncNavigation(tool == "craft" ? "craft" : _section, "tool:" + tool);
        AppVersionText.Text = $"ExileDock {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        RefreshRuntimeStatus();
        SetSidebarCollapsed(_shell.SidebarCollapsed);
        DiagnosticModeCheck.IsChecked = _shell.Diagnostics;

        var start = Sections.ContainsKey(_shell.Section) ? _shell.Section : "overview";
        if (NavItems().FirstOrDefault(r => r.Uid == start) is { } item)
        {
            if (item.IsChecked == true) Navigate(start);
            else item.IsChecked = true;
        }
    }

    private IEnumerable<RadioButton> NavItems() => NavPanel.Children.OfType<RadioButton>();

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingNavigation || PageHost is null || sender is not RadioButton { Uid: { Length: > 0 } section }) return;
        Navigate(section);
    }

    private void Navigate(string section, string? target = null)
    {
        if (!Sections.TryGetValue(section, out var definition)) return;
        _section = section;
        target ??= _shell.Segments.TryGetValue(section, out var remembered) && definition.Segments.Any(s => s.Target == remembered)
            ? remembered : definition.Segments[0].Target;
        // A hidden tab (remembered from an earlier version, or asked for) gives way to the section's first one.
        if (HiddenSections.Contains(target)) target = definition.Segments.First(s => !HiddenSections.Contains(s.Target)).Target;
        PageTitleText.Text = definition.Title;
        WindowSectionText.Text = definition.Title;
        BuildSegments(definition, target);
        ShowTarget(target);
        _shell.Section = section;
        _shell.Segments[section] = target;
        SaveShell();
    }

    private void BuildSegments(Section definition, string target)
    {
        SegmentBar.Children.Clear();
        if (definition.Segments.Length < 2) return;
        foreach (var segment in definition.Segments)
        {
            var button = new RadioButton
            {
                Content = segment.Label, Tag = segment.Target, GroupName = "PageSegment",
                IsChecked = segment.Target == target, Margin = new Thickness(0, 0, 4, 4),
                // Collapsed: no space, no focus and no arrow-key stop.
                Visibility = Show(!HiddenSections.Contains(segment.Target))
            };
            button.SetResourceReference(StyleProperty, "Segment");
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, "Segment-" + segment.Target.Replace(':', '-'));
            button.Checked += (_, _) =>
            {
                if (_syncingNavigation) return;
                _shell.Segments[_section] = segment.Target;
                ShowTarget(segment.Target);
                SaveShell();
            };
            SegmentBar.Children.Add(button);
        }
    }

    private void ShowTarget(string target)
    {
        var (kind, name) = (target.Split(':')[0], target.Split(':')[1]);
        PricePage.Visibility = Show(kind == "page" && name == "price");
        TradePage.Visibility = Show(kind == "page" && name == "whispers");
        MarketPage.Visibility = Show(kind == "page" && name == "market");
        SettingsPage.Visibility = Show(kind == "page" && name == "settings");
        if (kind == "page" && name == "updates" && UpdatesPage.Content is null) UpdatesPage.Content = new UpdatesView();
        UpdatesPage.Visibility = Show(kind == "page" && name == "updates");
        if (kind == "page" && name == "diagnostics" && DiagnosticsPage.Content is null) DiagnosticsPage.Content = new DiagnosticsView();
        DiagnosticsPage.Visibility = Show(kind == "page" && name == "diagnostics");
        if (kind == "page" && name == "learning" && LearningPage.Content is null) LearningPage.Content = CreateLearningView();
        LearningPage.Visibility = Show(kind == "page" && name == "learning");
        if (kind == "page" && name == "glossary" && GlossaryPage.Content is null) GlossaryPage.Content = new GlossaryView();
        GlossaryPage.Visibility = Show(kind == "page" && name == "glossary");
        HubPageView.Visibility = Show(kind is "build" or "tool");
        _syncingNavigation = true;
        try
        {
            if (kind == "build") HubPageView.ShowBuild(name);
            else if (kind == "tool") HubPageView.ShowTool(name);
        }
        finally { _syncingNavigation = false; }
        FocusTreeButton.Visibility = Show(target == "build:passives");
        if (target != "build:passives" && _treeFocus) SetTreeFocus(false);
        TargetShown(target);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A tool switched the build section itself (for example the advisor opened Smart Trade).</summary>
    private void OnBuildSectionShown(string tag)
    {
        if (_syncingNavigation) return;
        var target = "build:" + tag;
        var section = Sections.FirstOrDefault(s => s.Value.Segments.Any(x => x.Target == target)).Key;
        if (section is not null) SyncNavigation(section, target);
    }

    /// <summary>Moves the navigation highlight without opening anything again.</summary>
    private void SyncNavigation(string section, string target)
    {
        if (!Sections.TryGetValue(section, out var definition)) return;
        _syncingNavigation = true;
        try
        {
            if (NavItems().FirstOrDefault(r => r.Uid == section) is { } item) item.IsChecked = true;
            _section = section;
            PageTitleText.Text = definition.Title;
            WindowSectionText.Text = definition.Title;
            BuildSegments(definition, target);
            PricePage.Visibility = TradePage.Visibility = MarketPage.Visibility = Visibility.Collapsed;
            SettingsPage.Visibility = UpdatesPage.Visibility = DiagnosticsPage.Visibility = Visibility.Collapsed;
            LearningPage.Visibility = GlossaryPage.Visibility = Visibility.Collapsed;
            HubPageView.Visibility = Visibility.Visible;
            FocusTreeButton.Visibility = Show(target == "build:passives");
            _shell.Section = section;
            _shell.Segments[section] = target;
        }
        finally { _syncingNavigation = false; }
        SaveShell();
        TargetShown(target);
    }

    // ---- Sidebar, focus mode, shortcuts ----------------------------------------------------------------------

    private void CollapseSidebar_Click(object sender, RoutedEventArgs e) => SetSidebarCollapsed(!_shell.SidebarCollapsed);

    private void SetSidebarCollapsed(bool collapsed)
    {
        _shell.SidebarCollapsed = collapsed;
        Sidebar.Width = (double)FindResource(collapsed ? "SidebarCollapsedWidth" : "SidebarWidth");
        foreach (var group in new[] { NavGroupCharacter, NavGroupImprove, NavGroupSystem })
            group.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        foreach (var item in NavItems())
            item.ToolTip = collapsed ? (item.Content as string ?? "Обновления") : null;
        RuntimeStatusText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseButton.ToolTip = collapsed ? "Развернуть панель · Ctrl+B" : "Свернуть панель · Ctrl+B";
        SaveShell();
    }

    private void FocusTree_Click(object sender, RoutedEventArgs e) => SetTreeFocus(!_treeFocus);

    /// <summary>Gives the passive tree the whole window: no sidebar, page header or build header.</summary>
    private void SetTreeFocus(bool focus)
    {
        _treeFocus = focus;
        Sidebar.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        PageTitleText.Visibility = SegmentBar.Visibility = focus ? Visibility.Collapsed : Visibility.Visible;
        FocusTreeButton.Content = focus ? "Выйти из полноэкранного режима" : "Дерево на весь экран";
        HubPageView.Builds.SetCompact(focus);
    }

    /// <summary>Window shortcuts. Hotkey capture in the settings page takes precedence.</summary>
    private bool HandleShortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetSidebarCollapsed(!_shell.SidebarCollapsed);
            return true;
        }
        if (key == Key.F11 && _section == "passives")
        {
            SetTreeFocus(!_treeFocus);
            return true;
        }
        if (key == Key.F1 && Keyboard.FocusedElement is not Help.HelpIcon)
        {
            // F1: the tutorial of the section on screen (learning mode switches on as the user asked for it).
            _tutorials?.StartForCurrentSection();
            return true;
        }
        if (key == Key.Escape && _treeFocus)
        {
            SetTreeFocus(false);
            return true;
        }
        return false;
    }

    private void SaveShell()
    {
        try { AppPaths.WriteJsonFile(ShellFile, JsonSerializer.Serialize(_shell)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppPaths.Log("shell state save: " + ex.Message);
        }
    }

    // ---- Status bar ------------------------------------------------------------------------------------------

    private void RefreshRuntimeStatus()
    {
        var active = RuntimeUpdates.Current;
        var compatibility = RuntimeUpdates.Compatibility;
        var notice = active.Notice;
        RuntimeStatusText.Text = notice is null ? $"PoB2 {compatibility.Runtime} активен" : "PoB2: " + notice;
        RuntimeIcon.Data = (System.Windows.Media.Geometry)FindResource(notice is null ? "IconCheck" : "IconWarning");
        RuntimeIcon.Stroke = (System.Windows.Media.Brush)FindResource(notice is null ? "Success" : "Warning");
        try { UpdateDot.Visibility = RuntimeUpdates.Store.Read().Pending is null ? Visibility.Collapsed : Visibility.Visible; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            UpdateDot.Visibility = Visibility.Collapsed;
        }
    }

    private void DiagnosticMode_Changed(object sender, RoutedEventArgs e)
    {
        _shell.Diagnostics = DiagnosticModeCheck.IsChecked == true;
        SaveShell();
        DiagnosticsText.Visibility = Show(_shell.Diagnostics);
        if (!_shell.Diagnostics)
        {
            _diagnosticsTimer?.Stop();
            return;
        }
        // Two samples a second at most; nothing runs while diagnostic mode is off.
        _diagnosticsTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _diagnosticsTimer.Tick -= SampleDiagnostics;
        _diagnosticsTimer.Tick += SampleDiagnostics;
        _lastSample = DateTime.UtcNow;
        _lastCpu = Process.GetCurrentProcess().TotalProcessorTime;
        _diagnosticsTimer.Start();
    }

    private void SampleDiagnostics(object? sender, EventArgs e)
    {
        using var process = Process.GetCurrentProcess();
        var now = DateTime.UtcNow;
        var cpu = process.TotalProcessorTime;
        var share = (cpu - _lastCpu).TotalMilliseconds / Math.Max(1, (now - _lastSample).TotalMilliseconds) / Environment.ProcessorCount;
        _lastCpu = cpu;
        _lastSample = now;
        var engines = Process.GetProcessesByName("luajit");
        var count = engines.Length;
        foreach (var engine in engines) engine.Dispose();
        DiagnosticsText.Text = $"RAM {process.WorkingSet64 / 1048576.0:0} МБ · CPU {share * 100:0.0}% · LuaJIT {count} · потоков {process.Threads.Count}";
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(AppPaths.LogFile))
            Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
        else SaveStatusText.Text = "Журнал ещё не создан.";
    }
}
