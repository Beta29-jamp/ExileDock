using ExileCore.Core.SmartPrice;
using ExileCore.Core.Localization;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExileCore.App.Services;
using ExileCore.Core;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using MenuItem = System.Windows.Controls.MenuItem;
using ToolTip = System.Windows.Controls.ToolTip;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class EquipmentView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private const string Hint = "Правый клик по слоту открывает действия с предметом.";
    private static readonly Brush Bronze = Paint("#66563A"), Gold = Paint("#EAB96F"), Muted = Paint("#A0947A");
    private static readonly Brush Dark = Paint("#10100E"), Highlight = Paint("#3F2C1C");
    private static readonly Brush Text = Paint("#E2D8C4"), Panel = Paint("#171410");
    private static readonly Lazy<Brush> Grain = new(CreateGrain);
    private static readonly Dictionary<BitmapSource, BitmapSource?> Artwork = new();
    private readonly List<SlotControl> _slots = [];
    private readonly List<(int Set, Button Button)> _tabs = [];
    private readonly InventoryArtworkService? _artworkService;
    private HubBuild? _build;
    private Button? _selected;
    private bool _charmPending;
    private bool _artworkDiagnostics;

    internal event Action<string>? PasteRequested;
    internal event Action? CompareRequested;
    internal event Action<string>? ClearRequested;
    internal event Action<int>? WeaponSetRequested;

    public EquipmentView() : this(InventoryArtworkService.Shared) { }

    internal EquipmentView(InventoryArtworkService? artworkService)
    {
        _artworkService = artworkService;
        InitializeComponent();
        Board.Width = EquipmentLayout.Width;
        Board.Height = EquipmentLayout.Height;
        Place(Backplate, EquipmentLayout.Background);
        SurfaceGrain.Background = Grain.Value;
        var style = (Style)FindResource("EquipmentSocket");
        foreach (var entry in EquipmentLayout.Slots)
        {
            var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(EquipmentLayout.ItemPadding),
                SnapsToDevicePixels = true };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            var indicator = new TextBlock { VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Foreground = Muted, FontSize = 18 };
            var layers = new Grid { IsHitTestVisible = false };
            layers.Children.Add(indicator);
            layers.Children.Add(image);
            var button = new Button { Style = style, Content = layers, Background = Dark };
            var slot = new SlotControl(entry, button, image, indicator);
            _slots.Add(slot);
            AutomationProperties.SetName(button, entry.Label);
            button.Click += (_, _) => SelectSlot(button);
            button.PreviewKeyDown += (_, e) =>
            {
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
                if (e.Key == Key.V && slot.CanPaste) PasteRequested?.Invoke(slot.Key);
                else if (e.Key == Key.C && slot.Item is { IsEmpty: false } item) CopyItem(item);
                else return;
                e.Handled = true;
            };
            button.ContextMenuOpening += (_, _) => SelectSlot(button);
            slot.Paste.Click += (_, _) => PasteRequested?.Invoke(slot.Key);
            slot.Copy.Click += (_, _) => { if (slot.Item is { IsEmpty: false } item) CopyItem(item); };
            slot.Clear.Click += (_, _) => ClearRequested?.Invoke(slot.Key);
            button.ContextMenu = new ContextMenu { Background = Panel, Foreground = Text, BorderBrush = Bronze };
            button.ContextMenu.Items.Add(slot.Paste);
            button.ContextMenu.Items.Add(slot.Copy);
            button.ContextMenu.Items.Add(slot.Clear);
            var price = new MenuItem { Header = "Оценить в прайс-чеке" };
            price.Click += (_, _) => { if (slot.Item is { IsEmpty: false } item) Services.PriceCheckEntry.Open(item.RawText); };
            button.ContextMenu.Items.Add(price);
            var compare = new MenuItem { Header = "Сравнить предмет из буфера…" };
            compare.Click += (_, _) => CompareRequested?.Invoke();
            button.ContextMenu.Items.Add(compare);
            button.ContextMenu.Items.Add(new Separator());
            var diagnostics = new MenuItem { Header = "Диагностика изображений", IsCheckable = true, InputGestureText = "F9" };
            var reload = new MenuItem { Header = "Обновить изображения экипировки" };
            var open = new MenuItem { Header = "Открыть исходный файл" };
            diagnostics.Click += (_, _) => ToggleArtworkDiagnostics();
            reload.Click += (_, _) =>
            {
                _artworkService?.Refresh();
                foreach (var entry in _slots) CancelArtwork(entry);
                Refresh();
            };
            open.Click += (_, _) => OpenArtwork(slot);
            button.ContextMenu.Items.Add(diagnostics);
            button.ContextMenu.Items.Add(reload);
            button.ContextMenu.Items.Add(open);
            button.ContextMenuOpening += (_, _) =>
            {
                diagnostics.IsChecked = _artworkDiagnostics;
                open.Visibility = _artworkDiagnostics ? Visibility.Visible : Visibility.Collapsed;
                open.IsEnabled = slot.Artwork?.LocalPath is { Length: > 0 };
            };
            button.ToolTip = new ToolTip();
            button.ToolTipOpening += (_, _) =>
            {
                if (_artworkDiagnostics && slot.Item is { IsEmpty: false })
                {
                    button.ToolTip = CreateArtworkTooltip(slot);
                    return;
                }
                if (slot.Tooltip is null)
                    slot.Tooltip = CreateTooltip(slot.Layout.Label, slot.Item, slot.Image.Source is not null, slot.LockMessage);
                button.ToolTip = slot.Tooltip;
            };
            Add(button, entry.Bounds);
        }
        foreach (var (set, bounds) in EquipmentLayout.WeaponTabs)
        {
            var label = new TextBlock { Text = set == 1 ? "I" : "II", FontFamily = new System.Windows.Media.FontFamily("Georgia"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var button = new Button { Style = style, Content = label, ToolTip = $"Комплект оружия {label.Text}" };
            AutomationProperties.SetName(button, $"Комплект оружия {label.Text}");
            button.Click += (_, _) => WeaponSetRequested?.Invoke(set);
            _tabs.Add((set, button));
            Add(button, bounds);
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F9) return;
            ToggleArtworkDiagnostics();
            e.Handled = true;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Refresh();
            else foreach (var slot in _slots)
                if (slot.Request is not null) CancelArtwork(slot);
        };
        Refresh();
    }

    internal void SetBuild(HubBuild? build, bool charmPending = false)
    {
        if (!ReferenceEquals(_build, build)) SelectSlot(null);
        _build = build;
        _charmPending = charmPending;
        if (IsVisible) Refresh();
    }

    internal void ShowStatus(string message) => Help.Text = message;

    /// <summary>The names, tooltips and the open item in the language that was just chosen (no recalculation).</summary>
    public void OnLanguageChanged()
    {
        foreach (var slot in _slots) slot.Tooltip = null;
        Refresh();
    }

    private void Refresh()
    {
        var set = _build?.ActiveGearSet == 2 ? 2 : 1;
        var charmLimit = !_charmPending && int.TryParse(_build?.Stats.FirstOrDefault(s => s.Name == "CharmLimit")?.Value,
            out var limit) ? Math.Clamp(limit, 0, 3) : 0;
        foreach (var tab in _tabs)
        {
            tab.Button.IsEnabled = _build is not null;
            tab.Button.Foreground = tab.Set == set ? Gold : Muted;
            tab.Button.BorderBrush = tab.Set == set ? Gold : Bronze;
            tab.Button.Background = tab.Set == set ? Highlight : Dark;
        }
        foreach (var slot in _slots)
        {
            var previousKey = slot.Key;
            slot.Key = set == 2 ? slot.Layout.SwapSlot ?? slot.Layout.Slot : slot.Layout.Slot;
            slot.Item = _build?.Gear.FirstOrDefault(g => g.Slot == slot.Key);
            slot.Button.DataContext = slot.Item;
            var hasItem = slot.Item is { IsEmpty: false };
            var charmIndex = slot.Key.StartsWith("Чарм ", StringComparison.Ordinal) ? slot.Key[^1] - '0' : 0;
            var locked = charmIndex > charmLimit;
            slot.CanPaste = _build is not null && !locked;
            slot.Paste.IsEnabled = slot.CanPaste;
            slot.Paste.Header = hasItem ? "Заменить из буфера" : "Вставить из буфера";
            slot.Clear.IsEnabled = hasItem;
            slot.Copy.IsEnabled = hasItem && !string.IsNullOrWhiteSpace(slot.Item?.RawText);
            UpdateArtwork(slot);
            slot.Indicator.Text = hasItem && slot.Image.Source is null ? "◇" : locked && !hasItem ? "×" : "";
            slot.Button.Opacity = locked ? (hasItem ? 0.76 : 0.55) : 1;
            var lockMessage = !locked ? null : _charmPending
                ? "Доступность проверяется в PoB2." : $"Доступных ячеек для оберегов по данным PoB2: {charmLimit}.";
            if (previousKey != slot.Key || slot.TooltipData != slot.Item?.RawText || slot.LockMessage != lockMessage)
            {
                slot.Tooltip = null;
                slot.TooltipData = slot.Item?.RawText;
                slot.LockMessage = lockMessage;
            }
            AutomationProperties.SetName(slot.Button, hasItem
                ? $"{slot.Layout.Label}: {GameNames.Item(slot.Item!.Display)}" : slot.Layout.Label);
        }
        Help.Text = _build?.Gear.Any(g => g.Slot == "Флакон / чарм" && !g.IsEmpty) == true
            ? "У старого предмета не определён слот. Он сохранён в данных билда." : Hint;
        if (_detail is not null) ShowDetails(_detail);
    }

    internal void FocusSlot(string key)
    {
        if (_slots.Find(slot => slot.Key == key) is not { } found) return;
        SelectSlot(found.Button);
        found.Button.Focus();
        found.Button.BringIntoView();
    }

    private void SelectSlot(Button? button)
    {
        if (_selected is not null) _selected.BorderBrush = Bronze;
        _selected = button;
        if (button is not null) button.BorderBrush = Gold;
        ShowDetails(_slots.FirstOrDefault(s => ReferenceEquals(s.Button, button)));
    }

    // ---- Selected item panel (UI 2.0): only the chosen item, not every equipped one ----

    internal event Action<string>? TradeRequested;
    internal event Action? CraftRequested;
    private SlotControl? _detail;

    private void ShowDetails(SlotControl? slot)
    {
        _detail = slot;
        if (slot is null)
        {
            DetailTitle.Text = "Выбранный предмет";
            DetailContent.Content = null;
            DetailHint.Visibility = Visibility.Visible;
            DetailActions.IsEnabled = false;
            return;
        }
        DetailTitle.Text = slot.Layout.Label;
        DetailHint.Visibility = Visibility.Collapsed;
        DetailContent.Content = CreateItemContent(slot.Layout.Label, slot.Item, slot.Image.Source is not null, slot.LockMessage, out _);
        DetailActions.IsEnabled = true;
        DetailPaste.IsEnabled = slot.CanPaste;
        DetailCopy.IsEnabled = DetailClear.IsEnabled = slot.Item is { IsEmpty: false };
    }

    private void DetailPaste_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is { CanPaste: true } slot) PasteRequested?.Invoke(slot.Key);
    }

    private void DetailCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_detail?.Item is { IsEmpty: false } item) CopyItem(item);
    }

    private void DetailClear_Click(object sender, RoutedEventArgs e)
    {
        if (_detail is { } slot) ClearRequested?.Invoke(slot.Key);
    }

    private void DetailCompare_Click(object sender, RoutedEventArgs e) => CompareRequested?.Invoke();
    private void DetailTrade_Click(object sender, RoutedEventArgs e) => TradeRequested?.Invoke(_detail?.Key ?? "");
    private void DetailCraft_Click(object sender, RoutedEventArgs e) => CraftRequested?.Invoke();

    private void ToggleDetails_Click(object sender, RoutedEventArgs e)
    {
        var shown = DetailPanel.Visibility == Visibility.Visible;
        DetailPanel.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        ToggleDetails.Content = shown ? "Показать панель предмета" : "Скрыть панель";
    }

    private void CopyItem(HubGearItem item)
    {
        try { System.Windows.Clipboard.SetText(item.RawText); ShowStatus("Данные предмета скопированы."); }
        catch (System.Runtime.InteropServices.ExternalException) { ShowStatus("Буфер обмена занят."); }
    }

    private void UpdateArtwork(SlotControl slot)
    {
        var item = slot.Item;
        var identity = item is { IsEmpty: false } ? (item.Name, item.BaseType, item.Rarity) : default;
        if (identity == slot.Identity && (identity != default || slot.Image.Source is null)) return;
        CancelArtwork(slot);
        slot.Identity = identity;
        slot.Artwork = null;
        slot.Asset = null;
        slot.Image.Source = item is { IsEmpty: false } ? ResolveThumbnail(item) : null;
        if (_artworkService is null || item is not { IsEmpty: false }) return;
        var request = new CancellationTokenSource();
        slot.Request = request;
        slot.Load = LoadArtworkAsync(slot, identity, request);
    }

    private async Task LoadArtworkAsync(SlotControl slot, (string? Name, string? Base, string? Rarity) identity,
        CancellationTokenSource request)
    {
        try
        {
            var token = request.Token;
            var asset = await Task.Run(() => InventoryArtworkService.FindAsset(identity.Name ?? "",
                identity.Base ?? "", identity.Rarity ?? ""), token);
            if (!ReferenceEquals(slot.Request, request) || token.IsCancellationRequested) return;
            slot.Asset = asset;
            if (asset is null) return;
            var result = await _artworkService!.GetAsync(asset, token);
            if (!ReferenceEquals(slot.Request, request) || token.IsCancellationRequested || result is null) return;
            slot.Artwork = result;
            slot.Image.Source = result.Bitmap;
            slot.Indicator.Text = "";
            slot.Tooltip = null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(slot.Request, request)) slot.Request = null;
            request.Dispose();
        }
    }

    private static void CancelArtwork(SlotControl slot)
    {
        slot.Request?.Cancel();
        slot.Request = null;
        slot.Identity = default;
    }

    internal static BitmapSource? ResolveThumbnail(HubGearItem item)
    {
        var atlas = ItemIconAtlas.Instance;
        var rarity = item.Rarity?.ToUpperInvariant();
        var bitmap = rarity is "UNIQUE" or "УНИКАЛЬНЫЙ"
            ? atlas.Get(item.Name) ?? atlas.Get(item.BaseType) : atlas.Get(item.BaseType) ?? atlas.Get(item.Name);
        if (bitmap is null && (rarity is "MAGIC" or "ВОЛШЕБНЫЙ"))
            bitmap = atlas.Get(atlas.MatchMagicEquipmentBase(item.Name));
        if (bitmap is null) return null;
        if (Artwork.TryGetValue(bitmap, out var cached)) return cached;
        return Artwork[bitmap] = InventoryArtworkService.CropAlpha(bitmap);
    }

    internal Task WaitForArtworkAsync() => Task.WhenAll(_slots.Select(s => s.Load));

    internal IEnumerable<ArtworkMeasurement> MeasureArtwork()
        => _slots.Where(s => s.Item is { IsEmpty: false }).Select(MeasureArtwork);

    internal sealed record ArtworkMeasurement(string Slot, string Name, string Base, string Rarity, string? AssetPath,
        string? SourceUrl, string? CachePath, int OriginalWidth, int OriginalHeight, int DecodedWidth, int DecodedHeight,
        int VisibleWidth, int VisibleHeight,
        double ControlWidth, double ControlHeight, double DisplayWidth, double DisplayHeight, double DpiX, double DpiY,
        double ViewScale, double Upscaling, string CacheMode, string ScalingMode);

    private ArtworkMeasurement MeasureArtwork(SlotControl slot)
    {
        var art = slot.Artwork;
        var bitmap = (BitmapSource?)slot.Image.Source;
        var scale = Board.TransformToAncestor(this).TransformBounds(new Rect(0, 0, 1, 1)).Width;
        var dpi = VisualTreeHelper.GetDpi(slot.Image);
        var width = slot.Image.ActualWidth;
        var height = slot.Image.ActualHeight;
        var fit = bitmap is null ? 0 : Math.Min(width / bitmap.Width, height / bitmap.Height);
        var displayWidth = (bitmap?.Width ?? 0) * fit * scale * dpi.DpiScaleX;
        var displayHeight = (bitmap?.Height ?? 0) * fit * scale * dpi.DpiScaleY;
        var upscale = bitmap is null ? 0 : Math.Max(displayWidth / bitmap.PixelWidth, displayHeight / bitmap.PixelHeight);
        return new(slot.Key, slot.Item!.Name, slot.Item.BaseType, slot.Item.Rarity, slot.Asset?.Path,
            slot.Asset?.Url.AbsoluteUri, art?.LocalPath, art?.OriginalWidth ?? (bitmap is null ? 0 : 40),
            art?.OriginalHeight ?? (bitmap is null ? 0 : 40), art?.OriginalWidth ?? (bitmap is null ? 0 : 40),
            art?.OriginalHeight ?? (bitmap is null ? 0 : 40), bitmap?.PixelWidth ?? 0, bitmap?.PixelHeight ?? 0,
            width, height, displayWidth, displayHeight, dpi.DpiScaleX, dpi.DpiScaleY, scale, upscale,
            art?.CacheMode ?? (bitmap is null ? "нет изображения" : "атлас 40 × 40"),
            RenderOptions.GetBitmapScalingMode(slot.Image).ToString());
    }

    private ToolTip CreateArtworkTooltip(SlotControl slot)
    {
        var m = MeasureArtwork(slot);
        var content = new TextBlock
        {
            Text = $"{m.Name}\n{m.Base} · {m.Rarity}\nИсточник: {m.CacheMode}\n" +
                   $"Файл: {m.AssetPath ?? "встроенный атлас"}\n{m.SourceUrl}\n{m.CachePath}\n" +
                   $"Исходник: {m.OriginalWidth} × {m.OriginalHeight} px\nДекодировано: {m.DecodedWidth} × {m.DecodedHeight} px\n" +
                   $"Видимая область: {m.VisibleWidth} × {m.VisibleHeight} px\n" +
                   $"Контрол: {m.ControlWidth:F0} × {m.ControlHeight:F0} DIP\nЭкран: {m.DisplayWidth:F0} × {m.DisplayHeight:F0} px\n" +
                   $"DPI: {m.DpiX:P0} × {m.DpiY:P0} · Viewbox: {m.ViewScale:F2}×\nУвеличение: {m.Upscaling:F2}× · {m.ScalingMode}",
            Foreground = Text, TextWrapping = TextWrapping.Wrap
        };
        return new ToolTip { Content = content, MaxWidth = 560, Background = Panel, BorderBrush = Gold,
            BorderThickness = new Thickness(1), Padding = new Thickness(10), Placement = PlacementMode.Mouse };
    }

    private void ToggleArtworkDiagnostics()
    {
        _artworkDiagnostics = !_artworkDiagnostics;
        ShowStatus(_artworkDiagnostics ? "Диагностика изображений включена. Наведи курсор на предмет." : Hint);
    }

    private void OpenArtwork(SlotControl slot)
    {
        if (slot.Artwork?.LocalPath is not { Length: > 0 } path || !File.Exists(path)) return;
        try { using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { ShowStatus("Не удалось открыть файл изображения."); }
    }

    internal static ToolTip CreateTooltip(string label, HubGearItem? gear, bool artwork, string? locked)
    {
        var content = CreateItemContent(label, gear, artwork, locked, out var accent);
        return new ToolTip { Placement = PlacementMode.Mouse, MaxWidth = 420, Foreground = Text, Background = Panel,
            BorderBrush = accent, BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 8),
            Content = new ScrollViewer { MaxHeight = 475, Content = content } };
    }

    /// <summary>The game-like item description shared by the tooltip and the selected-item panel.</summary>
    internal static StackPanel CreateItemContent(string label, HubGearItem? gear, bool artwork, string? locked, out Brush accent)
    {
        var content = new StackPanel();
        var filled = gear is { IsEmpty: false };
        var rarity = gear?.Rarity?.ToUpperInvariant();
        accent = !filled ? Gold : rarity switch
        {
            "UNIQUE" or "УНИКАЛЬНЫЙ" => Paint("#D29455"), "RARE" or "РЕДКИЙ" => Paint("#E6D277"),
            "MAGIC" or "ВОЛШЕБНЫЙ" => Paint("#9CAFFD"), _ => Text
        };
        content.Children.Add(new TextBlock { Text = filled ? GameNames.Item(gear!.Display) : label, FontFamily = new System.Windows.Media.FontFamily("Georgia"),
            Foreground = accent, FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
        if (filled)
        {
            var baseType = rarity is "MAGIC" or "ВОЛШЕБНЫЙ"
                ? ItemIconAtlas.Instance.MatchMagicEquipmentBase(gear!.Name) ?? gear.BaseType : gear!.BaseType;
            var game = GameLocalization.Text;
            var subtitle = string.Join(" · ", new[]
                {
                    baseType == gear.Display || baseType is null ? null : GameNames.Base(baseType),
                    ItemTextLocalizer.Rarity(game, gear.Rarity ?? "")
                }.Where(s => !string.IsNullOrWhiteSpace(s)));
            var local = ItemCategories.Of(new PriceItem { BaseType = baseType ?? "", ItemClass = "" }) is var kind && (kind.IsWeapon || kind.IsArmour);
            if (subtitle.Length > 0) content.Children.Add(Line(subtitle, accent));
            var rows = gear.RawText.Replace("\r", "").Split('\n').Select(s => s.Trim()).ToArray();
            var header = Array.FindIndex(rows, s => s.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase));
            foreach (var row in rows.Skip(Math.Max(0, header + 1)).Where(s => s.Length != 0))
            {
                if (row == gear.Name || row == gear.BaseType || row.StartsWith("Unique ID:", StringComparison.OrdinalIgnoreCase)) continue;
                if (row.StartsWith("---", StringComparison.Ordinal)) { content.Children.Add(new Separator { Background = Bronze }); continue; }
                var clean = Regex.Replace(row, @"\{(?:variant|range):[^}]*\}", "");
                clean = TextUtil.StripTradeMarkup(clean);
                var corrupted = clean.Equals("Corrupted", StringComparison.OrdinalIgnoreCase);
                if (game.Active) clean = ItemTextLocalizer.Line(game, clean, local);
                else
                {
                    clean = clean.Replace("{implicit}", "Неявное: ").Replace("{rune}", "Руна: ").Replace("{enchant}", "Зачарование: ");
                    clean = clean.Replace("LevelReq:", "Требуется уровень:").Replace("Implicits:", "Неявных свойств:");
                }
                content.Children.Add(Line(clean, corrupted ? Paint("#F39583") : Text));
            }
            if (!artwork) content.Children.Add(Line("Изображение предмета недоступно.", Muted));
        }
        if (locked is not null) content.Children.Add(Line(locked, Muted));
        if (!filled && locked is null) content.Children.Add(Line("Вставить предмет из буфера обмена", Muted));
        return content;

        static TextBlock Line(string value, Brush brush) => new()
            { Text = value, Foreground = brush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
    }

    private void Add(FrameworkElement element, Rect bounds)
    {
        Place(element, bounds);
        Board.Children.Add(element);
    }

    private static void Place(FrameworkElement element, Rect bounds)
    {
        Canvas.SetLeft(element, bounds.X);
        Canvas.SetTop(element, bounds.Y);
        element.Width = bounds.Width;
        element.Height = bounds.Height;
    }

    private static Brush Paint(string value)
    {
        var brush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static Brush CreateGrain()
    {
        const int size = 192;
        const int stride = size * 4;
        var pixels = new byte[size * stride];
        var random = new Random(27);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var i = y * stride + x * 4;
            var grain = random.Next(0, 25);
            var wave = Math.Sin(Math.Tau * (x + 2 * y) / size) + Math.Cos(Math.Tau * (2 * x - y) / size)
                + Math.Sin(Math.Tau * (5 * x + 3 * y) / size) / 2;
            var tone = 0.5 + wave / 5;
            pixels[i] = (byte)(27 + 36 * tone);
            pixels[i + 1] = (byte)(27 + 51 * tone);
            pixels[i + 2] = (byte)(27 + 67 * tone);
            pixels[i + 3] = (byte)(grain + 14);
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        var brush = new ImageBrush(bitmap) { ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, size, size), TileMode = TileMode.Tile };
        brush.Freeze();
        return brush;
    }

    private sealed record SlotControl(EquipmentSlotLayout Layout, Button Button, Image Image, TextBlock Indicator)
    {
        public string Key { get; set; } = Layout.Slot;
        public HubGearItem? Item { get; set; }
        public bool CanPaste { get; set; }
        public ToolTip? Tooltip { get; set; }
        public string? TooltipData { get; set; }
        public string? LockMessage { get; set; }
        public (string? Name, string? Base, string? Rarity) Identity { get; set; }
        public InventoryArtwork? Artwork { get; set; }
        public ArtworkAsset? Asset { get; set; }
        public CancellationTokenSource? Request { get; set; }
        public Task Load { get; set; } = Task.CompletedTask;
        public MenuItem Paste { get; } = new() { InputGestureText = "Ctrl+V" };
        public MenuItem Copy { get; } = new() { Header = "Копировать данные", InputGestureText = "Ctrl+C" };
        public MenuItem Clear { get; } = new() { Header = "Снять предмет" };
    }
}
