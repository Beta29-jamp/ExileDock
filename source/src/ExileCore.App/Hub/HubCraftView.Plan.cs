using System.Globalization;
using System.Windows;

namespace ExileCore.App.Hub;

public partial class HubCraftView
{
    private static readonly string[] Routes = ["standard", "alchemy", "recovery"];
    private string PlanInputs => string.Join("|", CostBox.Text, BudgetBox.Text, TrialsBox.Text, SeedBox.Text,
        RoutePicker.SelectedEntry?.Value);

    private void UpdateRoute()
    {
        var route = CraftPlan.Route(RoutePicker.SelectedEntry?.Value ?? "standard");
        RouteText.Text = string.Join(" → ", route.Select(a => Services.GameNames.Currency(CraftEngine.ActionName(a)))) +
            "\nСтарт с новой базы; успех завершает попытку; после неудачи начинается новая. " +
            "Цены: base=" + string.Concat(route.Distinct().Select(a => $"; {a}="));
    }

    private async void RunMonteCarlo_Click(object sender, RoutedEventArgs e) => await RunPlansAsync(false);
    private async void CompareRoutes_Click(object sender, RoutedEventArgs e) => await RunPlansAsync(true);

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _request?.Cancel();
        McResultText.Text = "Расчёт остановлен.";
    }

    private async Task RunPlansAsync(bool compare)
    {
        if (_data is not { } data || _item is not { } item) return;
        if (_targets.Count == 0)
        {
            McResultText.Text = "Добавьте хотя бы одну цель.";
            return;
        }
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var targets = _targets.ToArray();
        var captured = CraftEngine.Clone(item);
        var selected = RoutePicker.SelectedEntry?.Value ?? "standard";
        var routes = compare ? Routes : [selected];
        var inputs = PlanInputs;
        _lastPlan = null;
        _lastPlanInputs = null;
        try
        {
            if (!int.TryParse(TrialsBox.Text, out var trials) || trials is < 100 or > 10000 ||
                !int.TryParse(SeedBox.Text, out var seed))
                throw new ArgumentException("Нужно от 100 до 10 000 попыток и целое значение Seed.");
            var prices = ReadPrices(CostBox.Text);
            int? budget = null;
            if (!string.IsNullOrWhiteSpace(BudgetBox.Text))
            {
                if (!CraftPrices.TryMoney(BudgetBox.Text.Trim(), out var amount) || prices is null)
                    throw new ArgumentException("Для бюджета укажите цены. Допускаются до трёх знаков после запятой.");
                budget = amount;
            }
            McResultText.Text = "Выполняется симуляция…";
            var reports = await Task.Run(() => routes.Select(route =>
                CraftPlan.Run(data, captured, targets, CraftPlan.Route(route), trials, seed, prices, budget, request.Token)).ToArray(),
                request.Token);
            if (request.IsCancellationRequested || inputs != PlanInputs) return;
            _lastPlan = reports[Array.IndexOf(routes, selected)];
            _lastPlanInputs = inputs;
            McResultText.Text = string.Join("\n\n", reports.Select((r, i) => FormatPlan(routes[i], r)));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) McResultText.Text = ex.Message; }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }

    private static CraftPrices? ReadPrices(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int? baseCost = null;
        var actions = new Dictionary<CraftAction, int>();
        foreach (var entry in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = entry.Split('=', StringSplitOptions.TrimEntries);
            if (pair is not [var name, var value] || !CraftPrices.TryMoney(value, out var amount))
                throw new FormatException("Цены задаются как ключ=цена. Разделитель записей — точка с запятой.");
            if (name.Equals("base", StringComparison.OrdinalIgnoreCase) && baseCost is null) baseCost = amount;
            else if (!Enum.TryParse<CraftAction>(name, true, out var action) || !Enum.IsDefined(action) ||
                     !actions.TryAdd(action, amount))
                throw new FormatException($"Неизвестная или повторная цена: {name}.");
        }
        return new(baseCost ?? throw new FormatException("Укажите цену базы ключом base."), actions);
    }

    private static string FormatPlan(string route, CraftPlanResult result)
    {
        var name = route switch { "alchemy" => "Алхимия", "recovery" => "Условная сфера хаоса", _ => "Пошаговое улучшение" };
        var summary = $"{name} · {result.Successes}/{result.Trials} · {result.Chance:P2} за попытку\n" +
            $"95% ДИ {result.Low:P2}–{result.High:P2} · seed {result.Seed} · шагов {result.Steps / (double)result.Trials:0.00}";
        if (result.MeanCost is not { } mean) return summary;
        summary += $"\nСредняя оценка: {Divine(mean)} · P50 {Divine(result.P50)} · P90 {Divine(result.P90)} · P99 {Divine(result.P99)}";
        if (result.BudgetChance is { } chance)
            summary += $"\nВ рамках бюджета: {(result.BudgetResolved ? "" : "не менее ")}{chance:P2} по выборке.";
        if (result.Censored > 0) summary += $"\nБез наблюдаемого успеха до 256 попыток: {result.Censored}/{result.Trials}.";
        if (result.Distribution.Count > 0 && result.P90 is { } p90)
            summary += $"\nДо P50: {result.Distribution.Where(x => x.Cost <= result.P50).Sum(x => x.Count)} траекторий" +
                $" · P50–P90: {result.Distribution.Where(x => x.Cost > result.P50 && x.Cost <= p90).Sum(x => x.Count)}" +
                $" · выше P90: {result.Distribution.Where(x => x.Cost > p90).Sum(x => x.Count)}.";
        return summary;
    }

    private static string Divine(double? units) => units is { } value
        ? (value / CraftPrices.Scale).ToString("0.###", CultureInfo.CurrentCulture) + " бож. сф." : "N/A";
}
