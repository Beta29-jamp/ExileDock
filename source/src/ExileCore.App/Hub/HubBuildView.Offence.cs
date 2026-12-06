using ExileCore.App.Services;
using System.Globalization;
using ExileCore.App.Theme;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Xml.Linq;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Brushes = System.Windows.Media.Brushes;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace ExileCore.App.Hub;

public partial class HubBuildView
{
    private PobCalculation? _offence;
    private CalculationTrace? _lastTrace;
    private long _calculationRevision;
    private bool _diagnosticsOpen;
    private int _offenceControlRefresh;

    private sealed record Choice<T>(T Value, string Name);
    internal sealed record CalculationTrace(long Revision, string RequestId, string XmlHash, string Xml,
        string? Raw, PobCalculation? Parsed, Dictionary<string, string>? Displayed, double Milliseconds, string? Error);
    internal CalculationTrace? LastTrace => _lastTrace;

    private static readonly (string Key, string Label)[] OffensiveStats =
    [
        ("CombinedDPS", "Совокупный DPS умения"), ("FullDPS", "Full DPS билда"),
        ("AverageHit", "Средний удар"), ("TotalDPS", "DPS от попаданий"),
        ("TotalDotDPS", "Урон со временем / сек"), ("HitChance", "Шанс попадания, %"),
        ("CritChance", "Шанс крита, %"), ("CritMultiplier", "Множитель крита, ×"),
        ("SkillTriggerRate", "Срабатываний / сек")
    ];

    private void SkillText_LostFocus(object sender, RoutedEventArgs e) => SkillsEdited();

