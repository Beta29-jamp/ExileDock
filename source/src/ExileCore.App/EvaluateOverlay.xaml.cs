using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ExileCore.App.Controls;
using ExileCore.App.Help;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace ExileCore.App;

/// <summary>
/// The Evaluate overlay: the whole price check next to the game — choose modifiers, bounds, profile and trade filters,
/// search and read the listings — without opening the main window. It is an ordinary topmost window of this process:
/// nothing is injected into the game, no input is forwarded to it, and the game keeps working outside the window.
/// It shows the same <see cref="PriceSession"/> as the price page.
/// </summary>
public partial class EvaluateOverlay : Window, ExileCore.App.Services.ILanguageAware
{
    private readonly AppServices _services;
    private readonly PriceSession _session;
    private readonly Dictionary<string, OverlayRow> _rows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _shown = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _hideTimer = new();
    private bool _syncing;
    private bool _showHidden;
    private bool _anchored;
    private bool _hiddenBySwitch;
    private bool _clickThrough;
    private bool _exiting;
    private bool _touched;
    private IntPtr _handle;
    private string _sort = "Price";
    private bool _ascending = true;
    private object? _pressed;
    private string? _note;
    private readonly List<HeaderFilterRow> _header;
    private bool _priceInvalid;
    /// <summary>A new check failed, so what is shown belongs to the item checked before it.</summary>
    private bool _previous;

