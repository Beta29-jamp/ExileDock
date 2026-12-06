using System.Collections.ObjectModel;
using ExileCore.App.Theme;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ExileCore.App.Controls;
using ExileCore.App.Services;
using ExileCore.Core.Localization;
using ExileCore.Core;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class HubCraftView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private readonly ObservableCollection<string> _history = [];
    private readonly ObservableCollection<CraftTarget> _targets = [];
    private readonly Stack<CraftItem> _undo = new();
    private readonly Stack<CraftItem> _redo = new();
    private CraftData? _data;
    private CraftItem? _item;
    private CancellationTokenSource? _request;
    private bool _loading;
    private bool _syncPickers;
    private CraftPlanResult? _lastPlan;
    private string? _lastPlanInputs;
    internal HubBuildView? Builds { get; set; }

    private const string NoOmen = "Без предзнаменования";
    private sealed record Choice(string Key, string Name);
    private sealed record Session(string Version, CraftItem Item, CraftTarget[] Targets, string[] History,
        CraftItem[] Undo, CraftItem[] Redo);
    private static string SessionFile => Path.Combine(AppPaths.DataDir, "craft-session-v1.json");

    public HubCraftView()
    {
        InitializeComponent();
        TargetList.ItemsSource = _targets;
        HistoryList.ItemsSource = _history;
        var routes = new List<PickerEntry>
        {
            new() { Name = "Пошаговое улучшение", Value = "standard" },
            new() { Name = "Алхимия → сфера возвышения", Value = "alchemy" },
            new() { Name = "Улучшение → условная сфера хаоса", Value = "recovery" }
        };
        Fill(RoutePicker, routes);
        RoutePicker.SelectFirst();
        RoutePicker.SelectionChanged += _ => { UpdateRoute(); Invalidate(); };
        UpdateRoute();
        Configure(RollChoice, [new("0", "Минимум"), new("1", "Середина"), new("2", "Максимум")]);
        RollChoice.SelectByName("Середина");
        Configure(MetricChoice,
            [new("CombinedDPS", "DPS"), new("FullDPS", "Full DPS"), new("TotalEHP", "EHP"), new("Life", "Здоровье")]);
        ClassPicker.SelectionChanged += _ => { if (!_syncPickers) FillVariants(); };
        CurrencyPicker.SelectionChanged += _ => UpdateRule();
        OmenPicker.SelectionChanged += _ => UpdateRule();
        SlotChoice.SelectionChanged += _ => { _request?.Cancel(); ComparisonText.Text = ""; };
        MetricChoice.SelectionChanged += _ => { _request?.Cancel(); ComparisonText.Text = ""; };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) _ = EnsureLoadedAsync();
            else _request?.Cancel();
        };
    }

    private static void Fill(ItemPicker picker, IEnumerable<PickerEntry> entries)
    {
        picker.ItemsSource = entries.ToList();
        picker.RefreshCategories();
    }

    private static void Configure(ItemPicker picker, IReadOnlyList<Choice> entries)
    {
        Fill(picker, entries.Select(c => new PickerEntry { Name = c.Name, Value = c.Key }));
        picker.SelectFirst();
    }

    internal async Task EnsureLoadedAsync()
    {
        if (_data is not null || _loading) return;
        _loading = true;
        DatasetText.Text = "Загрузка среза PoE 2…";
        _data = await CraftEngine.LoadAsync();
        _loading = false;
        if (_data is null)
        {
            DatasetText.Text = "Срез данных крафта отсутствует, повреждён или несовместим.";
            return;
        }
        DatasetText.Text = $"PoE 2 {_data.Version} · архивный срез GGPK · вероятности статической модели. " +
            "Значения на выпавших модах показаны по середине диапазона.";
        Fill(ClassPicker, _data.Variants.Keys.Order().Select(name => new PickerEntry { Name = name }));
        ClassPicker.SelectByName("Кольцо");
        FillVariants();
        if (CraftEngine.Variants(_data, "Кольцо").FirstOrDefault(v => v.Label == "Ruby Ring") is { } defaultBase)
            VariantPicker.SelectByValue(defaultBase.Id);
        FillCurrencies();
        var transmutation = _data.Currencies.FirstOrDefault(c => c.Name == CraftEngine.ActionName(CraftAction.Transmutation));
        CurrencyPicker.SelectByValue(transmutation?.Id);
        OmenPicker.SelectFirst();
        UpdateRule();
        NewItem();
    }

    /// <summary>The currency and omen lists: the shown names are the game's, the original names stay as aliases the engine
    /// and the search use.</summary>
    private void FillCurrencies()
    {
        if (_data is null) return;
        var currency = _data.Currencies.Select(c => CurrencyEntry(c.Name, c.Id))
            .Concat(_data.EssenceRules.DistinctBy(r => r.Currency).Select(r => CurrencyEntry(r.Name, r.Currency)));
        Fill(CurrencyPicker, currency.OrderBy(c => c.Name, StringComparer.CurrentCulture));
        Fill(OmenPicker, new[] { new PickerEntry { Name = NoOmen } }.Concat(_data.OmenRules
            .Select(row => CurrencyEntry(row.Name, row.Id)).OrderBy(row => row.Name, StringComparer.CurrentCulture)));
    }

    /// <summary>The workshop in the language that was just chosen. The item, targets, history and the simulation stay; the
    /// pickers keep their selection, and nothing is simulated again.</summary>
    public void OnLanguageChanged()
    {
        if (_data is null) return;
        var variant = VariantPicker.SelectedEntry?.Value;
        var currency = CurrencyPicker.SelectedEntry?.Value;
        var omen = OmenPicker.SelectedEntry?.Value;
        var before = _syncPickers;
        _syncPickers = true;
        try
        {
            FillVariants();
            if (variant is not null) VariantPicker.SelectByValue(variant);
            FillCurrencies();
            if (currency is not null) CurrencyPicker.SelectByValue(currency);
            if (omen is not null) OmenPicker.SelectByValue(omen); else OmenPicker.SelectFirst();
        }
        finally
        {
            _syncPickers = before;
        }
        UpdateRule();
        if (_item is not null) Render(false, false);
    }

    private static PickerEntry CurrencyEntry(string english, string id) =>
        new() { Name = GameNames.Currency(english), Value = id, Aliases = english };

    private void FillVariants()
    {
        if (_data is null || ClassPicker.SelectedEntry is not { } selected) return;
        Fill(VariantPicker, CraftEngine.Variants(_data, selected.Name)
            .Select(v => new PickerEntry
            {
                Name = GameNames.Base(v.Label) + (v.DropLevel > 0 ? $" · ур. {v.DropLevel}" : ""), Value = v.Id, Aliases = v.Label
            }));
        VariantPicker.SelectFirst();
    }

    private void NewItem_Click(object sender, RoutedEventArgs e) => NewItem();

    private void NewItem()
    {
        if (_data is null || ClassPicker.SelectedEntry is not { } type ||
            VariantPicker.SelectedEntry is not { } selected) return;
        if (!int.TryParse(ItemLevelBox.Text, out var level) || level is < 1 or > 100)
        {
            ActionStatus.Text = "Введите уровень от 1 до 100.";
            return;
        }
        var variant = CraftEngine.Variants(_data, type.Name).FirstOrDefault(v => v.Id == selected.Value);
        if (variant is null || level < variant.DropLevel)
        {
            ActionStatus.Text = "Уровень предмета ниже минимального уровня этой базы.";
            return;
        }
        if (_item is { } previous) Remember(previous, "Новый предмет");
        _item = CraftEngine.Create(_data, type.Name, variant.Id, level);
        _targets.Clear();
        Render();
        ActionStatus.Text = CraftEngine.SupportsModel(_data, _item)
            ? "База готова." : "Для этой базы доступны справочные сведения. Правила крафта требуют проверки.";
    }

    private void Render(bool synchronize = false, bool invalidate = true)
    {
        if (_item is null || _data is null) return;
        // A change of language only draws the same item again: a calculated route and a comparison stay.
        if (invalidate) Invalidate();
        if (synchronize)
        {
            _syncPickers = true;
            ClassPicker.SelectByName(_item.BaseClass);
            FillVariants();
            if (CraftEngine.FindVariant(_data, _item) is { } variant) VariantPicker.SelectByValue(variant.Id);
            ItemLevelBox.Text = _item.ItemLevel.ToString();
            _syncPickers = false;
        }
        ItemRarityText.Text = $"{_item.RarityRu.ToUpperInvariant()} · {_item.Count}/{_item.MaxAffixes}";
        ItemRarityText.Foreground = _item.Rarity switch
        {
            "magic" => Palette.Brush(Palette.RarityMagic),
            "rare" => Palette.Brush(Palette.RarityRare),
            _ => Palette.Brush(Palette.RarityNormal)
        };
        var shownName = GameNames.Base(_item.VariantLabel);
        if (ItemNameText.Text != shownName)
        {
            BaseIcon.Source = EquipmentView.ResolveThumbnail(new HubGearItem { Name = _item.VariantLabel, BaseType = _item.VariantLabel });
            BaseIcon.Visibility = BaseIcon.Source is null ? Visibility.Collapsed : Visibility.Visible;
        }
        ItemNameText.Text = shownName;
        ItemLevelText.Text = $"{_item.BaseClass} · ур. предмета {_item.ItemLevel} · действий с валютой {_item.Spent}";
        BaseStatsText.Text = string.Join("\n", _item.BaseStats.Split('\n').Select(l => ItemTextLocalizer.Line(GameLocalization.Text, l)));
        ImplicitText.Text = GameDisplay.Mod(_item.Implicit);
        AffixList.ItemsSource = _item.Prefixes.Concat(_item.Suffixes).ToArray();
        RefreshPool();
        var slots = CraftSlots.For(_item.BaseClass);
        if (SlotChoice.ItemsSource is not { } active || !active.Select(x => x.Value).SequenceEqual(slots))
            Configure(SlotChoice, slots.Select(slot => new Choice(slot, CraftSlots.Title(slot))).ToArray());
    }

    private void UpdateRule()
    {
        if (_data is null || CurrencyPicker.SelectedEntry is not { } choice) return;
        var omen = _data.OmenRules.FirstOrDefault(x => x.Id == OmenPicker.SelectedEntry?.Value);
        OmenText.Text = omen is null ? "" : EffectText(omen.Name, CraftMod.Clean(omen.Description));
        OmenText.Visibility = omen is null ? Visibility.Collapsed : Visibility.Visible;
        var row = _data.Currencies.FirstOrDefault(x => x.Id == choice.Value);
        RuleText.Text = row is null ? EffectText(choice.Aliases, "Эссенция с фиксированным модом. Доступность зависит от класса, уровня и групп модов.")
            : EffectText(row.Name, CraftMod.Clean(row.Description)) + (row.Name == "Divine Orb" ? " · Распределение значений не подтверждено." : "");
    }

    /// <summary>The game's own description of an item's effect; the dataset's text when the pack has none.</summary>
    private static string EffectText(string english, string fallback) =>
        GameLocalization.Text.Entry(GameKind.Currency, english)?.TextRu is { Length: > 0 } official ? official : fallback;

    private CraftAction? CurrencyAction() =>
        Enum.GetValues<CraftAction>().FirstOrDefault(
            a => CraftEngine.ActionName(a) == CurrencyPicker.SelectedEntry?.Aliases, (CraftAction)(-1)) is var action &&
        Enum.IsDefined(action) ? action : null;

    private void ApplyCurrency_Click(object sender, RoutedEventArgs e)
    {
        if (_data is null || _item is null || CurrencyPicker.SelectedEntry is not { } choice) return;
        var before = CraftEngine.Clone(_item);
        var omenId = ActiveOmen();
        var action = CurrencyAction();
        if (action is null && omenId is not null)
        {
            ActionStatus.Text = "Выберите валюту, указанную в активном предзнаменовании.";
            return;
        }
        var result = action is { } currencyAction ? CraftEngine.Apply(_data, _item, currencyAction, omenId: omenId)
            : CraftEngine.ApplyEssence(_data, _item, choice.Value ?? "");
        if (result.Ok)
        {
            if (omenId is not null)
            {
                OmenPicker.SelectFirst();
                UpdateRule();
            }
            Remember(before, Localized(result.Message));
            Render();
        }
        ActionStatus.Text = Localized(result.Message);

        // A success message is the action's name, with the omen's name after it.
        string Localized(string message) => string.Join(" · ", message.Split(" · ").Select(GameNames.Currency));
    }

    private string? ActiveOmen() => OmenPicker.SelectedEntry is { Name: not NoOmen } choice ? choice.Value : null;

    private void Chance_Click(object sender, RoutedEventArgs e)
    {
        if (_data is null || _item is null) return;
        var chance = CurrencyAction() is { } action ? CraftEngine.NextAffixChance(_data, _item, action, _targets, ActiveOmen()) : null;
        ActionStatus.Text = chance is { } value ? $"Все цели после этого шага · {value:P3} по весам среза."
            : "Выберите хотя бы одну цель и применимое действие с одним новым модификатором.";
    }

    private void RefreshPool()
    {
        if (_item is null || _data is null) return;
        var search = TargetSearch.Text.Trim();
        TargetPoolList.ItemsSource = CraftEngine.Pool(_data, CraftEngine.FindVariant(_data, _item), _item.ItemLevel)
            .Where(m => search.Length == 0 || GameText.Matches(search, $"{m.SearchText} {m.Tier} {m.ModGroup}", CraftModConverter.Shown(m)))
            .OrderByDescending(m => m.MinLevel).ThenBy(m => m.CleanName).ToArray();
    }

    private void TargetSearch_Changed(object sender, TextChangedEventArgs e) => RefreshPool();

    private void AddTarget_Click(object sender, RoutedEventArgs e)
    {
        if (TargetPoolList.SelectedItem is not CraftMod mod) return;
        if (_targets.Any(t => t.FamilyKey == mod.FamilyKey) || _targets.Count(t => t.Group == mod.Group) >= 3)
        {
            ActionStatus.Text = "Допускается одна цель на группу и до трёх целей на сторону.";
            return;
        }
        _targets.Add(new() { Mod = mod, MinLevel = mod.MinLevel });
        Invalidate();
    }

    private void RemoveTarget_Click(object sender, RoutedEventArgs e)
    {
        if (TargetList.SelectedItem is CraftTarget target && _targets.Remove(target)) Invalidate();
    }

    private void SetAffix_Click(object sender, RoutedEventArgs e)
    {
        if (_item is null || _data is null || TargetPoolList.SelectedItem is not CraftMod mod) return;
        var before = CraftEngine.Clone(_item);
        var fraction = RollChoice.SelectedEntry?.Value switch { "0" => 0d, "2" => 1d, _ => .5 };
        if (!CraftEngine.SetAffix(_data, _item, mod, fraction))
        {
            ActionStatus.Text = "Модификатор конфликтует с предметом или место уже занято.";
            return;
        }
        Remember(before, $"Вручную: {GameDisplay.Mod(mod.CleanName)}");
        Render();
    }

    private void RemoveAffix_Click(object sender, RoutedEventArgs e)
    {
        if (_item is null || _item.Corrupted || _item.Mirrored || AffixList.SelectedItem is not CraftAffix mod) return;
        var before = CraftEngine.Clone(_item);
        if (!_item.Prefixes.Remove(mod)) _item.Suffixes.Remove(mod);
        Remember(before, $"Удалён: {GameDisplay.Mod(mod.Text)}");
        Render();
    }

    private void Remember(CraftItem before, string action)
    {
        _undo.Push(before);
        _redo.Clear();
        AddHistory(action);
    }

    private void AddHistory(string text)
    {
        _history.Insert(0, $"{DateTime.Now:HH:mm} · {text}");
        if (_history.Count > 60) _history.RemoveAt(60);
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Restore(_undo, _redo, "Отмена");
    private void Redo_Click(object sender, RoutedEventArgs e) => Restore(_redo, _undo, "Повтор");

    private void Restore(Stack<CraftItem> source, Stack<CraftItem> destination, string text)
    {
        if (_item is null || !source.TryPop(out var state)) return;
        destination.Push(_item);
        if (state.VariantId != _item.VariantId || state.ItemLevel != _item.ItemLevel) _targets.Clear();
        _item = state;
        AddHistory(text);
        Render(synchronize: true);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_data is null || _item is null) return;
        var session = new Session(_data.Version, _item, _targets.ToArray(), _history.ToArray(),
            _undo.Take(30).ToArray(), _redo.Take(30).ToArray());
        AppPaths.WriteJsonFile(SessionFile, JsonSerializer.Serialize(session));
        ActionStatus.Text = "Сессия сохранена.";
    });

    private void Load_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (_data is null) return;
        if (!File.Exists(SessionFile))
        {
            ActionStatus.Text = "Сохранённой сессии пока нет.";
            return;
        }
        var session = JsonSerializer.Deserialize<Session>(File.ReadAllText(SessionFile));
        if (session?.Version != _data.Version || CraftEngine.FindVariant(_data, session.Item) is null)
            throw new InvalidDataException("Сессия относится к другому срезу данных или база отсутствует.");
        _item = session.Item;
        _targets.Clear();
        foreach (var target in session.Targets.Take(6)) _targets.Add(target);
        _history.Clear();
        foreach (var row in session.History.Take(60)) _history.Add(row);
        _undo.Clear();
        foreach (var state in session.Undo.Take(30).Reverse()) _undo.Push(state);
        _redo.Clear();
        foreach (var state in session.Redo.Take(30).Reverse()) _redo.Push(state);
        Render(synchronize: true);
        ActionStatus.Text = "Сессия восстановлена.";
    });

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { ActionStatus.Text = ex.Message; }
    }

    private void Invalidate()
    {
        _request?.Cancel();
        _lastPlan = null;
        _lastPlanInputs = null;
        McResultText.Text = "";
        ComparisonText.Text = "";
    }
}
