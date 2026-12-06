using System.IO;
using ExileCore.App.Theme;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using ExileCore.App.Controls;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Localization;
using Microsoft.Win32;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ExileCore.App;

public partial class MainWindow : Window, ExileCore.App.Services.ILanguageAware
{
    private readonly AppServices _services;
    private readonly ObservableCollection<TradeWhisper> _whispers = new();
    private readonly ObservableCollection<PriceListing> _marketListings = new();
    private readonly ObservableCollection<CurrencyRateRow> _currencyRows = new();
    private readonly ObservableCollection<CurrencyCategory> _currencyCategories = new();
    private readonly ObservableCollection<PickerEntry> _leagueEntries = new();
    private readonly ObservableCollection<PickerEntry> _baseTypeEntries = new();
    private readonly DispatcherTimer _gameTimer;
    private bool _checking;
    private bool _exiting;
    private bool _exitPending;
    private bool _priceHotkeyBusy;
    private bool _otherHotkeyBusy;
    // Polled on the UI thread. A native foreground hook can call back into a thread that is shutting down.
    private DispatcherTimer? _foreground;
    /// <summary>Replaced by checks that cannot move the real foreground window.</summary>
    internal Func<bool> PriceHotkeyContext = GameLocator.IsPriceHotkeyContext;
    private bool _logEnabled = true;
    private bool _suppressLeaguePickers;
    private int? _recordingHotkey;
    private System.Windows.Controls.Button? _recordingHotkeyButton;

    private static readonly SolidColorBrush RarityNormal = Brush(Palette.RarityNormal);
    private static readonly SolidColorBrush RarityMagic = Brush(Palette.RarityMagic);
    private static readonly SolidColorBrush RarityRare = Brush(Palette.RarityRare);
    private static readonly SolidColorBrush RarityUnique = Brush(Palette.RarityUnique);
    private static readonly SolidColorBrush RarityCurrency = Brush(Palette.AccentGold);
    private static readonly SolidColorBrush Green = Brush(Palette.Success);
    private static readonly SolidColorBrush Red = Brush(Palette.Danger);
    private static readonly SolidColorBrush Muted = Brush(Palette.TextSecondary);
    private static readonly SolidColorBrush Gold = Brush(Palette.AccentGold);

    public MainWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();
        if (!ReleasePolicy.Current.ChatTyping) ChatCopyHint.Visibility = Visibility.Visible;
        FitTo(SystemParameters.WorkArea.Size);
        Services.UiLocalizer.Enable(this);
        SmartPrice.Initialize(_services, OpenExternal);
        MarketListingsList.ItemsSource = _marketListings;
        WhispersList.ItemsSource = _whispers;
        CurrencyList.ItemsSource = _currencyRows;
        CurrencyCategoryList.ItemsSource = _currencyCategories;
        SettingsLeaguePicker.ItemsSource = _leagueEntries;
        MarketLeaguePicker.ItemsSource = _leagueEntries;
        MarketTypePicker.ItemsSource = _baseTypeEntries;
        SettingsLeaguePicker.SelectionChanged += OnSettingsLeagueChanged;
        InitializeShell();

        ApplySettingsToUi();
        _services.WhisperReceived += OnWhisper;
        _services.CurrencyUpdated += () => Dispatcher.BeginInvoke(UpdateCurrencyUi);
        _services.LeaguesUpdated += () => Dispatcher.BeginInvoke(() =>
        {
            // The league list can arrive after the application started shutting down: nothing to update then.
            if (System.Windows.Application.Current is null || PresentationSource.FromVisual(this) is null) return;
            RebuildLeagueEntries();
            UpdateLeagueUi();
        });

        _gameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _gameTimer.Tick += (_, _) => UpdateGameStatus();
        _gameTimer.Start();

        // SourceInitialized also fires for a window that is never shown (see EnsureHandle in App).
        SourceInitialized += (_, _) =>
        {
            _services.Hotkeys.Attach(new WindowInteropHelper(this).Handle);
            _services.Hotkeys.Pressed += OnHotkey;
            _foreground = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _foreground.Tick += (_, _) => SyncPriceHotkey();
            _foreground.Start();
            RegisterConfiguredHotkeys();
        };
        Closed += (_, _) =>
        {
            _gameTimer.Stop();
            _foreground?.Stop();
            _foreground = null;
        };
        Loaded += (_, _) =>
        {
            UpdateGameStatus();
            UpdateLogUi();
        };
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public async void ExitApplication()
    {
        if (_exiting || _exitPending) return;
        _exitPending = true;
        await HubPageView.ShutdownAsync();
        _exiting = true;
        App.Instance.Overlay?.CloseForExit();
        Close();
        Application.Current.Shutdown();
    }

    public async Task InitializeAsync()
    {
        SetApiStatus("TRADE API · ПОДКЛЮЧЕНИЕ", null);
        var progress = new Progress<string>(s => SmartPrice.ShowStartup("ЗАГРУЗКА", "Warning", s));
        try
        {
            await _services.InitializeAsync(progress);
        }
        catch (Exception ex)
        {
            AppPaths.Log("init: " + ex);
            SetApiStatus("TRADE API · ОШИБКА", false);
            SmartPrice.ShowStartup("ОФЛАЙН", "Danger", "Не удалось подключиться к trade API. Проверьте интернет.");
            return;
        }

        UpdateLeagueUi();
        UpdateCurrencyUi();
        UpdateLogUi();
        await LoadBaseTypesAsync();
        if (_services.StartupError is not null)
        {
            SetApiStatus("TRADE API · ОШИБКА", false);
            SmartPrice.ShowStartup("ОФЛАЙН", "Danger", _services.StartupError);
        }
        else
        {
            // A public build does not call the trade API: searches go through the official site in the browser.
            SetApiStatus(ReleasePolicy.Current.LiveTradeApi ? "TRADE API · ПУБЛИЧНЫЙ ПОИСК" : "ТОРГОВЛЯ · ЧЕРЕЗ САЙТ", true);
            SmartPrice.ShowStartup("ГОТОВО", "Success", "Скопируйте предмет в игре и нажмите Ctrl+D — моды предмета станут фильтрами поиска.");
        }
        if (_priceHotkeyBusy || _otherHotkeyBusy) SetApiStatus("HOTKEY BUSY", false);
    }