    public EvaluateOverlay(AppServices services)
    {
        _services = services;
        _session = services.Session;
        InitializeComponent();
        Services.UiLocalizer.Enable(this);
        _header = Enum.GetValues<ItemFilterKind>().Select(kind => new HeaderFilterRow(_session, kind, this, UpdateSearchButton)).ToList();
        HeaderList.ItemsSource = _header;
        EstimateHelp.Details = () => PriceText.EstimateDetails(_session, Settings.PriceDisplayCurrency);
        FillCombos();
        _session.Changed += OnSessionChanged;
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!Settings.OverlayPinned && !_touched && !IsMouseOver) HideOverlay(userClosed: false);
        };
        PreviewKeyDown += Window_PreviewKeyDown;
        PreviewMouseDown += (_, _) => Touch();
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_handle)?.AddHook(WndProc);
            ApplyOpacity();
        };
        Closing += (_, e) =>
        {
            if (_exiting) return;
            // Alt+F4 hides the overlay; the window is reused for the next item.
            e.Cancel = true;
            HideOverlay(userClosed: true);
        };
        UpdatePin();
        Render();
    }

    private AppSettings Settings => _services.Settings;
    private PriceQueryState? State => _session.State;

    /// <summary>The overlay stays where the user can see it only while the game (or ExileDock) is in front.</summary>
    internal bool HiddenBySwitch => _hiddenBySwitch;
    internal IReadOnlyCollection<OverlayRow> RowModels => _rows.Values;
    internal IReadOnlyList<HeaderFilterRow> HeaderModels => _header;
    /// <summary>The suggestions currently offered under «Расширить поиск».</summary>
    internal IEnumerable<string> RefinementLabels => Refinements(withBroad: false).Select(r => r.Label);

    // ---------- showing and hiding ----------

    /// <summary>Shows the overlay next to the cursor (or where the user left it).</summary>
    /// <param name="fromGame">Opened over the running game: it then follows the game's foreground.</param>
    public void ShowOverlay(bool fromGame = false)
    {
        _anchored = fromGame || _anchored && IsVisible;
        _hiddenBySwitch = false;
        _touched = false;
        if (!IsVisible)
        {
            new WindowInteropHelper(this).EnsureHandle();
            Place();
            Show();
            Render();
        }
        // Bring above the game without a focus fight: topmost is re-asserted once per opening.
        Topmost = false;
        Topmost = true;
        if (Settings.OverlayTakesFocus && fromGame) Activate();
        UpdateLesson();
        ScheduleHide();
    }

    public void HideOverlay(bool userClosed = true)
    {
        if (!IsVisible) return;
        var wasActive = IsActive;
        _hideTimer.Stop();
        ContextHelp.Close();
        Hide();
        if (!userClosed) return;
        _hiddenBySwitch = false;
        // A search nobody looks at any more is stopped; the price page keeps its own when it is visible.
        if (App.Instance?.ShellWindow is not { IsVisible: true }) _session.CancelSearch();
        // Give the keyboard back to the game once, only if the overlay held it.
        if (wasActive && _anchored)
        {
            var game = GameLocator.FindGameWindow();
            if (game != IntPtr.Zero) NativeInput.FocusGame(game);
        }
    }

    /// <summary>Called on application exit: really closes the window and releases the session subscription.</summary>
    public void CloseForExit()
    {
        _exiting = true;
        _session.Changed -= OnSessionChanged;
        _hideTimer.Stop();
        Close();
    }

    /// <summary>
    /// Follows the foreground window (called by the main window's foreground timer): the overlay hides when another
    /// program comes to the front and returns with the game. A pinned overlay never hides this way.
    /// </summary>
    internal void ForegroundChanged(bool gameInFront, bool ownInFront)
    {
        if (!_anchored || Settings.OverlayPinned || !Settings.OverlayHideOnSwitch) return;
        if (IsVisible && !gameInFront && !ownInFront)
        {
            HideOverlay(userClosed: false);
            _hiddenBySwitch = true;
        }
        else if (!IsVisible && _hiddenBySwitch && (gameInFront || ownInFront))
        {
            _hiddenBySwitch = false;
            Show();
            Render();
        }
    }

    /// <summary>The game was closed: an overlay opened over it goes away.</summary>
    internal void GameClosed()
    {
        if (!_anchored) return;
        _anchored = false;
        _hiddenBySwitch = false;
        if (!Settings.OverlayPinned) HideOverlay(userClosed: false);
    }

    /// <summary>A message that is not about a search: copy failed, not an item, demonstration.</summary>
    /// <param name="importFailed">A new item was asked for and not received: what stays on screen is the previous one.</param>
    public void ShowMessage(string title, string text, bool fromGame = false, bool importFailed = false)
    {
        _previous = importFailed && _session.Item is not null;
        MessageTitle.Text = title;
        MessageBody.Text = _previous ? text + "\nНиже — предыдущий предмет и его оценка." : text;
        MessagePanel.Visibility = Visibility.Visible;
        ShowOverlay(fromGame);
        Scroll.ScrollToTop();
        RenderStatus();
        RenderEstimate();
    }

    private void ScheduleHide()
    {
        _hideTimer.Stop();
        if (!Settings.OverlayAutoHide || Settings.OverlayPinned) return;
        _hideTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.AutoHideSeconds, 3, 300));
        _hideTimer.Start();
    }

    private void Touch()
    {
        _touched = true;
        _hideTimer.Stop();
    }

    // ---------- placement ----------

    private void Place()
    {
        if (_handle == IntPtr.Zero) return;
        GetCursorPos(out var cursor);
        var width = double.IsFinite(Settings.EvaluateWidth) ? Math.Clamp(Settings.EvaluateWidth, MinWidth, MaxWidth) : 460;
        var saved = double.IsFinite(Settings.EvaluateLeft) && double.IsFinite(Settings.EvaluateTop)
            ? new System.Drawing.Point((int)Settings.EvaluateLeft, (int)Settings.EvaluateTop)
            : (System.Drawing.Point?)null;
        var screens = System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea).ToList();
        var cursorArea = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)).WorkingArea;
        var area = saved is { } point && screens.FirstOrDefault(a => Reachable(a, point)) is { Width: > 0 } kept ? kept : cursorArea;
        if (saved is { } p && !Reachable(area, p)) saved = null;
        var scale = ScaleAt(area);
        var maxHeight = area.Height / scale;
        var height = double.IsFinite(Settings.EvaluateHeight) ? Settings.EvaluateHeight : Math.Min(920, maxHeight - 16);
        height = Math.Clamp(height, Math.Min(MinHeight, maxHeight), maxHeight);
        var (x, y) = saved is { } place
            ? (place.X, place.Y)
            : DefaultPosition(area, cursor.X, (int)Math.Round(width * scale), (int)Math.Round(16 * scale));
        // Keep the whole window inside the work area, then size it in the target monitor's own pixels.
        var w = (int)Math.Round(width * scale);
        var h = (int)Math.Round(height * scale);
        x = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - w));
        y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - h));
        SetWindowPos(_handle, IntPtr.Zero, x, y, w, h, SwpNoActivate | SwpNoZOrder);
        // A move to a monitor with another scale makes WPF rescale the size; set it again in that monitor's pixels.
        SetWindowPos(_handle, IntPtr.Zero, x, y, w, h, SwpNoActivate | SwpNoZOrder);
    }

    /// <summary>Beside the cursor's half of the screen, so the hovered item stays visible.</summary>
    internal static (int X, int Y) DefaultPosition(System.Drawing.Rectangle area, int cursorX, int width, int margin) =>
        (cursorX > area.Left + area.Width / 2 ? area.Left + margin : area.Right - width - margin, area.Top + margin);

    /// <summary>The saved corner is usable when the header would stay on this screen.</summary>
    internal static bool Reachable(System.Drawing.Rectangle area, System.Drawing.Point corner) =>
        corner.X >= area.Left - 40 && corner.X <= area.Right - 120 && corner.Y >= area.Top - 4 && corner.Y <= area.Bottom - 60;

    private static double ScaleAt(System.Drawing.Rectangle area)
    {
        var monitor = MonitorFromPoint(new NativePoint { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 }, 2);
        return monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
    }

    private void SaveBounds()
    {
        if (_handle == IntPtr.Zero || !GetWindowRect(_handle, out var rect)) return;
        Settings.EvaluateLeft = rect.Left;
        Settings.EvaluateTop = rect.Top;
        Settings.EvaluateWidth = ActualWidth;
        Settings.EvaluateHeight = ActualHeight;
        _services.Store.Save();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // The user finished moving or resizing the window.
        if (msg == WmExitSizeMove) SaveBounds();
        return IntPtr.Zero;
    }

    public void ApplyOpacity()
    {
        if (_handle == IntPtr.Zero) return;
        var alpha = (byte)Math.Round(255 * Math.Clamp(Settings.OverlayOpacityPercent, 55, 100) / 100.0);
        var style = GetWindowLong(_handle, GwlExstyle);
        SetWindowLong(_handle, GwlExstyle, style | WsExLayered);
        SetLayeredWindowAttributes(_handle, 0, alpha, LwaAlpha);
    }

    /// <summary>The optional click-through mode of the old overlay, toggled by its own hotkey; off unless the user asks.</summary>
    public bool ToggleClickThrough()
    {
        _clickThrough = !_clickThrough;
        _handle = new WindowInteropHelper(this).EnsureHandle();
        var style = GetWindowLong(_handle, GwlExstyle) | WsExLayered;
        style = _clickThrough ? style | WsExTransparent : style & ~WsExTransparent;
        SetWindowLong(_handle, GwlExstyle, style);
        ApplyOpacity();
        ThroughBadge.Visibility = _clickThrough ? Visibility.Visible : Visibility.Collapsed;
        UpdateFooter();
        return _clickThrough;
    }

    // ---------- rendering ----------

    private void OnSessionChanged(SessionChange change, object? origin)
    {
        if (change == SessionChange.Item)
        {
            _rows.Clear();
            _shown.Clear();
            _showHidden = false;
            _note = null;
            _previous = false;
            _priceInvalid = false;
            foreach (var row in _header) row.Discard();
            MessagePanel.Visibility = Visibility.Collapsed;
            if (IsVisible) Scroll.ScrollToTop();
        }
        // A hidden overlay draws nothing; it renders the whole session when it is shown.
        if (!IsVisible) return;
        switch (change)
        {
            case SessionChange.Item:
                Render();
                break;
            case SessionChange.Rows:
                RenderRows();
                RenderConditions();
                RenderStatus();
                RenderEstimate();
                break;
            case SessionChange.Query:
                RefreshRows();
                RenderConditions();
                RenderStatus();
                RenderEstimate();
                break;
            case SessionChange.Status:
                RenderStatus();
                RenderEstimate();
                RenderListings();
                break;
            case SessionChange.Result:
                _note = null;
                UpdateFooter();
                RenderStatus();
                RenderEstimate();
                RenderListings();
                break;
        }
    }

    /// <summary>The open overlay again in the language that was just chosen. The filters, the item and the results stay; no
    /// search is started.</summary>
    public void OnLanguageChanged()
    {
        if (IsVisible) Render();
    }

    private void Render()
    {
        RenderItem();
        RenderRows();
        RenderConditions();
        RenderStatus();
        RenderEstimate();
        RenderListings();
        UpdateFooter();
        UpdateLesson();
    }

    private void RenderItem()
    {
        var item = _session.Item;
        ItemBody.Visibility = SearchButton.Visibility = item is null || item.IsCurrency ? Visibility.Collapsed : Visibility.Visible;
        HeaderFilters.Visibility = Visibility.Collapsed;
        if (item is null)
        {
            ItemName.Text = "Предмет ещё не выбран";
            ItemName.Foreground = PriceText.Brush("TextPrimary");
            ItemBase.Text = $"Наведи на предмет в игре и нажми {Settings.PriceHotkey}.";
            ItemFacts.Text = ItemNotes.Text = QualityText.Text = "";
            ItemFacts.Visibility = ItemNotes.Visibility = QualityLine.Visibility = Visibility.Collapsed;
            return;
        }
        ItemName.Text = GameNames.Item(item.DisplayName);
        ItemName.Foreground = PriceText.Brush(item.Rarity switch
        {
            ItemRarity.Unique => "RarityUnique", ItemRarity.Rare => "RarityRare", ItemRarity.Magic => "RarityMagic",
            ItemRarity.Currency => "RarityCurrency", ItemRarity.Gem => "RarityGem", _ => "RarityNormal"
        });
        ItemBase.Text = item.Name.Length > 0 && item.BaseType != item.DisplayName ? GameNames.Base(item.BaseType) : GameNames.ItemClass(item.ItemClass);
        // Rarity, levels and quality are shown by their own filter rows; only the other facts are listed here.
        var facts = new List<string>();
        if (item.GemLevel is { } gem) facts.Add($"Уровень камня: {gem}");
        if (item.WaystoneTier is { } tier) facts.Add($"Тир камня: {tier}");
        if (item.SocketCount > 0) facts.Add($"Гнёзда: {item.SocketCount}");
        if (item.Weapon?.PhysicalDps is { } pdps) facts.Add($"pDPS {pdps:0.#}");
        if (item.Weapon?.ElementalDps is { } edps) facts.Add($"eDPS {edps:0.#}");
        ItemFacts.Text = string.Join(" · ", facts);
        ItemFacts.Visibility = facts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QualityLine.Visibility = item.CatalystKind is null || item.Quality is null ? Visibility.Collapsed : Visibility.Visible;
        QualityText.Text = item.CatalystKind is { } kind && item.Quality is { } q
            ? $"Качество модификаторов {CatalystQuality.Label(kind)}: +{q}%"
            : "";
        var notes = item.Notes.ToList();
        if (item.Unidentified) notes.Add("Предмет не опознан: ищется по базе.");
        ItemNotes.Text = string.Join("\n", notes);
        ItemNotes.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The header filters: the item's own values in the labels, the search conditions in the controls.</summary>
    private void RenderHeader()
    {
        if (State is not { } state || _session.Item is not { } item)
        {
            HeaderFilters.Visibility = Visibility.Collapsed;
            return;
        }
        HeaderFilters.Visibility = Visibility.Visible;
        RarityOriginal.Text = _session.Legacy?.RarityLabel ?? item.RarityText;
        var syncing = _syncing;
        _syncing = true;
        RarityCheck.IsChecked = state.Rarity.Enabled;
        Select(RarityCombo, state.Rarity.Option);
        RarityCombo.Opacity = state.Rarity.Enabled ? 1 : 0.55;
        _syncing = syncing;
        foreach (var row in _header) row.Refresh();
    }

    /// <summary>Rows that matter little for the item stay folded away until the user asks or selects them.</summary>
    internal static bool IsSecondary(FilterRow row) => !row.Enabled && !row.InfoOnly &&
        (row.Key.StartsWith("o:", StringComparison.Ordinal) || row.TradeId == "pseudo.pseudo_count_resistances" ||
         row.Kind == FilterKind.Property && row.Score < 5 || row.Kind == FilterKind.Pseudo && row.Score < 4);

    private void RenderRows()
    {
        RenderHeader();
        var state = State;
        if (state is null)
        {
            RowsList.ItemsSource = PseudoList.ItemsSource = HiddenList.ItemsSource = null;
            RowsMessage.Text = _session.IsLoading ? "Загружаю каталог торговых фильтров…" : _session.Error ?? "";
            RowsMessage.Visibility = RowsMessage.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            AffixText.Text = ModifiableText.Text = HiddenButton.Content as string ?? "";
            AffixText.Text = "";
            HiddenButton.Visibility = RestoreButton.Visibility = RedundantPanel.Visibility = Visibility.Collapsed;
            return;
        }
        foreach (var row in state.Rows.Where(r => !IsSecondary(r))) _shown.Add(row.Key);
        OverlayRow Model(FilterRow row)
        {
            if (!_rows.TryGetValue(row.Key, out var model)) _rows[row.Key] = model = new OverlayRow(_session, row, this);
            else model.Refresh(row);
            return model;
        }
        var main = state.Rows.Where(r => _shown.Contains(r.Key) && r.Kind != FilterKind.Pseudo).Select(Model).ToList();
        var pseudo = state.Rows.Where(r => _shown.Contains(r.Key) && r.Kind == FilterKind.Pseudo).OrderByDescending(r => r.Score).Select(Model).ToList();
        var hidden = state.Rows.Where(r => !_shown.Contains(r.Key)).Select(Model).ToList();
        Assign(RowsList, main);
        Assign(PseudoList, pseudo);
        Assign(HiddenList, hidden);
        HiddenList.Visibility = _showHidden ? Visibility.Visible : Visibility.Collapsed;
        HiddenButton.Visibility = hidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HiddenButton.Content = _showHidden ? "Свернуть скрытые свойства" : $"Показать скрытые свойства ({hidden.Count})";
        RestoreButton.Visibility = Visibility.Visible;
        RowsMessage.Visibility = state.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RowsMessage.Text = _session.Item?.Unidentified == true
            ? "Неопознанный предмет: ищется по базе и уровню."
            : "У предмета нет свойств, которые можно искать.";

        var item = _session.Item!;
        var affixLines = item.Mods.Where(m => m.Source is not (ModSource.Implicit or ModSource.Rune or ModSource.Enchant or ModSource.Corruption)).ToList();
        AffixText.Text = item.Affixes() is { } affixes
            ? $"{affixes.Prefixes + affixes.Suffixes} модификаторов: префиксы {affixes.Prefixes}, суффиксы {affixes.Suffixes}" +
              (affixes.Crafted > 0 ? $" · ремесленных: {affixes.Crafted}" : "")
            : item.Rarity is ItemRarity.Rare or ItemRarity.Magic
                ? $"Свойств: {affixLines.Sum(m => m.Lines.Count)} · занятые префиксы и суффиксы по этому описанию не определяются"
                : "";
        ModifiableText.Text = item.CanBeModified ? "Можно модифицировать"
            : item.Corrupted ? item.TwiceCorrupted ? "Дважды осквернён" : "Осквернён" : item.Mirrored ? "Отражённый" : item.Sanctified ? "Освящённый" : "Изменить нельзя";
        ModifiableText.Foreground = PriceText.Brush(item.CanBeModified ? "Success" : "Danger");
        RenderRedundant();
    }

    private static void Assign(ItemsControl control, List<OverlayRow> models)
    {
        if (control.ItemsSource is IEnumerable<OverlayRow> current && current.SequenceEqual(models)) return;
        control.ItemsSource = models;
    }

    private void RefreshRows()
    {
        RenderHeader();
        if (State is not { } state) return;
        foreach (var row in state.Rows)
            if (_rows.TryGetValue(row.Key, out var model)) model.Refresh(row);
        RenderRedundant();
    }

    private void RenderRedundant()
    {
        var redundant = State is { } state ? PriceRowBuilder.Redundant(state) : [];
        RedundantPanel.Visibility = redundant.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RedundantText.Text = string.Join("\n", redundant.Select(r =>
            $"«{GameDisplay.Mod(r.Total.ShownText)}» уже включает: {string.Join(", ", r.Parts.Select(p => GameDisplay.Mod(p.ShownText)))}."));
    }

    private void FillCombos()
    {
        _syncing = true;
        foreach (var (id, label) in TradeOptions.PriceCurrency) CurrencyCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id ?? "" });
        foreach (var (mode, _, label) in TradeOptions.Listing) ListingCombo.Items.Add(new ComboBoxItem { Content = label, Tag = mode.ToString() });
        foreach (var (id, label) in TradeOptions.ListedWithin) ListedCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id ?? "" });
        foreach (var (id, label, _) in ItemFilters.Rarities) RarityCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        foreach (var (tag, label) in new[] { ("auto", "авто"), ("divine", GameDisplay.Active ? GameDisplay.Unit("divine") : "divine"),
                     ("exalted", GameDisplay.Active ? GameDisplay.Unit("exalted") : "exalted"), ("chaos", GameDisplay.Active ? GameDisplay.Unit("chaos") : "chaos") })
            DisplayCombo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        _syncing = false;
    }

    private static void Select(ComboBox combo, string tag)
    {
        foreach (var entry in combo.Items.OfType<ComboBoxItem>())
            if (Equals(entry.Tag, tag)) { combo.SelectedItem = entry; return; }
    }

    private static string Selected(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    /// <summary>Conditions that have no control of their own on screen: they are counted on the folded section.</summary>
    private static readonly string[] ShownElsewhere =
        ["Тип торговли", "Время размещения", "Валюта цены", "Редкость", "Уровень предмета", "Требуемый уровень", "Качество"];

    private void RenderConditions()
    {
        if (State is not { } state) return;
        _syncing = true;
        (state.Profile switch
        {
            PriceProfile.Broad => BroadProfile, PriceProfile.Exact => ExactProfile, PriceProfile.CraftingBase => BaseProfile,
            PriceProfile.Custom => CustomProfile, _ => QuickProfile
        }).IsChecked = true;
        Select(CurrencyCombo, state.PriceCurrency ?? "");
        Select(ListingCombo, state.Listing.ToString());
        Select(ListedCombo, state.ListedWithin ?? "");
        Select(DisplayCombo, Settings.PriceDisplayCurrency);
        CorruptedCheck.IsChecked = state.MatchCorrupted;
        BaseTypeCheck.IsChecked = state.IncludeBaseType;
        if (!_priceInvalid)
        {
            SetText(PriceMinBox, state.PriceMin is { } min ? TradeQueryBuilder.Format(min) : "");
            SetText(PriceMaxBox, state.PriceMax is { } max ? TradeQueryBuilder.Format(max) : "");
        }
        _syncing = false;
        if (_session.CurrentQuery is { } query)
        {
            var extra = query.Conditions.Where(c => !ShownElsewhere.Contains(c.Name)).ToList();
            var all = string.Join("\n", query.Conditions.Select(c => $"{c.Name}: {c.Value}"));
            MoreConditions.Header = $"Дополнительные условия ({extra.Count})";
            // The folded header answers "what limits this search?" on hover, the open section lists it.
            MoreConditions.ToolTip = MoreConditions.IsExpanded ? null : "Все условия поиска:\n" + all;
            ConditionsText.Text = "Все условия поиска:\n" + all;
            ConditionNotes.Text = string.Join("\n", query.Notes.Select(n => "⚠ " + n));
            ConditionNotes.Visibility = query.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        static void SetText(TextBox box, string text) { if (!box.IsKeyboardFocused) box.Text = text; }
    }

    private string? InvalidInput() => _header.FirstOrDefault(r => r.IsInvalid)?.Invalid ?? _rows.Values.FirstOrDefault(r => r.IsInvalid)?.Invalid
                                      ?? (_priceInvalid ? "Цена от / до: нужны неотрицательные числа, «от» не больше «до»." : null);

    private void UpdateSearchButton()
    {
        var active = State?.Active.Count() ?? 0;
        var invalid = InvalidInput();
        SearchButton.Content = _session.IsSearching ? "Идёт поиск…" : invalid is null ? $"Найти похожие предметы ({active})" : "Исправь значения, чтобы искать";
        // A search with an entry that cannot be applied would silently use the old value: it is not offered.
        SearchButton.IsEnabled = State is not null && !_session.IsSearching && invalid is null;
        SearchButton.ToolTip = invalid;
        RefreshButton.IsEnabled = SearchButton.IsEnabled;
    }

    private void RenderStatus()
    {
        LeagueText.Text = _session.League;
        StateText.Text = _previous ? "ПРЕДЫДУЩИЙ ПРЕДМЕТ" : _session.StatusText;
        StateText.Foreground = PriceText.Brush(_previous ? "Warning" : _session.StatusKind);
        UpdateSearchButton();
        TradeButton.IsEnabled = _session.TradeUrl() is { Length: > 0 };
    }

    /// <summary>Title, price, range and reliability. Everything else is in the «?» card; errors stay visible here.</summary>
    private void RenderEstimate()
    {
        var result = _session.Result;
        var stale = _session.IsStale;
        EstimateCard.Visibility = _session.Item is null ? Visibility.Collapsed : Visibility.Visible;
        EstimateValues.Opacity = stale || _previous ? 0.5 : 1;
        ListingsList.Opacity = stale ? 0.55 : 1;
        EstimateLine.Inlines.Clear();
        CurrencyIcon.Visibility = ExpandButton.Visibility = Visibility.Collapsed;
        CopyPriceButton.IsEnabled = false;
        string? alert = null;

        void Headline(string text, bool price = false)
        {
            PriceMain.Text = text;
            PriceMain.FontSize = price ? 20 : 14;
        }
        void Line(string text, string? brush = null)
        {
            var run = new System.Windows.Documents.Run(text);
            if (brush is not null) run.Foreground = PriceText.Brush(brush);
            EstimateLine.Inlines.Add(run);
        }

        if (_session.CurrencyResult is { } rate)
        {
            Headline(rate.MedianLabel, price: rate.MedianDivine is not null);
            Line("Курс обмена по poe.ninja, не цена объявлений");
            alert = rate.Error;
            CopyPriceButton.IsEnabled = rate.MedianDivine is not null && !_previous;
        }
        else if (result is null)
        {
            if (_session.IsSearching) Headline("Поиск похожих предметов…");
            else if (_session.IsLoading) Headline("Загрузка каталога…");
            else if (_session.Error is { } error)
            {
                Headline("Не удалось выполнить поиск");
                alert = error + " Подробнее — «?».";
            }
            else Headline("Ожидает поиска");
        }
        else
        {
            var estimate = result.Estimate;
            var display = Settings.PriceDisplayCurrency;
            if (estimate.Market is { } market && estimate.Used > 0)
            {
                var currency = PriceText.CurrencyFor(market, result, display);
                var (itemName, fullName) = PriceText.Currency(currency);
                var icon = ItemIconAtlas.Instance.Get(itemName);
                Headline("≈ " + PriceText.Number(PriceText.In(market, result, currency)) + (icon is null ? " " + PriceText.Unit(currency) : ""), price: true);
                CurrencyIcon.Source = icon;
                CurrencyIcon.ToolTip = fullName;
                CurrencyIcon.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
                string In(double divine) => PriceText.Number(PriceText.In(divine, result, currency));
                if (result.Status == PriceRunStatus.Manual) Line($"Введено вручную: {estimate.Used} · ");
                else if (estimate.Used == 1) Line("1 аналог · ");
                if (estimate.Used > 1) Line($"Диапазон: {In(estimate.QuickSale!.Value)}–{In(estimate.NoRush!.Value)} {PriceText.Unit(currency)} · ");
                Line("Надёжность: " + estimate.ReliabilityLabel.ToLowerInvariant(), PriceText.ReliabilityBrush(estimate.Reliability));
                CopyPriceButton.IsEnabled = !stale && !_previous;
                if (result.Status == PriceRunStatus.Ok) alert = result.Message;
            }
            else
            {
                Headline(result.Status switch
                {
                    PriceRunStatus.NoListings => "Нет аналогов",
                    PriceRunStatus.AllRejected => "Нет подходящих лотов",
                    PriceRunStatus.Manual => "Нет цен для оценки",
                    _ => "Не удалось выполнить поиск"
                });
                if (result.Status != PriceRunStatus.NoListings) alert = result.Message is { Length: > 0 } message ? message + " Подробнее — «?»." : "Подробнее — «?».";
                else Line("Недостаточно данных", "TextMuted");
            }
            // Widening helps only when the search answered and found nothing usable, not when the source failed.
            if (!stale && !_session.IsSearching && !_previous && result.Status is PriceRunStatus.NoListings or PriceRunStatus.AllRejected &&
                Refinements(withBroad: true).Count > 0)
                ExpandButton.Visibility = Visibility.Visible;
        }
        if (_session.IsSearching && result is not null) alert = "Поиск похожих предметов…";
        else if (stale) alert = "Фильтры изменены — прежний результат. Нажми «Найти похожие предметы».";
        if (_previous) alert = "Это оценка предыдущего предмета.";
        AlertText.Text = alert ?? "";
        AlertText.ToolTip = alert;
        AlertText.Visibility = alert is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        EstimateLine.Visibility = EstimateLine.Inlines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (result is { Status: PriceRunStatus.ProviderUnavailable }) ManualExpander.Visibility = Visibility.Visible;
        else if (!ManualExpander.IsExpanded) ManualExpander.Visibility = Visibility.Collapsed;
        UpdateListingsHeight();
    }

    private void RenderListings()
    {
        var result = _session.Result;
        var items = result is null ? [] : Sorted(result.Listings).Select(l => new OverlayListing(l, result, Settings.PriceDisplayCurrency)).ToList();
        // Before an answer there is nothing to head: the estimate panel says what is happening.
        ListingsBlock.Visibility = result is null || _session.Item is null || _session.Item.IsCurrency ? Visibility.Collapsed : Visibility.Visible;
        ListingsList.ItemsSource = items;
        ListingsList.Visibility = ListingsHead.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ListingsList.Opacity = _session.IsStale ? 0.55 : 1;
        if (result is not null)
        {
            var manual = result.Status == PriceRunStatus.Manual;
            var answered = result.Pipeline.ResponseReceived;
            // "loaded / found"; a total the source never reported is not shown.
            ListingsCount.Text = manual ? result.Listings.Count.ToString() : answered ? $"{result.Listings.Count}/{result.Estimate.Found}" : "—";
            ListingsSource.Text = manual ? "Цены введены вручную"
                : result.Provider == OfficialTradeProvider.ProviderName ? "Результаты с pathofexile.com/trade" : "Результаты: " + result.Provider;
        }
        UpdateSortHeads();
        UpdateListingsHeight();
    }

    /// <summary>The list gets what is left after the item filters keep a usable height; it scrolls inside itself.</summary>
    private void UpdateListingsHeight()
    {
        if (Body.ActualHeight <= 0) return;
        double Height(FrameworkElement e) => e.IsVisible ? e.ActualHeight + e.Margin.Top + e.Margin.Bottom : 0;
        var fixedParts = Height(SearchButton) + Height(EstimateCard) + Height(ResultsHeader) + Height(ListingsHead) + 8;
        // The item and its modifiers keep most of the height; short listing rows still show several of them.
        var itemArea = Math.Clamp(Body.ActualHeight * 0.62, 140, 560);
        ListingsList.MaxHeight = Math.Clamp(Body.ActualHeight - fixedParts - itemArea, 62, 220);
    }

    private void Body_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateListingsHeight();

    private IEnumerable<MarketListing> Sorted(IEnumerable<MarketListing> listings)
    {
        Func<MarketListing, double> key = _sort switch
        {
            "Level" => l => l.ItemLevel ?? -1,
            "Quality" => l => l.Quality ?? -1,
            "Similarity" => l => l.Similarity,
            "Listed" => l => l.Indexed?.ToUnixTimeSeconds() ?? 0,
            _ => l => l.Divine ?? double.MaxValue
        };
        return _ascending ? listings.OrderBy(key) : listings.OrderByDescending(key);
    }

    private void UpdateSortHeads()
    {
        foreach (var (button, text) in new[]
                 {
                     (SortPrice, "Цена"), (SortLevel, "iLvl"), (SortQuality, "Кач."), (SortSimilarity, "Сход."), (SortListed, "Выставлен")
                 })
            button.Content = Equals(button.Tag, _sort) ? text + (_ascending ? " ↑" : " ↓") : text;
    }

    private void UpdateFooter() => FooterHint.Text = _note ?? (_clickThrough
        ? $"{Settings.ClickThroughHotkey} — вернуть управление мышью"
        : $"{Settings.PriceHotkey} — новый предмет · Esc — закрыть");

    private void Note(string text)
    {
        _note = text;
        UpdateFooter();
    }

    private void UpdateLesson() =>
        Lesson.Visibility = LearningService.Instance.Enabled && !Settings.OverlayLessonDone ? Visibility.Visible : Visibility.Collapsed;

    private void UpdatePin()
    {
        PinButton.Foreground = PriceText.Brush(Settings.OverlayPinned ? "AccentGold" : "TextSecondary");
        PinButton.Content = Settings.OverlayPinned ? "●" : "⊙";
    }

    // ---------- input ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Touch();
        if (e.Key != Key.Escape) return;
        // Escape first closes an open list or help card, then the overlay.
        if (ContextHelp.IsOpen || new[] { CurrencyCombo, ListingCombo, ListedCombo, RarityCombo, DisplayCombo }.Any(c => c.IsDropDownOpen)) return;
        e.Handled = true;
        HideOverlay(userClosed: true);
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_clickThrough || e.OriginalSource is DependencyObject source && Inside<Button>(source, (DependencyObject)sender)) return;
        try { DragMove(); }
        catch (InvalidOperationException) { /* the button was already released */ }
    }

    private static bool Inside<T>(DependencyObject element, DependencyObject until) where T : DependencyObject
    {
        for (var current = element; current is not null && current != until;
             current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (current is T) return true;
        return false;
    }

    private void Row_MouseDown(object sender, MouseButtonEventArgs e) => _pressed = sender;

    private void Row_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var pressed = _pressed;
        _pressed = null;
        if (!ReferenceEquals(pressed, sender) || sender is not FrameworkElement { DataContext: OverlayRow row } element) return;
        // Clicking a number box edits the bound; the check box toggles by itself.
        if (e.OriginalSource is DependencyObject source && (Inside<TextBox>(source, element) || Inside<CheckBox>(source, element))) return;
        if (!row.CanUse) return;
        row.Enabled = !row.Row.Enabled;
    }

    // A row is not focusable: clicking it moves only the keyboard focus, so a typed bound is taken over here as well.
    private void Bound_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit(sender as TextBox);

    /// <summary>Takes over a box the user edited; an untouched box changes nothing.</summary>
    private static void Commit(TextBox? box)
    {
        if (box?.GetBindingExpression(TextBox.TextProperty) is { IsDirty: true } edit) edit.UpdateSource();
    }

    private async void Bound_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        e.Handled = true;
        Commit(box);
        UpdateSearchButton();
        if (InvalidInput() is not null) return;
        await _session.SearchAsync();
    }

    private void Header_KeyDown(object sender, KeyEventArgs e) => Bound_KeyDown(sender, e);

    private void Rarity_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || State is not { } state) return;
        // Switching the filter on with "any" chosen takes the item's own rarity.
        var option = state.Rarity.Option;
        if (RarityCheck.IsChecked == true && option == RarityFilter.Any && _session.Item is { } item)
        {
            var own = item.Rarity.ToString().ToLowerInvariant();
            if (ItemFilters.Rarities.Any(r => r.Id == own)) option = own;
        }
        _session.SetRarity(RarityCheck.IsChecked == true, option, this);
        RenderHeader();
    }

    private void Rarity_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || State is null || Selected(RarityCombo) is not { Length: > 0 } option) return;
        // Choosing a rarity switches the filter on; "any" switches it off.
        _session.SetRarity(option != RarityFilter.Any, option, this);
        RenderHeader();
    }

    private void Hidden_Click(object sender, RoutedEventArgs e)
    {
        _showHidden = !_showHidden;
        RenderRows();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        _shown.Clear();
        _priceInvalid = false;
        foreach (var row in _rows.Values) row.Discard();
        foreach (var row in _header) row.Discard();
        _session.RestoreAuto(this);
        Note("Восстановлены значения предмета и настройки режима.");
        UpdateSearchButton();
    }

    private void Redundant_Click(object sender, RoutedEventArgs e)
    {
        if (State is not { } state) return;
        foreach (var part in PriceRowBuilder.Redundant(state).SelectMany(r => r.Parts).ToList())
            _session.SetEnabled(part, false, this);
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing || sender is not RadioButton { Tag: string tag } || !Enum.TryParse<PriceProfile>(tag, out var profile)) return;
        _session.SetProfile(profile, this);
        if (State is { } state && ItemFilters.AnyManual(state))
            Note("Твои условия по предмету (редкость, уровни, качество) сохранены. «Восстановить значения предмета» вернёт настройки режима.");
    }

    private void Condition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || State is null) return;
        _session.Update(state =>
        {
            state.PriceCurrency = Selected(CurrencyCombo) is { Length: > 0 } currency ? currency : null;
            if (Enum.TryParse<ListingMode>(Selected(ListingCombo), out var listing)) state.Listing = listing;
            state.ListedWithin = Selected(ListedCombo) is { Length: > 0 } listed ? listed : null;
        }, this);
    }

    private void Condition_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _session.Update(state =>
        {
            state.MatchCorrupted = CorruptedCheck.IsChecked == true;
            state.IncludeBaseType = BaseTypeCheck.IsChecked == true;
        }, this);
    }

    private void Condition_Lost(object sender, KeyboardFocusChangedEventArgs e) => ApplyNumbers();

    private async void Condition_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (ApplyNumbers()) await _session.SearchAsync();
    }

    private bool ApplyNumbers()
    {
        if (_syncing || State is null) return false;
        _priceInvalid = !PriceText.TryNumber(PriceMinBox.Text, out var min) || !PriceText.TryNumber(PriceMaxBox.Text, out var max) ||
                        min is { } a && max is { } b && a > b || min is < 0 || max is < 0;
        if (_priceInvalid)
        {
            Note(InvalidInput()!);
            UpdateSearchButton();
            return false;
        }
        _note = null;
        UpdateFooter();
        PriceText.TryNumber(PriceMaxBox.Text, out var upper);
        if (State.PriceMin != min || State.PriceMax != upper) _session.Update(state => { state.PriceMin = min; state.PriceMax = upper; }, this);
        UpdateSearchButton();
        return true;
    }

    private void Display_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || Selected(DisplayCombo) is not { Length: > 0 } display) return;
        Settings.PriceDisplayCurrency = display;
        _services.Store.Save();
        RenderEstimate();
        RenderListings();
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchFromButton(false);

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await SearchFromButton(true);

    private async Task SearchFromButton(bool refresh)
    {
        Keyboard.ClearFocus();
        if (InvalidInput() is { } invalid)
        {
            Note("Исправь значения: " + invalid);
            UpdateSearchButton();
            return;
        }
        _note = null;
        _previous = false;
        UpdateFooter();
        await _session.SearchAsync(refresh);
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string key) return;
        _ascending = key == _sort ? !_ascending : key is "Price";
        _sort = key;
        RenderListings();
    }

    private void Listing_Included(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: OverlayListing listing } box)
            _session.SetIncluded(listing.Listing, box.IsChecked == true, this);
    }

    private void Whisper_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not OverlayListing listing) return;
        var text = listing.Listing.Whisper;
        if (text.Length == 0) { Note("У этого лота нет сообщения продавцу (мгновенная покупка): открой поиск кнопкой Trade."); return; }
        ClipboardHelper.TrySetText(text);
        Note("Сообщение продавцу скопировано — отправь его в игре сам.");
    }

    private void Manual_Click(object sender, RoutedEventArgs e) => _ = ManualAsync();

    private async Task ManualAsync()
    {
        CurrencySnapshot? rates = null;
        try { rates = await _services.Ninja.GetCurrencyAsync(_session.League); }
        catch (Exception ex) { AppPaths.Log("manual price rates: " + ex.Message); }
        _session.Manual(ManualBox.Text, rates);
    }

    private void Trade_Click(object sender, RoutedEventArgs e)
    {
        if (_session.TradeUrl() is not { Length: > 0 } rawUrl || !ExternalLinks.TryNormalize(rawUrl, out var url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Note("Не удалось открыть браузер: " + ex.Message); }
    }

    private void CopyPrice_Click(object sender, RoutedEventArgs e)
    {
        var text = _session.CurrencyResult is { } rate ? rate.MedianLabel
            : _session.Result is { Estimate.Market: { } market } result && !_session.IsStale
                ? PriceText.Money(market, result, Settings.PriceDisplayCurrency)
                : null;
        if (text is null) { Note("Нет актуальной цены — сначала выполни поиск."); return; }
        Copy(text, $"Цена скопирована: {text}");
    }

    private void Copy(string text, string done) => Note(ClipboardHelper.TrySetText(text) ? done : "Буфер обмена занят — попробуй ещё раз.");

    /// <summary>The ways to widen (or narrow) the search; the profile row already has «Широкий», so menus leave it out.</summary>
    private List<RefinementSuggestion> Refinements(bool withBroad) =>
        _session.Result is { } result && !_session.IsStale && !_session.IsSearching
            ? result.Suggestions.Where(s => withBroad || !s.Label.StartsWith("Широкий", StringComparison.Ordinal)).ToList()
            : [];

    private void AddRefinements(ContextMenu menu, List<RefinementSuggestion> refinements)
    {
        foreach (var suggestion in refinements)
        {
            var entry = new MenuItem { Header = "     " + suggestion.Label, ToolTip = suggestion.Explanation + " Поиск повторится с этим изменением." };
            entry.Click += async (_, _) => await _session.ApplyAsync(suggestion);
            menu.Items.Add(entry);
        }
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ExpandButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        AddRefinements(menu, Refinements(withBroad: true));
        menu.IsOpen = menu.Items.Count > 0;
    }

    private void More_Click(object sender, RoutedEventArgs e) => BuildMoreMenu().IsOpen = true;

    internal ContextMenu BuildMoreMenu()
    {
        var menu = new ContextMenu { PlacementTarget = MoreButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Add(string header, Action action, bool enabled = true)
        {
            var entry = new MenuItem { Header = header, IsEnabled = enabled };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }
        var result = _session.Result;
        var refinements = Refinements(withBroad: false);
        Add(refinements.Count > 0 ? "Расширить или уточнить поиск" : "Расширить поиск — после нового поиска", () => { }, enabled: false);
        AddRefinements(menu, refinements);
        menu.Items.Add(new Separator());
        Add("Копировать торговую заметку (~b/o)", () =>
        {
            var note = PriceText.Note(result!.Estimate.Market!.Value, result, Settings.PriceDisplayCurrency);
            Copy(note, $"Скопировано: {note} — вставь заметку в игре сам.");
        }, result?.Estimate.Market is not null && !_session.IsStale && !_previous);
        Add("Копировать фильтры", () =>
        {
            var query = _session.CurrentQuery!;
            var lines = query.Conditions.Select(c => $"{c.Name}: {c.Value}")
                .Concat(State!.Active.Select(r => $"{GameDisplay.Mod(r.ShownText)}: {(r.Min is { } a ? "от " + TradeQueryBuilder.Format(a) : "")}" +
                                                  $"{(r.Max is { } b ? " до " + TradeQueryBuilder.Format(b) : "")}  [{r.TradeId}]"));
            Copy(string.Join(Environment.NewLine, lines.Append(query.Json)), "Фильтры скопированы.");
        }, State is not null);
        Add("Копировать описание предмета", () => Copy(_session.Item!.RawText, "Описание предмета скопировано."), _session.Item is not null);
        Add("Копировать диагностику", () => Copy(_session.Diagnostics(), "Диагностика поиска скопирована."), _session.Item is not null);
        Add("Подробнее об оценке", () => ContextHelp.Open(EstimateHelp, pinned: true), _session.Item is not null);
        Add("Ввести цены вручную", () =>
        {
            ManualExpander.Visibility = Visibility.Visible;
            ManualExpander.IsExpanded = true;
            ManualExpander.BringIntoView();
        }, State is not null);
        Add("Открыть в основной программе", () =>
        {
            if (App.Instance?.ShellWindow is { } shell) shell.ShowPricePage();
        });
        return menu;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SettingsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Toggle(string header, bool value, Action<bool> set)
        {
            var entry = new MenuItem { Header = (value ? "✓  " : "     ") + header };
            entry.Click += (_, _) =>
            {
                set(!value);
                _services.Store.Save();
                UpdatePin();
                ScheduleHide();
            };
            menu.Items.Add(entry);
        }
        Toggle("Искать сразу при проверке предмета", Settings.PriceAutoSearch, v => Settings.PriceAutoSearch = v);
        Toggle("Забирать клавиатуру при открытии (чтобы Esc закрывал сразу)", Settings.OverlayTakesFocus, v => Settings.OverlayTakesFocus = v);
        Toggle("Скрывать при переключении в другую программу", Settings.OverlayHideOnSwitch, v => Settings.OverlayHideOnSwitch = v);
        Toggle("Запоминать профиль для каждой категории предметов", Settings.PriceRememberByCategory, v => Settings.PriceRememberByCategory = v);
        Toggle($"Скрывать нетронутое окно через {Settings.AutoHideSeconds} с", Settings.OverlayAutoHide, v => Settings.OverlayAutoHide = v);
        menu.Items.Add(new Separator());
        foreach (var percent in new[] { 100, 95, 90, 80 })
            Toggle($"Непрозрачность {percent}%", Settings.OverlayOpacityPercent == percent, _ =>
            {
                Settings.OverlayOpacityPercent = percent;
                ApplyOpacity();
            });
        menu.Items.Add(new Separator());
        Toggle("Сбросить положение и размер", false, _ =>
        {
            Settings.EvaluateLeft = Settings.EvaluateTop = Settings.EvaluateHeight = double.NaN;
            Settings.EvaluateWidth = 460;
            Place();
        });
        menu.IsOpen = true;
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Settings.OverlayPinned = !Settings.OverlayPinned;
        _services.Store.Save();
        UpdatePin();
        ScheduleHide();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => HideOverlay(userClosed: true);

    private void Lesson_Click(object sender, RoutedEventArgs e)
    {
        Settings.OverlayLessonDone = true;
        _services.Store.Save();
        UpdateLesson();
    }

    // ---------- Win32 ----------

    private const int GwlExstyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExLayered = 0x80000;
    private const uint LwaAlpha = 0x2;
    private const int WmExitSizeMove = 0x0232;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint key, byte alpha, uint flags);
}
