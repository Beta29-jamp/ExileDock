using ExileCore.Core.Localization;
using System.Collections.ObjectModel;
using ExileCore.App.Theme;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileCore.App.Controls;
using ExileCore.App.Services;
using ExileCore.Core;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class HubBuildView : UserControl, ILanguageAware
{
    private readonly HubBuildStore _store;
    private List<HubBuildSummary> _catalog = new();
    private HubTreeData? _treeData;
    private HubBuild? _current;
    private bool _loaded;
    private bool _binding;
    private readonly PobRuntime _pobRuntime;
    private readonly Func<string> _readEquipmentClipboard;
    private CancellationTokenSource? _calculation;
    private string? _lastCalculation;

    private static readonly string[] Classes = ["Ranger", "Witch", "Druid", "Monk", "Sorceress", "Mercenary", "Warrior", "Huntress"];

    public HubBuildView() : this(new HubBuildStore(), new PobRuntime()) { }

    internal HubBuildView(HubBuildStore store, PobRuntime runtime, Func<string>? clipboard = null)
    {
        _store = store;
        _pobRuntime = runtime;
        _readEquipmentClipboard = clipboard ?? System.Windows.Clipboard.GetText;
        InitializeComponent();
        WireCalcs();
        WireOptimizer();
        GearPanel.PasteRequested += PasteEquipment;
        GearPanel.ClearRequested += ClearEquipment;
        GearPanel.WeaponSetRequested += SelectWeaponSet;
        GearPanel.TradeRequested += slot =>
        {
            SmartTradePanel.SelectSlot(slot);
            SmartTradeTab.IsChecked = true;
        };
        GearPanel.CraftRequested += () => OpenCraft?.Invoke();
        BuildPicker.SelectionChanged += _ => OnBuildSelected();
        ClassPicker.SelectionChanged += _ => OnClassSelected();
        AscPicker.SelectionChanged += _ => SaveCurrent();
        TreeView.AllocationChanged += () =>
        {
            if (_current is null) return;
            _store.QueueSave();
            UpdateCounts();
            QueueCalculation();
        };
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            _catalog = HubData.LoadBuildCatalog().Builds;
            _store.Load();
            _current = _store.Builds.FirstOrDefault();
            FillBuildPicker();
            LoadCurrent();
            _treeData = await Task.Run(HubTreeService.LoadAsync);
            if (_current is not { } build || _treeData is null) return;
            _binding = true;
            try { RefreshAscendancies(build.ClassName, build.Ascendancy); }
            finally { _binding = false; }
        };
        TreeView.PassiveSpecChanged += () =>
        {
            _store.QueueSave();
            LoadCurrent();
        };
    }

    internal Task ShutdownAsync()
    {
        StopCalcs();
        OptimizerPanel.Stop();
        SmartTradePanel.Stop();
        GearOptimizerPanel.Stop();
        AdvisorPanel.Stop();
        _nodePreview?.Cancel();
        _calculation?.Cancel();
        if (_loaded) _store.Save();
        return TreeView.ShutdownAsync();
    }

    private void FillBuildPicker()
    {
        _binding = true;
        var entries = _store.Builds.Select(b => new PickerEntry { Name = b.Name, Value = b.Id }).ToList();
        BuildPicker.ItemsSource = entries;
        BuildPicker.RefreshCategories();
        if (_current is not null) BuildPicker.SelectByName(_current.Name);
        _binding = false;
    }

    private void OnBuildSelected()
    {
        if (_binding || BuildPicker.SelectedEntry is not { } entry) return;
        SaveCurrent();
        _current = _store.Builds.FirstOrDefault(b => b.Id == entry.Value);
        ClearCalculation();
        LoadCurrent();
    }

    private void LoadCurrent()
    {
        if (_current is null) return;
        _binding = true;

        BuildNameBox.Text = _current.Name;
        LevelBox.Text = _current.Level.ToString();
        NotesBox.Text = _current.Notes;
        SubtitleText.Text = _current.Subtitle;

        FillClasses();

        RefreshAscendancies(_current.ClassName, _current.Ascendancy);
        GearPanel.SetBuild(_current);
        SkillList.ItemsSource = null;
        SkillList.ItemsSource = _current.Skills;
        RefreshOffenceControls();
        TreeView.SetBuild(_current);
        PobBox.Text = "";
        PobStatus.Text = "";
        UpdateCounts();
        RefreshHeader();
        _binding = false;
        QueueCalculation();
    }

    private void FillClasses()
    {
        if (_current is null) return;
        var classList = new List<PickerEntry> { new() { Name = "Не задан", Value = "" } };
        classList.AddRange(Classes.Select(c => new PickerEntry { Name = GameNames.Class(c), Value = c, Aliases = c }));
        ClassPicker.ItemsSource = classList;
        ClassPicker.RefreshCategories();
        ClassPicker.SelectByValue(Classes.Contains(_current.ClassName) ? _current.ClassName : "");
    }

    /// <summary>The build in the language that was just chosen: the names of the game, the captions of the options and the
    /// header. Nothing is recalculated and the build does not change.</summary>
    public void OnLanguageChanged()
    {
        if (_current is null) return;
        var binding = _binding;
        _binding = true;
        try
        {
            FillClasses();
            RefreshAscendancies(_current.ClassName, _current.Ascendancy);
            var skills = SkillList.ItemsSource;
            SkillList.ItemsSource = null;
            SkillList.ItemsSource = skills;
            RefreshOffenceControls();
            SubtitleText.Text = _current.Subtitle;
            RefreshHeader();
            _dashboardKey = null;
            if (_dashboardStats is { } stats) RefreshDashboard(stats);
            UpdateCounts();
        }
        finally
        {
            _binding = binding;
        }
    }

    private void ClearCalculation()
    {
        _calculation?.Cancel();
        _lastCalculation = null;
        _lastTrace = null;
        InvalidateCalcs(resetContext: true);
        InvalidateOptimizer();
        _offence = null;
        ShowOffence(null);
    }

    private void RefreshAscendancies(string className, string selected)
    {
        var asc = _treeData?.Classes.FirstOrDefault(c => c.Name == className)?.Ascendancies
            .Select(a => a.Name).OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name).ToList() ?? [];
        if (asc.Count == 0)
        {
            asc = className switch
            {
                "Ranger" => new List<string> { "Deadeye", "Pathfinder" },
                "Witch" => new List<string> { "Lich", "Infernalist", "Blood Mage", "Abyssal Lich" },
                "Druid" => new List<string> { "Oracle", "Shaman" },
                "Monk" => new List<string> { "Invoker", "Acolyte of Chayula", "Martial Artist" },
                "Sorceress" => new List<string> { "Stormweaver", "Chronomancer", "Disciple of Varashta" },
                "Mercenary" => new List<string> { "Witchhunter", "Gemling Legionnaire", "Tactician" },
                "Warrior" => new List<string> { "Titan", "Warbringer", "Smith of Kitava" },
                "Huntress" => new List<string> { "Ritualist", "Amazon", "Spirit Walker" },
                _ => new List<string>()
            };
            foreach (var name in _catalog.Where(b => b.ClassName == className).Select(b => b.Ascendancy))
                if (!string.IsNullOrWhiteSpace(name) && !asc.Contains(name)) asc.Add(name);
        }
        if (!string.IsNullOrWhiteSpace(selected) && !asc.Contains(selected)) asc.Add(selected);

        var ascList = new List<PickerEntry> { new() { Name = "Не задан", Value = "" } };
        ascList.AddRange(asc.Select(x => new PickerEntry { Name = GameNames.Ascendancy(x), Value = x, Aliases = x }));
        AscPicker.ItemsSource = ascList;
        AscPicker.RefreshCategories();
        AscPicker.SelectByValue(selected ?? "");
    }

    private void OnClassSelected()
    {
        if (_binding || _current is null || ClassPicker.SelectedEntry is not { } entry) return;
        _current.ClassName = entry.Value ?? "";
        _current.Ascendancy = "";
        RefreshAscendancies(_current.ClassName, "");
        SaveCurrent();
        SubtitleText.Text = _current.Subtitle;
    }

    private void SaveCurrent()
    {
        if (_binding || _current is null) return;
        if (int.TryParse(LevelBox.Text.Trim(), out var level)) level = Math.Clamp(level, 1, 100);
        else level = _current.Level;
        _current.Name = string.IsNullOrWhiteSpace(BuildNameBox.Text) ? ExileCore.Core.Localization.UiText.Shared.Display("Новый билд") : BuildNameBox.Text.Trim();
        _current.Level = level;
        _current.Notes = NotesBox.Text;
        _current.ClassName = ClassPicker.SelectedEntry?.Value ?? _current.ClassName;
        _current.Ascendancy = AscPicker.SelectedEntry?.Value ?? "";
        if (TreeView.IsReady) _current.PassiveNodes = TreeView.Allocated.ToList();
        _store.Save();
        UpdateCounts();
        SubtitleText.Text = _current.Subtitle;
        TreeView.SetBuild(_current);
        QueueCalculation();
    }

    private static List<int> ParseNodes(string text) =>
        text.Split(new[] { ',', ' ', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x, out var n) ? n : 0)
            .Where(n => n > 0)
            .Distinct()
            .ToList();

    private void UpdateCounts()
    {
        if (_current is null) return;
        GearCountText.Text = _current.Gear.Count(g => !g.IsEmpty).ToString();
        SkillCountText.Text = _current.Skills.Count(s => !string.IsNullOrWhiteSpace(s.Gems)).ToString();
        PassiveCountText.Text = _current.PassiveNodes.Count.ToString();
        StatsCountText.Text = _current.Stats.Count.ToString();
        ShowCalculationStats(_current.Stats);
        if (_calculation is null)
            SetStatus(_current.Stats.Count > 0
                ? "Сохранённые характеристики PoB2."
                : "Выбери класс или импортируй билд PoB2 для расчёта.");
    }

    private async void QueueCalculation()
    {
        if (_binding || _current is not { } build || string.IsNullOrWhiteSpace(build.ClassName)) return;
        if (!_pobRuntime.IsAvailable)
        {
            SetStatus("Расчёт PoB2 недоступен в этой сборке.");
            return;
        }
        var key = System.Text.Json.JsonSerializer.Serialize(new
        {
            build.Id, build.ClassName, build.Ascendancy, build.Level, build.ActiveGearSet, build.ActiveItemSet,
            build.ActivePassiveSpec, build.PassiveSpecs, build.PassiveNodes, build.PassiveWeaponSets, build.Gear,
            build.ActiveSkillSet, build.SkillSets, build.Skills, build.CombatConfigXml, build.PobSourceXml
        });
        if (_lastCalculation == key) return;
        _lastCalculation = key;
        InvalidateCalcs();
        InvalidateOptimizer();
        _calculation?.Cancel();
        using var request = new CancellationTokenSource();
        _calculation = request;
        var snapshot = build.Snapshot();
        var revision = ++_calculationRevision;
        var requestId = Guid.NewGuid().ToString("N");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string? xml = null, hash = null, raw = null;
        try
        {
            SetStatus("PoB2 пересчитывает характеристики…");
            ShowOffence(null, "Обновляем DPS…");
            GearPanel.SetBuild(build, charmPending: true);
            await Task.Delay(220, request.Token);
            var data = await Task.Run(HubTreeService.LoadAsync, request.Token);
            xml = await Task.Run(() => HubPob.Export(snapshot, data), request.Token);
            hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(xml)));
            var result = await _pobRuntime.CalculateDetailedAsync(xml, request.Token, value => raw = value);
            if (!ReferenceEquals(_current, build) || request.IsCancellationRequested) return;
            var stats = result.Stats!;
            build.Stats = stats;
            _offence = result;
            _lastTrace = new(revision, requestId, hash, xml, raw, result, null, clock.Elapsed.TotalMilliseconds, null);
            var displayed = ShowOffence(result);
            _lastTrace = _lastTrace with { Displayed = displayed };
            RefreshResolvedOffenceControls();
            GearPanel.SetBuild(build);
            ShowCalculationStats(stats);
            StatsCountText.Text = stats.Count.ToString();
            SetStatus("Характеристики пересчитаны PoB2.");
            RefreshOptimizer();
            _store.QueueSave();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_current, build) || request.IsCancellationRequested) return;
            _lastCalculation = null;
            SetStatus("Пересчёт PoB2 не завершён. Показаны сохранённые характеристики защиты.");
            if (xml is not null)
                _lastTrace = new(revision, requestId, hash ?? "—", xml, raw, null, null, clock.Elapsed.TotalMilliseconds, ex.Message);
            ShowOffence(null, "Актуальный DPS недоступен.");
            GearPanel.SetBuild(build, charmPending: true);
            AppPaths.Log("pob2 calculation: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_calculation, request))
            {
                _calculation = null;
                _ = RefreshCalcsAsync();
            }
        }
    }

    internal void ShowCalculationStats(List<HubStat> stats)
    {
        string Attribute(string key, string legacy) => stats.FirstOrDefault(s => s.Name == key)?.Value
            ?? stats.FirstOrDefault(s => s.Name == legacy)?.Value ?? "—";
        StrengthText.Text = Attribute("Str", "Strength");
        DexterityText.Text = Attribute("Dex", "Dexterity");
        IntelligenceText.Text = Attribute("Int", "Intelligence");
        var missing = new[] { ("MissingStr", "сила"), ("MissingDex", "ловкость"), ("MissingInt", "интеллект") }
            .Select(entry => (Label: entry.Item2, Value: stats.FirstOrDefault(s => s.Name == entry.Item1)?.Value))
            .Where(entry => entry.Value is not null).Select(entry => $"{entry.Label} {entry.Value}").ToArray();
        AttributeRequirementsText.Text = missing.Length == 0 ? "" : "Недостаточно атрибутов. Требуется " + string.Join(", ", missing);
        BuildStats.ItemsSource = stats.Where(s => s.Name is not
            ("Str" or "Dex" or "Int" or "Strength" or "Dexterity" or "Intelligence" or "MissingStr" or "MissingDex" or "MissingInt"
                or "Speed" or "HitSpeed" or "TotalDot" or "FullDotDPS" or "TriggerRateCap" or "Cooldown" or "ManaCost" or "CritDPS")
            && !OffensiveStats.Any(offensive => offensive.Key == s.Name)
            && s.Name is not ("FireResist" or "ColdResist" or "LightningResist" or "ChaosResist"))
            .Select(s => new HubStat { Name = StatName(s.Name), Value = double.TryParse(s.Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number) ? Number(number) : s.Value }).ToList();
        RefreshDashboard(stats);
    }

    // The name a PoB2 stat is listed under on the overview; keys without a caption stay as PoB2 wrote them.
    private static string StatName(string key) => key switch
    {
        "Spirit" => "Дух", "CharmLimit" => "Лимит оберегов", _ => OptimizerMetric.Label(key)
    };

    private void Field_LostFocus(object sender, RoutedEventArgs e) => SaveCurrent();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrent();
        FillBuildPicker();
        PobStatus.Text = "Сохранено " + DateTime.Now.ToString("HH:mm");
    }

    private void NewBuild_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrent();
        var build = HubBuildStore.NewBuild();
        build.Name = ExileCore.Core.Localization.UiText.Shared.Display("Новый билд " + (_store.Builds.Count + 1));
        _store.Builds.Add(build);
        _current = build;
        ClearCalculation();
        _store.Save();
        FillBuildPicker();
        LoadCurrent();
        BuildNameBox.Focus();
        BuildNameBox.SelectAll();
    }

    private void DeleteBuild_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (ExileCore.App.Services.Dialogs.Show($"Удалить билд «{_current.Name}»? Отменить это нельзя.", "ExileDock",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _store.Builds.RemoveAll(b => b.Id == _current.Id);
        if (_store.Builds.Count == 0) _store.Builds.Add(HubBuildStore.NewBuild());
        _current = _store.Builds.FirstOrDefault();
        ClearCalculation();
        _store.Save();
        FillBuildPicker();
        LoadCurrent();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (OverviewPanel is null) return;
        var tag = (sender as RadioButton)?.Tag as string ?? "overview";
        OverviewPanel.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        GearPanel.Visibility = tag == "gear" ? Visibility.Visible : Visibility.Collapsed;
        SkillsPanel.Visibility = tag == "skills" ? Visibility.Visible : Visibility.Collapsed;
        PassivesPanel.Visibility = tag == "passives" ? Visibility.Visible : Visibility.Collapsed;
        ImportPanel.Visibility = tag == "import" ? Visibility.Visible : Visibility.Collapsed;
        ConfigPanel.Visibility = tag == "configuration" ? Visibility.Visible : Visibility.Collapsed;
        LibraryPanel.Visibility = tag == "library" ? Visibility.Visible : Visibility.Collapsed;
        CalcsPanel.Visibility = tag == "calcs" ? Visibility.Visible : Visibility.Collapsed;
        OptimizerPanel.Visibility = tag == "optimizer" ? Visibility.Visible : Visibility.Collapsed;
        if (GearOptimizerPanel is not null)
            GearOptimizerPanel.Visibility = tag == "gear-optimizer" ? Visibility.Visible : Visibility.Collapsed;
        if (AdvisorPanel is not null)
            AdvisorPanel.Visibility = tag == "advisor" ? Visibility.Visible : Visibility.Collapsed;
        if (SmartTradePanel is not null)
        {
            SmartTradePanel.Visibility = tag == "smart-trade" ? Visibility.Visible : Visibility.Collapsed;
        }
        if (tag != "overview") SaveCurrent();
        if (tag == "calcs") _ = RefreshCalcsAsync();
        else StopCalcs();
        if (tag == "configuration" && _current is { } configBuild) RefreshStandaloneConfiguration(configBuild);
        if (tag is "optimizer" or "smart-trade" or "gear-optimizer" or "advisor") RefreshOptimizer();
        if (tag == "passives")
        {
            TreeView.SetBuild(_current);
            _ = TreeView.EnsureLoadedAsync();
        }
        RaiseSection(tag);
    }

    private void PasteEquipment(string slot)
    {
        if (_current is null) return;
        try
        {
            var text = _readEquipmentClipboard();
            if (string.IsNullOrWhiteSpace(text))
            {
                GearPanel.ShowStatus("Буфер обмена пуст.");
                return;
            }
            // The calculation core reads the English client's text: a Russian item is rewritten through the language pack.
            string? original = null;
            var unrecognised = "";
            if (GameLocalization.Text.Active && RussianItemText.IsRussian(text))
            {
                var converted = RussianItemText.ToEnglish(GameLocalization.Text, text);
                if (!converted.BaseFound)
                {
                    GearPanel.ShowStatus("Не удалось определить базу предмета из русского клиента. Предмет не установлен.");
                    return;
                }
                if (converted.Unrecognised.Count > 0)
                    unrecognised = $" Не распознано свойств: {converted.Unrecognised.Count} — расчёт их не учитывает: {string.Join("; ", converted.Unrecognised)}";
                (original, text) = (text, converted.Text);
            }
            var item = ItemParser.Parse(text);
            if (!item.HasItem || item.IsCurrency || item.IsGem)
            {
                GearPanel.ShowStatus("В буфере нет предмета экипировки PoE 2.");
                return;
            }
            var consumable = HubPob.EquipmentConsumableSlot(item.ItemClass, item.BaseType);
            if ((slot.StartsWith("Чарм ", StringComparison.Ordinal) ? "Чарм 1" : slot) != consumable &&
                (consumable is not null || slot.StartsWith("Флакон", StringComparison.Ordinal) || slot.StartsWith("Чарм ", StringComparison.Ordinal)))
            {
                GearPanel.ShowStatus("Предмет не подходит для этого слота.");
                return;
            }
            var expectedPage = slot switch
            {
                "Шлем" => "Helmets", "Нагрудник" => "Body_Armours", "Перчатки" => "Gloves",
                "Сапоги" => "Boots", "Амулет" => "Amulets", "Кольцо 1" or "Кольцо 2" => "Rings",
                "Пояс" => "Belts", _ => null
            };
            var page = ItemIconAtlas.Instance.GetPage(item.BaseType);
            if ((expectedPage is not null && page is not null && expectedPage != page) ||
                (slot.StartsWith("Оружие", StringComparison.Ordinal) && page is "Foci" or "Shields" or "Bucklers" or "Quivers"))
            {
                GearPanel.ShowStatus("Предмет не подходит для этого слота.");
                return;
            }
            var gear = _current.Gear.FirstOrDefault(x => x.Slot == slot);
            if (gear is null) return;
            gear.Name = item.DisplayName;
            gear.BaseType = item.BaseType;
            gear.Rarity = item.RarityKey.Length != 0 ? item.RarityKey.ToUpperInvariant() : item.RarityText;
            gear.ItemLevel = item.ItemLevel;
            gear.RawText = text;
            gear.OriginalText = original;
            EquipmentChanged();
            GearPanel.ShowStatus($"Установлен предмет «{GameNames.Item(item.DisplayName)}».{unrecognised}");
        }
        catch (Exception ex)
        {
            GearPanel.ShowStatus("Не удалось прочитать предмет: " + ex.Message);
        }
    }

    private void ClearEquipment(string slot)
    {
        if (_current?.Gear.FirstOrDefault(x => x.Slot == slot) is not { } gear || gear.IsEmpty) return;
        gear.Name = "";
        gear.BaseType = "";
        gear.Rarity = "";
        gear.ItemLevel = null;
        gear.RawText = "";
        gear.OriginalText = null;
        EquipmentChanged();
        GearPanel.ShowStatus("Предмет снят.");
    }

    private void SelectWeaponSet(int set)
    {
        if (_current is null || _current.ActiveGearSet == set) return;
        _current.ActiveGearSet = set;
        EquipmentChanged();
        RefreshOffenceControls();
    }

    private void EquipmentChanged()
    {
        GearPanel.SetBuild(_current);
        _store.QueueSave();
        UpdateCounts();
        QueueCalculation();
    }

    private void AddSkillGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        _current.Skills.Add(new HubSkillGroup { Label = "Новая группа", Gems = "" });
        SkillList.ItemsSource = null;
        SkillList.ItemsSource = _current.Skills;
        SkillsEdited();
    }

    private void RemoveSkillGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null || (sender as FrameworkElement)?.Tag is not HubSkillGroup group) return;
        _current.Skills.Remove(group);
        if (PobOffence.Current(_current).MainGroupId == group.Id) PobOffence.Current(_current).MainGroupId = null;
        if (_current.Skills.Count == 0) _current.Skills.Add(new HubSkillGroup());
        SkillList.ItemsSource = null;
        SkillList.ItemsSource = _current.Skills;
        SkillsEdited();
    }

    // The build picker shows and selects builds by name.
    private string UniqueBuildName(string wanted)
    {
        var name = wanted;
        for (var number = 2; _store.Builds.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)); number++)
            name = $"{wanted} ({number})";
        return name;
    }

    private void ImportPob_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var result = HubPob.Import(PobBox.Text);
        if (!result.Ok)
        {
            PobStatus.Foreground = Palette.Brush(Palette.Danger);
            PobStatus.Text = result.Error ?? "Ошибка импорта.";
            return;
        }

        var imported = result.Build!;
        // The import goes into a new build, so the selected one keeps its gear, notes and passives.
        SaveCurrent();
        var name = UniqueBuildName(imported.Name);
        _current = HubBuildStore.NewBuild();
        _store.Builds.Add(_current);
        _current.Name = name;
        _current.ClassName = imported.ClassName;
        _current.Ascendancy = imported.Ascendancy;
        _current.Level = imported.Level;
        _current.Notes = imported.Notes;
        _current.Gear = imported.Gear;
        _current.GearVersion = imported.GearVersion;
        _current.ActiveGearSet = imported.ActiveGearSet;
        _current.Skills = imported.Skills;
        _current.SkillSets = imported.SkillSets;
        _current.ActiveSkillSet = imported.ActiveSkillSet;
        _current.ActiveItemSet = imported.ActiveItemSet;
        _current.CombatConfigXml = imported.CombatConfigXml;
        _current.PassiveNodes = imported.PassiveNodes;
        _current.PassiveWeaponSets = imported.PassiveWeaponSets;
        _current.PassiveWeaponSet = imported.PassiveWeaponSet;
        _current.PassiveSpecs = imported.PassiveSpecs;
        _current.ActivePassiveSpec = imported.ActivePassiveSpec;
        _current.PobSourceXml = imported.PobSourceXml;
        _current.Stats = imported.Stats;
        ClearCalculation();
        HubBuildStore.Normalize(_current);
        _store.Save();
        FillBuildPicker();
        LoadCurrent();
        PobStatus.Foreground = Palette.Brush(Palette.Success);
        PobStatus.Text = $"Импортировано в новый билд «{name}»: {imported.Gear.Count(g => !g.IsEmpty)} предметов, {imported.PassiveNodes.Count} узлов.";
    }

    private async void ExportPob_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { } current) return;
        SaveCurrent();
        var snapshot = current.Snapshot();
        try
        {
            var data = await Task.Run(HubTreeService.LoadAsync);
            var xml = await Task.Run(() => HubPob.Export(snapshot, data));
            if (!ReferenceEquals(_current, current)) return;
            PobBox.Text = xml;
            PobStatus.Foreground = Palette.Brush(Palette.Success);
            PobStatus.Text = "XML сформирован. Можно скопировать.";
        }
        catch (Exception ex)
        {
            PobStatus.Foreground = Palette.Brush(Palette.Danger);
            PobStatus.Text = "Не удалось сформировать XML: " + ex.Message;
        }
    }

    private void CopyPob_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PobBox.Text)) return;
        try
        {
            System.Windows.Clipboard.SetText(PobBox.Text);
            PobStatus.Foreground = Palette.Brush(Palette.Success);
            PobStatus.Text = "Скопировано в буфер.";
        }
        catch
        {
            PobStatus.Text = "Не удалось скопировать.";
        }
    }
}
