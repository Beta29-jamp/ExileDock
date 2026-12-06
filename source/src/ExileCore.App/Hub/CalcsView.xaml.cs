using System.Globalization;
using ExileCore.App.Theme;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ExileCore.App.Hub;

public partial class CalcsView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private sealed record Choice<T>(T Value, string Name);
    private sealed record Stat(string Id, string Label, string Category, string Value, string Search,
        string Section, int Group, CalcsCell? Cell, string? Special = null);
    private sealed record TableRow(Dictionary<string, string> Cells, CalcsDetailRow Source);
    private CalculationSnapshot? _snapshot;
    private CalcsContext _context = new();
    private string _actor = "Player";
    private string _category = "";
    private string? _selectedId;
    private bool _refreshing;
    private readonly HashSet<string> _openedDetails = [];
    private string? _openedHash;
    private long _hits, _misses, _processes;
    internal CalculationSnapshot? Snapshot => _snapshot;
    internal event Action<CalcsContext>? ContextChanged;
    internal event Action<CalcsDetailRow>? Navigate;
    internal Func<CalcsDetailRow, bool>? IsSourceNavigable { get; set; }
    internal event Action? SaveTrace;

    // Application translation of the calculation captions (Assets/calcs-labels.ru.json); values and output keys are untouched.
    private static readonly Dictionary<string, string> Russian = LoadLabels();

    internal static Dictionary<string, string> LoadLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(CalcsView).Assembly.GetManifestResourceStream("ExileCore.Localization.calcs-labels.ru.json")!;
        using var document = JsonDocument.Parse(stream);
        foreach (var entry in document.RootElement.GetProperty("labels").EnumerateObject())
            labels[entry.Name] = entry.Value.GetString()!;
        return labels;
    }

    public CalcsView()
    {
        InitializeComponent();
        Status.Text = "Ожидание снимка билда.";
    }

    internal void Pending(string message)
    {
        _snapshot = null;
        StatsList.ItemsSource = null;
        DetailPanel.Children.Clear();
        DiagnosticText.Text = "";
        Summary.Text = "";
        Status.Text = message;
    }

    internal void Apply(CalculationSnapshot snapshot, CalcsContext context, long hits, long misses, long processes)
    {
        if (_openedHash != snapshot.XmlHash) _openedDetails.Clear();
        _openedHash = snapshot.XmlHash;
        _snapshot = snapshot;
        _context = context;
        (_hits, _misses, _processes) = (hits, misses, processes);
        if (!snapshot.Result.Actors.Any(a => a.Actor == _actor)) _actor = "Player";
        RefreshContext();
        RefreshCategories();
        RefreshStats();
        ShowDiagnostics();
    }

    /// <summary>Shows the calculation that is already here in the chosen language: PoB2 original captions in English.</summary>
    public void OnLanguageChanged()
    {
        if (_snapshot is null) return;
        RefreshContext();
        RefreshCategories();
        RefreshStats();
        ShowDiagnostics();
    }

    private CalcsActor? Actor => _snapshot?.Result.Actors.Find(a => a.Actor == _actor);

    private void RefreshContext()
    {
        if (_snapshot is not { Result: var result } || Actor is not { } actor) return;
        ContextControls.Children.Clear();
        AddChoice("Набор умений · просмотр", result.SkillSets.Select(set => new Choice<int>(set.Id, set.Name ?? $"Набор {set.Id}")),
            result.SkillSet, set => Change(new CalcsContext(Group: 1, Mode: _context.Mode, Weapon: _context.Weapon, SkillSet: set)));
        AddChoice("Группа умения", result.Groups.Select((g, i) => new Choice<int>(i + 1,
            $"{i + 1}. {GroupName(g)}{(g.SlotEnabled ? "" : " · другой комплект")}")), result.Group,
            group => Change(_context with { FollowOverview = false, Group = group, Variant = null, Gem = null, Effect = null, Part = null,
                Stage = null, StatSet = null, MinionSkill = null }));
        if (result.Groups.ElementAtOrDefault(result.Group - 1) is { } selected)
        {
            AddChoice("Активный вариант", selected.Variants.Select((v, i) => new Choice<int>(i + 1, Services.GameNames.Skill(Clean(v.Name)))), selected.Selected,
                index => Change(_context with { FollowOverview = false, Group = result.Group, Variant = index, Gem = null, Effect = null,
                    Part = null, Stage = null, StatSet = null, MinionSkill = null }));
            if (selected.Variants.ElementAtOrDefault(selected.Selected - 1) is { GemIndex: int gem } variant)
            {
                CalcsContext ForVariant() => _context with { FollowOverview = false, Group = result.Group,
                    Variant = selected.Selected, Gem = gem, Effect = variant.GrantedEffect };
                if (variant.Parts.Count > 1)
                    AddChoice("Часть", variant.Parts.Select((part, i) => new Choice<int>(i + 1, Services.GameNames.Skill(Clean(part.Name)))), result.Part ?? 1,
                        part => Change(ForVariant() with { Part = part, Stage = null }));
                if (variant.StatSets.Count > 1)
                    AddChoice("Набор эффектов", variant.StatSets.Select((part, i) => new Choice<int>(i + 1, Services.GameNames.Skill(Clean(part)))), result.StatSet ?? 1,
                        statSet => Change(ForVariant() with { StatSet = statSet }));
                if (variant.MultiStage || variant.Parts.ElementAtOrDefault((result.Part ?? 1) - 1)?.Stages == true)
                    AddStage(result.Stage ?? 1, stage => Change(ForVariant() with { Stage = stage }));
                if (result.MinionSkills.Count > 1)
                    AddChoice("Умение приспешника", result.MinionSkills.Select((name, i) => new Choice<int>(i + 1, Services.GameNames.Skill(Clean(name)))),
                        result.MinionSkill ?? 1, i => Change(ForVariant() with { MinionSkill = i }));
            }
        }
        AddChoice("Режим", new[] { new Choice<string>("EFFECTIVE", "Эффективный DPS"), new("COMBAT", "В бою"),
            new("BUFFED", "С усилениями"), new("UNBUFFED", "Без усилений") }, result.Mode, mode => Change(_context with { Mode = mode }));
        AddChoice("Объект", result.Actors.Select(a => new Choice<string>(a.Actor, a.Actor == "Player" ? "Персонаж" : "Приспешник")),
            _actor, actorId =>
            {
                _actor = actorId;
                RefreshContext();
                RefreshCategories();
                RefreshStats();
            });
        AddChoice("Оружие · просмотр", new[] { new Choice<int>(1, "Комплект I"), new(2, "Комплект II") },
            result.WeaponSet, set => Change(_context with { Weapon = set }));
        var sync = new Button { Content = "Как в обзоре", Padding = new Thickness(9, 5, 9, 5),
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 2, 8, 4) };
        sync.SetResourceReference(StyleProperty, "GhostButton");
        sync.Click += (_, _) => Change(new CalcsContext(FollowOverview: true));
        ContextControls.Children.Add(sync);
        Summary.Text = $"{Services.GameNames.Skill(Clean(actor.Skill))}  ·  Совокупный DPS {Number(actor.Outputs, "CombinedDPS")}  ·  Общий DPS (Full DPS) {CalcsDisplay.Text(result.FullDps)}  ·  Условия {result.ConfigSet}  ·  Ур. врага {result.EnemyLevel}";
        Status.Text = actor.Warning is { Length: > 0 } warning ? Clean(warning) :
            actor.Trigger is { Length: > 0 } trigger ? "Срабатывание · " + Clean(trigger) : $"PoB2 {result.Runtime} · CALCS / {result.Mode}";
    }

    private void AddChoice<T>(string label, IEnumerable<Choice<T>> values, T selected, Action<T> action)
    {
        var list = values.ToList();
        if (list.Count == 0) return;
        var panel = ContextField(label);
        var combo = new ComboBox { ItemsSource = list, DisplayMemberPath = "Name", MaxWidth = 245, MinWidth = 122, MinHeight = 28,
            SelectedItem = list.Find(item => EqualityComparer<T>.Default.Equals(item.Value, selected)) };
        combo.SetResourceReference(StyleProperty, "OffenceCombo");
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is Choice<T> choice) action(choice.Value); };
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        panel.Children.Add(combo);
    }

    private StackPanel ContextField(string label)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 9, 4) };
        AddText(panel, label, muted: true);
        ContextControls.Children.Add(panel);
        return panel;
    }

    private void AddStage(int current, Action<int> update)
    {
        var box = new TextBox { Text = current.ToString(CultureInfo.CurrentCulture), Width = 55, MinHeight = 28 };
        box.LostKeyboardFocus += (_, _) =>
        {
            if (int.TryParse(box.Text, out var stage) && stage > 0 && stage != current) update(stage);
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
                box.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        };
        ContextField("Стадии").Children.Add(box);
    }

    private void Change(CalcsContext context)
    {
        _context = context;
        ContextChanged?.Invoke(context);
    }

    private void RefreshCategories()
    {
        if (Actor is not { } actor) return;
        var items = new List<Choice<string>>
        {
            new("", "Все показатели"), new("overview", "Итоги и Full DPS"), new("offense", "Наступление"),
            new("defense", "Защита"), new("resources", "Ресурсы"), new("config", "Условия и предупреждения"),
            new("raw", "Выходные ключи PoB2")
        };
        items.AddRange(actor.Sections.Where(s => s.Applicable > 0).Select(s => new Choice<string>("section:" + s.Id, Label(s.Title))));
        _refreshing = true;
        Categories.SetResourceReference(StyleProperty, "OffenceCombo");
        Categories.ItemsSource = items;
        Categories.SelectedItem = items.Find(c => c.Value == _category) ?? items[0];
        _category = (Categories.SelectedItem as Choice<string>)?.Value ?? "";
        _refreshing = false;
    }

    private void RefreshStats()
    {
        if (_snapshot is not { Result: var result } || Actor is not { } actor) return;
        var list = new List<Stat>();
        foreach (var key in new[] { "CombinedDPS", "TotalDPS", "AverageHit", "TotalDotDPS", "SkillTriggerRate", "TotalEHP" })
        {
            if (actor.Outputs.TryGetValue(key, out var value))
                list.Add(new("summary/" + key, Label(key), "Итоги", CalcsDisplay.Text(value), key, "overview", 0, null));
        }
        list.Add(new("full-dps", Label("Full DPS"), "Итоги", CalcsDisplay.Text(result.FullDps), "FullDPS", "overview", 0, null, "full"));
        list.Add(new("conditions", "Настройки и эффекты", "Условия и предупреждения", $"{result.Config.Count}",
            string.Join(" ", result.Config.Keys), "config", 0, null, "config"));
        if (_category == "raw")
            foreach (var pair in actor.Outputs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                list.Add(new("raw/" + pair.Key, pair.Key, "Выход PoB2", CalcsDisplay.Text(pair.Value), pair.Key, "raw", 0, null));
        foreach (var section in actor.Sections)
        foreach (var sub in section.Subsections)
        foreach (var row in sub.Rows)
        foreach (var cell in row.Cells)
        {
            var title = row.Label ?? (cell.OutputPaths.Count > 0 ? string.Join(", ", cell.OutputPaths) : Clean(cell.Text));
            if (string.IsNullOrWhiteSpace(title)) continue;
            var caption = row.Cells.Count > 1 && !string.IsNullOrEmpty(cell.Caption) ? " · " + Label(cell.Caption) : "";
            var category = Label(section.Title);
            if (sub.Title != section.Title) category += " / " + Label(sub.Title);
            var search = $"{title} {section.Title} {sub.Title} {category} {string.Join(" ", cell.OutputPaths)} {cell.Format}";
            if (!string.IsNullOrWhiteSpace(SearchBox.Text) && actor.Details.TryGetValue(cell.Id, out var details))
            {
                search += " " + string.Join(" ", details.SelectMany(d => d.Rows.SelectMany(r =>
                    new[] { r.ModName, r.SourceId, r.Values.TryGetValue("sourceName", out var source) ? CalcsDisplay.Text(source) : null })));
            }
            var sectionGroup = section.Id == "DamageTaken" ? 3 : section.Group;
            list.Add(new(cell.Id, Label(title) + caption, category, Names(Clean(cell.Text)), search, section.Id, sectionGroup, cell));
        }
        var query = SearchBox.Text.Trim();
        var filtered = list.Where(item => MatchesCategory(item) &&
            (DetailedOnly.IsChecked != true || item.Special is not null || item.Cell?.HasBreakdown == true) &&
            (query.Length == 0 || (item.Search + " " + item.Label).Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _refreshing = true;
        StatsList.ItemsSource = filtered;
        StatsList.SelectedItem = filtered.Find(r => r.Id == _selectedId) ?? filtered.FirstOrDefault();
        _refreshing = false;
        ShowDetail();
    }

    private bool MatchesCategory(Stat item) => _category switch
    {
        "" => true,
        "offense" => item.Group == 1 && item.Section != "SkillSelect",
        "defense" => item.Group == 3,
        "resources" => item.Group == 2 && item.Section != "Attributes",
        "overview" or "config" or "raw" => item.Section == _category,
        _ => _category == "section:" + item.Section
    };

    private void ShowDetail()
    {
        DetailPanel.Children.Clear();
        if (_snapshot is not { Result: var result } || Actor is not { } actor || StatsList.SelectedItem is not Stat item)
        {
            if (_snapshot is not null) AddText(DetailPanel, "По текущему фильтру ничего не найдено.", muted: true);
            return;
        }
        _selectedId = item.Id;
        AddText(DetailPanel, item.Label, heading: true);
        AddText(DetailPanel, item.Category + "  ·  " + item.Value);
        if (item.Special == "full")
        {
            AddText(DetailPanel, "Состав Full DPS · режим основного расчёта MAIN", heading: true);
            var columns = new List<CalcsColumn> { new("name", "Skill"), new("skillPart", "Часть"), new("dps", "DPS"),
                new("count", "Count"), new("trigger", "Срабатывание"), new("source", "Source") };
            var table = AddTable(columns, result.FullDpsSkills.Select(r => new CalcsDetailRow(r, null, null, null, null, null, null, default, null, null, null)));
            var open = new Button { Content = "Открыть расчёт умения", IsEnabled = false, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            open.SetResourceReference(StyleProperty, "GhostButton");
            table.SelectionChanged += (_, _) => open.IsEnabled = FullDpsTarget(table.SelectedItem as TableRow, result).HasValue;
            open.Click += (_, _) =>
            {
                if (FullDpsTarget(table.SelectedItem as TableRow, result) is { } target)
                    Change(_context with { FollowOverview = false, Group = target.Group, Variant = target.Variant,
                        Gem = null, Effect = null, Part = null, Stage = null, StatSet = null });
            };
            DetailPanel.Children.Add(open);
            AddText(DetailPanel, "Периодический Full DPS · " + CalcsDisplay.Text(result.FullDotDps));
        }
        else if (item.Special == "config")
        {
            AddText(DetailPanel, $"Настройки пользователя · набор {result.ConfigSet} · фактический уровень врага {result.EnemyLevel}", heading: true);
            foreach (var entry in result.Config.OrderBy(e => e.Key)) AddText(DetailPanel, entry.Key + "  ·  " + CalcsDisplay.Text(entry.Value));
            if (result.Warnings.Count > 0) AddText(DetailPanel, "Предупреждения PoB2", heading: true);
            foreach (var warning in result.Warnings) AddText(DetailPanel, Clean(warning));
        }
        else if (item.Cell is { } cell && actor.Details.TryGetValue(cell.Id, out var details))
        {
            _openedDetails.Add(actor.Actor + ":" + cell.Id);
            if (cell.OutputPaths.Count > 0) AddText(DetailPanel, string.Join(", ", cell.OutputPaths), muted: true);
            foreach (var detail in details)
            {
                if (!string.IsNullOrEmpty(detail.Label)) AddText(DetailPanel, Label(detail.Label), heading: true);
                foreach (var line in detail.Lines) AddText(DetailPanel, Clean(line));
                if (detail.Columns.Count > 0)
                {
                    AddTable(detail.Columns, detail.Rows,
                        detail.Rows.Any(r => r.ModName is not null));
                }
                if (detail.Footer is { Length: > 0 } footer) AddText(DetailPanel, Clean(footer), muted: true);
            }
        }
        else AddText(DetailPanel, "Подробный расчёт недоступен для этой строки в текущем контексте PoB2.", muted: true);
        DetailScroll.ScrollToTop();
        ShowDiagnostics();
    }

    private static (int Group, int Variant)? FullDpsTarget(TableRow? row, CalcsResult result)
    {
        if (row?.Source.Values.TryGetValue("name", out var name) != true || name.ValueKind != JsonValueKind.String ||
            row.Source.Values.ContainsKey("trigger") || row.Source.Values.ContainsKey("source")) return null;
        var matches = result.Groups.SelectMany((g, index) =>
            g.Variants.Select((v, variant) => (v.Name, Group: index + 1, Variant: variant + 1)))
            .Where(v => v.Name == name.GetString()).Take(2).ToList();
        return matches.Count == 1 ? (matches[0].Group, matches[0].Variant) : null;
    }

    private DataGrid AddTable(IEnumerable<CalcsColumn> definitions, IEnumerable<CalcsDetailRow> rows, bool modifiers = false)
    {
        var columns = definitions.ToList();
        if (modifiers) columns.Add(new("modType", "Тип"));
        var table = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            EnableRowVirtualization = true, MaxHeight = 245, HeadersVisibility = DataGridHeadersVisibility.Column,
            Background = new SolidColorBrush(Color.FromRgb(15, 22, 33)), Foreground = Palette.Brush(Palette.TextPrimary),
            RowBackground = new SolidColorBrush(Color.FromRgb(20, 30, 43)), BorderBrush = Palette.Brush(Palette.TextMuted),
            GridLinesVisibility = DataGridGridLinesVisibility.None, Margin = new Thickness(0, 6, 0, 8),
            SelectionMode = DataGridSelectionMode.Single };
        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(35, 47, 61))));
        headerStyle.Setters.Add(new Setter(ForegroundProperty, Palette.Brush(Palette.AccentGold)));
        headerStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(7, 5, 7, 5)));
        table.ColumnHeaderStyle = headerStyle;
        foreach (var column in columns)
            table.Columns.Add(new DataGridTextColumn { Header = Label(column.Label), Binding = new System.Windows.Data.Binding($"Cells[{column.Key}]"),
                Width = DataGridLength.Auto, MinWidth = 67, MaxWidth = 380 });
        var values = rows.Select(row => new TableRow(columns.ToDictionary(c => c.Key,
            c => c.Key == "modType" ? row.ModType ?? "" :
                row.Values.TryGetValue(c.Key, out var value) ? Clean(CalcsDisplay.Text(value)) :
                c.Key == "name" ? row.ModName ?? "" : ""), row)).ToList();
        table.ItemsSource = values;
        DetailPanel.Children.Add(table);
        if (modifiers && values.Any(v => CanNavigate(v.Source)))
        {
            var open = new Button { Content = "К источнику", IsEnabled = false, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            open.SetResourceReference(StyleProperty, "GhostButton");
            table.SelectionChanged += (_, _) => open.IsEnabled = table.SelectedItem is TableRow selected && CanNavigate(selected.Source);
            open.Click += (_, _) => { if (table.SelectedItem is TableRow selected) Navigate?.Invoke(selected.Source); };
            DetailPanel.Children.Add(open);
        }
        return table;
    }

    private bool CanNavigate(CalcsDetailRow row) => IsSourceNavigable?.Invoke(row) == true;

    private void ShowDiagnostics()
    {
        if (_snapshot is not { Result: var result } snapshot || Actor is not { } actor) return;
        DiagnosticText.Text = $"Runtime {result.Runtime} · {result.Lua} · CALCS/{result.Mode}\n" +
            $"Ревизия {snapshot.BuildRevision} · запрос {snapshot.RequestId}\nXML {snapshot.XmlHash}\nConfig {snapshot.ConfigurationHash}\n" +
            $"{actor.Actor} · {Clean(actor.Skill)} · группа {result.Group} · оружие {result.WeaponSet}\n" +
            $"{actor.Sections.Count} разделов · {actor.Sections.Sum(s => s.Applicable)} ячеек · {actor.Details.Count} доступных разборов · {_openedDetails.Count} открыто\n" +
            $"{snapshot.ElapsedMs:F0} мс процесс · {result.ProjectionMs:F0} мс проекция · {snapshot.SerializationMs?.ToString("F0") ?? "—"} мс JSON · {snapshot.PayloadBytes:N0} байт\n" +
            $"Кэш {_hits} попаданий / {_misses} запросов · {_processes} процессов LuaJIT · CPU {snapshot.CpuMs?.ToString("F0") ?? "—"} мс · " +
            $"пик RAM по опросу {(snapshot.PeakWorkingSetBytes is long ram ? $"{ram / 1024d / 1024:F0} МБ" : "—")}";
    }

    private void FilterChanged(object sender, RoutedEventArgs e) { RefreshCategories(); RefreshStats(); }
    private void CategoriesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        _category = (Categories.SelectedItem as Choice<string>)?.Value ?? "";
        RefreshStats();
    }
    private void StatSelected(object sender, SelectionChangedEventArgs e) { if (!_refreshing) ShowDetail(); }
    private void SearchChanged(object sender, TextChangedEventArgs e) { if (StatsList is not null) RefreshStats(); }
    private void Diagnostics_Click(object sender, RoutedEventArgs e) => SaveTrace?.Invoke();

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = ExileCore.App.Services.Dialogs.Text("JSON (*.json)|*.json|Текст (*.txt)|*.txt"), FileName = "ExileDock-Calcs.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            WriteReport(dialog.FileName, dialog.FilterIndex == 2);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status.Text = ex.Message;
        }
    }

    internal void WriteReport(string path, bool text)
    {
        var snapshot = _snapshot ?? throw new InvalidOperationException("Нет актуального снимка расчёта.");
        var body = text ? ReportText() : JsonSerializer.Serialize(new
        {
            SelectedActor = _actor, SelectedRow = _selectedId, Snapshot = snapshot
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? body : Services.Dialogs.Text(body));
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        try { System.Windows.Clipboard.SetText(Services.Dialogs.Text(ReportText())); }
        catch (System.Runtime.InteropServices.ExternalException ex) { Status.Text = ex.Message; }
    }

    private string ReportText()
    {
        var text = new StringBuilder(DiagnosticText.Text).AppendLine().AppendLine(Summary.Text).AppendLine();
        foreach (var stat in StatsList.Items.OfType<Stat>()) text.AppendLine($"{stat.Category}\t{stat.Label}\t{stat.Value}");
        text.AppendLine();
        foreach (var element in DetailPanel.Children)
        {
            if (element is TextBlock line) text.AppendLine(line.Text);
            if (element is DataGrid table)
            {
                var columns = table.Columns.Select(c => (string)c.Header).ToArray();
                text.AppendLine(string.Join("\t", columns));
                foreach (var row in table.Items.OfType<TableRow>()) text.AppendLine(string.Join("\t", row.Cells.Values));
            }
        }
        return text.ToString();
    }

    private string Label(string value)
    {
        var word = Clean(value);
        return OriginalNames?.IsChecked == true || ExileCore.Core.Localization.UiLanguage.IsEnglish ? word : Russian.GetValueOrDefault(word.TrimEnd(':'), word);
    }

    // A value that lists skills ("Frost Bomb, Trinity") is shown with the game's names; any other value stays as it is.
    private string Names(string value)
    {
        if (OriginalNames?.IsChecked == true || value.Length == 0) return value;
        var parts = value.Split(", ");
        var game = Services.GameLocalization.Text;
        return parts.All(part => game.Find(ExileCore.Core.Localization.GameKind.Gem, part) is not null)
            ? string.Join(", ", parts.Select(Services.GameNames.Skill)) : value;
    }

    private static string GroupName(PobGroup group) =>
        (string.IsNullOrWhiteSpace(group.Name) || int.TryParse(group.Name, out _)) && group.Variants.Count > 0
            ? string.Join(", ", group.Variants.Select(v => Services.GameNames.Skill(Clean(v.Name))).Distinct()) : Services.GameNames.Skill(Clean(group.Name));
    private static string Number(Dictionary<string, JsonElement> outputs, string key)
        => outputs.TryGetValue(key, out var value) ? CalcsDisplay.Text(value) : "—";

    private static void AddText(Panel panel, string message, bool muted = false, bool heading = false)
    {
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap,
            Foreground = muted ? Palette.Brush(Palette.TextSecondary) : heading ? Palette.Brush(Palette.AccentGold) : Palette.Brush(Palette.TextPrimary),
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal, FontSize = heading ? 15 : 12,
            Margin = new Thickness(0, heading ? 6 : 2, 0, heading ? 4 : 2) });
    }

    private static string Clean(string? value) => value is null ? "" : Regex.Replace(value, @"\^(?:x[\dA-Fa-f]{6}|[0-9])", "");
}
