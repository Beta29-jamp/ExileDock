using System.Collections.ObjectModel;
using ExileCore.App.Theme;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ExileCore.Core;
using UserControl = System.Windows.Controls.UserControl;
using ComboBox = System.Windows.Controls.ComboBox;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ExileCore.App.Hub;

public partial class OptimizerView : UserControl
{
    private sealed record Choice(string Key, string Name);
    private readonly ObservableCollection<OptimizerComparison> _results = [];
    private readonly List<string> _items = [];
    private BuildComparisonService? _service;
    private ImmutableBuild? _baseline;
    private CancellationTokenSource? _request, _detail;
    private int _epoch, _evaluated;
    private OptimizerComparison? Selected => Candidates.SelectedItem as OptimizerComparison;
    private ICollectionView? _resultView;
    private string? _lastError;
    private IReadOnlyList<BreakdownChange> _breakdown = [];
    private OptimizationProfile? _lastProfile;
    private int _total;
    internal IReadOnlyList<OptimizerComparison> Results => _results;
    internal event Action<OptimizerComparison>? Apply;
    internal event Action<OptimizerComparison>? ShowTree;
    internal event Action<OptimizerComparison>? SaveVariant;

    public OptimizerView()
    {
        InitializeComponent();
        Configure(ToolKind, [new("item", "Предметы"), new("passive", "Пассивы и маршруты"),
            new("attribute", "Атрибуты"), new("build", "Варианты билдов")]);
        Configure(Objective, [new("CombinedDPS", "Совокупный DPS"), new("FullDPS", "Full DPS"),
            new("TotalEHP", "Защита · EHP"), new("PhysicalMaximumHitTaken", "Макс. физический удар"), new("Life", "Здоровье"),
            new("ManaCost", "Экономия маны"), new("Str", "Сила"), new("Dex", "Ловкость"), new("Int", "Интеллект"),
            new("Balanced", "Сбалансированный")]);
        Configure(PassiveMode, [new("0", "Обычные"), new("1", "Оружие I"), new("2", "Оружие II")]);
        Configure(ItemSlotChoice, new[] { new Choice("", "Автовыбор слотов") }.Concat(new[]
        {
            "Weapon 1", "Weapon 2", "Weapon 1 Swap", "Weapon 2 Swap", "Helmet", "Body Armour", "Gloves", "Boots",
            "Amulet", "Ring 1", "Ring 2", "Belt", "Flask 1", "Flask 2", "Charm 1", "Charm 2", "Charm 3"
        }.Select(slot => new Choice(slot, RussianSlot(slot)))).ToArray());
        SavedBuild.SetResourceReference(StyleProperty, "OffenceCombo");
        _resultView = CollectionViewSource.GetDefaultView(_results);
        _resultView.SortDescriptions.Add(new(nameof(OptimizerComparison.Score), ListSortDirection.Descending));
        _resultView.Filter = value => FilterInvalid.IsChecked != true || value is OptimizerComparison row && row.Violations.Count == 0;
        Candidates.ItemsSource = _resultView;
        StyleTable(Candidates);
        StyleTable(Details);
        ContextChanged();
    }

    internal void Setup(BuildComparisonService service) => _service = service;

    internal void SetBaseline(ImmutableBuild? baseline, IEnumerable<ImmutableBuild> saved, string? mainSummary = null)
    {
        if (_baseline?.Hash != baseline?.Hash || _baseline?.BuildId != baseline?.BuildId)
        {
            _request?.Cancel();
            _detail?.Cancel();
            _epoch++;
            _results.Clear();
            _baseline = baseline;
            Status.Text = baseline is null ? "Ожидание актуального расчёта билда." : "Выберите инструмент и запустите предпросмотр.";
        }
        if (baseline is not null)
        {
            var alternatives = saved.Where(s => s.BuildId != baseline.BuildId).Select(s => s with { Name = "Сохранённый · " + s.Name })
                .Concat(OptimizationSearch.ContextVariants(baseline).Select(a => a.State with { Name = a.Label })).ToList();
            SavedBuild.ItemsSource = alternatives;
            if (alternatives.Count > 0) SavedBuild.SelectedIndex = 0;
        }
        BuildContext.Text = baseline is null ? "Билд не готов к сравнению" : baseline.Name + "  ·  " + mainSummary;
    }

    internal void Invalidate() => SetBaseline(null, []);

