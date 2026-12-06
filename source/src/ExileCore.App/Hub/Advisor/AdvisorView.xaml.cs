using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExileCore.App.Theme;
using ExileCore.Core;
using ExileCore.Core.Advisor;
using ExileCore.Core.Gear;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Panel = System.Windows.Controls.Panel;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

/// <summary>The advisor tab. It shows calculated results and asks before anything changes the build.</summary>
public partial class AdvisorView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private sealed record Row(string Title, string Subtitle, string Badge, string Colour, object? Tag = null);
    private sealed record Option(string Id, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record PlanTag(Roadmap Plan, RoadmapStep? Step);

    private const string Normal = Palette.TextPrimary, Gold = Palette.AccentGold, Red = Palette.Danger, Amber = Palette.AccentGoldLight, Muted = Palette.TextSecondary,
        Green = Palette.Success;

    private static readonly (string Id, string Label)[] SectionList =
    [
        ("overview", "Обзор"), ("problems", "Проблемы"), ("offence", "Урон"), ("defence", "Защита"),
        ("skills", "Умения"), ("passives", "Пассивы"), ("equipment", "Экипировка"), ("config", "Настройки боя"),
        ("plan", "План развития"), ("history", "История")
    ];

    // UI 2.0: three groups instead of ten tabs; the detailed sections stay one click away inside their group.
    private static readonly (string Label, string[] Sections)[] SectionGroups =
    [
        ("Обзор и проблемы", ["overview", "problems"]),
        ("Рекомендации и анализ", ["offence", "defence", "skills", "passives", "equipment", "config"]),
        ("План развития", ["plan"]),
        ("История", ["history"])
    ];

    private BuildComparisonService? _service;
    private ImmutableBuild? _basis;
    private string? _buildId;
    private AdvisorRecord? _record;
    private CancellationTokenSource? _active;
    private CancellationTokenSource? _preview;
    private OptimizerComparison? _comparison;
    private string? _comparisonKey;
    private string _section = "overview";

    internal Func<IReadOnlyList<(string League, SmartTradeListing Listing)>>? TradeCandidates;
    internal Func<IReadOnlyList<SmartTradeRate>>? Rates;
    internal Func<string>? League;
    internal Func<HubTreeData?>? Tree;
    /// <summary>Applies a previewed change after confirmation; returns why it was not applied, or null.</summary>
    internal Func<AdvisorCommit, Task<string?>>? Commit;
    internal Action<OptimizerComparison>? SaveVariant;
    internal Action<OptimizerComparison>? ShowTree;
    internal Action<string>? OpenTab;
    internal string HistoryFile { get; set; } = AdvisorHistory.File;
    private static string LibraryFile => Path.Combine(AppPaths.DataDir, "smart-trade-library.json");

    internal AdvisorRecord? Record => _record;
    internal bool Busy => _active is not null;
    internal bool PreviewBusy => _preview is not null;
    internal OptimizerComparison? Comparison => _comparison;
    internal string? LastError { get; private set; }

    public AdvisorView()
    {
        InitializeComponent();
        LocalizeDefaults();
        foreach (var box in new[] { Mode, DpsMetric, ScenarioBoss }) box.SetResourceReference(StyleProperty, "OffenceCombo");
        Mode.ItemsSource = new Option[]
        {
            new("Quick", "Быстрый · до 340 расчётов"), new("Balanced", "Сбалансированный · до 900"),
            new("Deep", "Глубокий · до 2400")
        };
        Mode.SelectedIndex = 0;
        DpsMetric.ItemsSource = new[] { "CombinedDPS", "FullDPS", "TotalDPS", "TotalDotDPS", "AverageHit" };
        DpsMetric.SelectedIndex = 0;
        ScenarioBoss.ItemsSource = new Option[]
        {
            new("", "Как в билде"), new("None", "Boss: None"), new("Boss", "Boss: Boss"), new("Pinnacle", "Boss: Pinnacle")
        };
        ScenarioBoss.SelectedIndex = 0;
        foreach (var (label, ids) in SectionGroups)
        {
            var button = new RadioButton { Content = label, Tag = ids[0], GroupName = "AdvisorGroup", Margin = new(0, 0, 4, 4) };
            button.SetResourceReference(StyleProperty, "Segment");
            button.IsChecked = ids.Contains(_section);
            button.Checked += (_, _) =>
            {
                if (!ids.Contains(_section)) Show(ids[0]);
            };
            Sections.Children.Add(button);
        }
        ShowSubSections();
        Render();
    }

    internal void Setup(BuildComparisonService service) => _service = service;

    internal void SetBaseline(ImmutableBuild? basis, string? context = null)
    {
        if (basis is not null && basis.BuildId != _buildId)
        {
            _buildId = basis.BuildId;
            Stop();
            _record = null;
            ClearPreview();
            Status.Text = "Анализ не запускался.";
            Progress.Value = 0;
            PointHint.Text = "";
            ShowDetail(null);
        }
        _basis = basis;
        Context.Text = basis is null ? "Ожидание расчёта выбранного билда PoB2."
            : $"{basis.Name} · {context} · состояние {basis.Hash[..8]}";
        RunButton.IsEnabled = basis is not null && _active is null;
        Render();
    }

    internal void Stop()
    {
        _active?.Cancel();
        _preview?.Cancel();
    }

    /// <summary>Reasons why the shown analysis does not describe the current build.</summary>
    private IReadOnlyList<string> Staleness() => _record is null || _basis is null ? []
        : _record.Staleness(_basis.Hash, PobAdvisorEvaluator.Runtime, PobAdvisorEvaluator.DataVersion, DateTimeOffset.Now);

    // ---- Running the analysis ----

    private async void Run_Click(object sender, RoutedEventArgs e) => await RunAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e) => _active?.Cancel();

    internal async Task RunAsync()
    {
        if (_service is not { } service || _basis is not { } basis)
        {
            Status.Text = "Дождитесь расчёта выбранного билда.";
            return;
        }
        _active?.Cancel();
        ClearPreview();
        using var session = new CancellationTokenSource();
        _active = session;
        LastError = null;
        RunButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        var shown = DateTime.MinValue;
        try
        {
            var goals = ReadGoals();
            var settings = AdvisorSettings.For(Enum.Parse<AdvisorMode>(((Option)Mode.SelectedItem).Id));
            var constrained = GearConstraints.Safe(goals.Floors).Select(f => f.Metric)
                .Concat(GearConstraints.Safe(goals.Ceilings).Select(c => c.Metric))
                .Concat(GearConstraints.Safe(goals.Retain).Select(r => r.Metric)).ToArray();
            var evaluator = new PobAdvisorEvaluator(service, basis, constrained);
            Status.Text = "PoB2 читает билд…";
            Progress.IsIndeterminate = false;
            Progress.Value = 0;
            var facts = await evaluator.FactsAsync(session.Token);
            if (facts.Profile.Progress is { } points)
                PointHint.Text = $"По PoB2: использовано {points.Used} из {points.Maximum} (на 100 уровне), восхождения " +
                    $"{points.Ascendancy} из {points.AscendancyMaximum}. Сколько свободно сейчас, зависит от заданий.";
            var equipment = await EquipmentAsync(service, basis, goals, session.Token);
            var request = new AnalysisRequest(facts, goals, settings, equipment.Candidates)
            {
                LockedSupports = LockedSupportIds(facts), LockedNodes = Numbers(LockedNodes.Text),
                LockedSlots = Words(LockedSlots.Text).ToHashSet(StringComparer.OrdinalIgnoreCase),
                UserScenarios = Scenario(facts), DataVersion = PobAdvisorEvaluator.DataVersion
            };
            var progress = new Progress<AnalysisUpdate>(update =>
            {
                if (!ReferenceEquals(_active, session)) return;
                var p = update.Progress;
                Status.Text = $"{p.Stage} · {p.Done}/{p.Total}\nРасчётов {p.Used} из {p.Limit} · {p.Elapsed:mm\\:ss}";
                // Real counters only: the bar is the share of the calculation limit already spent.
                Progress.Value = p.Limit == 0 ? 0 : (double)p.Used / p.Limit;
                if (DateTime.UtcNow - shown < TimeSpan.FromSeconds(1)) return;
                shown = DateTime.UtcNow;
                Adopt(AdvisorRecord.From(update.Report, basis.BuildId, basis.Name, PobAdvisorEvaluator.DataVersion));
            });
            var engine = new AdvisorEngine(evaluator, evaluator);
            var report = await Task.Run(() => engine.RunAsync(request, progress, session.Token), CancellationToken.None);
            if (!ReferenceEquals(_active, session) || _buildId != basis.BuildId) return;
            _active = null;
            var record = AdvisorRecord.From(report, basis.BuildId, basis.Name, PobAdvisorEvaluator.DataVersion);
            if (equipment.Problems.Count > 0) record = record with { Notes = [.. record.Notes, .. equipment.Problems] };
            Adopt(record);
            var stats = report.Stats!;
            Status.Text = (stats.Cancelled ? "Отменено. Показаны готовые результаты." : "Готово.") +
                $"\nРасчётов {stats.Calculations} · {stats.Seconds:0} с · рекомендаций {record.Recommendations.Count}";
            Progress.Value = 1;
            // The results stay on screen even when the history cannot be written.
            try { AdvisorHistory.Save(HistoryFile, record); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastError = ex.Message;
                Status.Text += "\nВ историю не сохранено: " + ex.Message;
            }
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { Status.Text = "Анализ отменён."; }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Status.Text = "Анализ не выполнен: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_active, session)) _active = null;
            if (_active is null)
            {
                CancelButton.IsEnabled = false;
                RunButton.IsEnabled = _basis is not null;
            }
            Render();
        }
    }

    private void Adopt(AdvisorRecord record)
    {
        _record = record;
        Render();
    }

    private async Task<(IReadOnlyList<GearCandidate> Candidates, IReadOnlyList<string> Problems)> EquipmentAsync(
        BuildComparisonService service, ImmutableBuild basis, AdvisorGoals goals, CancellationToken token)
    {
        var offers = new List<GearOffer>();
        if (UseSets.IsChecked == true)
            offers.AddRange(GearOptimizerSources.ItemSets(basis).Select(o => o with { Ownership = Ownership.Owned }));
        var league = League?.Invoke().Trim() ?? "";
        if (UseTrade.IsChecked == true)
        {
            offers.AddRange((TradeCandidates?.Invoke() ?? []).Select(c => new GearOffer(
                GearOptimizerSources.OfferId("Smart Trade " + c.League, c.Listing.Raw, c.Listing.Price), c.Listing.Raw,
                "Smart Trade", Ownership.ForSale, c.Listing.Price, c.League)));
            offers.AddRange(GearOptimizerSources.Library(LibraryFile));
        }
        offers = offers.GroupBy(o => o.Id).Select(g => g.First()).ToList();
        if (offers.Count == 0) return ([], []);
        var resolved = await GearOptimizerSources.ResolveAsync(new PobGearEvaluator(service, basis), offers,
            Rates?.Invoke() ?? [], league, GearOptimizerView.WeaponSet(basis), DateTimeOffset.UtcNow, token);
        var usable = resolved.Candidates.Where(c => c.PurchaseCost is decimal cost && cost <= goals.Budget - goals.Reserve)
            .ToArray();
        var problems = resolved.Problems.ToList();
        if (usable.Length < resolved.Candidates.Count)
            problems.Add($"Предметов без цены или дороже бюджета: {resolved.Candidates.Count - usable.Length}.");
        return (usable, problems);
    }

    internal AdvisorGoals ReadGoals()
    {
        var rules = GearRuleText.Parse(RuleLines.Text, PobAdvisorEvaluator.KnownMetrics.ToList());
        if (rules.Wishes.Count > 0) throw new FormatException("Пожелания «~» задаются в полях целей.");
        var weights = Weights.Text.Split([' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(w => Number(w)).ToArray();
        if (weights.Length != 4) throw new FormatException("Весов должно быть четыре.");
        var goals = new AdvisorGoals((string)DpsMetric.SelectedItem, Optional(GoalDps), Optional(GoalEhp),
            Optional(GoalLife), Optional(GoalShield), Optional(GoalResist), Optional(GoalChaos), Optional(GoalMaxHit),
            Optional(GoalHit), Sustain.IsChecked == true, weights[0], weights[1], weights[2], weights[3],
            [.. rules.Floors], [.. rules.Retain], KeepSkill.IsChecked == true, KeepRequirements.IsChecked == true,
            Whole(FreePoints), Whole(FreeAscendancy), Whole(MaxRespec), Whole(Sockets), (decimal)(Optional(Budget) ?? 0),
            (decimal)(Optional(Reserve) ?? 0), Lineage.IsChecked == true, LowerTiers.IsChecked == true)
        { Ceilings = [.. rules.Ceilings] };
        goals.Validate();
        return goals;

        static double? Optional(TextBox box) => box.Text.Trim().Length == 0 ? null : Number(box.Text);
        static int Whole(TextBox box)
        {
            var value = Optional(box) ?? 0;
            return value == Math.Floor(value) && Math.Abs(value) < 10000 ? (int)value
                : throw new FormatException($"Нужно целое число: «{box.Text}».");
        }
    }

    private static double Number(string text) =>
        double.TryParse(text.Trim().Replace(" ", "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture,
            out var value) && double.IsFinite(value) ? value : throw new FormatException($"Не число: «{text}».");

    private static IReadOnlyList<string> Words(string text) =>
        text.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static IReadOnlySet<int> Numbers(string text) => Words(text).Select(w => int.TryParse(w, out var id) ? id
        : throw new FormatException($"Номер узла — целое число: «{w}».")).ToHashSet();

    private IReadOnlySet<string> LockedSupportIds(BuildFacts facts)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in Words(LockedGems.Text))
        {
            var found = (facts.Profile.Main?.Gems ?? []).Where(g => g.Support && g.EffectId is not null &&
                g.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (found.Length == 0) throw new FormatException($"Камня поддержки «{name}» нет в основной группе.");
            foreach (var gem in found) result.Add(gem.EffectId!);
        }
        return result;
    }

    private IReadOnlyList<ScenarioDefinition> Scenario(BuildFacts facts)
    {
        var edits = new List<ConfigEdit>();
        foreach (var name in Words(ScenarioOff.Text))
        {
            var input = facts.Profile.Config?.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    c.Label.TrimEnd(':', '?', ' ').Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException($"В настройках боя билда нет настройки «{name}».");
            edits.Add(new(input.Name, Remove: true));
        }
        var boss = (ScenarioBoss.SelectedItem as Option)?.Id;
        if (!string.IsNullOrEmpty(boss))
        {
            edits.RemoveAll(e => e.Name == "enemyIsBoss");
            edits.Add(new("enemyIsBoss", boss));
        }
        return edits.Count == 0 ? [] :
        [
            new("Свой сценарий", string.Join(", ", edits.Select(e => e.Remove ? "без " + e.Name : $"{e.Name} = {e.Text}")),
                Modification.Configure([.. edits]))
        ];
    }

    // ---- Rendering ----

    internal void Show(string section)
    {
        _section = section;
        var group = SectionGroups.First(g => g.Sections.Contains(section));
        foreach (var button in Sections.Children.OfType<RadioButton>())
            if (Services.UiLocalizer.SourceOf(button, ContentControl.ContentProperty) == group.Label && button.IsChecked != true) button.IsChecked = true;
        ShowSubSections();
        Rows.SelectedItem = null;
        Render();
        ShowDetail(null);
    }

    // The default weights are written for the culture of the interface (0,5 or 0.5); an edited value is left alone.
    private void LocalizeDefaults()
    {
        if (Weights.Text.Trim() is "1 1 0,5 1" or "1 1 0.5 1")
            Weights.Text = "1 1 " + 0.5.ToString(CultureInfo.CurrentCulture) + " 1";
    }

    /// <summary>The open section and the selected row again, with the names of the game in the language that was just chosen.</summary>
    public void OnLanguageChanged()
    {
        LocalizeDefaults();
        if (Rows is null || _section is null) return;
        var selected = (Rows.SelectedItem as Row)?.Title;
        ShowSubSections();
        Render();
        if (selected is not null && Rows.Items.Cast<Row>().FirstOrDefault(r => r.Title == selected) is { } same) Rows.SelectedItem = same;
    }

    /// <summary>The detailed sections of the active group, as a quiet tab line under the group switch.</summary>
    private void ShowSubSections()
    {
        SubSections.Children.Clear();
        var group = SectionGroups.First(g => g.Sections.Contains(_section));
        SubSections.Visibility = group.Sections.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (group.Sections.Length < 2) return;
        foreach (var id in group.Sections)
        {
            var tab = new RadioButton
            {
                Content = SectionList.First(s => s.Id == id).Label, GroupName = "AdvisorSection", IsChecked = id == _section
            };
            tab.SetResourceReference(StyleProperty, "TabLine");
            tab.Checked += (_, _) =>
            {
                if (_section != id) Show(id);
            };
            SubSections.Children.Add(tab);
        }
    }

    internal int RowCount => Rows.Items.Count;
    internal IEnumerable<string> RowTitles => Rows.Items.Cast<Row>().Select(r => r.Title);

    internal bool SelectRow(Func<string, object?, bool> match)
    {
        var row = Rows.Items.Cast<Row>().FirstOrDefault(r => match(r.Title, r.Tag));
        if (row is null) return false;
        Rows.SelectedItem = row;
        Rows.ScrollIntoView(row);
        return true;
    }

    private void Render()
    {
        if (Rows is null) return;
        var selected = (Rows.SelectedItem as Row)?.Title;
        var rows = new List<Row>();
        SectionActions.Children.Clear();
        var stale = Staleness();
        StaleBanner.Visibility = stale.Count > 0 && _section != "history" ? Visibility.Visible : Visibility.Collapsed;
        StaleText.Text = "Анализ устарел: " + string.Join(" ", stale) + " Выполните его заново, чтобы применять изменения.";
        if (_section == "history") History(rows);
        else if (_record is not { } record)
            rows.Add(new("Анализ ещё не выполнен", "Задайте цели слева и нажмите «Анализировать». Билд не изменяется.", "", Muted));
        else
        {
            switch (_section)
            {
                case "overview": Overview(record, rows); break;
                case "problems": Issues(record, rows, _ => true, "Проблемы по доступным данным не найдены."); break;
                case "offence": Offence(record, rows); break;
                case "defence": Defence(record, rows); break;
                case "skills":
                    foreach (var line in record.Supports) rows.Add(new(line, "", "", Muted));
                    Issues(record, rows, i => i.Category == IssueCategory.Skills);
                    Advice(record, rows, r => r.Change.Gems.Length > 0);
                    Trials(record, rows, TrialSections.Skills);
                    break;
                case "passives":
                    if (record.Points is { } p)
                        rows.Add(new($"Очки: {p.Used} из {p.Maximum}, восхождения {p.Ascendancy} из {p.AscendancyMaximum}",
                            $"Оценка PoB2 требуемого уровня: {p.RequiredLevel}. Сколько очков свободно сейчас, зависит от заданий.", "", Muted));
                    Issues(record, rows, i => i.Category is IssueCategory.Passives or IssueCategory.Attributes);
                    Advice(record, rows, r => r.Change.Nodes.Length + r.Change.RemoveNodes.Length > 0);
                    Trials(record, rows, TrialSections.Passives);
                    break;
                case "equipment":
                    Action(SectionActions, "Умный поиск", () => OpenTab?.Invoke("smart-trade"));
                    Action(SectionActions, "Smart Craft", () => OpenTab?.Invoke("craft"));
                    Action(SectionActions, "Gear Optimizer", () => OpenTab?.Invoke("gear-optimizer"));
                    Issues(record, rows, i => i.Category == IssueCategory.Equipment);
                    Advice(record, rows, r => r.Change.Equipment.Length > 0);
                    Trials(record, rows, TrialSections.Equipment);
                    if (!record.Trials.Any(t => t.Section == TrialSections.Equipment))
                        rows.Add(new("Предметы не рассчитывались", "Включите источники экипировки слева, или найдите предметы в Smart Trade " +
                            "и Smart Craft. Крафт не считается гарантированной покупкой и в общий поиск не входит.", "", Muted));
                    break;
                case "config":
                    Issues(record, rows, i => i.Category == IssueCategory.Configuration);
                    foreach (var effect in record.ConfigEffects)
                        rows.Add(new($"{effect.Label} = {effect.Value}",
                            $"Без этого условия: урон {Value(effect.DpsWithout)} (сейчас выше на {Percent(effect.DpsShare)}), " +
                            $"EHP {Value(effect.EhpWithout)} (на {Percent(effect.EhpShare)}).",
                            "Зависимость расчёта от условия, а не улучшение билда", Amber, effect));
                    Scenarios(record, rows);
                    break;
                case "plan": Plan(record, rows); break;
            }
            if (rows.Count == 0) rows.Add(new("В этом разделе нет результатов", "", "", Muted));
        }
        Rows.ItemsSource = rows;
        if (selected is not null) Rows.SelectedItem = rows.FirstOrDefault(r => r.Title == selected);
    }

    private void Overview(AdvisorRecord record, List<Row> rows)
    {
        rows.Add(new("Оценка по вашим целям: " + (record.Score is double s ? $"{s:0} / 100" : "N/A"),
            string.Join(" · ", record.ScoreParts.Select(p => $"{p.Name} {(p.Score is double v ? $"{v:0}" : "N/A")}")),
            "Доля выполненных целей, а не сила билда", Gold, record.ScoreParts));
        rows.Add(new("Архетип", string.Join(" · ", record.Archetype.Select(t => t.Name)),
            record.Skill is null ? "" : "Основное умение: " + record.Skill, Gold, record.Archetype));
        var serious = record.Issues.Where(i => i.Severity <= Severity.High).ToArray();
        rows.Add(new($"Серьёзных проблем: {serious.Length} из {record.Issues.Count} замечаний",
            string.Join(" · ", serious.Take(4).Select(i => i.Title)), "Раздел «Проблемы»", serious.Length > 0 ? Red : Green));
        if (record.Recommendations.Count == 0)
            rows.Add(new(_active is null ? "Улучшений не найдено" : "Поиск рекомендаций…",
                _active is null ? "В заданных пределах расчёт не нашёл изменения, улучшающего ваши цели." : "", "", Muted));
        Advice(record, rows, _ => true);
        foreach (var stage in record.Stages)
            rows.Add(new($"{stage.Stage}: {StageName(stage.State)}", stage.Message ?? "",
                $"расчётов {stage.Calculations} · {stage.Seconds:0.0} с", stage.State == StageState.Failed ? Red : Muted));
        foreach (var note in record.Notes) rows.Add(new(note, "", "Примечание", Muted));
        if (record.Stats is { } stats)
            rows.Add(new("Диагностика анализа",
                $"расчётов {stats.Calculations} · пакетных {stats.Screened} · общий поиск {stats.GlobalCalculations} · " +
                $"повторных проверок {stats.Verified} · расхождений {stats.ScreenMismatches}",
                $"{stats.Seconds:0.0} с · первая рекомендация через {(stats.FirstRecommendationSeconds is double f ? $"{f:0.0} с" : "—")}" +
                (stats.GlobalExhaustive ? " · перебор полный" : " · поиск эвристический"), Muted, _service?.Diagnostics));
        foreach (var format in AdvisorExport.Formats)
            Action(SectionActions, "Экспорт " + format.ToUpperInvariant(), () => ExportDialog(record, format));
    }

    private static string StageName(StageState state) => state switch
    {
        StageState.Done => "готово", StageState.Partial => "частично", StageState.Failed => "ошибка",
        StageState.Cancelled => "отменено", _ => "пропущено"
    };

    private static void Issues(AdvisorRecord record, List<Row> rows, Func<BuildIssue, bool> filter, string? empty = null)
    {
        var found = record.Issues.Where(filter).ToArray();
        rows.AddRange(found.Select(i => new Row($"{AdvisorNames.Level(i.Severity)} · {i.Title}", i.Evidence,
            AdvisorNames.Status(i.Status), i.Severity <= Severity.High ? Red : i.Severity == Severity.Medium ? Amber : Normal, i)));
        if (found.Length == 0 && empty is not null) rows.Add(new(empty, "", "", Green));
    }

    private void Advice(AdvisorRecord record, List<Row> rows, Func<Recommendation, bool> filter) =>
        rows.AddRange(record.Recommendations.Where(t => filter(t.Recommendation)).Select(t =>
        {
            var r = t.Recommendation;
            var state = t.State switch
            {
                TrackingState.Planned => "в плане · ", TrackingState.Done => "выполнено · ",
                TrackingState.Rejected => "отклонено · ", _ => ""
            };
            return new Row($"{r.Id} · {r.Title}", r.Reason,
                $"{state}{r.Category} · {AdvisorNames.Status(r.Status)} · {r.Risk}",
                !r.Feasible ? Amber : t.State == TrackingState.Rejected ? Muted : Green, t);
        }));

    private static void Trials(AdvisorRecord record, List<Row> rows, string section) =>
        rows.AddRange(record.Trials.Where(t => t.Section == section)
            .Select(t => new Row(t.Title, t.Detail, t.Status, Normal, t)));

    private static void Metrics(AdvisorRecord record, List<Row> rows, params string[] keys)
    {
        var shown = keys.Where(record.Current.ContainsKey)
            .Select(k => $"{AdvisorNames.Metric(k)}: {Value(record.Current[k])}").ToArray();
        if (shown.Length > 0)
            rows.Add(new("Сейчас по расчёту PoB2", string.Join(" · ", shown), AdvisorNames.Status(Verification.Verified), Gold,
                string.Join("\n", shown)));
    }

    private static void Offence(AdvisorRecord record, List<Row> rows)
    {
        Metrics(record, rows, "CombinedDPS", "TotalDPS", "FullDPS", "TotalDotDPS", "AverageHit", "Speed", "HitChance",
            "CritChance", "CritMultiplier");
        foreach (var tag in record.Archetype.Where(t => t.Name.StartsWith("Урон", StringComparison.Ordinal)))
            rows.Add(new(tag.Name, tag.Evidence, "Масштабирование урона", Gold));
        Issues(record, rows, i => i.Category is IssueCategory.Offence or IssueCategory.Resources);
        Scenarios(record, rows);
        Probes(record, rows, p => p.DpsPercent is double d && d != 0, p => p.DpsPercent, "урон");
    }

    private static void Defence(AdvisorRecord record, List<Row> rows)
    {
        Metrics(record, rows, "TotalEHP", "Life", "EnergyShield", "Armour", "Evasion", "FireResist", "ColdResist",
            "LightningResist", "ChaosResist", "PhysicalMaximumHitTaken", "FireMaximumHitTaken", "ColdMaximumHitTaken",
            "LightningMaximumHitTaken", "ChaosMaximumHitTaken");
        Issues(record, rows, i => i.Category is IssueCategory.Defence or IssueCategory.Resources);
        Scenarios(record, rows);
        Probes(record, rows, p => p.EhpPercent is double d && d != 0, p => p.EhpPercent, "EHP");
    }

    private static void Probes(AdvisorRecord record, List<Row> rows, Func<SensitivityProbe, bool> filter,
        Func<SensitivityProbe, double?> value, string name) =>
        rows.AddRange(record.Sensitivity.Where(filter).OrderByDescending(value).Select(p => new Row(
            $"Если добавить «{p.Modifier}»", $"{name} {Percent(value(p))}",
            AdvisorNames.Status(Verification.Hypothetical) + " · не привязано к предмету или узлу", Muted, p)));

    private static void Scenarios(AdvisorRecord record, List<Row> rows) =>
        rows.AddRange(record.Scenarios.Select(s => new Row("Сценарий · " + s.Name,
            s.Note ?? $"Урон {Value(s.Dps)} · EHP {Value(s.Ehp)}", s.Description, s.Note is null ? Normal : Muted, s)));

    private void Plan(AdvisorRecord record, List<Row> rows)
    {
        var planned = record.Recommendations.Where(t => t.State is TrackingState.Planned or TrackingState.Done).ToArray();
        if (planned.Length > 0)
        {
            rows.Add(new("Ваш план", "Добавленные вами рекомендации и их состояние.", "", Gold));
            Advice(record, rows, r => planned.Any(t => t.Recommendation.Id == r.Id));
        }
        foreach (var plan in record.Roadmaps)
        {
            rows.Add(new("Маршрут · " + plan.Name, plan.SafeEveryStep ? "Каждый шаг проходит ограничения."
                    : "Некоторые промежуточные состояния нарушают ограничения.",
                string.Join(" ", plan.Warnings), Gold, new PlanTag(plan, null)));
            foreach (var step in plan.Steps)
                rows.Add(new($"    {step.Number}. {step.Title}",
                    string.Join(" · ", step.Deltas.Take(3)),
                    (step.Cost > 0 ? $"{step.Cost:0.########} бож. сф. · всего {step.Cumulative:0.########} · " : "") +
                    (step.Safe ? "состояние допустимо" : "временно нарушает: " + string.Join(" ", step.Violations)),
                    step.Safe ? Normal : Amber, new PlanTag(plan, step)));
        }
        rows.Add(new("Прокачка по уровням", "PARTIAL: план строится по зависимостям изменений текущего состояния. " +
            "Пошаговый план по уровням персонажа не рассчитывается.", "", Muted));
    }

    private void History(List<Row> rows)
    {
        List<AdvisorRecord> records;
        try { records = AdvisorHistory.Read(HistoryFile); }
        catch (Exception ex)
        {
            rows.Add(new("Историю не удалось прочитать", ex.Message, "", Red));
            return;
        }
        foreach (var record in records)
        {
            var stale = _basis is null || record.BuildId != _basis.BuildId ? ["Другой билд."]
                : record.Staleness(_basis.Hash, PobAdvisorEvaluator.Runtime, PobAdvisorEvaluator.DataVersion, DateTimeOffset.Now);
            rows.Add(new($"{record.Created:dd.MM.yyyy HH:mm} · {record.Title ?? record.BuildName}",
                $"{record.Mode} · {record.Skill} · рекомендаций {record.Recommendations.Count} · оценка " +
                (record.Score is double s ? $"{s:0}" : "N/A"),
                stale.Count == 0 ? "актуален" : "устарел: " + string.Join(" ", stale), stale.Count == 0 ? Green : Muted, record));
        }
        if (records.Count == 0) rows.Add(new("История пуста", "Каждый выполненный анализ сохраняется здесь.", "", Muted));
    }

    // ---- Details and actions ----

    private void Rows_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetail(Rows.SelectedItem as Row);

    private static Button Action(Panel panel, string text, Action run, bool enabled = true, string? tip = null)
    {
        var button = new Button { Content = text, Padding = new(10, 4, 10, 4), Margin = new(0, 0, 5, 5), IsEnabled = enabled };
        button.SetResourceReference(StyleProperty, "GhostButton");
        if (tip is not null)
        {
            button.ToolTip = tip;
            ToolTipService.SetShowOnDisabled(button, true);
        }
        button.Click += (_, _) => run();
        panel.Children.Add(button);
        return button;
    }

    private void ShowDetail(Row? row)
    {
        if (Actions is null) return;
        Actions.Children.Clear();
        if (row is null)
        {
            DetailTitle.Text = "Подробности";
            Detail.Text = "Выберите строку, чтобы увидеть объяснение и действия.";
            return;
        }
        DetailTitle.Text = row.Title.Trim();
        Detail.Text = Join(row.Subtitle, row.Badge);
        var current = _record is not null && _basis is not null && _record.BaselineHash == _basis.Hash &&
            Staleness().Count == 0;
        switch (row.Tag)
        {
            case TrackedRecommendation tracked:
            {
                var r = tracked.Recommendation;
                Detail.Text = Explain(r);
                Change(r.Change, r.Id + " " + r.Title, current, current && r.Feasible,
                    r.Feasible ? "Билд изменился: выполните анализ заново" : "Нарушает ограничения: " + string.Join(" ", r.Violations));
                Action(Actions, tracked.State == TrackingState.Planned ? "Убрать из плана" : "В план",
                    () => Track(r.Id, tracked.State == TrackingState.Planned ? TrackingState.New : TrackingState.Planned));
                Action(Actions, tracked.State == TrackingState.Rejected ? "Вернуть" : "Отклонить",
                    () => Track(r.Id, tracked.State == TrackingState.Rejected ? TrackingState.New : TrackingState.Rejected));
                if (r.Change.Equipment.Length > 0) Action(Actions, "Умный поиск", () => OpenTab?.Invoke("smart-trade"));
                break;
            }
            case TrialRow { Change: { } change } trial:
                Change(change, trial.Title, current, false, "Применяются только проверенные рекомендации и планы");
                break;
            case PlanTag tag:
            {
                var change = tag.Step?.State ?? tag.Plan.Total;
                var recommended = _record?.Recommendations.FirstOrDefault(t => t.Recommendation.Change.Key == tag.Plan.Total.Key);
                var allowed = tag.Step?.Safe ?? recommended?.Recommendation.Feasible ??
                    (tag.Plan.Steps.Count > 0 && tag.Plan.Steps[^1].Safe);
                Detail.Text = Join(row.Subtitle, row.Badge, tag.Step is null
                        ? "Весь маршрут применяется одним изменением и проверяется целиком."
                        : "Состояние билда после этого и всех предыдущих шагов, рассчитанное целиком.",
                    string.Join("\n", (tag.Step?.Deltas ?? []).Select(d => d.ToString())), string.Join("\n", tag.Plan.Warnings));
                Change(change, tag.Plan.Name + (tag.Step is null ? "" : " · шаг " + tag.Step.Number), current, current && allowed,
                    "Состояние нарушает ограничения или анализ устарел");
                break;
            }
            case BuildIssue issue:
                Detail.Text = Join(issue.Evidence, "Что сделать: " + issue.Action, AdvisorNames.Status(issue.Status),
                    "Код: " + issue.Id);
                var target = issue.Category switch
                {
                    IssueCategory.Skills => "skills", IssueCategory.Passives or IssueCategory.Attributes => "passives",
                    IssueCategory.Equipment => "equipment", IssueCategory.Configuration => "config", _ => null
                };
                if (target is not null && target != _section) Action(Actions, "Открыть раздел", () => Show(target));
                break;
            case IReadOnlyList<ScorePart> parts:
                Detail.Text = Join("Оценка — доля выполненных ваших целей по группам, взвешенная вашими весами.",
                    string.Join("\n\n", parts.Select(p => $"{p.Name} (вес {p.Weight:0.##}): " +
                        (p.Score is double v ? $"{v:0}\n" + string.Join("\n", p.Details) : "N/A — цели не заданы или значения неизвестны"))));
                break;
            case IReadOnlyList<ArchetypeTag> tags:
                Detail.Text = string.Join("\n", tags.Select(t => $"{t.Name} — {t.Evidence}"));
                break;
            case AdvisorRecord record:
                Detail.Text = Join(row.Subtitle, row.Badge, "Расчёт: " + record.Runtime, "Данные: " + record.DataVersion);
                Action(Actions, "Открыть", () => Open(record));
                Action(Actions, "Пересчитать", () => _ = Recalculate(record), _basis?.BuildId == record.BuildId && _active is null,
                    "Выберите билд этой записи");
                Action(Actions, "Дублировать", () => Duplicate(record));
                foreach (var format in AdvisorExport.Formats)
                    Action(Actions, format.ToUpperInvariant(), () => ExportDialog(record, format));
                Action(Actions, "Удалить", () => Delete(record));
                break;
            case string text:
                Detail.Text = Join(row.Subtitle, row.Badge, text);
                break;
        }

        static string Join(params string[] parts) => string.Join("\n\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static string Explain(Recommendation r)
    {
        var lines = new List<string>
        {
            "Что сделать:\n" + string.Join("\n", r.Actions.Select(a => "• " + a)),
            "Почему: " + r.Reason,
            "Изменение метрик:\n" + (r.Deltas.Count == 0 ? "—" : string.Join("\n", r.Deltas.Select(d => d.ToString()))),
            $"Стоимость: {r.CostNote}\nОчки: {r.Points} обычных, {r.AscendancyPoints} восхождения; перераспределение {r.Respec}."
        };
        if (r.Violations.Count > 0) lines.Add("Нарушения:\n" + string.Join("\n", r.Violations));
        if (r.Introduces.Count > 0) lines.Add("Новые проблемы:\n" + string.Join("\n", r.Introduces));
        if (r.Downsides.Count > 0) lines.Add("Ухудшается:\n" + string.Join("\n", r.Downsides));
        if (r.Dependencies.Count > 0) lines.Add("Зависимости:\n" + string.Join("\n", r.Dependencies));
        lines.Add("Риск: " + r.Risk);
        lines.Add(AdvisorNames.Status(r.Status) + "\n" + r.StatusReason);
        lines.Add("Как проверить: " + r.HowToVerify);
        lines.Add($"Контекст: {r.Context}\n{r.Runtime}\nСостояние билда: {r.Revision[..Math.Min(8, r.Revision.Length)]}");
        return string.Join("\n\n", lines);
    }

    private void Change(Modification change, string label, bool current, bool canApply, string blocked)
    {
        Action(Actions, "Предпросмотр", () => _ = PreviewAsync(change, label), current && _preview is null,
            "Билд изменился: выполните анализ заново");
        var ready = _comparison is not null && _comparisonKey == change.Key && current;
        if (change.Nodes.Length + change.RemoveNodes.Length > 0)
            Action(Actions, "Показать путь", () => ShowTree?.Invoke(_comparison!), ready, "Сначала выполните предпросмотр");
        Action(Actions, "Сохранить копию", () => SaveVariant?.Invoke(_comparison!), ready, "Сначала выполните предпросмотр");
        Action(Actions, "Применить…", () => _ = ApplyAsync(change, label), ready && canApply && _comparison!.CanApply,
            ready ? blocked : "Сначала выполните предпросмотр");
        if (ready) Detail.Text = Describe(_comparison!) + "\n\n————\n\n" + Detail.Text;
    }

    private string Describe(OptimizerComparison comparison)
    {
        // Only values that really differ, with the translated ones first.
        var changed = comparison.Metrics.Where(m => m.Absolute is double d ? Math.Abs(d) > 1e-6 : m.Before != m.After)
            .ToArray();
        var lines = new List<string>
        {
            "ПРЕДПРОСМОТР: всё изменение рассчитано заново целиком.",
            changed.Length == 0 ? "Значения не изменились." : string.Join("\n", changed.Where(Named).Select(m =>
                new MetricDelta(m.Key, OptimizerMetric.Get(comparison.A.Outputs, m.Key),
                    OptimizerMetric.Get(comparison.B.Outputs, m.Key)) is { Before: not null, After: not null } delta
                    ? delta.ToString() : $"{m.Name}: {m.Before} → {m.After}")) +
                (changed.Count(m => !Named(m)) is var other and > 0
                    ? $"\n…и ещё {other} технических значений PoB2; их источники — в разделе «Расчёты» ниже." : "")
        };
        if (comparison.Context.Count > 0) lines.Add(string.Join("\n", comparison.Context));
        if (comparison.Violations.Count > 0) lines.Add("Нарушения: " + string.Join(" ", comparison.Violations));
        if (_breakdowns.TryGetValue(comparison.RequestId, out var breakdown)) lines.Add(breakdown);
        return string.Join("\n\n", lines);
    }

    private readonly Dictionary<string, string> _breakdowns = new();

    private static bool Named(OptimizerMetric metric) =>
        metric.Name != metric.Key || AdvisorNames.Metric(metric.Key) != metric.Key;

    internal async Task PreviewAsync(Modification change, string label)
    {
        if (_service is not { } service || _basis is not { } basis || _record is not { } record) return;
        _preview?.Cancel();
        using var request = new CancellationTokenSource();
        _preview = request;
        _comparison = null;
        Status.Text = "Предпросмотр: PoB2 рассчитывает всё изменение…";
        try
        {
            var profile = new OptimizationProfile(Points: 1000, KeepSkill: record.Goals.KeepSkill,
                KeepRequirements: record.Goals.KeepRequirements);
            var comparison = await service.CompareAsync(basis, basis, PobAdvisorEvaluator.Request(basis.Xml, change), label,
                profile, false, change.Config.IsEmpty, request.Token);
            if (comparison.B.Incompatible is { } reason) throw new InvalidOperationException("PoB2 отклонил изменение: " + reason);
            if (request.IsCancellationRequested || _basis?.Hash != basis.Hash) return;
            _comparison = comparison;
            _comparisonKey = change.Key;
            Status.Text = "Предпросмотр готов.";
            ShowDetail(Rows.SelectedItem as Row);
            // What changed on the Calcs sheet explains the numbers with the engine's own breakdown.
            var changes = await service.BreakdownAsync(comparison, request.Token);
            _breakdowns.Clear();
            _breakdowns[comparison.RequestId] = $"Расчёты: изменилось строк {changes.Count}.\n" +
                string.Join("\n", changes.Take(25).Select(c =>
                    $"• {c.Label}: {c.Before.Split('\n')[0]} → {c.After.Split('\n')[0]}"));
            if (ReferenceEquals(_comparison, comparison)) ShowDetail(Rows.SelectedItem as Row);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Status.Text = "Предпросмотр не выполнен: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_preview, request)) _preview = null;
            ShowDetail(Rows.SelectedItem as Row);
        }
    }

    private void ClearPreview()
    {
        _preview?.Cancel();
        _comparison = null;
        _comparisonKey = null;
        _breakdowns.Clear();
    }

    internal bool KeepsCopy => KeepCopy.IsChecked == true;

    internal async Task ApplyAsync(Modification change, string title)
    {
        if (_comparison is not { } preview || _comparisonKey != change.Key || _record is not { } record || Commit is null) return;
        var stale = Staleness();
        if (stale.Count > 0 || _basis?.Hash != preview.Baseline.Hash)
        {
            Status.Text = "Не применено: " + (stale.Count > 0 ? string.Join(" ", stale) : "билд изменился после предпросмотра.");
            return;
        }
        var recommendation = record.Recommendations.FirstOrDefault(t => t.Recommendation.Change.Key == change.Key);
        var problem = await Commit(new(preview.Baseline, preview, !change.Equipment.IsEmpty, "Советник · " + title,
            KeepsCopy));
        Status.Text = problem is null ? "Изменение применено. Выполните анализ заново для следующих шагов."
            : "Не применено: " + problem;
        if (problem is not null) return;
        if (recommendation is not null)
        {
            var updated = record with
            {
                Recommendations = record.Recommendations.Select(t => t == recommendation
                    ? t with { State = TrackingState.Done } : t).ToArray()
            };
            AdvisorHistory.Save(HistoryFile, updated);
            if (_record?.Id == updated.Id) _record = updated;
        }
        ClearPreview();
        Render();
    }

    internal void Track(string recommendationId, TrackingState state)
    {
        if (_record is not { } record) return;
        _record = record with
        {
            Recommendations = record.Recommendations.Select(t => t.Recommendation.Id == recommendationId
                ? t with { State = state } : t).ToArray()
        };
        Guard(() => AdvisorHistory.Save(HistoryFile, _record));
        Render();
    }

    internal void Open(AdvisorRecord record)
    {
        ClearPreview();
        _record = record;
        Show("overview");
    }

    internal async Task Recalculate(AdvisorRecord record)
    {
        WriteGoals(record.Goals, record.Mode);
        Show("overview");
        await RunAsync();
    }

    internal void WriteGoals(AdvisorGoals goals, AdvisorMode mode)
    {
        static string Text(double? value) => value?.ToString("0.########", CultureInfo.CurrentCulture) ?? "";
        Mode.SelectedItem = Mode.Items.Cast<Option>().First(o => o.Id == mode.ToString());
        DpsMetric.SelectedItem = goals.DpsMetric;
        GoalDps.Text = Text(goals.Dps); GoalEhp.Text = Text(goals.Ehp); GoalLife.Text = Text(goals.Life);
        GoalShield.Text = Text(goals.EnergyShield); GoalResist.Text = Text(goals.ElementalResist);
        GoalChaos.Text = Text(goals.ChaosResist); GoalMaxHit.Text = Text(goals.MaxHit); GoalHit.Text = Text(goals.HitChance);
        Sustain.IsChecked = goals.Sustain;
        Weights.Text = string.Join(" ", new[] { goals.OffenceWeight, goals.DefenceWeight, goals.ResourceWeight,
            goals.RequirementsWeight }.Select(w => Text(w)));
        RuleLines.Text = string.Join("\n", GearConstraints.Safe(goals.Floors).Select(f => $"{f.Metric} >= {Text(f.Minimum)}")
            .Concat(GearConstraints.Safe(goals.Ceilings).Select(c => $"{c.Metric} <= {Text(c.Maximum)}"))
            .Concat(GearConstraints.Safe(goals.Retain).Select(k => $"{k.Metric} -{Text(k.MaxLossPercent)}%")));
        KeepSkill.IsChecked = goals.KeepSkill; KeepRequirements.IsChecked = goals.KeepRequirements;
        FreePoints.Text = goals.FreePoints.ToString(); FreeAscendancy.Text = goals.FreeAscendancy.ToString();
        MaxRespec.Text = goals.MaxRespec.ToString(); Sockets.Text = goals.SupportSockets == 0 ? "" : goals.SupportSockets.ToString();
        Budget.Text = goals.Budget.ToString(CultureInfo.CurrentCulture);
        Reserve.Text = goals.Reserve.ToString(CultureInfo.CurrentCulture);
        Lineage.IsChecked = goals.LineageSupports; LowerTiers.IsChecked = goals.LowerTiers;
    }

    internal void Duplicate(AdvisorRecord record) => Guard(() =>
    {
        AdvisorHistory.Save(HistoryFile, record with
        {
            Id = Guid.NewGuid().ToString("N"), Title = (record.Title ?? record.BuildName) + " · копия"
        });
        Render();
    });

    internal void Delete(AdvisorRecord record) => Guard(() =>
    {
        AdvisorHistory.Delete(HistoryFile, record.Id);
        ShowDetail(null);
        Render();
    });

    internal void Export(AdvisorRecord record, string path)
    {
        var format = Path.GetExtension(path).TrimStart('.');
        var text = AdvisorExport.Write(record, format);
        // A readable report follows the interface language; the JSON of the record stays as it is.
        File.WriteAllText(path, format.Equals("json", StringComparison.OrdinalIgnoreCase) ? text : Services.Dialogs.Text(text),
            new System.Text.UTF8Encoding(true));
    }

    private void ExportDialog(AdvisorRecord record, string format)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"build-advisor-{record.Created:yyyyMMdd-HHmm}.{format}", DefaultExt = "." + format,
            Filter = $"{format.ToUpperInvariant()}|*.{format}"
        };
        if (dialog.ShowDialog() == true) Guard(() => Export(record, dialog.FileName));
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Status.Text = ex.Message;
        }
    }

    private static string Value(double? value) => value?.ToString("#,0.##", CultureInfo.CurrentCulture) ?? "—";
    private static string Percent(double? value) =>
        value is double v ? v.ToString("+0.#;-0.#;0", CultureInfo.CurrentCulture) + "%" : "—";
}
