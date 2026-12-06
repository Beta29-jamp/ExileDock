using ExileCore.Core.Localization;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ExileCore.App.Services;
using ExileCore.Core;
using ComboBox = System.Windows.Controls.ComboBox;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class SmartTradeView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private sealed record Choice(string Id, string Text);
    private sealed record QueueItem(string League, SmartTradeListing Listing);
    private readonly ClipboardSmartTradeProvider _clipboard = new();
    private readonly List<QueueItem> _queue = [];
    private readonly Dictionary<string, SmartTradeEvaluation> _evaluated = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _failed = new(StringComparer.Ordinal);
    private readonly List<SmartTradeRate> _rates;
    private readonly List<SmartTradeSearchEntry> _history;
    private SmartTradeAnalysis? _analysis;
    private BuildComparisonService? _service;
    private ImmutableBuild? _basis;
    private SmartTradeRequest? _lastQuery;
    private CancellationTokenSource? _active;
    private int _revision;
    private bool _ready;
    private string? _message;
    private SmartTradeEvaluation? Selected => Results.SelectedItem as SmartTradeEvaluation;
    private static string Data(string filename) => Path.Combine(AppPaths.DataDir, "smart-trade-" + filename + ".json");
    internal event Action<OptimizerComparison>? Equip;

    public SmartTradeView()
    {
        InitializeComponent();
        _rates = SmartTradeJournal.Read<SmartTradeRate>(Data("rates")).ToList();
        _history = SmartTradeJournal.Read<SmartTradeSearchEntry>(Data("history")).ToList();
        Stock(Slot, [new("Ring 1","Кольцо 1"),new("Ring 2","Кольцо 2"),new("Amulet","Амулет"),new("Belt","Пояс"),
            new("Weapon 1","Оружие I · основная рука"),new("Weapon 2","Оружие I · вторая рука"),
            new("Weapon 1 Swap","Оружие II · основная рука"),new("Weapon 2 Swap","Оружие II · вторая рука"),
            new("Helmet","Шлем"),new("Body Armour","Нагрудник"),new("Gloves","Перчатки"),new("Boots","Сапоги"),
            new("Flask 1","Флакон жизни"),new("Flask 2","Флакон маны"),new("Charm 1","Оберег 1"),new("Charm 2","Оберег 2"),new("Charm 3","Оберег 3")]);
        Stock(Mode, [new("Manual","Ручной"),new("Smart","Умные фильтры"),new("Similar","Похожий предмет"),new("Upgrade","Строгое улучшение")]);
        Stock(Objective, [new("CombinedDPS","Совокупный DPS"),new("FullDPS","Full DPS"),new("TotalEHP","Защита · EHP"),
            new("Life","Здоровье"),new("EnergyShield","Энергетический щит"),new("PhysicalMaximumHitTaken","Макс. физический удар")]);
        Stock(Rarity, [new("","Любая"),new("NORMAL","Обычный"),new("MAGIC","Волшебный"),new("RARE","Редкий"),new("UNIQUE","Уникальный")]);
        Stock(Sort, [new("DPS/Div","DPS за 1 бож. сф."),new("EHP/Div","EHP за 1 бож. сф."),new("Gain","Прирост DPS"),
            new("CombinedDPS","Итоговый DPS"),new("FullDPS","Итоговый Full DPS"),new("EHP","Прирост EHP"),
            new("PhysicalMaximumHitTaken","Макс. физический удар"),new("Price","Цена"),new("Balanced","Баланс DPS и EHP")]);
        foreach (var box in new[] { Slot, Mode, Objective, Rarity, Recent, Library, Sort })
            box.SetResourceReference(StyleProperty, "OffenceCombo");
        Currency.ItemsSource =new[] { "divine", "exalted", "chaos" };
        Currency.SelectedIndex = 0;
        RefreshLeagues();
        LeagueOptions.Changed += OnLeaguesChanged;
        _ready = true;
        UpdateHistory();
        UpdateLibrary();
        foreach (var input in new[] { Slot, Mode, Objective, Rarity })
            input.SelectionChanged += (_, _) => QueryEdited();
        foreach (var input in new[] { BaseTypeField, Budget, Resistance, ItemLevel, MinEhp, MinLife, MinShield, MinChaos, WeightsField })
            input.TextChanged += (_, _) => QueryEdited();
        League.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => QueryEdited()));
        KeepEhp.Checked += (_, _) => QueryEdited();
        KeepEhp.Unchecked += (_, _) => QueryEdited();
        SetBaseline(null);
    }

    private string _followedLeague = "";

    private void OnLeaguesChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshLeagues();
        else Dispatcher.BeginInvoke(RefreshLeagues);
    }

    /// <summary>Follows the league of the settings until the user picks another one or has work in progress.</summary>
    private void RefreshLeagues()
    {
        var shown = League.Text.Trim();
        var follow = shown.Length == 0 || shown == _followedLeague && _queue.Count == 0 && _active is null;
        League.ItemsSource = LeagueOptions.With(_history.Select(item => item.Request.League));
        if (follow) _followedLeague = LeagueOptions.Current;
        League.Text = follow ? _followedLeague : shown;
    }

    internal void Setup(BuildComparisonService service)
    {
        _service = service;
        _analysis = new SmartTradeAnalysis(service);
    }

    internal void SetBaseline(ImmutableBuild? basis, string? context = null)
    {
        if (_basis?.Hash != basis?.Hash || _basis?.BuildId != basis?.BuildId)
        {
            InvalidateResults();
            _basis = basis;
        }
        ContextText.Text = basis is null ? "Ожидание расчёта выбранного билда PoB2." : $"{basis.Name} · {context}";
        if (_ready) RefreshRows();
    }

    internal void Stop() => _active?.Cancel();

    private void QueryEdited()
    {
        if (_lastQuery is { } previous)
        {
            try { if (ReadQuery() != previous) InvalidateResults(); }
            catch (FormatException) { InvalidateResults(); }
            catch (ArgumentException) { InvalidateResults(); }
        }
        else if (_active is not null) InvalidateResults();
        RefreshRows();
    }

    private void InvalidateResults()
    {
        _revision++;
        Stop();
        _lastQuery = null;
        _evaluated.Clear();
        _failed.Clear();
        _message = null;
    }

    private static void Stock(ComboBox box, Choice[] choices)
    {
        box.DisplayMemberPath = nameof(Choice.Text);
        box.SelectedValuePath = nameof(Choice.Id);
        box.ItemsSource = choices;
        box.SelectedIndex = 0;
    }

    private static string Key(ComboBox box) => (string?)box.SelectedValue ?? "";

    /// <summary>Preselects the equipment slot when the search is opened from the equipment page.</summary>
    internal void SelectSlot(string slot)
    {
        if (string.IsNullOrWhiteSpace(Slot.ItemsSource is null ? null : slot)) return;
        var match = Slot.Items.OfType<Choice>().FirstOrDefault(c => c.Id == slot || c.Text == slot ||
            c.Text.StartsWith(slot, StringComparison.CurrentCultureIgnoreCase) || slot.StartsWith(c.Text, StringComparison.CurrentCultureIgnoreCase));
        if (match is not null) Slot.SelectedItem = match;
    }

    private SmartTradeRequest ReadQuery()
    {
        _ = BrowserSmartTradeProvider.Search(League.Text);
        var mode = Enum.Parse<TradeSearchMode>(Key(Mode));
        var slot = Key(Slot);
        var baseName = BaseTypeField.Text.Trim();
        if (mode == TradeSearchMode.Similar && baseName.Length == 0 && _basis is { } basis)
            baseName = SmartTradeAnalysis.EquippedBase(basis, slot) ?? "";
        var resistance = ReadDecimal(Resistance.Text, -200, 100, "сопротивления");
        var ilvl = ReadDecimal(ItemLevel.Text, 1, 100, "уровень предмета");
        if (ilvl is not null && decimal.Truncate(ilvl.Value) != ilvl.Value)
            throw new FormatException("Уровень предмета должен быть целым.");
        return new(League.Text.Trim(), slot, mode, Key(Objective), baseName,
            ReadDecimal(Budget.Text, 0.000001m, 100_000_000, "бюджет"), KeepEhp.IsChecked == true,
            (double?)resistance, Key(Rarity), (int?)ilvl,
            new SmartTradeLimits((double?)ReadDecimal(MinEhp.Text, 0, 1_000_000_000, "EHP"),
                (double?)ReadDecimal(MinLife.Text, 0, 1_000_000_000, "здоровье"),
                (double?)ReadDecimal(MinShield.Text, 0, 1_000_000_000, "щит"),
                (double?)ReadDecimal(MinChaos.Text, -200, 100, "сопротивление хаосу")), ReadWeights());
    }

    private SmartTradeWeights ReadWeights()
    {
        var values = WeightsField.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (values.Length != 7) throw new FormatException("Введите семь весов через пробел.");
        var w = values.Select(value => (double)(ReadDecimal(value, 0, 100, "вес") ?? 0)).ToArray();
        return new(w[0], w[1], w[2], w[3], w[4], w[5], w[6]);
    }

    private static decimal? ReadDecimal(string text, decimal minimum, decimal maximum, string field)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (decimal.TryParse(text.Trim().Replace(',', '.'), style, CultureInfo.InvariantCulture, out var number) &&
            number >= minimum && number <= maximum) return number;
        throw new FormatException($"Проверьте поле «{field}».");
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var query = ReadQuery();
            Filters.Text = BrowserSmartTradeProvider.Describe(query, []);
            if (query.Mode is not (TradeSearchMode.Smart or TradeSearchMode.Upgrade)) return;
            if (_basis is not { } basis || _analysis is not { } analysis) return;
            using var request = Begin();
            var revision = _revision;
            _message = "PoB2 проверяет чувствительность билда…";
            RefreshRows();
            try
            {
                var hints = await analysis.SuggestAsync(basis, query, request.Token);
                if (IsCurrent(request, revision))
                {
                    Filters.Text = BrowserSmartTradeProvider.Describe(query, hints);
                    _message = hints.Count == 0 ? "Проверенные модификаторы не повысили целевой показатель." :
                        $"PoB2 подтвердил {hints.Count} подсказки для ручного выбора.";
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            finally { Finish(request); }
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private CancellationTokenSource Begin()
    {
        Stop();
        var request = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _active = request;
        return request;
    }

    private bool IsCurrent(CancellationTokenSource request, int revision) =>
        ReferenceEquals(_active, request) && _revision == revision && !request.IsCancellationRequested;

    private void Finish(CancellationTokenSource request)
    {
        if (!ReferenceEquals(_active, request)) return;
        _active = null;
        RefreshRows();
    }

    /// <summary>The results list again with the names of the game in the language that was just chosen (no new calculation).</summary>
    public void OnLanguageChanged() => RefreshRows();

    private void RefreshRows()
    {
        if (!_ready) return;
        var selected = Selected?.Listing;
        var scored = _evaluated.Values.Where(row => row.Eligible || ShowRejected.IsChecked == true).ToArray();
        var sort = Key(Sort);
        var ordered = scored.OrderByDescending(row => row.Eligible)
            .ThenByDescending(row => SortScore(row, sort) ?? double.NegativeInfinity).ThenBy(row => row.Name).ToArray();
        Results.ItemsSource = ordered;
        Results.SelectedItem = ordered.FirstOrDefault(row => row.Listing == selected) ?? ordered.FirstOrDefault();
        var received = _queue.Count(item => string.Equals(item.League, League.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        Status.Text = $"В очереди лиги: {received} · рассчитано: {_evaluated.Count} · отклонено: {_evaluated.Values.Count(row => !row.Eligible) + _failed.Count}"
            + (string.IsNullOrEmpty(_message) ? "" : "\n" + _message);
        Diagnostics.Text = "Данные: ручной импорт. Получение объявлений через API недоступно.\n" + _service?.Diagnostics + (ShowRejected.IsChecked == true ? "\n" + string.Join("\n", _failed.Values) : "");
    }

    private double? SortScore(SmartTradeEvaluation row, string sort) => sort switch
    {
        "DPS/Div" => row.PerDivine("CombinedDPS"), "EHP/Div" => row.PerDivine("TotalEHP"), "Gain" => row.Delta("CombinedDPS"),
        "EHP" => row.Delta("TotalEHP"), "Price" => row.Value?.Divine is decimal d ? -(double)d : null,
        "Balanced" => Balanced(row),
        _ => row.After(sort)
    };

    private double? Balanced(SmartTradeEvaluation row)
    {
        var w = _lastQuery?.Weights ?? new();
        var weight = w.Damage + w.Defence + w.Life + w.Shield + w.Resists + w.MaximumHit + w.Price;
        if (weight == 0) return null;
        var price = 0d;
        if (w.Price > 0)
        {
            if (row.Value?.Divine is not decimal amount) return null;
            var scale = _lastQuery?.MaxDivine ?? 1m;
            price = -100 * (double)(amount / scale);
        }
        var resists = new[] {"FireResist","ColdResist","LightningResist","ChaosResist"}.Average(key => row.Delta(key) ?? 0);
        return (w.Damage * (row.Percent("CombinedDPS") ?? 0) + w.Defence * (row.Percent("TotalEHP") ?? 0) +
            w.Life * (row.Percent("Life") ?? 0) + w.Shield * (row.Percent("EnergyShield") ?? 0) +
            w.Resists * resists + w.MaximumHit * (row.Percent("PhysicalMaximumHitTaken") ?? 0) + w.Price * price) / weight;
    }

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var selected = Selected;
        Apply.IsEnabled = selected?.Eligible == true;
        // Without a chosen offer the other actions have nothing to act on and show as inactive.
        CalcsButton.IsEnabled = ListingButton.IsEnabled = CopyItemButton.IsEnabled = PriceItemButton.IsEnabled = LibraryButton.IsEnabled = selected is not null;
        ComparisonCards.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        DpsBefore.Text = selected?.Before("CombinedDPS") is double current ? current.ToString("N2") : "—";
        DpsAfter.Text = selected?.After("CombinedDPS") is double candidate ? candidate.ToString("N2") : "—";
        ComparisonList.Rows = selected is null ? null : ExileCore.App.Controls.ComparisonTable.From(selected.Comparison);
        Detail.Text = selected is null ? "" : $"{GameNames.Item(selected.Name)} · {GameNames.Skill(selected.Comparison.A.Skill)} · оружие {selected.Comparison.A.Weapon}\n" +
            $"DPS {selected.Before("CombinedDPS"):N2} → {selected.After("CombinedDPS"):N2}   •   " +
            $"Full DPS {selected.Before("FullDPS"):N2} → {selected.After("FullDPS"):N2}   •   EHP {selected.Before("TotalEHP"):N2} → {selected.After("TotalEHP"):N2}\n" +
            $"{selected.Price} · {selected.Value?.Availability ?? "нормализация недоступна"}" +
            (selected.Value?.Rate is { } rate ? $" · {rate.Observed.ToLocalTime():g}" : "");
        // The item as the game would show it in Russian; the stored listing text stays the original.
        RawDetail.Text = selected is null ? "" : string.Join("\n", selected.Listing.Raw.Replace("\r", "").Split('\n')
                .Select(line => ItemTextLocalizer.Line(GameLocalization.Text, line))) + "\n\n" +
            string.Join("\n", selected.Comparison.Metrics.Where(m => m.Absolute is not null and not 0)
                .Take(35).Select(m => $"{m.Name}: {m.Before} → {m.After}"));
    }

    private void Sort_Changed(object sender, SelectionChangedEventArgs e) => RefreshRows();
    private void Filter_Changed(object sender, RoutedEventArgs e) => RefreshRows();

    private void ShowError(Exception ex)
    {
        _message = ex.Message;
        RefreshRows();
    }
}