    internal void OpenItem(string raw)
    {
        ToolKind.SelectedIndex = 0;
        RemoveItem.IsChecked = false;
        ItemSlotChoice.SelectedIndex = 0;
        ItemText.Text = raw;
    }

    internal void OpenNode(int id, int mode)
    {
        ToolKind.SelectedIndex = 1;
        NodeText.Text = id.ToString(CultureInfo.InvariantCulture);
        PassiveMode.SelectedIndex = Math.Clamp(mode, 0, 2);
    }

    internal async Task RunComparisonAsync()
    {
        if (_baseline is not { } basis || _service is not { } service) return;
        _request?.Cancel();
        _detail?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var epoch = ++_epoch;
        var seconds = ClampInt(TimeBudget.Text, 15, 900, 90);
        request.CancelAfter(TimeSpan.FromSeconds(seconds));
        var ct = request.Token;
        var profile = ReadProfile();
        _lastProfile = profile;
        var mode = PassiveMode.SelectedIndex;
        var tool = Key(ToolKind);
        var query = NodeText.Text.Trim();
        var removeNode = RemoveNode.IsChecked == true;
        var alternate = AlternateRoutes.IsChecked == true;
        var selectedBuild = SavedBuild.SelectedItem as ImmutableBuild;
        var controlled = Controlled.IsChecked == true;
        var draft = ItemText.Text.Trim();
        var chosenSlot = Key(ItemSlotChoice);
        var removeItem = RemoveItem.IsChecked == true;
        var items = _items.Append(draft).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var report = new Progress<OptimizationProgress>(step =>
        {
            if (_epoch != epoch) return;
            _evaluated = step.Evaluated;
            _total = step.Total;
            if (step.Result is { } row)
            {
                _results.Add(row);
                if (Candidates.SelectedIndex < 0) Candidates.SelectedIndex = 0;
            }
            if (step.Error is not null) _lastError = step.Error;
            Status.Text = $"Проверено {step.Evaluated}/{step.Total} · ошибок {step.Failed} · {step.Elapsed.TotalSeconds:F1} с";
            DiagnosticsText.Text = service.Diagnostics + (_lastError is null ? "" : "\n" + _lastError);
        });

        _evaluated = 0;
        _total = 0;
        _lastError = null;
        Status.Text = "PoB2 проверяет исходное состояние и допустимые варианты…";
        _results.Clear();
        try
        {
            if (tool == "build")
            {
                var other = selectedBuild ?? throw new InvalidOperationException("Выберите сохранённый билд или набор.");
                if (controlled) other = other.WithConfiguration(basis);
                var row = await service.CompareAsync(basis, other, new(other.Xml), other.Name, profile with { KeepSkill = false },
                    false, false, ct);
                ((IProgress<OptimizationProgress>)report).Report(new(1, 1, 0, timer.Elapsed, row, null));
            }
            else if (tool == "item")
            {
                var plans = new List<OptimizationCandidate>();
                if (removeItem && chosenSlot.Length > 0)
                    plans.Add(new($"Снять · {RussianSlot(chosenSlot)}", new("", "item", Slot: chosenSlot)));
                else if (removeItem) throw new InvalidOperationException("Для снятия выберите конкретный слот.");
                foreach (var item in items.Where(i => !removeItem && i.Length != 0))
                {
                    try
                    {
                        var checkedItem = await service.RunAsync(new(basis.Xml, "slots", Item: item), false, ct);
                        var matches = (checkedItem.Result.Slots ?? []).Where(slot => chosenSlot.Length == 0 || slot == chosenSlot).ToList();
                        foreach (var slot in matches)
                            plans.Add(new($"{RussianSlot(slot)} · {checkedItem.Result.ItemName}", new("", "item", Item: item, Slot: slot)));
                        if (matches.Count == 0) _lastError = checkedItem.Result.ItemName + " · нет совместимого слота.";
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _lastError = ex.Message;
                    }
                }
                if (plans.Count == 0) throw new InvalidOperationException("У PoB2 нет совместимого слота для указанных предметов.");
                await OptimizationSearch.EvaluateAsync(service, basis, plans, profile, report, ct);
            }
            else
            {
                var ids = query.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => int.TryParse(s, out var i) ? i : -1).ToList();
                var explicitNodes = ids.Count > 0 && ids.All(n => n > 0);
                var plan = (await service.RunAsync(new(basis.Xml, "nodes", Nodes: explicitNodes ? ids.ToArray() : null, Mode: mode,
                    Budget: explicitNodes ? Math.Max(25, profile.Points) : profile.Points, Alternatives: alternate && explicitNodes),
                    tool == "passive" && !explicitNodes, ct)).Result;
                if (tool == "attribute")
                {
                    var attributes = (plan.Nodes ?? []).Where(n => n.Options.Count > 0 &&
                        (explicitNodes || n.Allocated && n.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToList();
                    if (attributes.Count == 0) throw new InvalidOperationException("Укажите ID переключаемого узла.");
                    if (attributes.Count == 1)
                    {
                        var node = attributes[0];
                        var options = node.Options.Select((name, i) => new OptimizationCandidate($"{node.Id} · {name}",
                            new("", "passives", Nodes: [node.Id], Choices: [i + 1], Mode: mode))).ToList();
                        await OptimizationSearch.EvaluateAsync(service, basis, options, profile, report, ct);
                    }
                    else
                    {
                        attributes = attributes.Where(n => n.Allocated).ToList();
                        var best = await OptimizationSearch.CoordinatesAsync(service, basis, attributes, profile, report, ct);
                        if (best is not null && epoch == _epoch)
                            _results.Add(best with { Label = "Лучший найденный набор · " + string.Join(", ", best.Targets) });
                    }
                }
                else if (removeNode && explicitNodes && ids.Count == 1)
                {
                    var node = plan.Nodes?.SingleOrDefault(n => n.Id == ids[0] && n.Allocated)
                        ?? throw new InvalidOperationException("Выбранный пассив не распределён.");
                    await OptimizationSearch.EvaluateAsync(service, basis, [new("Возврат · " + node.Name,
                        new("", "passives", Nodes: [node.Id], Mode: mode, Remove: true))], profile, report, ct);
                }
                else
                {
                    var variants = OptimizationSearch.Rankable(plan, profile, mode, explicitNodes ? null : query);
                    if (variants.Count == 0) throw new InvalidOperationException("По заданным условиям нет доступных маршрутов.");
                    await OptimizationSearch.EvaluateAsync(service, basis, variants, profile, report, ct);
                }
            }
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            if (epoch == _epoch)
            {
                Status.Text += $" · завершено за {timer.Elapsed.TotalSeconds:F1} с.";
                if (_results.Count >= profile.Limit) Status.Text += " Достигнут лимит поиска.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (epoch == _epoch) Status.Text = $"Поиск остановлен · проверено {_evaluated}. Доступны частичные результаты.";
        }
        catch (Exception ex)
        {
            if (epoch == _epoch) {Status.Text = ex.Message; DiagnosticsText.Text = service.Diagnostics + "\n" + ex.Message;}
        }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }

    internal void Stop() { _request?.Cancel(); _detail?.Cancel(); }

    private OptimizationProfile ReadProfile()
    {
        var attributes = Numbers(MinAttributes.Text);
        var weights = Numbers(Weights.Text);
        return new(Key(Objective), ClampInt(PointBudget.Text, 0, 65, 5), ClampInt(CandidateLimit.Text, 1, 500, 24),
            Parse(MinLife.Text), Parse(MinEhp.Text), Parse(MinDps.Text), Parse(MinRes.Text, double.NegativeInfinity),
            attributes.ElementAtOrDefault(0), attributes.ElementAtOrDefault(1), attributes.ElementAtOrDefault(2),
            KeepMain.IsChecked == true, KeepRequirements.IsChecked == true, weights.ElementAtOrDefault(0), weights.ElementAtOrDefault(1),
            weights.ElementAtOrDefault(2), Soft.IsChecked == true, PerPoint.IsChecked == true);
    }

    private void CandidateChanged(object sender, SelectionChangedEventArgs e)
    {
        _detail?.Cancel();
        _breakdown = [];
        if (Selected is not { } row) {ApplyButton.IsEnabled = false; Details.ItemsSource = null; SelectedHeader.Text = ""; return;}
        ApplyButton.IsEnabled = row.CanApply;
        DiagnosticsText.Text = _service?.Diagnostics + $"\nЗапрос {row.RequestId}\nA {row.Baseline.Hash}\nB {row.Candidate.Hash}";
        SelectedHeader.Text = $"{row.Label} · {row.B.Skill} · конф. {row.B.Config} · оружие {row.B.Weapon}\n" +
            (row.Cost.Added > 0 ? $"DPS на очко {row.Efficiency}\n" : "") +
            string.Join(" · ", row.Context.Concat(row.Violations)
                .Concat(row.B.Blocking.Except(row.A.Blocking)).Concat(row.B.Warnings.Except(row.A.Warnings)).Distinct().Take(8));
        Columns(("Показатель", "Name", 165), ("Исходный", "Before", 91), ("Вариант", "After", 91),
            ("Разница", "Change", 133), ("Оценка", "DirectionMark", 85));
        Details.ItemsSource = row.Metrics;
    }

    private async void Breakdown_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || _service is not { } service) return;
        _detail?.Cancel();
        using var request = new CancellationTokenSource();
        _detail = request;
        try
        {
            Status.Text = "PoB2 строит оба подробных разбора…";
            var changes = await service.BreakdownAsync(row, request.Token);
            if (request.IsCancellationRequested || Selected != row) return;
            Columns(("Ключ расчётов", "Id", 168), ("Показатель", "Label", 145), ("Исходный", "Before", 140),
                ("Вариант", "After", 140), ("Источники +/−", "Sources", 200));
            Details.ItemsSource = changes;
            _breakdown = changes;
            Status.Text = $"Изменённых строк расчётов: {changes.Count}. Источники показывают изменения таблиц PoB2.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) Status.Text = ex.Message; }
        finally { if (ReferenceEquals(_detail, request)) _detail = null; }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } result) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "ExileDock-comparison", Filter = "JSON (*.json)|*.json|TXT (*.txt)|*.txt|CSV (*.csv)|*.csv" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (dialog.FilterIndex == 2) File.WriteAllText(dialog.FileName, Services.Dialogs.Text(TextReport(result)));
            else if (dialog.FilterIndex == 3) File.WriteAllText(dialog.FileName, Services.Dialogs.Text(CsvReport(result)));
            else File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(new
            {
                result.RequestId, result.Label, result.Baseline.Hash, CandidateHash = result.Candidate.Hash, result.A.Runtime,
                result.A.Skill, AlternativeSkill = result.B.Skill, result.Context, result.Cost, result.Score,
                result.Metrics, result.Violations, result.Targets, result.Added, result.Removed, result.ElapsedMs,
                Profile = _lastProfile, Evaluated = _evaluated, Available = _total, Breakdown = _breakdown
            }, new JsonSerializerOptions { WriteIndented = true,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {Status.Text = ex.Message;}
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        try { System.Windows.Clipboard.SetText(Services.Dialogs.Text(TextReport(row))); }
        catch (System.Runtime.InteropServices.ExternalException ex) { Status.Text = ex.Message; }
    }

    private string TextReport(OptimizerComparison result) => $"ExileDock · PoB2 {result.A.Runtime}\n{result.Label}\n" +
        $"Запрос {result.RequestId}\nA {result.Baseline.Hash}\nB {result.Candidate.Hash}\n" +
        $"{result.A.Skill} → {result.B.Skill}\n{result.Points}\nОхват {_evaluated}/{_total}\n" +
        string.Join("\n", result.Context.Concat(result.Violations)) + "\n" + CsvReport(result) +
        string.Join("\n", _breakdown.Select(d => $"{d.Id}\t{d.Before}\t{d.After}\t{d.Sources}"));

    private static string CsvReport(OptimizerComparison result)
    {
        string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        return "Key,Name,Baseline,Candidate,Absolute,Relative\n" + string.Join("\n", result.Metrics.Select(m =>
            string.Join(",", Quote(m.Key), Quote(m.Name), Quote(m.Before), Quote(m.After),
                m.Absolute?.ToString("R", CultureInfo.InvariantCulture) ?? "", m.Relative?.ToString("R", CultureInfo.InvariantCulture) ?? ""))) + "\n";
    }

    private void Columns(params (string Caption, string Path, double Width)[] entries)
    {
        Details.Columns.Clear();
        foreach (var entry in entries)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            if (entry.Path == "DirectionMark")
            {
                var better = new DataTrigger { Binding = new System.Windows.Data.Binding("Quality"), Value = 1 };
                better.Setters.Add(new Setter(ForegroundProperty, Palette.Brush(Palette.Success)));
                style.Triggers.Add(better);
                var worse = new DataTrigger { Binding = new System.Windows.Data.Binding("Quality"), Value = -1 };
                worse.Setters.Add(new Setter(ForegroundProperty, Palette.Brush(Palette.Danger)));
                style.Triggers.Add(worse);
            }
            Details.Columns.Add(new DataGridTextColumn { Header = entry.Caption, Binding = new System.Windows.Data.Binding(entry.Path),
                Width = entry.Width, ElementStyle = style });
        }
    }

