using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ExileCore.App.Services;
using ExileCore.App.Theme;
using ExileCore.Core;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;

namespace ExileCore.App.Hub;

/// <summary>
/// UI 2.0 parts of the build workspace: the section switch driven by the main navigation, the build header,
/// the character dashboard and "My builds". Every number shown here comes from the stats PoB2 returned for
/// the build (the last calculation or the values saved with it); nothing is estimated in the interface.
/// </summary>
public partial class HubBuildView
{
    internal sealed record MetricCard(string Label, string Value, string Note, System.Windows.Media.Brush Brush, string? Tip)
    {
        /// <summary>The contextual help topic of the card («?» next to the label).</summary>
        public string HelpTopic => Label switch
        {
            "Full DPS" => "Overview.FullDPS", "Совокупный DPS" => "Overview.CombinedDPS", "Эффективный запас здоровья" => "Overview.EHP",
            "Здоровье" => "Overview.Life", "Энергетический щит" => "Overview.EnergyShield", "Макс. физ. удар" => "Overview.MaxHit",
            "Мана" => "Overview.Mana", "Дух" => "Overview.Spirit", _ => "Overview.Metrics"
        };
    }
    internal sealed record LibraryRow(string Id, string Name, string Character, string Level, string Skill, string Dps, string Saved);

    /// <summary>Raised whenever the visible section changes, including changes made by the tools themselves.</summary>
    internal event Action<string>? SectionShown;

    /// <summary>Raised when the calculation status line changes; the window shows it in the status bar.</summary>
    internal event Action<string>? StatusChanged;

    internal string CurrentSection { get; private set; } = "overview";

    /// <summary>Opens a section by its tag, the same way the section switch does.</summary>
    internal void ShowSection(string tag)
    {
        var tab = SectionTabs.Child is WrapPanel tabs
            ? tabs.Children.OfType<RadioButton>().FirstOrDefault(r => (string)r.Tag == tag) : null;
        if (tab is null) return;
        if (tab.IsChecked == true) RaiseSection(tag);
        else tab.IsChecked = true;
    }

    private void RaiseSection(string tag)
    {
        CurrentSection = tag;
        BuildHeader.Visibility = tag is "library" or "import" ? Visibility.Collapsed : Visibility.Visible;
        if (tag == "library") RefreshLibrary();
        if (tag == "overview" && _dashboardStats is { } pending) RefreshDashboard(pending);
        SectionShown?.Invoke(tag);
    }

    /// <summary>Hides the build header, used by the full-screen passive tree.</summary>
    internal void SetCompact(bool compact) =>
        BuildHeader.Visibility = compact || CurrentSection is "library" or "import" ? Visibility.Collapsed : Visibility.Visible;

    private void SetStatus(string text)
    {
        OverviewStatus.Text = text;
        StatusChanged?.Invoke(text);
    }

    // ---- Build header and dashboard -------------------------------------------------------------------------

    private void RefreshHeader()
    {
        if (_current is not { } build) return;
        var character = GameNames.Character(build.ClassName, build.Ascendancy);
        HeaderClassText.Text = character.Length > 0 ? character : "Класс не задан";
        HeaderLevelText.Text = "Уровень " + build.Level.ToString(CultureInfo.CurrentCulture);
        HeaderSkillText.Text = _offence?.SkillName is { Length: > 0 } skill ? GameNames.Skill(skill) : "Основное умение не рассчитано";
        var sets = new List<string>();
        if (build.SkillSets.Count > 1) sets.Add("умения: " + (build.SkillSets.FirstOrDefault(s => s.Id == build.ActiveSkillSet)?.Title ?? $"набор {build.ActiveSkillSet}"));
        var itemSets = HubPob.ItemSets(build).ToList();
        if (itemSets.Count > 1) sets.Add("предметы: " + (itemSets.FirstOrDefault(s => s.Id == build.ActiveItemSet).Title ?? itemSets[0].Title));
        if (build.PassiveSpecs.Count > 1) sets.Add("дерево: " + $"{build.ActivePassiveSpec + 1} из {build.PassiveSpecs.Count}");
        HeaderSetsText.Text = string.Join(" · ", sets);
        DashboardTitle.Text = build.Name;
        DashboardSubtitle.Text = $"{HeaderClassText.Text} · {HeaderLevelText.Text} · {HeaderSkillText.Text}";
    }

    private List<HubStat>? _dashboardStats;
    private string? _dashboardKey;