    private void SkillText_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        SkillsEdited();
    }

    private void RefreshResolvedOffenceControls()
    {
        var revision = ++_offenceControlRefresh;
        if (!OffenceSelection.IsKeyboardFocusWithin || System.Windows.Input.Keyboard.FocusedElement is not TextBox field)
        {
            RefreshOffenceControls();
            return;
        }
        field.LostKeyboardFocus += RefreshAfterEdit;
        void RefreshAfterEdit(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        {
            field.LostKeyboardFocus -= RefreshAfterEdit;
            Dispatcher.InvokeAsync(() =>
            {
                if (revision == _offenceControlRefresh && _calculation is null) RefreshOffenceControls();
            });
        }
    }

    private void SkillsEdited(bool rebuild = true)
    {
        if (_binding || _current is null) return;
        if (rebuild) RefreshOffenceControls();
        _store.QueueSave();
        UpdateCounts();
        QueueCalculation();
    }

    private void RefreshOffenceControls()
    {
        OffenceSelection.Children.Clear();
        if (_current is not { } build) return;
        var set = PobOffence.Current(build);
        var metadata = _offence?.SkillSet == build.ActiveSkillSet ? _offence.Groups : null;
        var groups = build.Skills.Where(g => g.SourceXml is not null || !string.IsNullOrWhiteSpace(g.Gems)).ToList();
        AddHeading(OffenceSelection, "Основное умение");
        AddChoice(OffenceSelection, "Набор умений", build.SkillSets.Select(s => new Choice<int>(s.Id, s.Title ?? $"Набор {s.Id}")),
            build.ActiveSkillSet, id =>
            {
                PobOffence.Switch(build, id);
                _offence = null;
                SkillList.ItemsSource = build.Skills;
                SkillsEdited();
            });
        AddChoice(OffenceSelection, "Набор экипировки", HubPob.ItemSets(build).Select(s => new Choice<string>(s.Id, s.Title)),
            build.ActiveItemSet ?? HubPob.ItemSets(build).FirstOrDefault().Id ?? "1", id =>
            {
                HubPob.SwitchItemSet(build, id);
                EquipmentChanged();
                RefreshOffenceControls();
            });
        AddChoice(OffenceSelection, "Комплект оружия", new[] { new Choice<int>(1, "Комплект I"), new Choice<int>(2, "Комплект II") },
            build.ActiveGearSet, SelectWeaponSet);

        var main = groups.Find(g => g.Id == set.MainGroupId)
            ?? groups.FirstOrDefault(g => HasFlag(PobOffence.Group(g), "enabled", "active"));
        var groupRows = groups.Select((group, i) =>
        {
            var state = PobOffence.Group(group);
            var resolved = metadata?.ElementAtOrDefault(i);
            // The calculation's skill names are shown in the game's words; a label the user typed stays as typed.
            var name = resolved?.Name is { } calculated ? (calculated == group.Label ? calculated : GameNames.Skill(calculated))
                : string.IsNullOrWhiteSpace(group.Label) ? GameNames.GemList(group.Gems) : group.Label;
            if (resolved is { Variants.Count: > 0 } && (string.IsNullOrWhiteSpace(name) || int.TryParse(name, out _)))
                name = string.Join(", ", resolved.Variants.Select(v => GameNames.Skill(v.Name)).Distinct());
            var suffix = !HasFlag(state, "enabled", "active") ? " · выключена" :
                resolved?.SlotEnabled == false ? " · другой комплект оружия" : "";
            return new Choice<string>(group.Id, $"{i + 1}. {name}{suffix}");
        }).ToList();
        AddChoice(OffenceSelection, "Группа", groupRows, main?.Id ?? "", id =>
        {
            set.MainGroupId = id;
            SkillsEdited();
        });
        if (main is not null)
        {
            var xml = PobOffence.Group(main);
            var resolved = metadata?.ElementAtOrDefault(groups.IndexOf(main));
            var activeIndex = Math.Max(1, PobOffence.Number(xml, "mainActiveSkill", 1));
            var available = resolved?.Variants ?? [];
            var variant = available.ElementAtOrDefault(Math.Min(activeIndex, available.Count) - 1);
            if (available.Count > 0)
                AddChoice(OffenceSelection, "Активный вариант", available.Select((v, i) => new Choice<int>(i + 1, GameNames.Skill(v.Name))),
                    Math.Min(activeIndex, available.Count), i => Update("mainActiveSkill", i));
            var flags = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            OffenceSelection.Children.Add(flags);
            AddCheck(flags, "Группа включена", HasFlag(xml, "enabled", "active"), value =>
            {
                xml.Attribute("active")?.Remove();
                if (!value) set.MainGroupId = null;
                Update("enabled", value);
            });
            AddCheck(flags, "Учитывать в Full DPS", HasFlag(xml, "includeInFullDPS"), value => Update("includeInFullDPS", value));
            AddNumber(OffenceSelection, "Число экземпляров для Full DPS", (string?)xml.Attribute("groupCount"), 1, 999, value => Update("groupCount", value));

            if (variant?.GemIndex is int gemIndex && xml.Elements("Gem").ElementAtOrDefault(gemIndex - 1) is { } activeGem)
            {
                if (variant.StatSets.Count > 1 && variant.GrantedEffect is { } effect)
                {
                    var statIndex = activeGem.Elements("StatSetIndex").FirstOrDefault(e => (string?)e.Attribute("grantedEffect") == effect);
                    AddChoice(OffenceSelection, "Набор эффектов", variant.StatSets.Select((v, i) => new Choice<int>(i + 1, GameNames.Skill(v))),
                        PobOffence.Number(statIndex, "index", PobOffence.Number(activeGem, "statSetIndex", 1)), i =>
                        {
                            statIndex ??= new XElement("StatSetIndex", new XAttribute("grantedEffect", effect));
                            if (statIndex.Parent is null) activeGem.Add(statIndex);
                            UpdateGem(statIndex, "index", i);
                        });
                }
                var part = PobOffence.Number(activeGem, "skillPart", 1);
                if (variant.Parts.Count > 1)
                    AddChoice(OffenceSelection, "Часть умения", variant.Parts.Select((v, i) => new Choice<int>(i + 1, v.Name)),
                        part, i => UpdateGem(activeGem, "skillPart", i));
                if (variant.MultiStage || variant.Parts.ElementAtOrDefault(part - 1)?.Stages == true)
                    AddNumber(OffenceSelection, "Стадии", (string?)activeGem.Attribute("skillStageCount"), 1, 999,
                        n => UpdateGem(activeGem, "skillStageCount", n));
            }

            var gemEditor = new Expander { Header = "Уровни, качество и состояние камней", Margin = new Thickness(0, 8, 0, 0) };
            OffenceSelection.Children.Add(gemEditor);
            var gemPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            gemEditor.Content = gemPanel;
            foreach (var gem in xml.Elements("Gem"))
            {
                var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
                gemPanel.Children.Add(row);
                AddCheck(row, GameNames.Gem(PobOffence.GemName(gem)), (string?)gem.Attribute("enabled") != "false",
                    value => UpdateGem(gem, "enabled", value, false));
                AddNumber(row, "Уровень", (string?)gem.Attribute("level"), 1, 100, n => UpdateGem(gem, "level", n, false));
                AddNumber(row, "Качество", (string?)gem.Attribute("quality"), 0, 100, n => UpdateGem(gem, "quality", n ?? 0, false));
            }

            void Update(string key, object? value) => UpdateGem(xml, key, value);
            void UpdateGem(XElement target, string key, object? value, bool rebuild = true)
            {
                target.SetAttributeValue(key, key == "level" ? value ?? 1 : value);
                PobOffence.UpdateGroup(main, xml);
                SkillsEdited(rebuild);
            }
        }
        RefreshCombatOptions(build);
        if (ConfigurationTab.IsChecked == true && !ConfigEditor.IsKeyboardFocusWithin) RefreshStandaloneConfiguration(build);
    }

    private void RefreshStandaloneConfiguration(HubBuild build)
    {
        ConfigEditor.Children.Clear();
        if (_offence?.ConfigOptions is not { Count: > 0 })
            AddNote(ConfigEditor, "Ожидание расчёта PoB2 или выбора билда.");
        RefreshCombatOptions(build, ConfigEditor);
    }

    private void RefreshCombatOptions(HubBuild build, System.Windows.Controls.Panel? destination = null)
    {
        if (_offence?.ConfigOptions is not { Count: > 0 } options) return;
        var expander = new Expander { Header = "Условия боя PoB2", Margin = new Thickness(0, 8, 0, 0),
            IsExpanded = destination is not null };
        (destination ?? OffenceSelection).Children.Add(expander);
        var fields = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        expander.Content = fields;
        var config = build.CombatConfigXml is { } xml ? XElement.Parse(xml) : new XElement("Config");
        // On the Configuration page options are settings rows: name on the left, control on the right.
        _rowLayout = destination is not null;
        var sets = config.Elements("ConfigSet").ToList();
        var activeId = PobOffence.Number(config, "activeConfigSet", 1);
        if (sets.Count > 1)
            AddChoice(fields, "Набор условий", sets.Select(s => new Choice<int>(PobOffence.Number(s, "id", 1),
                (string?)s.Attribute("title") ?? "Набор")), activeId, id =>
            {
                config.SetAttributeValue("activeConfigSet", id);
                StoreConfig();
            });
        var active = sets.FirstOrDefault(s => PobOffence.Number(s, "id", 1) == activeId) ?? sets.FirstOrDefault() ?? config;
        foreach (var option in options)
        {
            var first = fields.Children.Count;
            var input = active.Elements("Input").FirstOrDefault(e => (string?)e.Attribute("name") == option.Key);
            var caption = ConfigText.Option(option.Key, StripColour(option.Name));
            if (option.Type is "count" or "integer")
                AddNumber(fields, caption, (string?)input?.Attribute("number"), option.Key == "enemyLevel" ? 1 : option.Type == "count" ? 0 : -200,
                    option.Key == "enemyLevel" ? 85 : 200, value => SetInput(option.Key, "number", value));
            else if (option.Type == "check")
                AddCheck(fields, caption, (string?)input?.Attribute("boolean") == "true", value => SetInput(option.Key, "boolean", value));
            else if (option.Type == "list")
                AddChoice(fields, caption, new[] { new Choice<string>("", "По умолчанию") }
                    .Concat(option.Choices.Select(c => new Choice<string>(c.Value, ConfigText.Choice(StripColour(c.Label))))),
                    (string?)input?.Attribute("string") ?? "", value => SetInput(option.Key, "string", value.Length == 0 ? null : value));
            foreach (var created in fields.Children.OfType<FrameworkElement>().Skip(first))
            {
                // The search matches the key and the original caption as well as the shown one.
                created.Uid = option.Key + " " + StripColour(option.Name);
                if (caption != StripColour(option.Name)) created.ToolTip = StripColour(option.Name);
            }
            // Configuration page: a «?» only for PoB2 options with a verified explanation in the help content.
            if (_rowLayout && Help.HelpContent.Instance.Topic("Config." + option.Key) is not null &&
                fields.Children.OfType<FrameworkElement>().Skip(first).SelectMany(e => e is Panel p ? p.Children.OfType<TextBlock>() : [])
                    .FirstOrDefault() is { } label)
                label.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new Help.HelpIcon { Topic = "Config." + option.Key })
                    { BaselineAlignment = BaselineAlignment.Center });
        }
        _rowLayout = false;
        if (destination is not null) FilterConfiguration();

        void SetInput(string key, string category, object? value)
        {
            active.Elements("Input").Where(e => (string?)e.Attribute("name") == key).Remove();
            if (value is not null)
                active.Add(new XElement("Input", new XAttribute("name", key), new XAttribute(category, value)));
            StoreConfig();
        }
        void StoreConfig()
        {
            build.CombatConfigXml = config.ToString(SaveOptions.DisableFormatting);
            SkillsEdited(false);
        }
    }

    private Dictionary<string, string> ShowOffence(PobCalculation? result, string? status = null)
    {
        var displayed = new Dictionary<string, string>(StringComparer.Ordinal);
        OffenceOutput.Children.Clear();
        AddHeading(OffenceOutput, "Наступление");
        if (!string.IsNullOrEmpty(result?.SkillName)) AddNote(OffenceOutput, GameNames.Skill(result.SkillName));
        if (status is not null) AddNote(OffenceOutput, status);
        if (result?.Stats is { } stats)
        {
            var grid = new StackPanel();
            OffenceOutput.Children.Add(grid);
            foreach (var (key, label) in OffensiveStats)
            {
                if (stats.FirstOrDefault(s => s.Name == key)?.Value is not { } number)
                {
                    if (key is "CombinedDPS" or "FullDPS") AddRow(grid, label, "—");
                    continue;
                }
                if (key is "AverageHit" or "TotalDPS" && !result.Attack && !result.Spell && number == "0") continue;
                if (key is "HitChance" && !result.Attack) continue;
                displayed[key] = Format(number);
                AddRow(grid, label, Display(number));
            }
            if (stats.FirstOrDefault(s => s.Name == "Speed")?.Value is { } speed &&
                (result.Attack || result.Spell) && !result.Triggered)
            {
                displayed["Speed"] = Format(speed);
                AddRow(grid, result.Attack ? "Атак / сек" : "Чар / сек", Display(speed));
            }
            if (result.TriggerSource is { } source) AddNote(OffenceOutput, "Источник срабатывания · " + source);
            if (result.Warning is { } warning && warning != result.TriggerSource) AddNote(OffenceOutput, StripColour(warning));
            if (result.Triggered && !displayed.ContainsKey("SkillTriggerRate"))
                AddNote(OffenceOutput, "Для срабатывающего умения PoB2 не вернул частоту в текущих условиях.");
            if (result.Minion.ValueKind == JsonValueKind.Object && result.Minion.TryGetProperty("CombinedDPS", out var minionDps) &&
                minionDps.ValueKind == JsonValueKind.Number)
            {
                displayed["Minion.CombinedDPS"] = Format(minionDps.GetRawText());
                AddNote(OffenceOutput, "Совокупный DPS приспешника · " + displayed["Minion.CombinedDPS"]);
            }
            if (displayed.GetValueOrDefault("CombinedDPS") == "0")
                AddNote(OffenceOutput, "PoB2 вернул нулевой урон для выбранного умения и текущих условий.");
        }
        var diagnostic = new Expander { Header = "Диагностика PoB2", IsExpanded = _diagnosticsOpen, Margin = new Thickness(0, 6, 0, 0) };
        diagnostic.Expanded += (_, _) => _diagnosticsOpen = true;
        diagnostic.Collapsed += (_, _) => _diagnosticsOpen = false;
        var debug = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        diagnostic.Content = debug;
        if (_lastTrace is { } trace)
        {
            var parsed = trace.Parsed;
            AddNote(debug, $"PoB2 0.23.1 · {parsed?.LuaJit ?? "—"} · ревизия {trace.Revision} · {trace.Milliseconds:F0} мс");
            AddNote(debug, $"Запрос {trace.RequestId} · SHA-256 отправленного XML {trace.XmlHash}");
            AddNote(debug, $"Группа {parsed?.MainGroup} · набор умений {parsed?.SkillSet} · набор предметов {parsed?.ItemSet} · оружие {parsed?.WeaponSet} · дерево {parsed?.TreeSpec} · узлы {parsed?.NodeCount}");
            if (parsed?.Stats is { } values)
                AddNote(debug, string.Join(" · ", values.Where(s => s.Name is "CombinedDPS" or "TotalDPS" or "FullDPS").Select(s => s.Name + "=" + s.Value)));
            if (trace.Error is not null) AddNote(debug, trace.Error);
            AddNote(debug, "Файл включает XML без заметок и метаданных импорта, ответ LuaJIT и показатели интерфейса.");
            var export = new Button { Content = "Сохранить диагностику…", HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Padding = new Thickness(8, 4, 8, 4) };
            export.Click += (_, _) =>
            {
                if (_lastTrace is { } latest) SaveCalculationTrace(latest);
            };
            debug.Children.Add(export);
        }
        OffenceOutput.Children.Add(diagnostic);
        return displayed;
    }

    private static void SaveCalculationTrace(CalculationTrace trace)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = ExileCore.App.Services.Dialogs.Text("Диагностика PoB2 (*.json)|*.json"), FileName = "ExileDock-PoB2-diagnostics.json" };
        if (dialog.ShowDialog() != true) return;
        var xml = XElement.Parse(trace.Xml);
        xml.Elements("Notes").Remove();
        xml.Elements("Import").Remove();
        xml.Element("Build")?.Attribute("name")?.Remove();
        foreach (var name in xml.Descendants().Attributes().Where(a => a.Name.LocalName is "accountName" or "characterName" or "accountToken"))
            name.Remove();
        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(trace with { Xml = xml.ToString() },
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (IOException ex)
        {
            ExileCore.App.Services.Dialogs.Show(ex.Message, "ExileDock");
        }
    }

    private static bool HasFlag(XElement element, params string[] names)
        => names.Any(name => (string?)element.Attribute(name) == "true");

    private static string StripColour(string text) => Regex.Replace(text, @"\^(?:x[0-9A-Fa-f]{6}|[0-9])", "");
    private static string Format(string value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        ? number.ToString("G10", CultureInfo.CurrentCulture) : value;

    private static void AddHeading(Panel panel, string value)
    {
        var heading = new TextBlock { Text = value };
        heading.SetResourceReference(StyleProperty, "Heading");
        panel.Children.Add(heading);
    }

    private static void AddNote(Panel panel, string value) => panel.Children.Add(new TextBlock
    {
        Text = value, Foreground = Palette.Brush(Palette.TextSecondary), FontSize = 12, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 10, 4)
    });

    /// <summary>A table row: label on the left, the PoB2 value right-aligned.</summary>
    private static void AddRow(Panel panel, string label, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(StyleProperty, "RowLabel");
        name.Foreground = Palette.Brush(Palette.TextSecondary);
        var number = new TextBlock { Text = value };
        number.SetResourceReference(StyleProperty, "RowValue");
        Grid.SetColumn(number, 1);
        row.Children.Add(name);
        row.Children.Add(number);
        panel.Children.Add(row);
    }

    [ThreadStatic] private static bool _rowLayout;

    /// <summary>A settings row: the option name on the left, its control right-aligned.</summary>
    private static Panel Row(Panel panel, string label, double controlWidth)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3), MinHeight = 30 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(controlWidth) });
        row.Children.Add(new TextBlock { Text = StripColour(label), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0) });
        panel.Children.Add(row);
        return row;
    }

    private void AddChoice<T>(Panel panel, string label, IEnumerable<Choice<T>> values, T selected, Action<T> commit)
    {
        var choices = values.ToList();
        if (choices.Count == 0) return;
        var target = panel;
        if (_rowLayout) target = Row(panel, label, 260);
        else AddNote(panel, label);
        var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(Choice<T>.Name),
            SelectedItem = choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, selected)),
            Margin = new Thickness(0, 0, 0, 4), MinHeight = 26 };
        combo.SetResourceReference(FrameworkElement.StyleProperty, "OffenceCombo");
        System.Windows.Automation.AutomationProperties.SetName(combo, label);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is Choice<T> item) commit(item.Value);
        };
        if (_rowLayout)
        {
            combo.Margin = new Thickness(0);
            Grid.SetColumn(combo, 1);
        }
        target.Children.Add(combo);
    }

    private static void AddCheck(Panel panel, string label, bool selected, Action<bool> commit)
    {
        var field = new CheckBox { Content = label, IsChecked = selected, Margin = new Thickness(0, 4, 12, 4) };
        field.Click += (_, _) => commit(field.IsChecked == true);
        panel.Children.Add(field);
    }

    private static void AddNumber(Panel panel, string label, string? value, int min, int max, Action<int?> commit)
    {
        Panel row;
        if (_rowLayout) row = Row(panel, label, 100);
        else
        {
            row = new WrapPanel { Margin = new Thickness(0, 2, 12, 2) };
            AddNote(row, label);
        }
        var box = new TextBox { Text = value ?? "", Width = _rowLayout ? 100 : 62, MinHeight = 24,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right, HorizontalContentAlignment = System.Windows.HorizontalAlignment.Right };
        if (_rowLayout) Grid.SetColumn(box, 1);
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        box.LostKeyboardFocus += (_, _) =>
        {
            var entered = box.Text.Trim();
            if (entered == (value ?? "")) return;
            if (entered.Length == 0) commit(null);
            else if (int.TryParse(entered, out var number) && number >= min && number <= max) commit(number);
            else { box.Text = value ?? ""; return; }
            value = entered;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) box.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        };
        row.Children.Add(box);
        if (!_rowLayout) panel.Children.Add(row);
    }
}