    private void ToolChanged(object sender, SelectionChangedEventArgs e) { if (NodeHint is not null) ContextChanged(); }
    private void ContextChanged()
    {
        var kind = Key(ToolKind);
        ItemControls.Visibility = kind == "item" ? Visibility.Visible : Visibility.Collapsed;
        BuildControls.Visibility = kind == "build" ? Visibility.Visible : Visibility.Collapsed;
        NodeControls.Visibility = kind is "passive" or "attribute" ? Visibility.Visible : Visibility.Collapsed;
        NodeHint.Text = kind == "attribute" ? "ID через пробел. Для нескольких распределённых узлов проверяются комбинации."
            : "ID узла или часть названия. Пустое поле запускает рейтинг доступных маршрутов.";
        RemoveNode.Visibility = AlternateRoutes.Visibility = kind == "passive" ? Visibility.Visible : Visibility.Collapsed;
        if (ItemCount is not null) ItemCount.Text = $"В очереди: {_items.Count}";
    }

    private async void Run_Click(object sender, RoutedEventArgs e) => await RunComparisonAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => Stop();
    private void FilterChanged(object sender, RoutedEventArgs e) => _resultView?.Refresh();
    private void Apply_Click(object sender, RoutedEventArgs e) { if (Selected is { CanApply: true } picked) Apply?.Invoke(picked); }
    private void Tree_Click(object sender, RoutedEventArgs e) { if (Selected is { } picked) ShowTree?.Invoke(picked); }
    private void Save_Click(object sender, RoutedEventArgs e) { if (Selected is { } picked) SaveVariant?.Invoke(picked); }
    private void Clipboard_Click(object sender, RoutedEventArgs e)
    {
        try { ItemText.Text = System.Windows.Clipboard.GetText(); }
        catch (System.Runtime.InteropServices.ExternalException ex) {Status.Text = ex.Message;}
    }
    private void AddItem_Click(object sender, RoutedEventArgs e)
    {
        var value = ItemText.Text.Trim();
        if (value.Length == 0) return;
        var parsed = ItemParser.Parse(value);
        if (!parsed.HasItem || parsed.IsCurrency || parsed.IsGem) {Status.Text = "Вставьте полный игровой текст предмета."; return;}
        if (!_items.Contains(value, StringComparer.Ordinal)) _items.Add(value);
        ItemCount.Text = $"В очереди: {_items.Count}";
    }
    private void ClearItems_Click(object sender, RoutedEventArgs e) { _items.Clear(); ItemCount.Text = "В очереди: 0"; }