    /// <summary>
    /// Fills the dashboard. Saving a build on every section switch calls this, so the cards are only rebuilt while the
    /// Overview is shown and only when the PoB2 values behind them changed.
    /// </summary>
    private void RefreshDashboard(List<HubStat> stats)
    {
        RefreshHeader();
        _dashboardStats = stats;
        if (CurrentSection != "overview") return;
        var key = string.Join("|", stats.Select(s => s.Name + "=" + s.Value)) + "#" + (_lastTrace?.RequestId ?? "") + "#" +
            (_calculation is null) + (_offence is null);
        if (key == _dashboardKey) return;
        _dashboardKey = key;
        double? Stat(string key) => stats.FirstOrDefault(s => s.Name == key)?.Value is { } text &&
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        var raw = RawOutput();
        double? Raw(string key) => raw is { } output && output.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

        var cards = new List<MetricCard>();
        var primary = Palette.Brush(Palette.TextPrimary);
        void Add(string label, double? value, string note, string? tip = null, System.Windows.Media.Brush? brush = null)
        {
            if (value is null) return;
            cards.Add(new(label, Number(value.Value), note, brush ?? primary, tip));
        }

        var full = Stat("FullDPS");
        var combined = Stat("CombinedDPS");
        Add("Full DPS", full is > 0 ? full : null, "все включённые умения", "FullDPS из PoB2", Palette.Brush(Palette.AccentGoldLight));
        Add("Совокупный DPS", combined, _offence?.SkillName is { } main ? GameNames.Skill(main) : "основное умение", "CombinedDPS основного умения из PoB2");
        Add("Эффективный запас здоровья", Raw("TotalEHP"), raw is null ? "" : "EHP по расчёту PoB2", "TotalEHP из последнего расчёта PoB2");
        var life = Stat("Life") ?? 0;
        var shield = Stat("EnergyShield") ?? 0;
        // The pool that carries the character comes first; a minor pool is not shown as a headline number.
        if (life + shield > 0)
        {
            if (life >= 0.2 * (life + shield)) Add("Здоровье", life, Raw("LifeUnreserved") is { } free && free < life ? $"свободно {Number(free)}" : "");
            if (shield >= 0.2 * (life + shield)) Add("Энергетический щит", shield, "", null, Palette.Brush(Palette.Information));
        }
        Add("Макс. физ. удар", Raw("PhysicalMaximumHitTaken"), "по расчёту PoB2", "Наибольший физический удар, который выдержит персонаж, по PoB2");
        if (cards.Count < 6) Add("Мана", Stat("Mana"), Raw("ManaUnreserved") is { } mana ? $"свободно {Number(mana)}" : "");
        if (cards.Count < 6 && Stat("Spirit") is > 0) Add("Дух", Stat("Spirit"), Raw("SpiritUnreserved") is { } spirit ? $"свободно {Number(spirit)}" : "");
        MetricCards.ItemsSource = cards.Take(6).ToList();

        ResistanceCards.ItemsSource = new[]
        {
            Resist("Огонь", Stat("FireResist"), Palette.Strength), Resist("Холод", Stat("ColdResist"), Palette.Intelligence),
            Resist("Молния", Stat("LightningResist"), Palette.AccentGold), Resist("Хаос", Stat("ChaosResist"), Palette.Chaos)
        };

        var warnings = new List<string>();
        var missing = new[] { ("MissingStr", "силы"), ("MissingDex", "ловкости"), ("MissingInt", "интеллекта") }
            .Select(e => (Label: e.Item2, Value: stats.FirstOrDefault(s => s.Name == e.Item1)?.Value)).Where(e => e.Value is not null)
            .Select(e => $"{e.Value} {e.Label}").ToArray();
        if (missing.Length > 0) warnings.Add("Недостаточно атрибутов для требований: не хватает " + string.Join(", ", missing) + ".");
        if (Raw("ManaUnreserved") is { } freeMana && Stat("ManaCost") is { } cost && cost > freeMana)
            warnings.Add($"Стоимость основного умения ({Number(cost)} маны) больше свободной маны ({Number(freeMana)}).");
        if (Raw("SpiritUnreserved") is < 0) warnings.Add("Зарезервировано больше духа, чем доступно.");
        if (combined is 0 && _offence is not null) warnings.Add("PoB2 вернул нулевой урон для основного умения в текущих условиях.");
        if (_calculation is null && _offence is null && stats.Count > 0)
            warnings.Add("Показаны сохранённые значения: актуальный расчёт PoB2 ещё не получен.");
        Warnings.ItemsSource = warnings;
    }

    private static MetricCard Resist(string label, double? value, string colour) =>
        new(label, value is { } v ? v.ToString("0.#", CultureInfo.CurrentCulture) + "%" : "—", "", Palette.Brush(colour), null);

    private CalculationTrace? _rawSource;
    private JsonElement? _raw;

