using System.Diagnostics;
using ExileCore.App.Theme;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Gear;
using ComboBox = System.Windows.Controls.ComboBox;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

/// <summary>
/// An optimized combination the build owner is asked to store. <see cref="ExpectedHash"/> is the build state the
/// user saw; the owner refuses to write over any other state.
/// </summary>
internal sealed record GearCommit(ImmutableBuild SearchBasis, string ExpectedHash, string CandidateXml, string Title,
    bool Activate);

public partial class GearOptimizerView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private static readonly string[] PobSlots =
    [
        "Weapon 1", "Weapon 2", "Helmet", "Body Armour", "Gloves", "Boots", "Amulet", "Ring 1", "Ring 2", "Belt",
        "Flask 1", "Flask 2", "Charm 1", "Charm 2", "Charm 3"
    ];

    private static readonly Dictionary<string, string> SlotTitles = new()
    {
        ["Weapon 1"] = "Основная рука", ["Weapon 2"] = "Вторая рука", ["Weapon 1 Swap"] = "Основная рука II",
        ["Weapon 2 Swap"] = "Вторая рука II", ["Helmet"] = "Шлем", ["Body Armour"] = "Нагрудник",
        ["Gloves"] = "Перчатки", ["Boots"] = "Сапоги", ["Amulet"] = "Амулет", ["Ring 1"] = "Кольцо 1",
        ["Ring 2"] = "Кольцо 2", ["Belt"] = "Пояс", ["Flask 1"] = "Флакон жизни", ["Flask 2"] = "Флакон маны",
        ["Charm 1"] = "Оберег 1", ["Charm 2"] = "Оберег 2", ["Charm 3"] = "Оберег 3"
    };

    private sealed record Option(string Id, string Text) { public override string ToString() => Text; }

    internal sealed class SlotRow
    {
        public string Slot { get; init; } = "";
        public string Title { get; init; } = "";
        public string Current { get; init; } = "";
        internal string CurrentRaw { get; init; } = "";
        public string[] Modes { get; } = ["Оптимизировать", "Заблокирован", "Обязательно заменить", "Только свои", "Только покупки"];
        public int Mode { get; set; }
        public string Cap { get; set; } = "";
    }

    internal sealed class CandidateRow
    {
        internal GearOffer Offer { get; init; } = null!;
        public string Name { get; init; } = "";
        public string Detail { get; init; } = "";
        public string Raw => Offer.Raw;
        internal HubGearItem Item { get; init; } = new();
        public System.Windows.Media.Imaging.BitmapSource? Icon => EquipmentView.ResolveThumbnail(Item);
        public System.Windows.Controls.ToolTip Tip => EquipmentView.CreateTooltip("Кандидат", Item, true, null);
        public string Price { get; set; } = "";
        public string Currency { get; set; } = "divine";
        public string[] Owners { get; } = ["Продаётся", "Своё", "Недоступно", "Зарезервировано"];
        public int Owner { get; set; }
    }

    internal sealed record PlanRow(string Title, string Summary, AlternativePlan? Plan, SavedPlan? Saved);
    internal sealed record MetricRow(string Name, string Before, string After, string Change, string Color);
    internal sealed record CurveRow(string Text, double Bar);

    internal sealed class StepRow
    {
        public string Title { get; init; } = "";
        public string State { get; init; } = "";
        internal PurchaseStep Step { get; init; } = null!;
        public string[] Statuses { get; } = ["Запланировано", "Куплено", "Своё", "Применено", "Недоступно", "Заменено", "Пропущено"];
        public int Status { get; set; }
        public string Paid { get; set; } = "";
    }

    private sealed record HistoryRow(string Text, GearSessionRecord Record);

    private BuildComparisonService? _service;
    private ImmutableBuild? _basis;
    private string? _buildId;
    private readonly HashSet<string> _acceptedHashes = [];
    private readonly GearEvaluationCache _cache = new();
    private readonly List<CandidateRow> _candidates = [];
    private ImmutableBuild? _searchBasis;
    private GearRules? _rules;
    private SearchResult? _result;
    private PurchasePlan? _purchase;
    private GearSessionRecord? _record;
    private CancellationTokenSource? _active;

    internal Func<IReadOnlyList<(string League, SmartTradeListing Listing)>>? TradeCandidates;
    internal Func<IReadOnlyList<SmartTradeRate>>? Rates;
    internal Action<string, string, decimal>? SaveRate;
    /// <summary>Stores a combination in the build; returns the new state hash, or null when it was not stored.</summary>
    internal Func<GearCommit, string?>? Commit;

    internal SearchResult? Result => _result;
    internal PurchasePlan? Purchase => _purchase;
    internal bool Busy => _active is not null;
    private static string LibraryFile => Path.Combine(AppPaths.DataDir, "smart-trade-library.json");

    public GearOptimizerView()
    {
        InitializeComponent();
        foreach (var box in new[] { Objective, Mode, TargetMetric, History })
            box.SetResourceReference(StyleProperty, "OffenceCombo");
        Objective.ItemsSource = new Option[]
        {
            new("CombinedDPS", "Максимум Combined DPS"), new("FullDPS", "Максимум Full DPS"),
            new("TotalEHP", "Максимум EHP"), new("Life", "Максимум здоровья"), new("EnergyShield", "Максимум щита"),
            new("Armour", "Максимум брони"), new("Evasion", "Максимум уклонения"),
            new("PhysicalMaximumHitTaken", "Макс. физический удар"), new("FireMaximumHitTaken", "Макс. удар огня"),
            new("ColdMaximumHitTaken", "Макс. удар холода"), new("LightningMaximumHitTaken", "Макс. удар молнии"),
            new("ChaosMaximumHitTaken", "Макс. удар хаоса"), new("balanced", "Баланс по весам"),
            new("divine:CombinedDPS", "Прирост DPS на 1 бож. сф."), new("divine:TotalEHP", "Прирост EHP на 1 бож. сф."),
            new("cheapest", "Самое дешёвое достижение цели")
        };
        TargetMetric.ItemsSource = PobGearEvaluator.Metrics;
        TargetMetric.SelectedItem = "FullDPS";
        Mode.ItemsSource = new Option[]
        {
            new("Quick", "Быстрый"), new("Balanced", "Сбалансированный"), new("Deep", "Глубокий"),
            new("Exhaustive", "Полный перебор")
        };
        Objective.SelectedIndex = 0;
        Mode.SelectedIndex = 1;
        RateCurrency.ItemsSource = new[] { "exalted", "chaos" };
        RateCurrency.Text = "exalted";
        RefreshLeagues();
        LeagueOptions.Changed += OnLeaguesChanged;
        UpdateHistory();
    }

    internal void Setup(BuildComparisonService service) => _service = service;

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
        var follow = shown.Length == 0 || shown == _followedLeague && _candidates.Count == 0 && _active is null;
        League.ItemsSource = LeagueOptions.With([]);
        if (follow) _followedLeague = LeagueOptions.Current;
        League.Text = follow ? _followedLeague : shown;
    }

    /// <summary>The slots and candidates in the language that was just chosen; the modes, limits and results stay as they are.</summary>
    public void OnLanguageChanged()
    {
        if (_basis is { } basis) RebuildSlots(basis);
        RefreshCandidates();
    }

    internal void SetBaseline(ImmutableBuild? basis, string? context = null)
    {
        // Opening the tab again with the same calculated state changes nothing: keep the slot rows the user edited.
        if (basis is not null && ReferenceEquals(basis, _basis)) return;
        if (basis is not null && basis.BuildId != _buildId)
        {
            _buildId = basis.BuildId;
            _acceptedHashes.Clear();
            Stop();
            ClearResult();
            _candidates.Clear();
            RefreshCandidates();
            Slots.ItemsSource = null;
        }
        _basis = basis;
        if (basis is not null) RebuildSlots(basis);
        Context.Text = basis is null ? "Ожидание расчёта выбранного билда PoB2."
            : $"{basis.Name} · {context} · состояние {basis.Hash[..8]}";
        UpdateButtons();
    }

    // While the build is recalculating the state is unknown: storing waits, but the session is not called stale.
    private bool IsStale => _searchBasis is not null && _basis is not null &&
        _basis.Hash != _searchBasis.Hash && !_acceptedHashes.Contains(_basis.Hash);

    internal void Stop() => _active?.Cancel();

    private void RebuildSlots(ImmutableBuild basis)
    {
        var items = PobXml.Parse(basis.Xml).Element("Items");
        var active = (string?)items?.Attribute("activeItemSet") ?? "1";
        var worn = items is null ? new Dictionary<string, string>() : GearOptimizerSources.Worn(items, active);
        var swap = WeaponSet(basis) == 2;
        var previous = (Slots.ItemsSource as IEnumerable<SlotRow>)?.ToDictionary(r => r.Slot) ?? [];
        Slots.ItemsSource = PobSlots.Select(name => swap && name.StartsWith("Weapon", StringComparison.Ordinal) ? name + " Swap" : name)
            .Select(slot =>
            {
                var raw = worn.GetValueOrDefault(slot, "");
                var name = raw.Length == 0 ? "пусто" : Services.GameNames.Item(ClipboardSmartTradeProvider.ParseItem(raw).Name);
                return new SlotRow
                {
                    // Unique items often define a build; the lock stays the user's decision.
                    Slot = slot, Title = $"{SlotTitles.GetValueOrDefault(slot, slot)} · {name}" +
                        (raw.Length > 0 && ClipboardSmartTradeProvider.ParseItem(raw).IsUnique ? " · уникальный: проверьте, не заблокировать ли" : ""),
                    Current = name,
                    CurrentRaw = raw, Mode = previous.GetValueOrDefault(slot)?.Mode ?? 0,
                    Cap = previous.GetValueOrDefault(slot)?.Cap ?? ""
                };
            }).ToArray();
    }

    internal static int WeaponSet(ImmutableBuild basis)
    {
        var items = PobXml.Parse(basis.Xml).Element("Items");
        var active = (string?)items?.Attribute("activeItemSet") ?? "1";
        var set = items?.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == active)
            ?? items?.Element("ItemSet");
        return ((string?)set?.Attribute("useSecondWeaponSet") ?? (string?)items?.Attribute("useSecondWeaponSet")) == "true" ? 2 : 1;
    }

    private void Objective_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var id = (Objective.SelectedItem as Option)?.Id;
        TargetPanel.Visibility = id == "cheapest" ? Visibility.Visible : Visibility.Collapsed;
        WeightsPanel.Visibility = id == "balanced" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Mode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var settings = SearchSettings.For(SelectedMode);
        MaxEvaluations.Text = settings.MaxEvaluations.ToString(CultureInfo.InvariantCulture);
        MaxMinutes.Text = settings.MaxDuration.TotalMinutes.ToString("0", CultureInfo.InvariantCulture);
        BeamWidth.Text = settings.BeamWidth.ToString(CultureInfo.InvariantCulture);
        PerSlot.Text = settings.CandidatesPerSlot == int.MaxValue ? "" : settings.CandidatesPerSlot.ToString(CultureInfo.InvariantCulture);
    }

    private SearchMode SelectedMode => Enum.Parse<SearchMode>((Mode.SelectedItem as Option)?.Id ?? "Balanced");

    // ----- candidates -----

    internal void AddOffers(IEnumerable<GearOffer> offers)
    {
        var added = 0;
        foreach (var offer in offers)
        {
            if (_candidates.Any(c => c.Offer.Id == offer.Id)) continue;
            var item = ClipboardSmartTradeProvider.ParseItem(offer.Raw);
            _candidates.Add(new CandidateRow
            {
                Item = new HubGearItem { Name = item.Name, BaseType = item.BaseType, Rarity = item.RarityText, RawText = offer.Raw },
                Offer = offer, Name = string.IsNullOrWhiteSpace(item.Name) ? "предмет" : item.Name,
                Detail = $"{item.BaseType} · {offer.Source}" + (offer.League is null ? "" : " · " + offer.League),
                Price = offer.Price?.Amount.ToString(CultureInfo.InvariantCulture) ?? "",
                Currency = offer.Price?.Currency ?? "divine", Owner = (int)offer.Ownership
            });
            added++;
        }
        RefreshCandidates();
        Status.Text = $"Добавлено кандидатов: {added}. Всего: {_candidates.Count}.";
    }

    private void RefreshCandidates()
    {
        Candidates.ItemsSource = null;
        Candidates.ItemsSource = _candidates;
    }

    private void Paste_Click(object sender, RoutedEventArgs e) => Guard(() =>
        AddOffers([GearOptimizerSources.FromText(System.Windows.Clipboard.GetText(), "вручную", Ownership.ForSale, null)]));

    private void FromTrade_Click(object sender, RoutedEventArgs e) => Guard(() => AddOffers(
        (TradeCandidates?.Invoke() ?? []).Select(c => new GearOffer(
            GearOptimizerSources.OfferId("Smart Trade " + c.League, c.Listing.Raw, c.Listing.Price), c.Listing.Raw,
            "Smart Trade", Ownership.ForSale, c.Listing.Price, c.League))));

    private void FromLibrary_Click(object sender, RoutedEventArgs e) => Guard(() => AddOffers(GearOptimizerSources.Library(LibraryFile)));

    private void FromSets_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_basis is not { } basis) throw new InvalidOperationException("Дождитесь расчёта билда.");
        AddOffers(GearOptimizerSources.ItemSets(basis));
        Status.Text += " Отметьте «Своё» только те предметы, которые у вас действительно есть.";
    });

    private void ClearCandidates_Click(object sender, RoutedEventArgs e)
    {
        _candidates.Clear();
        RefreshCandidates();
    }

    private void RemoveCandidate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is CandidateRow row) _candidates.Remove(row);
        RefreshCandidates();
    }

    private void Rate_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var currency = SmartTradeCurrency.Key(RateCurrency.Text);
        var value = Money(RateValue.Text, "курс") ?? throw new FormatException("Укажите курс.");
        if (currency.Length == 0 || currency == "divine" || value <= 0)
            throw new FormatException("Укажите валюту и положительный курс. Для божественной сферы курс не нужен.");
        (SaveRate ?? throw new InvalidOperationException("Хранилище курсов недоступно."))(League.Text.Trim(), currency, value);
        Status.Text = $"Курс «{Services.GameDisplay.CurrencyName(currency)}» сохранён для лиги {League.Text.Trim()}.";
    });

    // ----- search -----

    private static decimal? Money(string text, string field)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return decimal.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var value) ? value : throw new FormatException($"Проверьте поле «{field}».");
    }

    private static int? Whole(string text, string field, int minimum, int maximum)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return int.TryParse(text.Trim(), out var value) && value >= minimum && value <= maximum
            ? value : throw new FormatException($"Поле «{field}»: целое число {minimum}–{maximum}.");
    }

    private GearRules ReadRules()
    {
        var slots = (Slots.ItemsSource as IEnumerable<SlotRow>)?.ToArray()
            ?? throw new InvalidOperationException("Дождитесь расчёта билда.");
        var caps = slots.Select(s => (s.Slot, Cap: Money(s.Cap, "лимит слота " + s.Title))).Where(x => x.Cap.HasValue)
            .ToDictionary(x => x.Slot, x => x.Cap!.Value);
        var budget = new GearBudget(Money(Budget.Text, "бюджет") ?? throw new FormatException("Укажите бюджет."),
            Money(Reserve.Text, "резерв") ?? 0, caps);
        budget.Validate();
        var id = (Objective.SelectedItem as Option)?.Id ?? "CombinedDPS";
        GearObjective objective;
        if (id == "balanced")
        {
            var parts = Weights.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => (double)(Money(v, "веса") ?? 0)).ToArray();
            if (parts.Length != 9) throw new FormatException("Введите девять весов через пробел.");
            var weights = new Dictionary<string, double>
            {
                ["CombinedDPS"] = parts[0], ["TotalEHP"] = parts[1], ["PhysicalMaximumHitTaken"] = parts[2],
                ["Life"] = parts[3], ["EnergyShield"] = parts[4], ["FireResist"] = parts[5] / 3,
                ["ColdResist"] = parts[5] / 3, ["LightningResist"] = parts[5] / 3,
                ["ManaCost"] = -parts[6]
            };
            objective = new(ObjectiveKind.Balanced, "CombinedDPS", weights.Where(w => w.Value != 0)
                .ToDictionary(w => w.Key, w => w.Value), PriceWeight: parts[7], ReplacementWeight: parts[8]);
        }
        else if (id == "cheapest")
            objective = new(ObjectiveKind.CheapestTarget, (string)TargetMetric.SelectedItem,
                Target: (double)(Money(TargetValue.Text, "цель") ?? throw new FormatException("Укажите целевое значение.")));
        else if (id.StartsWith("divine:", StringComparison.Ordinal))
            objective = new(ObjectiveKind.GainPerDivine, id[7..]);
        else objective = new(ObjectiveKind.Metric, id);

        var parsed = GearRuleText.Parse(RuleLines.Text, PobGearEvaluator.Metrics);
        var constraints = new GearConstraints([.. parsed.Floors], [.. parsed.Ceilings], [.. parsed.Retain],
            [.. GearRuleText.ParseRequired(Required.Text, slots.Select(s => s.Slot).ToArray())],
            [.. Forbidden.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)],
            KeepSkill.IsChecked == true, KeepRequirements.IsChecked == true,
            Whole(MaxReplacements.Text, "макс. замен", 0, 30));
        var soft = new SoftConstraints([.. parsed.Wishes],
            (Whole(ReplacementPenalty.Text, "штраф за замену", 0, 100) ?? 0) / 100.0);
        return new(budget, slots.Select(s => new SlotState(s.Slot, (SlotMode)s.Mode, s.Current, s.CurrentRaw)).ToArray(),
            objective, constraints, soft);
    }

    private SearchSettings ReadSettings()
    {
        var settings = SearchSettings.For(SelectedMode);
        return settings with
        {
            MaxEvaluations = Whole(MaxEvaluations.Text, "макс. расчётов", 1, 100_000) ?? settings.MaxEvaluations,
            MaxDuration = TimeSpan.FromMinutes(Whole(MaxMinutes.Text, "макс. минут", 1, 1440) ?? (int)settings.MaxDuration.TotalMinutes),
            BeamWidth = Whole(BeamWidth.Text, "beam width", 1, 200) ?? settings.BeamWidth,
            CandidatesPerSlot = Whole(PerSlot.Text, "кандидатов на слот", 1, 1000) ?? settings.CandidatesPerSlot
        };
    }

    private IReadOnlyList<GearOffer> ReadOffers() => _candidates.Select(row =>
    {
        var amount = Money(row.Price, "цена " + row.Name);
        return row.Offer with
        {
            Ownership = (Ownership)row.Owner,
            Price = amount is > 0 ? new SmartTradePrice(amount.Value, row.Currency.Trim()) : null
        };
    }).ToArray();

    private CancellationTokenSource Begin()
    {
        if (_active is not null) throw new InvalidOperationException("Дождитесь завершения расчёта или нажмите «Стоп».");
        _active = new CancellationTokenSource();
        UpdateButtons();
        return _active;
    }

    private void Finish(CancellationTokenSource request)
    {
        if (ReferenceEquals(_active, request)) _active = null;
        request.Dispose();
        UpdateButtons();
    }

    private void ClearResult()
    {
        _result = null;
        _searchBasis = null;
        _rules = null;
        _purchase = null;
        _record = null;
        Plans.ItemsSource = null;
        Priorities.ItemsSource = null;
        Curve.ItemsSource = null;
        Comparison.ItemsSource = null;
        Steps.ItemsSource = null;
        PlanText.Text = ShopWarnings.Text = Diagnostics.Text = "";
        CalcsText.Visibility = Visibility.Collapsed;
    }

    private async void Find_Click(object sender, RoutedEventArgs e)
    {
        try { await FindAsync(); } catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal async Task FindAsync()
    {
        if (_basis is not { } basis || _service is not { } service)
            throw new InvalidOperationException("Дождитесь расчёта билда в PoB2.");
        var rules = ReadRules();
        var settings = ReadSettings();
        var offers = ReadOffers();
        var league = League.Text.Trim();
        var buildId = _buildId;
        var request = Begin();
        var token = request.Token;
        try
        {
            ClearResult();
            _acceptedHashes.Clear();
            _searchBasis = basis;
            _rules = rules;
            var evaluator = new PobGearEvaluator(service, basis);
            Status.Text = "PoB2 проверяет предметы и слоты…";
            var (candidates, problems) = await GearOptimizerSources.ResolveAsync(evaluator, offers,
                Rates?.Invoke() ?? [], league, WeaponSet(basis), DateTimeOffset.UtcNow, token);
            var progress = new Progress<SearchProgress>(p =>
            {
                if (!ReferenceEquals(_active, request)) return;
                var best = p.Best is { Combination.Replacements: > 0 } found
                    ? $"\nЛучший допустимый: замен {found.Combination.Replacements}, цена {found.Cost} бож. сф." : "";
                Status.Text = $"{p.Phase} · расчётов {p.Evaluated} из лимита {settings.MaxEvaluations}\n" +
                    $"допустимых {p.Valid} · отклонено {p.Rejected} · из кэша {p.CacheHits} · {p.Elapsed:mm\\:ss}" + best;
            });
            var engine = new GearSearchEngine(evaluator, _cache);
            var result = await Task.Run(() => engine.RunAsync(rules, candidates, evaluator.ContextKey, settings, progress, token));
            if (_buildId != buildId) return;
            Show(rules, result, problems);
            _record = Record(basis, rules, settings, result, offers, league);
            GearHistory.Save(GearHistory.File, _record);
            UpdateHistory();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Status.Text = "Поиск остановлен."; }
        finally { Finish(request); }
    }

    private GearSessionRecord Record(ImmutableBuild basis, GearRules rules, SearchSettings settings, SearchResult result,
        IReadOnlyList<GearOffer> offers, string league)
    {
        var constraints = RuleLines.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)
            .Concat(rules.Slots.Where(s => s.Mode != SlotMode.Optimize).Select(s => $"{s.Slot}: {s.Mode}")).ToArray();
        var plans = OptimizationPlans.Alternatives(rules, result).Select(GearHistory.Plan).ToArray();
        return new(Guid.NewGuid().ToString("N"), basis.BuildId, basis.Name, basis.Hash, PobGearEvaluator.Runtime,
            DateTimeOffset.UtcNow, league, rules.Budget.Total, rules.Budget.Reserve,
            (Objective.SelectedItem as Option)?.Text ?? "", constraints, offers.Select(o => o.Source).Distinct().ToArray(),
            settings.Mode.ToString(), result.Calculations, result.Stop.ToString(), result.Exhaustive, plans, [], []);
    }

    private void Show(GearRules rules, SearchResult result, IReadOnlyList<string> problems)
    {
        _result = result;
        var alternatives = OptimizationPlans.Alternatives(rules, result);
        var listed = alternatives.Select(a => a.Result.Combination.Identity).ToHashSet();
        var pareto = ParetoFrontier.Build(result.Evaluated).Where(r => r.Combination.Replacements > 0 &&
            !listed.Contains(r.Combination.Identity)).Select((r, i) => new AlternativePlan([$"Парето {i + 1}"], r));
        var rows = alternatives.Concat(pareto).Select(plan => new PlanRow(plan.Title, Summary(result.Baseline, plan.Result), plan, null)).ToArray();
        Plans.ItemsSource = rows;
        Priorities.ItemsSource = result.Priorities.Select(p =>
            $"{SlotTitles.GetValueOrDefault(p.Slot, p.Slot)}: {p.Priority} · кандидатов {p.Candidates}" +
            (p.Candidates == 0 ? "" : $" · DPS {Signed(p.BestDpsGain)} · EHP {Signed(p.BestEhpGain)}" +
                (p.CheapestUpgrade is decimal c ? $" · от {c:0.##} бож. сф." : ""))).ToArray();
        var curve = OptimizationPlans.BudgetCurve(rules, result);
        var top = curve.Max(p => p.BestDps) ?? 0;
        var metric = OptimizationPlans.DpsMetric(result.Baseline);
        Curve.ItemsSource = curve.Select(p => new CurveRow(
            $"{p.Budget:0.##} бож. сф. · {metric} {Number(p.BestDps)} · EHP {Number(p.BestEhp)}" +
            (p.DpsPlan is { } plan ? $" · замен {plan.Combination.Replacements}, цена {plan.Cost:0.##}" : " · нет допустимых"),
            top > 0 && p.BestDps is double v ? Math.Max(0, v / top) * 220 : 0)).ToArray();

        var valid = result.Evaluated.Count(r => r.Feasible);
        var coverage = result.Exhaustive ? "полный перебор допустимых по цене комбинаций"
            : "эвристический поиск: лучший найденный вариант может быть не оптимальным";
        var stop = result.Stop switch
        {
            StopReason.EvaluationLimit => "достигнут лимит расчётов", StopReason.TimeLimit => "достигнут лимит времени",
            StopReason.Cancelled => "остановлено пользователем", _ => "поиск завершён"
        };
        Status.Text = $"{stop} · {coverage}\nРасчётов {result.Calculations} · из кэша {result.CacheHits} · " +
            $"комбинаций {result.Evaluated.Count} · допустимых {valid} · {result.Elapsed:mm\\:ss}";
        if (alternatives.Count == 0)
        {
            var reasons = result.Evaluated.Where(r => !r.Feasible).SelectMany(r => r.Violations)
                .GroupBy(v => v).OrderByDescending(g => g.Count()).Take(5).Select(g => $"• {g.Key} ({g.Count()})");
            Status.Text += (valid > 0 && result.Baseline.Feasible
                ? "\nДопустимых улучшений не найдено: текущая экипировка не хуже."
                : $"\nДопустимых вариантов нет при бюджете {rules.Budget.Available} бож. сф. Ограничения не ослаблялись.") +
                (reasons.Any() ? "\nЧаще всего мешает:\n" + string.Join("\n", reasons) : "") +
                "\nМожно добавить кандидатов, изменить бюджет, слоты или ограничения.";
        }
        if (!result.Baseline.Feasible)
            Status.Text += "\nТекущая экипировка нарушает: " + string.Join(" ", result.Baseline.Violations.Take(3));
        var times = result.CalculationMs.Order().ToArray();
        Diagnostics.Text = string.Join("\n",
            problems.Concat(result.Notes)
            .Concat(result.Pools.Rejected.GroupBy(r => r.Reason).Select(g => $"Отклонено «{g.Key}»: {g.Count()}"))
            .Concat(result.Pools.Rejected.Take(40).Select(r => $"  {r.Slot} · {Services.GameNames.Item(r.Item.Name)}: {r.Reason}"))
            .Append($"Кандидатов в пулах {result.Pools.Count} · пространство {result.SpaceSize} · ошибок расчёта {result.Failures} · " +
                $"невозможных пропущено {result.Skipped}")
            .Append(times.Length == 0 ? "Все расчёты взяты из кэша." :
                $"Расчёт: среднее {times.Average():F0} мс · P95 {times[(int)Math.Ceiling(times.Length * .95) - 1]:F0} мс")
            .Append($"Память ExileDock {Process.GetCurrentProcess().WorkingSet64 / 1048576} МиБ")
            .Append(_service?.Diagnostics ?? ""));
        if (rows.Length > 0) Plans.SelectedIndex = 0;
        UpdateButtons();
    }

    private static string Signed(double? value) => value is double v ? v.ToString("+#,0.##;-#,0.##;0", CultureInfo.CurrentCulture) : "—";
    private static string Number(double? value) => value is double v ? v.ToString("#,0.##", CultureInfo.CurrentCulture) : "—";

    private static string Summary(EvaluatedCombination baseline, EvaluatedCombination plan) =>
        $"{plan.Cost:0.##} бож. сф. · замен {plan.Combination.Replacements} · DPS {Signed(plan.Metric("CombinedDPS") - baseline.Metric("CombinedDPS"))}" +
        $" · EHP {Signed(plan.Metric("TotalEHP") - baseline.Metric("TotalEHP"))}";

    internal AlternativePlan? SelectedPlan => (Plans.SelectedItem as PlanRow)?.Plan;

    private void Plans_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _purchase = null;
        Steps.ItemsSource = null;
        ShopWarnings.Text = "";
        CalcsText.Visibility = Visibility.Collapsed;
        var row = Plans.SelectedItem as PlanRow;
        if (row?.Saved is { } saved)
        {
            PlanText.Text = $"Сохранённый результат (требует пересчёта)\nЦена {saved.CostDivine} бож. сф.\n" +
                string.Join("\n", saved.Items.Select(i => $"{i.Slot}: {i.Name} · {i.CostDivine} бож. сф."));
            Comparison.ItemsSource = saved.Metrics.Select(m => new MetricRow(OptimizerMetric.Label(m.Key), "—",
                Number(m.Value), "", Palette.TextSecondary)).ToArray();
        }
        else if (row?.Plan is { } plan && _result is { } result && _rules is { } rules)
        {
            var chosen = plan.Result;
            PlanText.Text = $"{plan.Title}\nЦена {chosen.Cost} бож. сф. · остаток {rules.Budget.Available - chosen.Cost} бож. сф. · " +
                $"резерв {rules.Budget.Reserve}\n" +
                string.Join("\n", chosen.Combination.Items.Select(pair =>
                    $"{SlotTitles.GetValueOrDefault(pair.Key, pair.Key)}: {pair.Value.Name} · {pair.Value.PurchaseCost} бож. сф." +
                    (pair.Value.Price is { } price ? $" (продавец: {Services.GameDisplay.Price((double)price.Amount, price.Currency)})" : "") +
                    $" · {pair.Value.Source}")) +
                "\nЦены введены или импортированы вручную; наличие предложений не проверялось." +
                "\nОграничения выполнены · расчёт PoB2" +
                (chosen.Notes.Count == 0 ? "" : "\n" + string.Join("\n", chosen.Notes));
            Comparison.ItemsSource = PobGearEvaluator.Metrics.Select(key => (Key: key,
                    Before: result.Baseline.Metric(key), After: chosen.Metric(key)))
                .Where(m => m.Before.HasValue || m.After.HasValue)
                .Select(m =>
                {
                    var delta = m.After - m.Before;
                    var relative = m.Before is double old && old != 0 && delta is double d ? $" ({d / Math.Abs(old):+0.#%;-0.#%;0%})" : "";
                    var quality = delta is double change ? Math.Sign(change) * OptimizerMetric.Direction(m.Key) : 0;
                    return new MetricRow(OptimizerMetric.Label(m.Key), Number(m.Before), Number(m.After),
                        delta is double x && x != 0 ? Signed(x) + relative : "—",
                        quality > 0 ? Palette.Success : quality < 0 ? Palette.Danger : Palette.TextSecondary);
                }).ToArray();
        }
        else
        {
            PlanText.Text = "";
            Comparison.ItemsSource = null;
        }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var idle = _active is null;
        var plan = idle && SelectedPlan is not null && _result is not null;
        Find.IsEnabled = idle && _basis is not null;
        StopButton.IsEnabled = !idle;
        Shop.IsEnabled = CalcsDiff.IsEnabled = plan;
        SaveSet.IsEnabled = Apply.IsEnabled = plan && _basis is not null && !IsStale;
        Reoptimize.IsEnabled = idle && _purchase is not null;
        if (IsStale && _result is not null && !Status.Text.StartsWith("УСТАРЕЛО", StringComparison.Ordinal))
            Status.Text = $"УСТАРЕЛО: билд изменился. Результаты относятся к состоянию {_searchBasis!.Hash[..8]}.\n" + Status.Text;
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => Stop();

    // ----- plan actions -----

    private async void Shop_Click(object sender, RoutedEventArgs e)
    {
        try { await ShopAsync(); } catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal async Task ShopAsync()
    {
        if (SelectedPlan is not { } plan || _rules is not { } rules || _searchBasis is not { } basis || _service is not { } service) return;
        var request = Begin();
        try
        {
            Status.Text = "Подбирается порядок покупок…";
            var evaluator = new PobGearEvaluator(service, basis);
            var purchase = await Task.Run(() => new PurchasePlanner(evaluator, _cache)
                .BuildAsync(rules, plan.Result.Combination, evaluator.ContextKey, request.Token));
            if (!ReferenceEquals(SelectedPlan, plan)) return;
            _purchase = purchase;
            Steps.ItemsSource = purchase.Steps.Select(step => new StepRow
            {
                Step = step,
                Title = $"{step.Number}. {SlotTitles.GetValueOrDefault(step.Slot, step.Slot)}: {Services.GameNames.Item(step.CurrentName)} → {Services.GameNames.Item(step.Item.Name)}\n" +
                    $"{step.Cost} бож. сф. · всего {step.Cumulative} · остаток {step.Remaining}" +
                    (step.Item.Source.Length > 0 ? " · " + step.Item.Source : ""),
                State = $"DPS {Number(step.State.Metric("CombinedDPS"))} · EHP {Number(step.State.Metric("TotalEHP"))} · " +
                    (step.State.Feasible ? "ограничения выполнены" : "нарушено: " + string.Join(" ", step.State.Violations))
            }).ToArray();
            ShopWarnings.Text = string.Join("\n", purchase.Warnings);
            Status.Text = purchase.SafeEveryStep ? "Порядок покупок без промежуточных нарушений."
                : "В плане есть промежуточные нарушения — см. предупреждения.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { Status.Text = "План покупок остановлен."; }
        finally { Finish(request); }
    }

    private async void CalcsDiff_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPlan is not { } plan || _searchBasis is not { } basis || _service is not { } service) return;
        try
        {
            var request = Begin();
            try
            {
                var evaluator = new PobGearEvaluator(service, basis);
                var comparison = await service.CompareAsync(basis, basis, evaluator.Request(plan.Result.Combination),
                    plan.Title, new OptimizationProfile(), true, false, request.Token);
                var rows = await service.BreakdownAsync(comparison, request.Token);
                CalcsText.Visibility = Visibility.Visible;
                CalcsText.Text = rows.Count == 0 ? "Разделы расчётов не изменились." : string.Join("\n",
                    rows.Take(150).Select(r => $"{r.Label}: {r.Before} → {r.After} {r.Sources}"));
            }
            finally { Finish(request); }
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async void SaveSet_Click(object sender, RoutedEventArgs e)
    {
        try { await CommitAsync(false); } catch (Exception ex) { Status.Text = ex.Message; }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        try { await CommitAsync(true); } catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal async Task CommitAsync(bool activate)
    {
        if (SelectedPlan is not { } plan || _rules is not { } rules || _searchBasis is not { } basis ||
            _result is not { } result || _service is not { } service) return;
        if (_basis is not { } shown || IsStale)
            throw new InvalidOperationException("Билд изменился или пересчитывается. Выполните поиск заново.");
        // Rates expire and may be edited after the search: the price is confirmed again before storing.
        var rates = Rates?.Invoke() ?? [];
        foreach (var item in plan.Result.Combination.Items.Values.Where(i => i.Ownership != Ownership.Owned))
            if (item.Price is { } price && SmartTradeCurrency.Normalize(price, League.Text.Trim(), rates, DateTimeOffset.UtcNow).Divine != item.Cost)
                throw new InvalidOperationException($"{item.Name}: цена в божественных сферах больше не подтверждается. Выполните поиск заново.");
        var request = Begin();
        try
        {
            var evaluator = new PobGearEvaluator(service, basis);
            var output = await evaluator.OutputAsync(plan.Result.Combination, false, request.Token);
            var check = GearJudge.Judge(rules, result.Baseline.Evaluation, plan.Result.Combination, PobGearEvaluator.ToEvaluation(output));
            if (!check.Feasible || output.Xml is null)
                throw new InvalidOperationException("Повторная проверка не пройдена: " + string.Join(" ", check.Violations));
            if (_basis?.Hash != shown.Hash) throw new InvalidOperationException("Билд изменился. Выполните поиск заново.");
            var title = $"{plan.Names[0]} · {plan.Result.Cost:0.##} бож. сф. · {DateTime.Now:dd.MM HH:mm}" +
                (_record is null ? "" : " · " + _record.Id[..6]);
            if (Commit?.Invoke(new(basis, shown.Hash, output.Xml, title, activate)) is not { } hash)
            {
                Status.Text = "Набор не сохранён: действие отменено или билд изменился.";
                return;
            }
            _acceptedHashes.Add(hash);
            if (activate) _acceptedHashes.Clear();
            Status.Text = activate
                ? $"План применён набором «{title}». Прежний набор предметов сохранён — вернуться можно, выбрав его."
                : $"Сохранён новый набор «{title}». Активный набор не менялся.";
            if (_record is not null)
            {
                _record = _record with { SavedItemSets = [.. _record.SavedItemSets, title] };
                GearHistory.Save(GearHistory.File, _record);
                UpdateHistory();
            }
        }
        finally { Finish(request); }
    }

    private IReadOnlyList<TrackedPurchase> ReadTracking() =>
        (Steps.ItemsSource as IEnumerable<StepRow>)?.Select(row => new TrackedPurchase(row.Step.Slot, row.Step.Item.Id,
            row.Step.Item.Name, row.Step.Item.PurchaseCost, (PurchaseStatus)row.Status,
            Money(row.Paid, "фактическая цена " + row.Step.Item.Name))).ToArray() ?? [];

    private async void Reoptimize_Click(object sender, RoutedEventArgs e)
    {
        try { await ReoptimizeAsync(); } catch (Exception ex) { Status.Text = ex.Message; }
    }

    internal async Task ReoptimizeAsync()
    {
        if (_rules is not { } rules) return;
        var tracking = ReadTracking();
        var known = _candidates.Select(c => new GearCandidate(c.Offer.Id, c.Name, c.Raw, [], null, (Ownership)c.Owner, c.Offer.Source)).ToArray();
        var budget = new GearBudget(Money(Budget.Text, "бюджет") ?? rules.Budget.Total, Money(Reserve.Text, "резерв") ?? 0);
        var next = Reoptimization.Apply(budget, known, tracking);
        if (_record is not null) GearHistory.Save(GearHistory.File, _record with { Tracking = tracking });
        foreach (var row in _candidates)
        {
            var updated = next.Candidates.First(c => c.Id == row.Offer.Id);
            row.Owner = (int)updated.Ownership;
        }
        RefreshCandidates();
        Budget.Text = next.Budget.Total.ToString(CultureInfo.InvariantCulture);
        Reserve.Text = next.Budget.Reserve.ToString(CultureInfo.InvariantCulture);
        await FindAsync();
        if (next.Warnings.Count > 0) Status.Text += "\n" + string.Join("\n", next.Warnings);
    }

    // ----- history -----

    private void UpdateHistory()
    {
        var selected = (History.SelectedItem as HistoryRow)?.Record.Id;
        var rows = GearHistory.Read(GearHistory.File).Select(r => new HistoryRow(
            $"{r.Created.ToLocalTime():dd.MM HH:mm} · {r.BuildName} · {r.Budget} бож. сф. · {r.Plans.FirstOrDefault()?.Name ?? "без планов"}", r)).ToArray();
        History.ItemsSource = rows;
        History.SelectedItem = rows.FirstOrDefault(r => r.Record.Id == selected) ?? rows.FirstOrDefault();
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (History.SelectedItem is not HistoryRow { Record: var record }) return;
        if (_active is not null) throw new InvalidOperationException("Сначала остановите расчёт.");
        ClearResult();
        _record = record;
        League.Text = record.League;
        _followedLeague = "";
        Budget.Text = record.Budget.ToString(CultureInfo.InvariantCulture);
        Reserve.Text = record.Reserve.ToString(CultureInfo.InvariantCulture);
        AddOffers(record.Plans.SelectMany(p => p.Items).Select(i =>
            new GearOffer(i.ItemId, i.Raw, i.Source, i.Ownership, i.OriginalPrice)));
        Plans.ItemsSource = record.Plans.Select(p => new PlanRow(p.Name, $"{p.CostDivine} бож. сф. · сохранено", null, p)).ToArray();
        var stale = record.Staleness(_basis?.Hash ?? "", PobGearEvaluator.Runtime, DateTimeOffset.UtcNow);
        Status.Text = $"{record.Objective} · {record.Mode} · расчётов {record.Calculations}\n" +
            (stale.Count == 0 ? "Контекст совпадает. " : string.Join(" ", stale) + " ") +
            "Чтобы применить, выполните поиск заново.";
        UpdateButtons();
    });

    private void Rename_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (History.SelectedItem is not HistoryRow { Record: var record } || record.Plans.Count == 0 ||
            string.IsNullOrWhiteSpace(PlanName.Text)) return;
        var index = Math.Max(0, record.Plans.ToList().FindIndex(p => p.Name == (Plans.SelectedItem as PlanRow)?.Saved?.Name));
        var plans = record.Plans.ToArray();
        plans[index] = plans[index] with { Name = PlanName.Text.Trim() };
        GearHistory.Save(GearHistory.File, record with { Plans = plans });
        UpdateHistory();
    });

    private void Duplicate_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (History.SelectedItem is not HistoryRow { Record: var record }) return;
        GearHistory.Save(GearHistory.File, record with { Id = Guid.NewGuid().ToString("N") });
        UpdateHistory();
    });

    private void Delete_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (History.SelectedItem is not HistoryRow { Record: var record } ||
            ExileCore.App.Services.Dialogs.Show("Удалить запись истории?", "ExileDock", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        GearHistory.Delete(GearHistory.File, record.Id);
        UpdateHistory();
    });

    private void Export_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (History.SelectedItem is not HistoryRow { Record: var record }) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON|*.json", FileName = "gear-plan-" + record.Id[..6] + ".json" };
        if (dialog.ShowDialog() != true) return;
        System.IO.File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        Status.Text = "План экспортирован.";
    });

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