    private static string Key(ComboBox box) => (box.SelectedItem as Choice)?.Key ?? "";
    // A decimal comma or point is accepted in either interface language: "0,5" and "0.5" are both one half (never 5).
    private static double Parse(string text, double fallback = 0) => double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float,
        CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : fallback;
    private static double[] Numbers(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => Parse(s)).ToArray();
    private static int ClampInt(string s, int min, int max, int fallback) => int.TryParse(s, out var i) ? Math.Clamp(i, min, max) : fallback;
    private static string RussianSlot(string name) => HubPob.MapSlot(name) is { Length: > 0 } local ? local : name;

    private static void Configure(ComboBox box, Choice[] items)
    {
        box.ItemsSource = items;
        box.DisplayMemberPath = "Name";
        box.MinHeight = 29;
        box.SetResourceReference(StyleProperty, "OffenceCombo");
        box.SelectedIndex = 0;
    }

    private static void StyleTable(DataGrid grid)
    {
        grid.Background = new SolidColorBrush(Color.FromRgb(15, 22, 33));
        grid.RowBackground = new SolidColorBrush(Color.FromRgb(20, 30, 43));
        grid.Foreground = Palette.Brush(Palette.TextPrimary);
        grid.GridLinesVisibility = DataGridGridLinesVisibility.None;
        grid.BorderBrush = Palette.Brush(Palette.TextMuted);
        var style = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        style.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(35, 47, 61))));
        style.Setters.Add(new Setter(ForegroundProperty, Palette.Brush(Palette.AccentGold)));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(6, 4, 6, 4)));
        grid.ColumnHeaderStyle = style;
    }
}