    /// <summary>The scalar PoB2 output of the last calculation, parsed once per calculation.</summary>
    private JsonElement? RawOutput()
    {
        if (ReferenceEquals(_rawSource, _lastTrace)) return _raw;
        _rawSource = _lastTrace;
        _raw = null;
        if (_lastTrace?.Raw is not { Length: > 0 } text) return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            _raw = document.RootElement.TryGetProperty("Raw", out var raw) && raw.ValueKind == JsonValueKind.Object ? raw.Clone() : null;
        }
        catch (JsonException) { }
        return _raw;
    }

    /// <summary>A PoB2 number for display; the value itself is not rounded anywhere else.</summary>
    internal static string Display(string invariant) => double.TryParse(invariant, NumberStyles.Float, CultureInfo.InvariantCulture,
        out var value) ? Number(value) : invariant;

    internal static string Number(double value) =>
        Math.Abs(value) >= 100 ? value.ToString("#,0", CultureInfo.CurrentCulture) : value.ToString("0.##", CultureInfo.CurrentCulture);

    // ---- Configuration search -------------------------------------------------------------------------------

    private void ConfigSearch_TextChanged(object sender, TextChangedEventArgs e) => FilterConfiguration();

    /// <summary>Shows only the options whose label or PoB2 key contains the query; values are not touched.</summary>
    private void FilterConfiguration()
    {
        var query = ConfigSearch.Text.Trim();
        foreach (var fields in ConfigEditor.Children.OfType<Expander>().Select(x => x.Content).OfType<Panel>())
        {
            fields.Children.OfType<FrameworkElement>().ToList().ForEach(element =>
            {
                var text = (element.Uid ?? "") + " " + Label(element);
                element.Visibility = query.Length == 0 || text.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
            });
        }

        static string Label(FrameworkElement element) => element switch
        {
            TextBlock t => t.Text,
            System.Windows.Controls.CheckBox c => c.Content as string ?? "",
            Panel p => string.Join(" ", p.Children.OfType<TextBlock>().Select(t => t.Text)),
            _ => System.Windows.Automation.AutomationProperties.GetName(element)
        };
    }

    // ---- My builds ------------------------------------------------------------------------------------------

    private void RefreshLibrary()
    {
        var query = LibrarySearch.Text.Trim();
        var selected = (LibraryList.SelectedItem as LibraryRow)?.Id ?? _current?.Id;
        var rows = _store.Builds.Select(b =>
        {
            var character = GameNames.Character(b.ClassName, b.Ascendancy);
            var dps = b.Stats.FirstOrDefault(s => s.Name == "FullDPS")?.Value ?? b.Stats.FirstOrDefault(s => s.Name == "CombinedDPS")?.Value;
            var shownDps = dps is not null && double.TryParse(dps, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0
                ? Number(number) : "—";
            var skill = b.Skills.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g.Label))?.Label ?? "";
            var saved = _store.LastChanged(b).ToString("g", CultureInfo.CurrentCulture);
            return new LibraryRow(b.Id, b.Name, character.Length > 0 ? character : "—", b.Level.ToString(CultureInfo.CurrentCulture),
                skill, shownDps, saved);
        }).Where(r => query.Length == 0 || $"{r.Name} {r.Character} {r.Skill}".Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        LibraryList.ItemsSource = rows;
        LibraryList.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
    }

    private void LibrarySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (LibraryPanel.IsVisible) RefreshLibrary();
    }

    private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var any = LibraryList.SelectedItem is LibraryRow;
        LibraryOpen.IsEnabled = LibraryDuplicate.IsEnabled = LibraryDelete.IsEnabled = any;
    }

    private void LibraryOpen_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryRow row) return;
        OpenBuild(row.Id);
        ShowSection("overview");
    }

    private void OpenBuild(string id)
    {
        if (_current?.Id == id) return;
        SaveCurrent();
        _current = _store.Builds.FirstOrDefault(b => b.Id == id) ?? _current;
        ClearCalculation();
        FillBuildPicker();
        LoadCurrent();
    }

    private void LibraryDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryRow row || _store.Builds.FirstOrDefault(b => b.Id == row.Id) is not { } source) return;
        SaveCurrent();
        var copy = source.Snapshot();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = source.Name + " (копия)";
        _store.Builds.Insert(_store.Builds.IndexOf(source) + 1, copy);
        _store.Save();
        FillBuildPicker();
        RefreshLibrary();
        LibraryList.SelectedItem = (LibraryList.ItemsSource as IEnumerable<LibraryRow>)?.FirstOrDefault(r => r.Id == copy.Id);
    }

    private void LibraryImport_Click(object sender, RoutedEventArgs e) => ShowSection("import");

    private void LibraryDelete_Click(object sender, RoutedEventArgs e)
    {
        if (LibraryList.SelectedItem is not LibraryRow row) return;
        if (_current?.Id != row.Id) OpenBuild(row.Id);
        DeleteBuild_Click(sender, e);
        RefreshLibrary();
    }
}
