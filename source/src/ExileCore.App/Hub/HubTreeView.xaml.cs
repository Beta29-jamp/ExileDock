using System.Windows;
using ExileCore.App.Theme;
using System.Windows.Controls;
using System.Windows.Input;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using ExileCore.App.Hub.Gpu;
using ExileCore.App.Services;
using ExileCore.Core.Localization;
using ExileCore.Core;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class HubTreeView : UserControl
{
    private HubTreeData? _data;
    private HubBuild? _build;
    private bool _loading;
    private bool _ready;
    private bool _shuttingDown;
    private bool _settingWeaponMode;
    private HubTreeNode? _attributeNode;
    private int? _navigationNode;
    private int[]? _optimizerHighlights;
    private int? _optimizerHover;
    internal event Action<int, int>? OptimizerRequested;
    internal event Action? OptimizerHoverChanged;
    private readonly DispatcherTimer _diagnosticsTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private GpuTreeHost? _gpuHost;
    internal GpuTreeHost? GpuHost => _gpuHost;
    internal bool BenchmarkGpu { get; set; }
    internal bool ForceWpf { get; set; }
    internal double GpuScenePreparationMs { get; private set; }

    public event Action? AllocationChanged;
    public event Action? PassiveSpecChanged;

    public HubTreeView()
    {
        InitializeComponent();
        CanvasView.NodeToggled += OnNodeToggled;
        CanvasView.NodeHovered += OnNodeHovered;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            AttributePopup.IsOpen = false;
            ClearHover();
            if (DiagnosticsPopup.IsOpen) ToggleDiagnostics();
        };
        PreviewKeyDown += (_, e) =>
        {
            if ((e.Key == Key.F9 || e.SystemKey == Key.F9) && _optimizerHover is int id)
            {
                OptimizerRequested?.Invoke(id, _build?.PassiveWeaponSet ?? 0);
                e.Handled = true;
                return;
            }
            if (e.Key != Key.F10 && e.SystemKey != Key.F10) return;
            ToggleDiagnostics();
            e.Handled = true;
        };
        _diagnosticsTimer.Tick += (_, _) => RefreshDiagnostics();
    }

    public bool IsReady => _ready;

    public void SetBuild(HubBuild? build)
    {
        if (!ReferenceEquals(_build, build)) AttributePopup.IsOpen = false;
        _build = build;
        _settingWeaponMode = true;
        WeaponMode.SelectedIndex = build?.PassiveWeaponSet ?? 0;
        SpecPicker.ItemsSource = build?.PassiveSpecs.Select((spec, index) =>
            string.IsNullOrWhiteSpace(spec.Title) ? $"Дерево {index + 1}" : spec.Title).ToArray();
        SpecPicker.SelectedIndex = build?.ActivePassiveSpec ?? -1;
        SpecPicker.Visibility = build?.PassiveSpecs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _settingWeaponMode = false;
        CanvasView.SetSelectedClass(build?.ClassName, build?.Ascendancy);
        ApplyAllocated();
    }

    public IReadOnlyCollection<int> Allocated => _build?.PassiveNodes ?? new List<int>();

    public async Task EnsureLoadedAsync()
    {
        if (_ready || _loading || _shuttingDown) return;
        _loading = true;
        LoadingText.Visibility = Visibility.Visible;
        LoadingText.Text = "Загрузка дерева пассивов…";
        try
        {
            _data = await Task.Run(HubTreeService.LoadAsync);
            if (_data is null)
            {
                LoadingText.Text = "Не удалось загрузить дерево. Проверь интернет и попробуй ещё раз.";
                StateText.Text = "ошибка";
                return;
            }
            var useGpu = !ForceWpf && !Environment.GetCommandLineArgs().Contains("--wpf-tree", StringComparer.Ordinal);
            var atlas = await Task.Run(TreeAssetAtlas.Load);
            if (_shuttingDown) return;
            CanvasView.SetData(_data, atlas, useGpu);
            _ready = true;
            LoadingText.Visibility = Visibility.Collapsed;
            CanvasView.FitView();
            StateText.Text = $"узлов: {_data.Nodes.Count}";
            ApplyAllocated();
            PrepareNodeTexts(_data);
            if (useGpu) await StartGpuPrototypeAsync();
            else StateText.Text = "WPF";
        }
        catch (Exception ex)
        {
            AppPaths.Log("passive tree initialization: " + ex);
            _ready = false;
            LoadingText.Visibility = Visibility.Visible;
            LoadingText.Text = "Не удалось открыть дерево пассивов.";
            StateText.Text = "ошибка";
            if (BenchmarkGpu) throw;
        }
        finally
        {
            _loading = false;
            if (_ready && _navigationNode is int pending) NavigateToNode(pending);
        }
    }

    internal void NavigateToNode(int id)
    {
        if (!_ready || _loading) { _navigationNode = id; return; }
        _navigationNode = null;
        if (!IsVisible || _data?.Nodes.GetValueOrDefault(id.ToString(System.Globalization.CultureInfo.InvariantCulture)) is not { } node) return;
        var marker = CanvasView.NodeHoverVisual(node);
        var current = CanvasView.GpuCamera;
        var zoom = Math.Max(current.Zoom, 0.075f);
        var middle = new System.Numerics.Vector2((float)CanvasView.ActualWidth / 2, (float)CanvasView.ActualHeight / 2);
        var camera = current with { Zoom = zoom, Offset = middle - marker.Position * zoom };
        CanvasView.SetCameraTransform(camera);
        _gpuHost?.SetCamera(camera);
        SetSearchHighlight([node.Id]);
        _gpuHost?.ShowHover(marker, []);
        OnNodeHovered(node, 0);
        if (_optimizerHighlights is { } handles)
        {
            SetSearchHighlight(handles.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            _optimizerHighlights = null;
        }
    }

    internal void NavigateOptimizer(int[] ids, int focus)
    {
        _optimizerHighlights = ids;
        NavigateToNode(focus);
    }

    internal void UpdateOptimizerHover(int id, string message)
    {
        if (_optimizerHover != id || !IsVisible) return;
        NodeOptimizerText.Text = message;
        NodeOptimizerText.Visibility = Visibility.Visible;
    }

    private async Task StartGpuPrototypeAsync()
    {
        var timer = Stopwatch.StartNew();
        try
        {
            var scene = await CanvasView.PrepareGpuSceneAsync();
            if (_shuttingDown) return;
            GpuScenePreparationMs = timer.Elapsed.TotalMilliseconds;
            var host = new GpuTreeHost(scene, CanvasView.GpuCamera, BenchmarkGpu);
            _gpuHost = host;
            host.RenderingFailed += FailGpuPrototype;
            host.PointerMoved += OnGpuPointerMoved;
            host.NodeClicked += CanvasView.ToggleGpuNode;
            host.DiagnosticsRequested += ToggleDiagnostics;
            TreeSurface.Children.Add(host);
            host.SetCamera(CanvasView.GpuCamera);
            UpdateGpuAllocation();
            host.SetSearch(CanvasView.GpuSearchRings());
            await host.FirstFrame.WaitAsync(TimeSpan.FromSeconds(12));
            if (!ReferenceEquals(_gpuHost, host)) return;
            CanvasView.Visibility = Visibility.Hidden;
            StateText.Text = "Direct3D 11";
            AppPaths.Log($"D3D11 tree: scene={GpuScenePreparationMs:F1}ms; " +
                $"first frame after {timer.Elapsed.TotalMilliseconds:F1}ms from scene preparation");
        }
        catch (Exception ex)
        {
            await HandleGpuFailureAsync(ex);
            if (BenchmarkGpu) throw;
        }
    }

    internal Task ShutdownAsync()
    {
        _shuttingDown = true;
        return StopGpuPrototypeAsync();
    }

    internal async Task StopGpuPrototypeAsync()
    {
        if (_gpuHost is not { } host)
        {
            if (!_shuttingDown) CanvasView.UseWpfFallback();
            return;
        }
        _gpuHost = null;
        host.RenderingFailed -= FailGpuPrototype;
        host.PointerMoved -= OnGpuPointerMoved;
        host.NodeClicked -= CanvasView.ToggleGpuNode;
        host.DiagnosticsRequested -= ToggleDiagnostics;
        CanvasView.HoverGpuNode(null);
        try
        {
            await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException ex)
        {
            AppPaths.Log("D3D11 tree shutdown: " + ex.Message);
        }
        TreeSurface.Children.Remove(host);
        host.Dispose();
        if (_shuttingDown) return;
        CanvasView.UseWpfFallback();
        CanvasView.Visibility = Visibility.Visible;
    }

    private void OnGpuPointerMoved(Vector2? world)
    {
        if (_gpuHost is not { } host) return;
        var hover = CanvasView.HoverGpuNode(world);
        host.ShowHover(hover, CanvasView.GpuRoute);
    }

    private async void FailGpuPrototype(Exception error) => await HandleGpuFailureAsync(error);

    private async Task HandleGpuFailureAsync(Exception error)
    {
        if (_shuttingDown || StateText.ToolTip is not null) return;
        StateText.ToolTip = error.Message;
        await StopGpuPrototypeAsync();
        StateText.Text = "WPF · Direct3D недоступен";
        AppPaths.Log("D3D11 tree fallback: " + error);
    }

    private void ApplyAllocated()
    {
        if (!_ready) return;
        var build = _build;
        CanvasView.BlockedPathNodes = build?.PassiveWeaponSets.Where(pair => pair.Value != build.PassiveWeaponSet)
            .Select(pair => pair.Key).ToHashSet() ?? [];
        CanvasView.SetAllocated(build?.PassiveNodes.Where(id =>
            !build.PassiveWeaponSets.TryGetValue(id, out var mode) || mode == build.PassiveWeaponSet) ?? []);
        UpdateGpuAllocation();
        if (CanvasView.HoveredNode is { } hovered)
        {
            OnNodeHovered(hovered, CanvasView.PathLength);
            _gpuHost?.ShowHover(CanvasView.NodeHoverVisual(hovered), CanvasView.GpuRoute);
        }
        CountText.Text = $"{_build?.PassiveNodes.Count ?? 0} узлов";
    }

    private void UpdateGpuAllocation()
    {
        if (_gpuHost is { } host)
            host.SetAllocation(CanvasView.Allocated, CanvasView.AvailableGpuNodes(), _build?.ClassName, _build?.Ascendancy,
                _build?.CurrentPassiveSpec.TreeVersion == PassiveAttributes.TreeVersion ? _build.CurrentPassiveSpec.Attributes : null);
    }

    internal void OnNodeToggled(HubTreeNode node, bool right)
    {
        if (_build is null || node.NumericId == 0) return;
        if (_build.CurrentPassiveSpec.TreeVersion != PassiveAttributes.TreeVersion)
        {
            SearchStatusText.Text = "Для изменения узлов нужно дерево 0.5.";
            return;
        }
        if (node.IsAscendancyStart || node.ClassStartIndex.Count != 0 || node.ClassesStart.Count != 0) return;
        var id = node.NumericId;
        var choice = ReadAttributeHotkey();
        var spec = _build.CurrentPassiveSpec;
        if (node.AttributeOptions is not null)
        {
            var allocated = CanvasView.Allocated.Contains(id);
            if (choice is { } hotkey) CommitPassive(node, hotkey);
            else if (right)
            {
                var current = spec.Attributes.GetValueOrDefault(id);
                CommitPassive(node, current is >= AttributeChoice.Strength and <= AttributeChoice.Intelligence
                    ? (AttributeChoice)((int)current % 3 + 1) : spec.LastSelectedAttribute);
            }
            else if (allocated || CanvasView.FindPath(node).Length != 0) OpenAttributePicker(node, allocated);
            return;
        }
        if (right && choice is null) return;
        if (CanvasView.Allocated.Contains(id) && !right) RemovePassive(node);
        else CommitPassive(node, choice);
    }

    internal void CommitPassive(HubTreeNode node, AttributeChoice? choice)
    {
        if (_build is not { } build || _data is null ||
            build.CurrentPassiveSpec.TreeVersion != PassiveAttributes.TreeVersion) return;
        var spec = build.CurrentPassiveSpec;
        var id = node.NumericId;
        var path = CanvasView.Allocated.Contains(id) ? [id] : CanvasView.FindPath(node);
        if (path.Length == 0) return;
        if (choice is { } selected) spec.LastSelectedAttribute = selected;
        var requested = string.IsNullOrEmpty(node.AscendancyId) ? build.PassiveWeaponSet : 0;
        var changed = false;
        foreach (var pathId in path)
        {
            if (!_data.Nodes.TryGetValue(pathId.ToString(), out var step) || step.IsAscendancyStart ||
                step.ClassStartIndex.Count != 0 || step.ClassesStart.Count != 0) continue;
            if (pathId == id && step.AttributeOptions is not null && choice is { } explicitChoice)
            {
                changed |= spec.Attributes.GetValueOrDefault(id) != explicitChoice;
                spec.Attributes[id] = explicitChoice;
            }
            if (CanvasView.Allocated.Contains(pathId)) continue;
            if (!build.PassiveNodes.Contains(pathId)) build.PassiveNodes.Add(pathId);
            if (requested > 0) build.PassiveWeaponSets[pathId] = requested;
            else build.PassiveWeaponSets.Remove(pathId);
            if (step.AttributeOptions is not null) spec.Attributes[pathId] = spec.LastSelectedAttribute;
            changed = true;
        }
        if (changed || choice is not null) PublishPassiveChange();
    }

    internal void RemovePassive(HubTreeNode node)
    {
        if (_build is not { } build || !build.PassiveNodes.Contains(node.NumericId)) return;
        var removed = new HashSet<int> { node.NumericId };
        for (var mode = 0; mode <= 2; mode++)
        {
            var visible = build.PassiveNodes.Where(id => !build.PassiveWeaponSets.TryGetValue(id, out var set) ||
                set == mode).ToHashSet();
            if (!visible.Contains(node.NumericId)) continue;
            var connected = CanvasView.ConnectedNodes(visible);
            visible.Remove(node.NumericId);
            connected.ExceptWith(CanvasView.ConnectedNodes(visible));
            foreach (var id in connected)
                if (build.PassiveNodes.Contains(id) && build.PassiveWeaponSets.GetValueOrDefault(id) == mode)
                    removed.Add(id);
        }
        build.PassiveNodes.RemoveAll(removed.Contains);
        foreach (var id in removed)
        {
            build.PassiveWeaponSets.Remove(id);
            build.CurrentPassiveSpec.Attributes.Remove(id);
        }
        PublishPassiveChange();
    }

    private void PublishPassiveChange()
    {
        ApplyAllocated();
        AllocationChanged?.Invoke();
    }

    private void OpenAttributePicker(HubTreeNode node, bool allocated)
    {
        if (node.AttributeOptions is not { } options) return;
        _attributeNode = node;
        NodePopup.IsOpen = false;
        AttributeOptionsPanel.Children.Clear();
        AttributeOptionsPanel.Children.Add(new TextBlock
        {
            Text = "Выберите атрибут", FontSize = 15, Foreground = Palette.Brush(Palette.AccentGold),
            Margin = new Thickness(0, 0, 0, 8)
        });
        var colors = new[] { Palette.Strength, Palette.Dexterity, Palette.Intelligence };
        System.Windows.Controls.Button? focus = null;
        for (var i = 0; i < options.Length; i++)
        {
            var choice = PassiveAttributes.Options[i];
            var option = options[i];
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(colors[i]);
            var box = new StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical };
            var selected = _build?.CurrentPassiveSpec.Attributes.GetValueOrDefault(node.NumericId) == choice.Choice;
            var shown = NodeText(node.NumericId, option.Name, option.Stats);
            box.Children.Add(new TextBlock { Text = (selected ? "✓  " : "") + choice.Label +
                    (GameLocalization.Text.Active ? "" : "  /  " + option.Name),
                Foreground = new System.Windows.Media.SolidColorBrush(color) });
            box.Children.Add(new TextBlock { Text = string.Join("\n", shown.Lines),
                FontSize = 11, Foreground = Palette.Brush(Palette.TextSecondary) });
            var button = new System.Windows.Controls.Button { Content = box, Style = (Style)FindResource("TreeButton"),
                Margin = new Thickness(0, 0, 0, 4) };
            button.Click += (_, _) => { AttributePopup.IsOpen = false; CommitPassive(node, choice.Choice); };
            AttributeOptionsPanel.Children.Add(button);
            if (focus is null || selected) focus = button;
        }
        if (allocated) AddAction("Снять узел", () => RemovePassive(node));
        AddAction("Отмена", () => { });
        var position = CanvasView.NodeHoverVisual(node).Position;
        var anchor = _gpuHost is { } host ? host.WorldToDips(position) : CanvasView.GpuCamera.WorldToScreen(position);
        AttributePopup.HorizontalOffset = anchor.X + 12;
        AttributePopup.VerticalOffset = anchor.Y + 12;
        AttributePopup.IsOpen = true;
        focus?.Focus();

        void AddAction(string text, Action action)
        {
            var button = new System.Windows.Controls.Button { Content = text, Style = (Style)FindResource("TreeButton"),
                Margin = new Thickness(0, 0, 0, 4) };
            button.Click += (_, _) => { AttributePopup.IsOpen = false; action(); };
            AttributeOptionsPanel.Children.Add(button);
        }
    }

    private void AttributePopup_Closed(object? sender, EventArgs e) => _attributeNode = null;

    private void AttributePopup_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { AttributePopup.IsOpen = false; e.Handled = true; }
    }

    private void SpecPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingWeaponMode || _build is null || SpecPicker.SelectedIndex < 0 ||
            SpecPicker.SelectedIndex == _build.ActivePassiveSpec) return;
        AttributePopup.IsOpen = false;
        _build.SelectPassiveSpec(SpecPicker.SelectedIndex);
        SetBuild(_build);
        PassiveSpecChanged?.Invoke();
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    private static AttributeChoice? ReadAttributeHotkey() => TranslateAttributeHotkey(key => GetKeyState(key) < 0);

    internal static AttributeChoice? TranslateAttributeHotkey(Func<int, bool> pressed)
    {
        if (pressed('2') || pressed('S') || pressed(0x62)) return AttributeChoice.Strength;
        if (pressed('3') || pressed('D') || pressed(0x63)) return AttributeChoice.Dexterity;
        if (pressed('1') || pressed('I') || pressed(0x61)) return AttributeChoice.Intelligence;
        return null;
    }

    private void WeaponMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingWeaponMode || _build is null || WeaponMode.SelectedIndex < 0) return;
        _build.PassiveWeaponSet = WeaponMode.SelectedIndex;
        ClearHover();
        ApplyAllocated();
        AllocationChanged?.Invoke();
    }

    private void ResetTree_Click(object sender, RoutedEventArgs e)
    {
        if (_build is null || (_build.PassiveNodes.Count == 0 && _build.CurrentPassiveSpec.Attributes.Count == 0)) return;
        if (ExileCore.App.Services.Dialogs.Show(Window.GetWindow(this), "Снять все пассивы, включая оба набора оружия?",
                "ExileDock", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            ResetAllocation();
    }

    internal void ResetAllocation()
    {
        if (_build is null) return;
        _build.PassiveNodes.Clear();
        _build.PassiveWeaponSets.Clear();
        _build.CurrentPassiveSpec.Attributes.Clear();
        _build.CurrentPassiveSpec.LastSelectedAttribute = AttributeChoice.Strength;
        ClearHover();
        ApplyAllocated();
        AllocationChanged?.Invoke();
    }

    private void OnNodeHovered(HubTreeNode? node, int pathLength)
    {
        if (_optimizerHover != node?.NumericId)
        {
            _optimizerHover = node?.NumericId;
            NodeOptimizerText.Text = "F9 · сравнить пассив";
            NodeOptimizerText.Visibility = node is not null && OptimizerRequested is not null ? Visibility.Visible : Visibility.Collapsed;
            OptimizerHoverChanged?.Invoke();
        }
        if (node is null || !IsVisible || _attributeNode is not null)
        {
            NodePopup.IsOpen = false;
            return;
        }
        var position = CanvasView.NodeHoverVisual(node).Position;
        var anchor = _gpuHost is { } host ? host.WorldToDips(position) : CanvasView.GpuCamera.WorldToScreen(position);
        NodePopup.HorizontalOffset = anchor.X + 16;
        NodePopup.VerticalOffset = anchor.Y + 16;
        var spec = _build?.CurrentPassiveSpec;
        var choice = spec?.Attributes.GetValueOrDefault(node.NumericId);
        var option = choice is >= AttributeChoice.Strength and <= AttributeChoice.Intelligence &&
            PassiveAttributes.For(spec!.TreeVersion, node.NumericId) is { } options ? options[(int)choice.Value - 1] : null;
        var text = NodeText(node.NumericId, option?.Name ?? node.Name, option?.Stats ?? node.Stats);
        // A chosen attribute is named by the attribute itself, which the node's own row ("Характеристика") does not say.
        var title = option is not null && GameLocalization.Text.Active ? PassiveAttributes.Options[(int)choice!.Value - 1].Label : text.Name;
        NodeTitle.Text = string.IsNullOrWhiteSpace(title) ? "Пассивный узел" : title;
        NodeStats.Text = string.Join("\n", text.Lines);
        NodeStats.Visibility = NodeStats.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NodeRouteText.Text = $"Кратчайший путь · узлов для добавления: {pathLength - 1}";
        NodeRoute.Visibility = pathLength > 1 ? Visibility.Visible : Visibility.Collapsed;
        NodePopup.IsOpen = true;
    }

    private void ClearHover()
    {
        CanvasView.HoverGpuNode(null);
        _gpuHost?.ShowHover(null, []);
        NodePopup.IsOpen = false;
        if (_optimizerHover is not null)
        {
            _optimizerHover = null;
            OptimizerHoverChanged?.Invoke();
        }
    }

    internal void ToggleDiagnostics()
    {
        DiagnosticsPopup.IsOpen = !DiagnosticsPopup.IsOpen;
        if (_gpuHost is { } host) host.DiagnosticsEnabled = DiagnosticsPopup.IsOpen;
        if (DiagnosticsPopup.IsOpen)
        {
            RefreshDiagnostics();
            _diagnosticsTimer.Start();
        }
        else _diagnosticsTimer.Stop();
    }

    private void RefreshDiagnostics()
    {
        var assembly = typeof(HubTreeView).Assembly;
        var version = assembly.GetName().Version?.ToString(3) ?? "N/A";
        var commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GitCommit")?.Value ?? "N/A";
        var gpu = _gpuHost is { FirstFrame.IsCompletedSuccessfully: true } active ? active : null;
        var (counters, intervals) = gpu?.Diagnostics() ?? (default, Array.Empty<double>());
        Array.Sort(intervals);
        string Value(Func<double> get, string unit) => intervals.Length == 0 ? "N/A" : $"{get():F2}{unit}";
        double Percentile(double q) => intervals[Math.Clamp((int)Math.Ceiling(q * intervals.Length) - 1, 0, intervals.Length - 1)];
        string Counter(int value) => gpu is null ? "N/A" : value.ToString();
        DiagnosticsText.Text = string.Join("\n",
            $"Renderer: {(gpu is not null ? "Direct3D 11" : _ready && _gpuHost is null ? "WPF" : "N/A")}",
            $"GPU: {counters.Adapter ?? "N/A"}", $"Аппаратный режим: {(counters.Adapter is null ? "N/A" : "да")}",
            $"FPS (DXGI): {Value(() => 1000 / intervals.Average(), "")}",
            $"Кадр: {Value(() => Percentile(0.5), " мс")}",
            $"P95 / P99: {Value(() => Percentile(0.95), " мс")} / {Value(() => Percentile(0.99), " мс")}",
            $"Draw calls: {Counter(counters.DrawCalls)}", $"Обновления буферов: {Counter(counters.Updates)}",
            $"Загрузки текстур: {Counter(counters.Uploads)}", $"Сборки GPU-сцены: {Counter(counters.SceneLoads)}",
            $"Кадры WPF: {CanvasView.WpfRenderCalls}", $"Версия: {version}", $"Git: {commit}");
    }

    private void Search_Click(object sender, RoutedEventArgs e) => Search();

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Search();
        e.Handled = true;
    }

    internal void Search()
    {
        if (_data is null) return;
        var query = (SearchBox.Text ?? "").Trim();
        if (query.Length == 0)
        {
            SetSearchHighlight([]);
            SearchStatusText.Text = "";
            return;
        }

        // Both languages are searched; a node is listed once whichever matched.
        var matches = _data.Nodes.Values
            .Where(n => NodeMatches(n, query))
            .Select(n => n.Id)
            .ToList();
        SetSearchHighlight(matches);
        SearchStatusText.Text = matches.Count == 0 ? "не найдено" : $"найдено: {matches.Count}";
    }

    private void ResetSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SetSearchHighlight([]);
        SearchStatusText.Text = "";
    }

    private static PassiveText NodeText(int id, string name, IReadOnlyList<string> stats) => GameLocalization.Text.PassiveNode(id, name, stats);

    // Bilingual search reads every node's Russian text: they are prepared off the UI thread, from a copy taken here.
    private static void PrepareNodeTexts(HubTreeData data)
    {
        if (!GameLocalization.Text.Active) return;
        var nodes = data.Nodes.Values.Select(n => (n.NumericId, n.Name, Stats: n.Stats.ToArray())).ToList();
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var node in nodes) NodeText(node.NumericId, node.Name, node.Stats);
            }
            catch (Exception ex)
            {
                AppPaths.Log("passive node texts: " + ex);
            }
        });
    }

    // The Russian name and lines of a node in the form the search compares, made once per node text.
    private static readonly ConditionalWeakTable<PassiveText, string> Searchable = new();

    /// <summary>Original or Russian name and description, ё read as е.</summary>
    internal static bool NodeMatches(HubTreeNode node, string query)
    {
        // The original data first, without copying strings: this runs for every node on every search.
        var wanted = query.Trim();
        if (node.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var stat in node.Stats)
            if (stat.Contains(wanted, StringComparison.OrdinalIgnoreCase) ||
                stat.Contains('[') && GameMarkup.Plain(stat).Contains(wanted, StringComparison.OrdinalIgnoreCase))
                return true;
        if (!GameLocalization.Text.Active) return false;
        var russian = Searchable.GetValue(NodeText(node.NumericId, node.Name, node.Stats),
            text => GameText.Fold(text.Name + "\n" + string.Join("\n", text.Lines)));
        return russian.Contains(GameText.Fold(wanted), StringComparison.Ordinal);
    }

    private void SetSearchHighlight(IEnumerable<string> matches)
    {
        CanvasView.SetHighlight(matches);
        if (_gpuHost is { } host) host.SetSearch(CanvasView.GpuSearchRings());
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomBy(1.25);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / 1.25);

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        ClearHover();
        CanvasView.FitView();
        _gpuHost?.SetCamera(CanvasView.GpuCamera);
    }

    private void ZoomBy(double factor)
    {
        ClearHover();
        if (_gpuHost is { } gpu) gpu.ZoomBy((float)factor);
        else CanvasView.ZoomBy(factor);
    }
}