    private void ApplySettingsToUi()
    {
        var s = _services.Settings;
        OpacitySlider.Value = Math.Clamp(s.OverlayOpacityPercent, 55, 100);
        OpacityValueText.Text = $"{s.OverlayOpacityPercent}%";
        AutoHideBox.Text = s.AutoHideSeconds.ToString(CultureInfo.InvariantCulture);
        UseValuesCheck.IsChecked = s.UseValueFilters;
        MinimizeTrayCheck.IsChecked = s.MinimizeToTray;
        TradeSoundCheck.IsChecked = s.TradeSound;
        LogPathBox.Text = s.LogPath;
        DataPathText.Text = AppPaths.DataDir;
        FillAbout();
        LeaguePillText.Text = s.League.ToUpperInvariant();
        SidebarLeagueText.Text = s.League;
        MarketRareOnly.IsChecked = true;
        UpdateHotkeyLabels();
        GameLanguageCombo.SelectedIndex = UiLanguage.IsEnglish ? 1 : 0;
        ShowGameLanguage();
    }

    private void GameLanguage_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (GameLanguageCombo.SelectedItem is not System.Windows.Controls.ComboBoxItem { Tag: string language } ||
            language == UiLanguage.Current) return;
        AppLanguage.Switch(_services, language);
        ShowGameLanguage();
    }

    private void ShowGameLanguage() => GameLanguageStatus.Text = GameLocalization.Status;

    /// <summary>The shell in the language that was just chosen: the selector, the pack status and the open tutorial.</summary>
    public void OnLanguageChanged()
    {
        GameLanguageCombo.SelectedIndex = UiLanguage.IsEnglish ? 1 : 0;
        ShowGameLanguage();
        _tutorials?.OnLanguageChanged();
    }

    private void LanguagePack_Click(object sender, RoutedEventArgs e) => OpenTarget("page:updates");

    private void Licenses_Click(object sender, RoutedEventArgs e) => new Controls.LicensesWindow { Owner = this }.ShowDialog();

    private void Privacy_Click(object sender, RoutedEventArgs e) => ShowDocument(Controls.LicensesWindow.Privacy);

    private void Terms_Click(object sender, RoutedEventArgs e) => ShowDocument(Controls.LicensesWindow.Terms);

    private void ShowDocument(string document)
    {
        var window = new Controls.LicensesWindow { Owner = this };
        window.Open(document);
        window.ShowDialog();
    }

    private void FillAbout()
    {
        var assembly = typeof(MainWindow).Assembly;
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location is { Length: > 0 } location ? location : Environment.ProcessPath ?? "");
        var commit = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GitCommit")?.Value;
        AboutText.Text = $"ExileDock {assembly.GetName().Version?.ToString(3)} · {ReleasePolicy.Current.Profile}" +
            (commit is { Length: >= 8 } ? $" · {commit[..8]}" : "") + $" · .NET {Environment.Version}";
    }

    private void RebuildLeagueEntries()
    {
        _suppressLeaguePickers = true;
        _leagueEntries.Clear();
        var leagues = _services.Leagues.Count > 0
            ? _services.Leagues
            : new List<TradeLeague>
            {
                new() { Id = _services.LeagueOrDefault(), Text = _services.LeagueOrDefault() },
                new() { Id = "Standard", Text = "Standard" },
                new() { Id = "Hardcore", Text = "Hardcore" }
            };

        foreach (var league in leagues)
        {
            var group = league.Text == "Standard" ? "Standard"
                : league.Text == "Hardcore" || league.Text.StartsWith("HC ", StringComparison.OrdinalIgnoreCase) ? "Hardcore"
                : "Лиги";
            _leagueEntries.Add(new PickerEntry
            {
                Name = league.Text,
                Group = group,
                Value = league.Id
            });
        }
        _suppressLeaguePickers = false;
    }

    private void UpdateLeagueUi()
    {
        var league = _services.LeagueOrDefault();
        LeaguePillText.Text = league.ToUpperInvariant();
        SidebarLeagueText.Text = league;
        if (_leagueEntries.Count == 0) RebuildLeagueEntries();
        SettingsLeaguePicker.RefreshCategories();
        MarketLeaguePicker.RefreshCategories();
        SettingsLeaguePicker.SelectByName(league);
        MarketLeaguePicker.SelectByName(league);
    }

    private void OnSettingsLeagueChanged(PickerEntry entry)
    {
        if (_suppressLeaguePickers) return;
        _services.Settings.League = entry.Name;
        LeaguePillText.Text = entry.Name.ToUpperInvariant();
        SidebarLeagueText.Text = entry.Name;
        _suppressLeaguePickers = true;
        MarketLeaguePicker.SelectByName(entry.Name);
        _suppressLeaguePickers = false;
        // The choice is stored at once and reaches the Smart Trade and optimizer selectors.
        _services.SaveSettings();
        _ = RefreshCurrencyForLeagueAsync();
    }

    private async Task RefreshCurrencyForLeagueAsync()
    {
        try
        {
            await _services.RefreshCurrencyAsync(true);
            UpdateCurrencyUi();
        }
        catch (Exception ex)
        {
            AppPaths.Log("league currency: " + ex);
        }
    }

    private async Task LoadBaseTypesAsync()
    {
        MarketTypePicker.Placeholder = "Загружаю базы…";
        try
        {
            var data = await _services.Trade.GetItemsAsync();
            var entries = new List<PickerEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in data.Result)
            {
                if (group.Id == "gem") continue;
                foreach (var item in group.Entries)
                {
                    var name = item.Type?.Trim();
                    if (string.IsNullOrWhiteSpace(name) || name.StartsWith("[DNT]", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!seen.Add(name)) continue;
                    var page = ItemIconAtlas.Instance.GetPage(name);
                    var iconName = name;
                    if (page is null && group.Id == "wombgift")
                    {
                        page = "Wombgift";
                        iconName = "Aldur's Legacy";
                    }
                    var groupName = page is null
                        ? TradeGroupDisplayName(group.Id, group.Label)
                        : ItemIconAtlas.ClassDisplayName(page);
                    entries.Add(new PickerEntry
                    {
                        // The shown name is localized; the value is the English type the trade query sends.
                        Name = GameNames.Base(name),
                        Value = name,
                        Aliases = name,
                        Group = groupName,
                        IconName = iconName
                    });
                }
            }
            entries.Sort((a, b) =>
            {
                var group = string.Compare(a.Group, b.Group, StringComparison.CurrentCulture);
                return group != 0 ? group : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
            _baseTypeEntries.Clear();
            foreach (var entry in entries) _baseTypeEntries.Add(entry);
            MarketTypePicker.RefreshCategories();
        }
        catch (Exception ex)
        {
            AppPaths.Log("base types: " + ex);
            AddFallbackBaseTypes();
        }

        if (_baseTypeEntries.Count == 0) AddFallbackBaseTypes();
        MarketTypePicker.Placeholder = "Начни вводить название…";
        MarketTypePicker.SelectByValue("Dualstring Bow");
        if (MarketTypePicker.SelectedEntry is null && _baseTypeEntries.Count > 0)
            MarketTypePicker.SelectFirst();
    }

    private void AddFallbackBaseTypes()
    {
        foreach (var name in new[]
                 {
                     "Dualstring Bow", "Gold Ring", "Stellar Amulet", "Heavy Belt",
                     "Divine Orb", "Exalted Orb", "Chaos Orb", "Mirror of Kalandra",
                     "Omen of Whittling", "Sapphire Ring", "Expert Dualstring Bow"
                 })
        {
            if (_baseTypeEntries.Any(e => string.Equals(e.Value, name, StringComparison.OrdinalIgnoreCase))) continue;
            var page = ItemIconAtlas.Instance.GetPage(name);
            _baseTypeEntries.Add(new PickerEntry
            {
                Name = GameNames.Base(name),
                Value = name,
                Aliases = name,
                Group = page is null ? "Разное" : ItemIconAtlas.ClassDisplayName(page),
                IconName = name
            });
        }
    }

    private static string TradeGroupDisplayName(string id, string fallback) => id switch
    {
        "weapon" => "Оружие",
        "armour" => "Броня",
        "accessory" => "Аксессуары",
        "currency" => "Валюта",
        "flask" => "Фляги",
        "gem" => "Камни",
        "jewel" => "Самоцветы",
        "map" => "Карты",
        "sanctum" => "Санктум",
        "wombgift" => "Wombgift",
        _ => string.IsNullOrWhiteSpace(fallback) ? "Разное" : fallback
    };

    private void UpdateCurrencyUi()
    {
        if (_services.Currency is not { } snapshot)
        {
            AppPaths.Log("currency ui: snapshot is null");
            return;
        }

        var previous = (CurrencyCategoryList.SelectedItem as CurrencyCategory)?.Id;
        _currencyCategories.Clear();
        foreach (var category in snapshot.Categories) _currencyCategories.Add(category);
        if (_currencyCategories.Count == 0)
        {
            _currencyRows.Clear();
            foreach (var row in NinjaClient.TopRows(snapshot, 12)) _currencyRows.Add(row);
            CurrencyList.ItemsSource = _currencyRows;
        }
        else
        {
            var selected = _currencyCategories.FirstOrDefault(c => c.Id == previous) ?? _currencyCategories[0];
            CurrencyCategoryList.SelectedItem = selected;
            CurrencyList.ItemsSource = selected.Rows;
        }
        if (snapshot.IsFallback)
            SetApiStatus("TRADE API · КЭШ", null);
    }

    private void CurrencyCategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CurrencyCategoryList.SelectedItem is CurrencyCategory category)
            CurrencyList.ItemsSource = category.Rows;
    }

    private bool _gameScan;

    /// <summary>
    /// The game indicator. Enumerating every process of the system is not free, so it runs off the UI thread and is
    /// skipped while the window is minimised or hidden in the tray, where nobody can see the indicator.
    /// </summary>
    private async void UpdateGameStatus()
    {
        var overlayShown = App.Instance?.Overlay is { IsVisible: true } or { HiddenBySwitch: true };
        if (_gameScan || !overlayShown && (!IsVisible || WindowState == WindowState.Minimized)) return;
        _gameScan = true;
        bool found;
        try { found = await Task.Run(() => GameLocator.FindGameWindow() != IntPtr.Zero); }
        finally { _gameScan = false; }
        if (!found) App.Instance?.Overlay?.GameClosed();
        if (found)
        {
            GameDot.Fill = Green;
            GameStatusText.Text = "ИГРА НАЙДЕНА";
            GameStatusText.Foreground = Green;
        }
        else
        {
            GameDot.Fill = Muted;
            GameStatusText.Text = "ИГРА НЕ НАЙДЕНА";
            GameStatusText.Foreground = Muted;
        }
    }

    private void UpdateLogUi()
    {
        var path = _services.Log.Path;
        var exists = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        LogPathText.Text = string.IsNullOrWhiteSpace(path) ? "Путь не выбран" : path;
        LogPathBox.Text = path ?? "";
        if (exists && _logEnabled)
        {
            LogDot.Fill = Green;
            LogDotText.Text = "слушаю";
            LogDotText.Foreground = Green;
            LogStateText.Text = "слушаю Client.txt";
        }
        else
        {
            LogDot.Fill = Muted;
            LogDotText.Text = exists ? "на паузе" : "не найден";
            LogDotText.Foreground = Muted;
            LogStateText.Text = exists ? "пауза" : "Client.txt не найден";
        }
    }

    private void SetApiStatus(string text, bool? ok)
    {
        ApiStatusText.Text = text;
        ApiDot.Fill = ok == true ? Green : ok == false ? Red : Gold;
        ApiStatusText.Foreground = ok == true ? Green : ok == false ? Red : Gold;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    /// <summary>
    /// With a large Windows scaling the screen can be smaller than the window's minimum size (1920×1080 at 175 % leaves about
    /// 1097×617 units): the window then fits the screen instead of reaching beyond it.
    /// </summary>
    internal void FitTo(System.Windows.Size area)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
            MaxHeight = double.PositiveInfinity;
        }
        else
        {
            MaxHeight = SystemParameters.WorkArea.Height + 8;
            WindowState = WindowState.Maximized;
        }
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (MaximizeButton is not null)
            MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_recordingHotkey is not null) EndHotkeyCapture(true);
        if (_services.Settings.MinimizeToTray)
        {
            Hide();
            _services.Tray.ShowBalloon("ExileDock",
                $"Свернуто в трей. {_services.Settings.PriceHotkey} работает, когда активна игра.");
        }
        else ExitApplication();
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting) return;
        if (_recordingHotkey is not null) EndHotkeyCapture(true);
        if (_services.Settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
        }
        else
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(ExitApplication));
        }
    }

    private async void OnHotkey(int id)
    {
        if (_recordingHotkey is not null) return;
        switch (id)
        {
            case 1:
                await PriceCheckClipboardAsync(fromHotkey: true);
                break;
            case 2:
                ShowOverlay();
                break;
            case 3:
                ToggleClickThrough();
                break;
        }
    }

    private void RegisterConfiguredHotkeys()
    {
        _services.Hotkeys.UnregisterAll();
        var failed = false;
        failed |= !TryRegisterHotkey(2, _services.Settings.OverlayHotkey);
        failed |= !TryRegisterHotkey(3, _services.Settings.ClickThroughHotkey);
        _otherHotkeyBusy = failed;
        _priceHotkeyBusy = false;
        SyncPriceHotkey();
        if (_priceHotkeyBusy || _otherHotkeyBusy)
            SetApiStatus("HOTKEY BUSY", false);
    }

    private void SyncPriceHotkey()
    {
        // No timer means the window has no handle yet or is already closed.
        if (_foreground is null || _recordingHotkey is not null) return;
        FollowForeground();
        if (!PriceHotkeyContext())
        {
            _services.Hotkeys.Unregister(1);
            return;
        }
        if (_services.Hotkeys.IsRegistered(1)) return;
        var wasBusy = _priceHotkeyBusy;
        _priceHotkeyBusy = !TryRegisterHotkey(1, _services.Settings.PriceHotkey);
        if (_priceHotkeyBusy && !wasBusy) SetApiStatus("HOTKEY BUSY", false);
    }

    /// <summary>The overlay hides while another program is in front; checked only while it has something to follow.</summary>
    private void FollowForeground()
    {
        if (App.Instance?.Overlay is not { } overlay || !(overlay.IsVisible || overlay.HiddenBySwitch)) return;
        var window = GameLocator.ForegroundWindow;
        if (window == IntPtr.Zero) return;
        overlay.ForegroundChanged(GameLocator.IsGameForeground(), GameLocator.IsOwnWindow(window));
    }

    private bool TryRegisterHotkey(int id, string text)
    {
        if (!HotkeyBinding.TryParse(text, out var binding)) return false;
        return _services.Hotkeys.Register(id, binding.Modifiers, binding.Key);
    }

    private void UpdateHotkeyLabels()
    {
        var settings = _services.Settings;
        if (PriceHotkeyButton is not null) PriceHotkeyButton.Content = settings.PriceHotkey;
        if (OverlayHotkeyButton is not null) OverlayHotkeyButton.Content = settings.OverlayHotkey;
        if (ClickThroughHotkeyButton is not null) ClickThroughHotkeyButton.Content = settings.ClickThroughHotkey;
        if (PriceHotkeyHint is not null) PriceHotkeyHint.Text = settings.PriceHotkey.Replace("+", " + ");
        if (OverlayHotkeyHint is not null) OverlayHotkeyHint.Text = settings.OverlayHotkey.Replace("+", " + ");
        if (ClickThroughHotkeyHint is not null) ClickThroughHotkeyHint.Text = settings.ClickThroughHotkey.Replace("+", " + ");
    }

    private void PriceHotkey_Click(object sender, RoutedEventArgs e) => BeginHotkeyCapture(1, PriceHotkeyButton);

    private void OverlayHotkey_Click(object sender, RoutedEventArgs e) => BeginHotkeyCapture(2, OverlayHotkeyButton);

    private void ClickThroughHotkey_Click(object sender, RoutedEventArgs e) => BeginHotkeyCapture(3, ClickThroughHotkeyButton);

    private void BeginHotkeyCapture(int id, System.Windows.Controls.Button button)
    {
        _recordingHotkey = id;
        _recordingHotkeyButton = button;
        button.Content = "Нажми…";
        button.Foreground = Gold;
        SaveStatusText.Text = "Нажми новую комбинацию. Esc — отмена.";
        SaveStatusText.Foreground = Gold;
        _services.Hotkeys.UnregisterAll();
        button.Focus();
    }

    private void EndHotkeyCapture(bool restore)
    {
        var button = _recordingHotkeyButton;
        _recordingHotkey = null;
        _recordingHotkeyButton = null;
        if (button is not null) button.Foreground = (Brush)FindResource("Text");
        UpdateHotkeyLabels();
        if (restore) RegisterConfiguredHotkeys();
        SaveStatusText.Text = restore ? "" : "Горячие клавиши изменены";
        SaveStatusText.Foreground = Green;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_recordingHotkey is not { } id)
        {
            e.Handled = HandleShortcut(e);
            return;
        }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            EndHotkeyCapture(true);
            return;
        }
        if (!HotkeyBinding.IsBindableKey(key))
        {
            SaveStatusText.Text = "Нажми Ctrl/Alt/Shift + клавишу";
            return;
        }
        var modifiers = Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
        if (!HotkeyBinding.TryCreate(modifiers, key, out var binding))
        {
            SaveStatusText.Text = "Нужен Ctrl, Alt или Shift";
            return;
        }
        if (HasHotkeyConflict(id, binding))
        {
            SaveStatusText.Text = "Эта комбинация уже занята";
            return;
        }

        switch (id)
        {
            case 1: _services.Settings.PriceHotkey = binding.ToString(); break;
            case 2: _services.Settings.OverlayHotkey = binding.ToString(); break;
            case 3: _services.Settings.ClickThroughHotkey = binding.ToString(); break;
        }
        _services.SaveSettings();
        _recordingHotkey = null;
        _recordingHotkeyButton = null;
        UpdateHotkeyLabels();
        RegisterConfiguredHotkeys();
        SaveStatusText.Text = "Горячие клавиши изменены";
        SaveStatusText.Foreground = Green;
    }

    private bool HasHotkeyConflict(int id, HotkeyBinding candidate)
    {
        var settings = _services.Settings;
        var values = new[]
        {
            (Id: 1, Text: settings.PriceHotkey),
            (Id: 2, Text: settings.OverlayHotkey),
            (Id: 3, Text: settings.ClickThroughHotkey)
        };
        foreach (var item in values)
        {
            if (item.Id == id) continue;
            if (!HotkeyBinding.TryParse(item.Text, out var other)) continue;
            if (other.Modifiers == candidate.Modifiers && other.Key == candidate.Key) return true;
        }
        return false;
    }

    /// <summary>The overlay hotkey: shows the current price check (or the copied item) again, or hides it.</summary>
    private void ShowOverlay()
    {
        var overlay = App.Instance.Overlay;
        if (overlay is null) return;
        if (overlay.IsVisible) { overlay.HideOverlay(); return; }
        var fromGame = GameLocator.IsGameForeground();
        if (_services.Session.Item is null && ClipboardHelper.TryGetText() is { } text &&
            Core.SmartPrice.PriceItemParser.Parse(text) is { HasItem: true, RarityText.Length: > 0 })
            _ = _services.Session.LoadAsync(text, autoSearch: false);
        if (_services.Session.Item is null)
            overlay.ShowMessage("Нет данных", "Сначала сделай прайс-чек: наведи на предмет в игре и нажми " + _services.Settings.PriceHotkey + ".", fromGame);
        else overlay.ShowOverlay(fromGame);
    }

    /// <summary>The demonstration shows a sample item without searching, and says so.</summary>
    public void ShowOverlayDemo()
    {
        _ = _services.Session.LoadAsync("""
            Item Class: Rings
            Rarity: Rare
            Пример
            Gold Ring
            --------
            Quality (Fire Modifiers): +20% (augmented)
            --------
            Item Level: 80
            --------
            8% increased Rarity of Items found (implicit)
            --------
            36% increased Fire Damage
            +169 to maximum Mana
            +39% to Lightning Resistance
            +13% to all Elemental Resistances
            """, autoSearch: false);
        App.Instance.Overlay?.ShowMessage("Демонстрация", "Пример предмета, а не твой. Поиск не выполнялся — нажми кнопку поиска, чтобы проверить его на площадке.");
    }

    /// <summary>Brings up the price page with the current session.</summary>
    public void ShowPricePage()
    {
        if (NavItems().FirstOrDefault(r => r.Uid == "trade") is { } nav)
        {
            _syncingNavigation = true;
            nav.IsChecked = true;
            _syncingNavigation = false;
        }
        Navigate("trade", "page:price");
        ShowFromTray();
    }

    /// <summary>Opens the price page and checks an item given as game text (entry point for Equipment, Smart Trade, Craft and others).</summary>
    public async Task<bool> OpenPriceCheckAsync(string itemText)
    {
        ShowPricePage();
        var ok = await SmartPrice.CheckTextAsync(itemText);
        if (!ok) SmartPrice.ShowStartup("НЕ ПРЕДМЕТ", "Danger", "Этот текст не похож на предмет Path of Exile 2.");
        return ok;
    }

    public async Task PriceCheckClipboardAsync(bool fromHotkey)
    {
        // Only the copy itself is guarded: a new check replaces a search that is still running.
        if (_checking) return;
        _checking = true;
        CheckPriceButton.IsEnabled = false;
        var overlay = App.Instance.Overlay;
        var gameFocused = false;
        try
        {
            var copied = false;
            gameFocused = fromHotkey && GameLocator.IsGameForeground();
            // The hotkey pressed while the overlay has the keyboard and the cursor is over the game: the player means the
            // item under the cursor, so the game gets the focus back once before the copy.
            if (fromHotkey && !gameFocused && overlay is { IsActive: true } && GameLocator.GameUnderCursor() is { } game && game != IntPtr.Zero)
            {
                NativeInput.FocusGame(game);
                await Task.Delay(90);
                gameFocused = GameLocator.IsGameForeground();
            }
            if (gameFocused)
            {
                // One keypress of the player is one copy: Ctrl+C is sent once and the program only waits for the clipboard to change.
                // When it does not, the player is asked to copy the item by hand; there are no automatic retries.
                var seq = NativeInput.ClipboardSequence;
                NativeInput.CopyToClipboard(scancode: true, includeModifier: true);
                for (var i = 0; i < 12; i++)
                {
                    await Task.Delay(45);
                    if (NativeInput.ClipboardSequence != seq)
                    {
                        copied = true;
                        break;
                    }
                }
            }
            else if (!fromHotkey)
            {
                copied = true;
            }

            if (gameFocused && !copied)
            {
                SmartPrice.ShowStartup("НЕТ КОПИИ", "Danger",
                    "Автокопирование не сработало. Нажми Ctrl+C на предмете и «Из буфера». Если игра запущена от администратора — запусти ExileDock так же.");
                overlay?.ShowMessage("Не удалось скопировать",
                    "Нажми Ctrl+C на предмете в игре и повтори горячую клавишу. Если игра запущена от администратора — запусти ExileDock так же.", true, importFailed: true);
                return;
            }

            var text = ClipboardHelper.TryGetText();
            if (string.IsNullOrWhiteSpace(text))
            {
                SmartPrice.ShowStartup("НЕТ ДАННЫХ", "Danger", "В буфере нет текста. Наведи на предмет в игре и нажми Ctrl+D.");
                overlay?.ShowMessage("Нет предмета", "Наведи на предмет в игре и нажми Ctrl+D.", gameFocused, importFailed: true);
                return;
            }

            var check = _services.Session.LoadAsync(text);
            // The item is parsed before the first wait, so the answer "not an item" is known at once.
            if (check.IsCompleted && !await check)
            {
                SmartPrice.ShowStartup("НЕ ПРЕДМЕТ", "Danger", "В буфере нет предмета Path of Exile 2.");
                overlay?.ShowMessage("Это не предмет", "Скопируй предмет в игре (Ctrl+C) или нажми Ctrl+D, наведя на него.", gameFocused, importFailed: true);
                return;
            }
            // A check watched on the price page stays there; any other one (game, tray, another page) opens the overlay.
            if (!(IsActive && SmartPrice.IsVisible)) overlay?.ShowOverlay(gameFocused);
        }
        catch (Exception ex)
        {
            AppPaths.Log("price check: " + ex);
            SmartPrice.ShowStartup("ОШИБКА", "Danger", ex.Message);
            overlay?.ShowMessage("Ошибка", ex.Message, gameFocused, importFailed: true);
        }
        finally
        {
            _checking = false;
            CheckPriceButton.IsEnabled = true;
        }
    }

    private async void CheckPrice_Click(object sender, RoutedEventArgs e) => await PriceCheckClipboardAsync(fromHotkey: true);

    private async void PasteCheck_Click(object sender, RoutedEventArgs e) => await PriceCheckClipboardAsync(fromHotkey: false);

    private void MarketListing_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PriceListing listing) return;
        if (!string.IsNullOrWhiteSpace(listing.Whisper))
        {
            ClipboardHelper.TrySetText(listing.Whisper);
            MarketEmptyText.Text = "Whisper скопирован.";
        }
        else
        {
            ClipboardHelper.TrySetText(listing.PriceText);
            MarketEmptyText.Text = "Цена скопирована.";
        }
    }

    private async void MarketSearch_Click(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        if (!button.IsEnabled) return;
        var type = MarketTypePicker.SelectedEntry?.Value?.Trim() ?? "";
        if (type.Length == 0)
        {
            MarketEmpty.Visibility = Visibility.Visible;
            MarketEmptyText.Text = "Выбери базовый тип предмета из списка.";
            return;
        }
        var league = MarketLeaguePicker.SelectedEntry?.Name?.Trim() ?? _services.LeagueOrDefault();
        double? max = null;
        if (!string.IsNullOrWhiteSpace(MarketMaxBox.Text))
        {
            var raw = MarketMaxBox.Text.Replace(',', '.');
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || value <= 0 || !double.IsFinite(value))
            {
                MarketEmpty.Visibility = Visibility.Visible;
                MarketEmptyText.Text = "Максимальная цена должна быть положительным числом.";
                return;
            }
            max = value;
        }
        button.IsEnabled = false;
        _marketListings.Clear();
        MarketResultCount.Text = "…";
        MarketEmpty.Visibility = Visibility.Visible;
        MarketEmptyText.Text = "Ищу на официальном trade…";
        try
        {
            var rarity = MarketRareOnly.IsChecked == true ? "rare" : "any";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(70));
            var result = await _services.Checker.SearchCustomAsync(league, type, rarity, max, timeout.Token);
            foreach (var l in result.Listings) _marketListings.Add(l);
            MarketResultCount.Text = result.Total > 0
                ? $"{result.Total} найдено"
                : result.Listings.Count > 0 ? $"{result.Listings.Count} найдено" : "0";
            MarketEmpty.Visibility = result.Listings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MarketEmptyText.Text = result.Error ?? (result.Total == 0 ? "Ничего не найдено." : "Готово.");
        }
        catch (Exception ex)
        {
            MarketEmpty.Visibility = Visibility.Visible;
            MarketResultCount.Text = "—";
            MarketEmptyText.Text = ex is OperationCanceledException ? "Поиск занял слишком много времени. Попробуй ещё раз." : ex.Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void OpenMarket_Click(object sender, RoutedEventArgs e)
    {
        var league = MarketLeaguePicker.SelectedEntry?.Name?.Trim() ?? _services.LeagueOrDefault();
        // The site opens with the chosen base type, rarity and price limit already filled in.
        var type = MarketTypePicker.SelectedEntry?.Value?.Trim() ?? "";
        double? max = double.TryParse(MarketMaxBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
            value > 0 && double.IsFinite(value) ? value : null;
        var url = type.Length == 0 && max is null
            ? _services.Trade.MarketUrl(league)
            : _services.Trade.SearchUrl(league, PriceChecker.MarketQuery(type, MarketRareOnly.IsChecked == true ? "rare" : "any", max));
        AppPaths.Log("official market click: " + url);
        OpenExternal(url);
    }

    private void OpenExternal(string url)
    {
        if (!ExternalLinks.TryNormalize(url, out var safe))
        {
            AppPaths.Log("refused to open a link that is not http(s): " + (url.Length > 80 ? url[..80] : url));
            return;
        }
        url = safe;
        AppPaths.Log("open url: " + url);

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            ScheduleBrowserActivation();
            return;
        }
        catch (Exception ex)
        {
            AppPaths.Log("Process.Start url error: " + ex);
        }

        try
        {
            var result = ShellExecuteW(IntPtr.Zero, "open", url, null, null, 1);
            if (result.ToInt64() > 32) return;
            AppPaths.Log("ShellExecute returned " + result.ToInt64());
        }
        catch (Exception ex)
        {
            AppPaths.Log("ShellExecute error: " + ex);
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{url}\"") { UseShellExecute = true });
            return;
        }
        catch (Exception ex)
        {
            AppPaths.Log("explorer open error: " + ex);
        }

        foreach (var browser in KnownBrowsers())
        {
            try
            {
                if (!File.Exists(browser)) continue;
                Process.Start(new ProcessStartInfo(browser, $"\"{url}\"") { UseShellExecute = true });
                return;
            }
            catch (Exception ex)
            {
                AppPaths.Log("browser open error (" + browser + "): " + ex);
            }
        }

        ClipboardHelper.TrySetText(url);
        MarketEmpty.Visibility = Visibility.Visible;
        MarketEmptyText.Text = "Не удалось открыть браузер. Ссылка скопирована в буфер обмена.";
    }

    private static IEnumerable<string> KnownBrowsers()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe");
        yield return Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe");
        yield return Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe");
        yield return Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe");
        yield return Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe");
        yield return Path.Combine(programFiles, "Mozilla Firefox", "firefox.exe");
        yield return Path.Combine(programFilesX86, "Mozilla Firefox", "firefox.exe");
    }

    private static void ScheduleBrowserActivation()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(700);
            try
            {
                foreach (var name in new[] { "msedge", "chrome", "firefox", "opera", "brave" })
                {
                    var process = Process.GetProcessesByName(name)
                        .FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
                    if (process is null) continue;
                    NativeInput.FocusGame(process.MainWindowHandle);
                    break;
                }
            }
            catch
            {
                // best effort only
            }
        });
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr ShellExecuteW(IntPtr hwnd, string? operation, string file,
        string? parameters, string? directory, int showCommand);

    private async void RefreshCurrency_Click(object sender, RoutedEventArgs e)
    {
        await _services.RefreshCurrencyAsync(true);
        UpdateCurrencyUi();
        MarketEmptyText.Text = "Курсы обновлены.";
    }

    private void OnWhisper(TradeWhisper whisper)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _whispers.Insert(0, whisper);
            while (_whispers.Count > 80) _whispers.RemoveAt(_whispers.Count - 1);
            WhisperCountText.Text = _whispers.Count.ToString(CultureInfo.InvariantCulture);
            WhispersEmpty.Visibility = Visibility.Collapsed;
            LastBuyerName.Text = whisper.Name;
            LastBuyerItem.Text = whisper.Summary;
            InviteLastButton.IsEnabled = true;
            ThanksLastButton.IsEnabled = true;
            TradeLastButton.IsEnabled = true;
            if (_services.Settings.TradeSound)
            {
                try { System.Media.SystemSounds.Asterisk.Play(); } catch { }
            }
        });
    }

    private void InviteWhisper_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TradeWhisper w) SendCommand($"/invite {w.Name}");
    }

    private void CopyWhisper_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TradeWhisper w)
        {
            ClipboardHelper.TrySetText($"@{w.Name} {w.Message}");
            LogStateText.Text = "whisper скопирован";
        }
    }

    private void InviteLast_Click(object sender, RoutedEventArgs e)
    {
        if (_services.LastWhisper is { } w) SendCommand($"/invite {w.Name}");
    }

    private void TradeLast_Click(object sender, RoutedEventArgs e)
    {
        if (_services.LastWhisper is { } w) SendCommand($"/tradewith {w.Name}");
    }

    private void ThanksLast_Click(object sender, RoutedEventArgs e)
    {
        if (_services.LastWhisper is { } w) SendCommand($"@{w.Name} thanks");
    }

    private void SendCommand(string command)
    {
        if (!ReleasePolicy.Current.ChatTyping)
        {
            LogStateText.Text = ClipboardHelper.TrySetText(command)
                ? "команда скопирована — вставь в чат игры и отправь"
                : "буфер обмена занят, попробуй ещё раз";
            return;
        }
        var hwnd = GameLocator.FindGameWindow();
        if (hwnd == IntPtr.Zero)
        {
            LogStateText.Text = "Игра не найдена";
            _services.Tray.ShowBalloon("ExileDock", "Path of Exile 2 не запущен — команда не отправлена.");
            return;
        }
        LogStateText.Text = "отправляю команду…";
        _ = Task.Run(() =>
        {
            NativeInput.FocusGame(hwnd);
            Thread.Sleep(90);
            var sent = NativeInput.SendChatCommand(hwnd, command);
            Dispatcher.BeginInvoke(() => LogStateText.Text = sent
                ? "команда отправлена"
                : "команда не отправлена: окно игры не в фокусе");
        });
    }

    private void ClearWhispers_Click(object sender, RoutedEventArgs e)
    {
        _whispers.Clear();
        WhisperCountText.Text = "0";
        WhispersEmpty.Visibility = Visibility.Visible;
        LastBuyerName.Text = "—";
        LastBuyerItem.Text = "Нет активного whisper";
        InviteLastButton.IsEnabled = ThanksLastButton.IsEnabled = TradeLastButton.IsEnabled = false;
    }

    private void WatchLog_Changed(object sender, RoutedEventArgs e)
    {
        // Raised while the window is still being built: wait until every status element exists.
        if (!IsInitialized || LogPathBox is null || LogDot is null) return;
        _logEnabled = WatchLogToggle.IsChecked == true;
        if (_logEnabled) _services.Log.Start(_services.Settings.LogPath);
        else _services.Log.Stop();
        UpdateLogUi();
    }

    private void ChooseLog_Click(object sender, RoutedEventArgs e) => BrowseLog();

    private void BrowseLog_Click(object sender, RoutedEventArgs e) => BrowseLog();

    private void BrowseLog()
    {
        var dialog = new OpenFileDialog { Filter = ExileCore.App.Services.Dialogs.Text("Client.txt|Client.txt|Текстовые файлы|*.txt|Все файлы|*.*"), CheckFileExists = true };
        if (Directory.Exists(Path.GetDirectoryName(_services.Settings.LogPath)))
            dialog.InitialDirectory = Path.GetDirectoryName(_services.Settings.LogPath);
        if (dialog.ShowDialog(this) == true)
        {
            LogPathBox.Text = dialog.FileName;
            _services.Settings.LogPath = dialog.FileName;
            _services.SaveSettings();
            _services.Log.Start(dialog.FileName);
            UpdateLogUi();
        }
    }

    private void AutoLog_Click(object sender, RoutedEventArgs e)
    {
        var found = GameLocator.FindLogPath();
        if (found is null)
        {
            LogPathBox.Text = "";
            _services.Tray.ShowBalloon("ExileDock", "Client.txt не найден автоматически. Укажи путь вручную.");
            return;
        }
        LogPathBox.Text = found;
        _services.Settings.LogPath = found;
        _services.SaveSettings();
        _services.Log.Start(found);
        UpdateLogUi();
    }

    private async void LoadLeagues_Click(object sender, RoutedEventArgs e)
    {
        LeagueStatusText.Text = "Загружаю…";
        try
        {
            var leagues = await _services.LoadLeaguesAsync();
            if (leagues.Count > 0)
            {
                _services.Leagues.Clear();
                _services.Leagues.AddRange(leagues);
                RebuildLeagueEntries();
                UpdateLeagueUi();
                _services.PublishLeagues();
                LeagueStatusText.Text = string.Join(" · ", leagues.Select(l => l.Text));
            }
            else LeagueStatusText.Text = "Локальный список пуст. Актуальную лигу можно ввести в «Умном поиске».";
        }
        catch (Exception ex)
        {
            LeagueStatusText.Text = ex.Message;
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var s = _services.Settings;
        s.League = SettingsLeaguePicker.SelectedEntry?.Name?.Trim() ?? s.League;
        s.LogPath = LogPathBox.Text.Trim();
        s.OverlayOpacityPercent = (int)Math.Round(OpacitySlider.Value);
        if (int.TryParse(AutoHideBox.Text.Trim(), out var autoHide)) s.AutoHideSeconds = Math.Clamp(autoHide, 3, 300);
        s.UseValueFilters = UseValuesCheck.IsChecked == true;
        s.MinimizeToTray = MinimizeTrayCheck.IsChecked == true;
        s.TradeSound = TradeSoundCheck.IsChecked == true;
        _services.SaveSettings();
        _services.Log.Start(s.LogPath);
        UpdateLogUi();
        UpdateLeagueUi();
        RegisterConfiguredHotkeys();
        LeaguePillText.Text = s.League.ToUpperInvariant();
        SidebarLeagueText.Text = s.League;
        App.Instance.Overlay?.ApplyOpacity();
        SaveStatusText.Text = "Сохранено " + DateTime.Now.ToString("HH:mm");
        _ = ClearSaveStatusLater();
    }

    private async Task ClearSaveStatusLater()
    {
        await Task.Delay(3500);
        SaveStatusText.Text = "";
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText is null) return;
        OpacityValueText.Text = $"{(int)Math.Round(e.NewValue)}%";
        App.Instance?.Overlay?.ApplyOpacity();
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.DataDir) { UseShellExecute = true });
    }

    private void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppPaths.ClearDownloadedCache(AppPaths.CacheDir);
            InventoryArtworkService.Shared.Refresh();
            SaveStatusText.Text = "Кэш очищен";
            _ = ClearSaveStatusLater();
        }
        catch (Exception ex)
        {
            SaveStatusText.Text = "Ошибка: " + ex.Message;
        }
    }

    private void ToggleClickThrough()
    {
        var overlay = App.Instance.Overlay;
        if (overlay is null) return;
        var mode = overlay.ToggleClickThrough();
        _services.Tray.ShowBalloon("ExileDock", mode
            ? "Сквозной режим включён: клики проходят в игру. Ctrl+Shift+X вернёт управление."
            : "Сквозной режим выключен.");
    }
}

