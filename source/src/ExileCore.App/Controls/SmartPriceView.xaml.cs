using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Controls;

/// <summary>
/// The price page. It shows the shared <see cref="PriceSession"/> (the same one the Evaluate overlay shows): the item's
/// modifiers are the trade filters, and a change made here is searched after a short pause.
/// </summary>
public partial class SmartPriceView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private AppServices? _services;
    private Action<string>? _open;
    private bool _syncing;
    private bool _dirty;

    public SmartPriceView()
    {
        InitializeComponent();
        // A hidden page is not redrawn while the overlay works; it catches up when it is opened.
        IsVisibleChanged += (_, _) => { if (IsVisible && _dirty) RenderAll(); };
    }

    private PriceSession Session => _services!.Session;
    public SmartPriceResult? Result => _services?.Session.Result;
    public PriceQueryState? State => _services?.Session.State;
    public PriceItem? Item => _services?.Session.Item;

    public void Initialize(AppServices services, Action<string> openExternal)
    {
        _services = services;
        _open = openExternal;
        _syncing = true;
        Select(MaxModsCombo, Math.Clamp(services.Settings.PriceMaxMods, 2, 6).ToString(CultureInfo.InvariantCulture));
        Select(RangeCombo, "P100");
        Select(IlvlCombo, "Ignore");
        foreach (var (id, label) in TradeOptions.PriceCurrency) CurrencyCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id ?? "" });
        foreach (var (mode, _, label) in TradeOptions.Listing) ListingCombo.Items.Add(new ComboBoxItem { Content = label, Tag = mode.ToString() });
        foreach (var (id, label) in TradeOptions.ListedWithin) ListedCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id ?? "" });
        Select(CurrencyCombo, services.Settings.PriceCurrency);
        Select(ListingCombo, services.Settings.PriceListing);
        Select(ListedCombo, services.Settings.PriceListedWithin);
        ProfileButton(ParseProfile(services.Settings.PriceProfile)).IsChecked = true;
        _syncing = false;
        services.Session.Changed += OnSessionChanged;
    }

    /// <summary>Status before any item was checked, or why a check could not start.</summary>
    public void ShowStartup(string state, string color, string message)
    {
        SetState(state, color);
        ListingsEmptyText.Text = message;
        if (Item is null) RowsEmptyText.Text = message;
    }

    /// <summary>Checks an item from its game text (Russian or English, plain or advanced). False when the text is not an item.</summary>
    public Task<bool> CheckTextAsync(string text) => _services is null ? Task.FromResult(false) : Session.LoadAsync(text, autoSearch: true);

    private void OnSessionChanged(SessionChange change, object? origin)
    {
        if (!IsVisible) { _dirty = true; return; }
        switch (change)
        {
            case SessionChange.Item:
                RenderItem();
                break;
            case SessionChange.Rows:
                SyncControls();
                RenderRows();
                RenderQuery();
                RenderStale();
                break;
            case SessionChange.Query:
                SyncControls();
                // The box the user types in here already shows its value; other windows' edits need new rows.
                if (!ReferenceEquals(origin, this)) RenderRows();
                RenderQuery();
                RenderStale();
                break;
            case SessionChange.Status:
                RenderStatus();
                break;
            case SessionChange.Result:
                RenderResult();
                break;
        }
    }

    /// <summary>The page again in the language that was just chosen, from the data it already has: no new search.</summary>
    public void OnLanguageChanged()
    {
        if (IsVisible) RenderAll();
        else _dirty = true;
    }

    private void RenderAll()
    {
        _dirty = false;
        if (_services is null || Item is null) return;
        RenderItem();
        if (State is not null)
        {
            SyncControls();
            RenderRows();
            RenderQuery();
        }
        RenderResult();
        RenderStatus();
    }

    // ---------- rendering ----------

    private void RenderStatus()
    {
        SetState(Session.StatusText, Session.StatusKind);
        SearchButton.IsEnabled = State is not null && !Session.IsSearching;
        if (State is null)
        {
            RowsEmpty.Visibility = Visibility.Visible;
            RowsList.ItemsSource = null;
            RowsEmptyText.Text = Session.IsLoading ? "Загружаю каталог торговых фильтров…"
                : Item?.IsCurrency == true ? "Валюта оценивается по курсу poe.ninja — фильтры не нужны." : Session.Error ?? "";
        }
        if (Session.Error is { Length: > 0 } error) ShowMessage(error);
    }

    private void RenderItem()
    {
        if (Item is not { } item) return;
        ItemName.Text = GameNames.Item(item.DisplayName);
        ItemBase.Text = item.Name.Length > 0 && item.BaseType != item.DisplayName ? GameNames.Base(item.BaseType) : GameNames.ItemClass(item.ItemClass);
        var parts = new List<string> { ItemCategories.Of(item).Label };
        if (item.ItemLevel is { } ilvl) parts.Add($"ilvl {ilvl}");
        if (item.Quality is { } q)
            parts.Add(item.CatalystKind is { } kind ? $"качество {CatalystQuality.Label(kind)} {q}%" : $"качество {q}%");
        if (item.Weapon?.PhysicalDps is { } pdps) parts.Add($"pDPS {pdps:0.#}");
        if (item.Weapon?.ElementalDps is { } edps) parts.Add($"eDPS {edps:0.#}");
        if (item.Corrupted) parts.Add(item.TwiceCorrupted ? "дважды осквернён" : "осквернён");
        if (item.FracturedItem) parts.Add("расколотый");
        if (item.Unidentified) parts.Add("не опознан");
        if (item.Affixes() is { } affixes) parts.Add($"префиксы {affixes.Prefixes}, суффиксы {affixes.Suffixes}");
        parts.Add(item.Language == "ru" ? "RU" : "EN");
        if (item.Advanced) parts.Add("расширенное описание");
        ItemSummary.Text = string.Join("  ·  ", parts);
        ItemSummary.ToolTip = string.Join("\n", parts.Concat(item.Notes));
        RarityChip.Visibility = Visibility.Visible;
        RarityText.Text = Session.Legacy!.RarityLabel.ToUpperInvariant();
        var brush = (Brush)FindResource(item.Rarity switch
        {
            ItemRarity.Unique => "RarityUnique", ItemRarity.Rare => "RarityRare", ItemRarity.Magic => "RarityMagic",
            ItemRarity.Currency => "RarityCurrency", ItemRarity.Gem => "RarityGem", _ => "RarityNormal"
        });
        ItemName.Foreground = brush;
        RarityText.Foreground = brush;
        var icon = ItemIconAtlas.Instance.Get(Session.Schema?.TypeForTrade(item.BaseType) ?? item.BaseType) ?? ItemIconAtlas.Instance.Get(item.BaseType);
        ItemIcon.Source = icon;
        ItemIconFallback.Visibility = icon is null ? Visibility.Visible : Visibility.Collapsed;
        ClearEstimate();
    }

    private void RenderRows()
    {
        if (State is not { } state) return;
        var rows = state.Rows
            .OrderByDescending(r => r.Enabled)
            .ThenBy(r => r.Selectable ? 0 : 1)
            .ThenByDescending(r => r.Score)
            .Select(r => new RowVm(r, Session, this, OnRowChanged)).ToList();
        RowsList.ItemsSource = rows;
        RowsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RowsEmptyText.Text = Item?.Unidentified == true
            ? "Неопознанный предмет: ищется по базе и уровню."
            : "У предмета нет модификаторов, которые можно искать.";
        SearchButton.IsEnabled = !Session.IsSearching;
        TradeButton.IsEnabled = CopyFiltersButton.IsEnabled = true;
    }

    private void OnRowChanged() => Session.SearchSoon();

    private void RenderQuery()
    {
        if (Session.CurrentQuery is not { } query) return;
        var active = State?.Active.Count() ?? 0;
        // Header conditions chosen in either window are named here, so a narrowed search is never a surprise.
        var header = query.Conditions.Where(c => c.Name is "Уровень предмета" or "Требуемый уровень" or "Качество")
            .Select(c => $"{c.Name.ToLowerInvariant()} {c.Value}");
        QueryText.Text = string.Join(" · ", new[] { $"Фильтров: {active}" }.Concat(header).Append($"запрос {query.Hash}")) +
                         (query.Notes.Count > 0 ? " · ⚠ " + query.Notes[0] : "");
        QueryText.ToolTip = string.Join("\n", query.Conditions.Select(c => $"{c.Name}: {c.Value}")) + "\n" + query.Json;
    }

    private void RenderStale()
    {
        var stale = Session.IsStale;
        ListingsList.Opacity = stale ? 0.55 : 1;
        EstimateTiles.Opacity = stale ? 0.45 : 1;
        if (stale) ShowMessage("Фильтры изменены — показан прежний результат.");
    }

    private void ClearEstimate()
    {
        QuickText.Text = MarketText.Text = NoRushText.Text = "—";
        QuickUnit.Text = MarketUnit.Text = NoRushUnit.Text = "";
        QuickSubText.Text = MarketSubText.Text = NoRushSubText.Text = "";
        ReliabilityText.Text = "нет данных";
        StatsText.Text = ReasonsText.Text = "";
        MessageText.Visibility = Visibility.Collapsed;
        SuggestionsPanel.Children.Clear();
        SuggestionsPanel.Visibility = Visibility.Collapsed;
        ListingsList.ItemsSource = null;
        ListingsEmpty.Visibility = Visibility.Visible;
        ListingsEmptyText.Text = "Идёт поиск…";
        ListingsCount.Text = "0";
        EstimateTiles.Opacity = ListingsList.Opacity = 1;
        RefreshButton.IsEnabled = SensitivityButton.IsEnabled = false;
    }

    /// <summary>The number and the currency are separate elements, so a long price never runs into the next column.</summary>
    private static void ShowPrice(TextBlock number, TextBlock unit, string money)
    {
        var (value, name) = PriceText.Split(money);
        number.Text = value;
        unit.Text = name;
        unit.Visibility = name.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        number.ToolTip = money;
    }

    private void RenderResult()
    {
        if (Session.CurrencyResult is { } rate)
        {
            ClearEstimate();
            ShowPrice(MarketText, MarketUnit, rate.MedianLabel);
            MarketSubText.Text = rate.Notice ?? "";
            ReliabilityText.Text = rate.MedianDivine is null ? "нет данных" : "курс";
            ReasonsText.Text = rate.Error ?? "Курс обмена валют, не цена объявлений.";
            ListingsEmptyText.Text = rate.Error ?? "Для валюты показан курс.";
            return;
        }
        if (Session.Result is not { } r) return;
        var e = r.Estimate;
        var display = _services!.Settings.PriceDisplayCurrency;
        string Price(double? divine) => divine is { } d ? PriceText.Money(d, r, display) : "—";
        string Sub(double? divine) => divine is { } d && r.ExaltedPerDivine > 0
            ? $"{GameDisplay.Number(d * r.ExaltedPerDivine)} {(GameDisplay.Active ? GameDisplay.Unit("exalted") : "exalted")}" : "";
        // One listing is shown as it is: no range is invented from a single price.
        var single = e.Used == 1;
        ShowPrice(QuickText, QuickUnit, single ? "—" : Price(e.QuickSale));
        ShowPrice(MarketText, MarketUnit, Price(e.Market));
        ShowPrice(NoRushText, NoRushUnit, single ? "—" : Price(e.NoRush));
        QuickSubText.Text = single ? "" : Sub(e.QuickSale);
        MarketSubText.Text = single ? "один лот" : e.Median is { } median ? $"медиана {Price(median)}" : "";
        NoRushSubText.Text = single ? "" : Sub(e.NoRush);
        ReliabilityText.Text = e.ReliabilityLabel.ToLowerInvariant();
        ReliabilityText.Foreground = (Brush)FindResource(e.Reliability switch
        {
            Reliability.High => "Success", Reliability.Medium => "Warning", _ => "Danger"
        });
        StatsText.Text = e.Used > 0
            ? $"учтено {e.Used} из {e.Fetched} · сходство {e.AverageSimilarity:0}%" + (e.Mad is { } mad ? $" · MAD {ParsedItem.FormatNumber(mad)}" : "")
            : "";
        ReasonsText.Text = string.Join(" ", e.Reasons);
        if (r.Message is { Length: > 0 } message) ShowMessage(message);
        else MessageText.Visibility = Visibility.Collapsed;

        SuggestionsPanel.Children.Clear();
        foreach (var suggestion in r.Suggestions)
        {
            var button = new Button { Content = suggestion.Label, ToolTip = suggestion.Explanation + " Поиск изменится только после нажатия.", Margin = new Thickness(0, 0, 6, 6) };
            button.Click += async (_, _) => await Session.ApplyAsync(suggestion);
            SuggestionsPanel.Children.Add(button);
        }
        SuggestionsPanel.Visibility = r.Suggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var listings = r.Listings.Select(l => new ListingVm(l, r, display, Session, this)).OrderBy(l => l.Listing.Divine ?? double.MaxValue).ToList();
        ListingsList.ItemsSource = listings;
        ListingsEmpty.Visibility = listings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListingsEmptyText.Text = r.Status switch
        {
            PriceRunStatus.ProviderUnavailable => "Поиск через API недоступен. Нажмите TRADE — фильтры уже подставлены — или введите цены вручную.",
            PriceRunStatus.NoListings => "Похожих предметов нет. Фильтры не ослаблены — выберите вариант выше или измените таблицу.",
            PriceRunStatus.RateLimited => "Площадка ограничила частоту запросов. Подождите и повторите.",
            PriceRunStatus.Error => r.Message ?? "Ошибка поиска.",
            _ => r.Message ?? "Нет объявлений с ценой."
        };
        ListingsCount.Text = e.Found > 0 ? $"найдено {e.Found} · загружено {listings.Count}" + (r.FromCache ? " · кэш" : "") : "0";
        var (state, kind) = PriceSession.Describe(r);
        SetState(state, kind);
        RefreshButton.IsEnabled = true;
        SensitivityButton.IsEnabled = r.Status == PriceRunStatus.Ok && State?.Active.Any() == true;
        RenderStale();
        RenderDiagnostics();
    }

    private void RenderDiagnostics() => DiagnosticsBox.Text = Session.Diagnostics();

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessageText.Visibility = Visibility.Visible;
    }

    private void SetState(string text, string color)
    {
        StateText.Text = text;
        StateText.Foreground = (Brush)FindResource(color);
    }

    // ---------- controls ----------

    private void SyncControls()
    {
        if (State is not { } state) return;
        _syncing = true;
        ProfileButton(state.Profile).IsChecked = true;
        Select(RangeCombo, state.RangeMode switch
        {
            RangeMode.Percent => "P" + state.RangePercent.ToString(CultureInfo.InvariantCulture),
            var mode => mode.ToString()
        });
        Select(IlvlCombo, Item is { } item ? ItemFilters.PolicyOf(state, item).ToString() : "Ignore");
        Select(CurrencyCombo, state.PriceCurrency ?? "");
        Select(ListingCombo, state.Listing.ToString());
        Select(ListedCombo, state.ListedWithin ?? "");
        _syncing = false;
    }

    private RadioButton ProfileButton(PriceProfile profile) => profile switch
    {
        PriceProfile.Broad => BroadProfile, PriceProfile.Exact => ExactProfile, PriceProfile.CraftingBase => BaseProfile,
        PriceProfile.Custom => CustomProfile, _ => QuickProfile
    };

    private PriceProfile SelectedProfile() =>
        BroadProfile.IsChecked == true ? PriceProfile.Broad : ExactProfile.IsChecked == true ? PriceProfile.Exact :
        BaseProfile.IsChecked == true ? PriceProfile.CraftingBase : CustomProfile.IsChecked == true ? PriceProfile.Custom : PriceProfile.Quick;

    private static PriceProfile ParseProfile(string? text) => Enum.TryParse<PriceProfile>(text, true, out var p) ? p : PriceProfile.Quick;

    private int MaxMods() => (MaxModsCombo.SelectedItem as ComboBoxItem)?.Tag is string tag && int.TryParse(tag, out var n) ? n : 4;

    private static void Select(ComboBox combo, string tag)
    {
        foreach (var entry in combo.Items.OfType<ComboBoxItem>())
            if (Equals(entry.Tag, tag)) { combo.SelectedItem = entry; return; }
    }

    private static string Selected(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void Profile_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _services is null) return;
        var before = State?.Profile;
        Session.SetProfile(SelectedProfile(), this);
        if (State is not null && State.Profile != before) Session.SearchSoon();
    }

    private void Range_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || State is null || Selected(RangeCombo) is not { Length: > 0 } tag) return;
        Session.Update(state =>
        {
            if (tag.StartsWith('P'))
            {
                state.RangeMode = RangeMode.Percent;
                state.RangePercent = int.Parse(tag[1..], CultureInfo.InvariantCulture);
            }
            else state.RangeMode = Enum.Parse<RangeMode>(tag);
            RangeCalculator.Apply(state);
        }, this, rows: true);
        Session.SearchSoon();
    }

    private void Ilvl_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || State is null || Item is not { } item || Selected(IlvlCombo) is not { Length: > 0 } tag || tag == "Custom") return;
        Session.Update(state => ItemFilters.SetPolicy(state, item, Enum.Parse<IlvlPolicy>(tag)), this);
        Session.SearchSoon();
    }

    private void Trade_Condition_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || State is null) return;
        Session.Update(state =>
        {
            state.PriceCurrency = Selected(CurrencyCombo) is { Length: > 0 } currency ? currency : null;
            if (Enum.TryParse<ListingMode>(Selected(ListingCombo), out var listing)) state.Listing = listing;
            state.ListedWithin = Selected(ListedCombo) is { Length: > 0 } listed ? listed : null;
        }, this);
        Session.SearchSoon();
    }

    private void MaxMods_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _services is null) return;
        _services.Settings.PriceMaxMods = MaxMods();
        _services.Store.Save();
        if (State is not { Profile: PriceProfile.Quick or PriceProfile.Broad } state) return;
        state.MaxAutoMods = MaxMods();
        Session.RestoreAuto(this);
        Session.SearchSoon();
    }

    private void RangeBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private async void Search_Click(object sender, RoutedEventArgs e) => await Session.SearchAsync();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await Session.SearchAsync(bypassCache: true);

    private void Trade_Click(object sender, RoutedEventArgs e)
    {
        if (Session.TradeUrl() is { Length: > 0 } url) _open?.Invoke(url);
    }

    private void CopyFilters_Click(object sender, RoutedEventArgs e)
    {
        if (Item is not { } item || State is not { } state || Session.CurrentQuery is not { } query) return;
        var sb = new StringBuilder();
        sb.AppendLine($"{item.DisplayName} ({Session.Schema?.TypeForTrade(item.BaseType) ?? item.BaseType})");
        foreach (var row in state.Active)
            sb.AppendLine($"{row.ShownText}: {(row.Min is { } min ? "от " + TradeQueryBuilder.Format(min) : "")}{(row.Max is { } max ? " до " + TradeQueryBuilder.Format(max) : "")}" +
                          $"  [{row.TradeId}]");
        sb.AppendLine(query.Json);
        ClipboardHelper.TrySetText(sb.ToString());
        QueryText.Text = "Фильтры скопированы в буфер обмена.";
    }

    private void CopyWhisper_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ListingVm vm) return;
        ClipboardHelper.TrySetText(vm.Listing.Whisper.Length > 0 ? vm.Listing.Whisper : vm.Listing.PriceText);
        QueryText.Text = vm.Listing.Whisper.Length > 0 ? "Сообщение продавцу скопировано — отправьте его в игре сами." : "Цена скопирована.";
    }

    private async void Manual_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || Item is null || State is null) return;
        CurrencySnapshot? rates = null;
        try { rates = await _services.Ninja.GetCurrencyAsync(Session.League); }
        catch (Exception ex) { AppPaths.Log("manual price rates: " + ex.Message); }
        Session.Manual(ManualBox.Text, rates);
    }

    private async void Sensitivity_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || Session.Result is not { } result) return;
        SensitivityButton.IsEnabled = false;
        var progress = new Progress<string>(text => QueryText.Text = "Анализ влияния: " + text);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            Session.Sensitivity = await _services.SmartPrice.AnalyzeSensitivityAsync(result, Session.Schema, Session.League, progress, cts.Token);
            QueryText.Text = "Анализ влияния готов — см. диагностику.";
            DiagnosticsExpander.IsExpanded = true;
            RenderDiagnostics();
        }
        catch (Exception ex)
        {
            QueryText.Text = "Анализ влияния прерван: " + ex.Message;
        }
        finally
        {
            SensitivityButton.IsEnabled = true;
        }
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e) => ClipboardHelper.TrySetText(Session.Diagnostics());

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"exiledock-price-{DateTime.Now:yyyyMMdd-HHmmss}.txt", Filter = ExileCore.App.Services.Dialogs.Text("Текст (*.txt)|*.txt|JSON (*.json)|*.json")
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var r = Session.Result;
        var text = dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? JsonSerializer.Serialize(new
            {
                item = Item?.RawText, profile = State?.Profile.ToString(), query = r?.Query.Json, url = r?.TradeUrl,
                status = r?.Status.ToString(), pipeline = r?.Pipeline, estimate = r?.Estimate, listings = r?.Listings.Select(l => new
                {
                    l.Amount, l.Currency, l.Divine, l.Similarity, l.Excluded, l.ExclusionReason, l.Indexed
                }), log = r?.Log
            }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            : Session.Diagnostics();
        File.WriteAllText(dialog.FileName, Services.Dialogs.Text(text), new UTF8Encoding(false));
    }

    // ---------- view models ----------

    private sealed class RowVm(FilterRow row, PriceSession session, object owner, Action changed) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public FilterRow Row => row;
        // The line as the item has it (quality included); the trade filter text goes below.
        public string Label => (!row.Resolved && !row.InfoOnly ? "⚠ " : "") + GameDisplay.Mod(row.ShownText, GameDisplay.PrefersLocal(session.Item));
        public string Detail
        {
            get
            {
                if (row.InfoOnly) return "только информация: фильтра на площадке нет";
                if (!row.Resolved) return TradeSchema.UnresolvedText;
                var quality = row.QualityApplied != 0 && row.BaseValue is { } b ? $" · в тексте {TradeQueryBuilder.Format(b)}, с качеством" : "";
                return row.Kind == FilterKind.Stat ? $"{row.SourceLabel}{quality} · фильтр «{GameDisplay.Mod(row.Label)}»"
                    : row.Kind == FilterKind.Pseudo && row.ItemText.Length > 0 ? $"{row.SourceLabel} · {GameDisplay.Mod(row.ItemText)}" : row.SourceLabel;
            }
        }
        public string ValueText => row.Value is { } v ? TradeQueryBuilder.Format(v) : "—";
        public string TierText => row.TierLabel;
        public string RollText => row.RollLabel;
        public string ScoreText => row.Selectable ? row.Score.ToString("0.#", CultureInfo.InvariantCulture) : "—";
        public bool CanUse => row.Selectable;
        public bool CanGroup => row.Selectable && row.Kind != FilterKind.Property;
        public Brush LabelBrush => (Brush)Application.Current.FindResource(!row.Resolved && !row.InfoOnly ? "Warning" : row.Enabled ? "TextPrimary" : "TextSecondary");
        public string Tooltip => PriceText.RowDetails(row);

        public bool Enabled
        {
            get => row.Enabled;
            set
            {
                if (row.Enabled == value) return;
                session.SetEnabled(row, value, owner);
                changed();
            }
        }

        public string MinText
        {
            get => row.Min is { } m ? TradeQueryBuilder.Format(m) : "";
            set => SetBounds(value, true);
        }

        public string MaxText
        {
            get => row.Max is { } m ? TradeQueryBuilder.Format(m) : "";
            set => SetBounds(value, false);
        }

        private void SetBounds(string text, bool lower)
        {
            if (!PriceText.TryNumber(text, out var n)) return;
            var min = lower ? n : row.Min;
            var max = lower ? row.Max : n;
            if (min == row.Min && max == row.Max || min is { } a && max is { } b && a > b) return;
            session.SetBounds(row, min, max, owner);
            Notify(nameof(MinText));
            Notify(nameof(MaxText));
            Notify(nameof(Enabled));
            changed();
        }

        public int GroupIndex
        {
            get => (int)row.Group;
            set
            {
                if ((int)row.Group == value || value < 0) return;
                session.Update(_ => row.Group = (StatGroupKind)value, owner);
                Notify();
                changed();
            }
        }

        private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        public override string ToString() => row.Key;
    }

    private sealed class ListingVm(MarketListing listing, SmartPriceResult result, string display, PriceSession session, object owner)
    {
        public MarketListing Listing => listing;
        public string PriceText => GameDisplay.Price(listing.Amount, listing.Currency);
        public string DivineText => listing.Divine is { } d ? Controls.PriceText.Money(d, result, display) : "нет курса";
        public string SimilarityText => $"{listing.Similarity:0}%";
        public string Account => listing.Account.Length > 0 ? listing.Account : listing.Name;
        public double RowOpacity => listing.Excluded ? 0.45 : 1;
        public string Note => listing.Excluded && listing.ExclusionReason is { } reason ? "не учтено: " + reason
            : string.Join(" · ", new[]
            {
                listing.Indexed is { } t ? Controls.PriceText.Age(t) : "", listing.ItemLevel is { } ilvl ? $"ilvl {ilvl}" : "",
                listing.Quality is { } q ? $"кач. {q}%" : ""
            }.Where(s => s.Length > 0));
        public string Tooltip => listing.ModLines.Count > 0 ? string.Join("\n", listing.ModLines.Select(l => GameDisplay.Mod(l))) : GameNames.Base(listing.TypeLine);

        public bool Included
        {
            get => !listing.ExcludedByUser;
            set => session.SetIncluded(listing, value, owner);
        }
    }
}
