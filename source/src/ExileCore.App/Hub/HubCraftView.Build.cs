using System.Windows;
using ExileCore.Core;

namespace ExileCore.App.Hub;

internal static class CraftSlots
{
    public static string[] For(string itemClass) => itemClass switch
    {
        "Кольцо" => ["Ring 1", "Ring 2"],
        "Амулет" => ["Amulet"],
        "Пояс" => ["Belt"],
        "Лук" or "Жезл" => ["Weapon 1", "Weapon 1 Swap"],
        "Щит" => ["Weapon 2", "Weapon 2 Swap"],
        "Сапоги" => ["Boots"],
        "Нагрудник" => ["Body Armour"],
        _ => []
    };

    public static string Title(string slot) => slot switch
    {
        "Ring 1" => "Кольцо 1", "Ring 2" => "Кольцо 2", "Amulet" => "Амулет", "Belt" => "Пояс",
        "Weapon 1" => "Оружие I", "Weapon 1 Swap" => "Оружие II", "Weapon 2" => "Доп. рука I",
        "Weapon 2 Swap" => "Доп. рука II", "Boots" => "Сапоги", "Body Armour" => "Нагрудник",
        _ => slot
    };
}

public partial class HubCraftView
{
    private string Export()
    {
        if (_data is null || _item is null) throw new InvalidOperationException("Создайте предмет.");
        return CraftItemExport.ToPob(_data, _item);
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        System.Windows.Clipboard.SetText(Export());
        ActionStatus.Text = "Текст предмета для PoB2 скопирован.";
    });

    private void PriceCheck_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        Services.PriceCheckEntry.Open(Export());
        ActionStatus.Text = "Предмет открыт в прайс-чеке.";
    });

    private void Library_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (Builds is null) throw new InvalidOperationException("Откройте Крафт через ExileDock.");
        Builds.SaveCraftToLibrary(Export());
        ActionStatus.Text = "Виртуальный предмет сохранён в общую библиотеку.";
    });

    private void Optimizer_Click(object sender, RoutedEventArgs e) => Guard(() =>
    {
        if (Builds is null) throw new InvalidOperationException("Откройте Крафт через ExileDock.");
        Builds.QueueCraftOffer(Export());
        ActionStatus.Text = "Предмет передан как виртуальный кандидат с неизвестной стоимостью.";
    });

    private async void Preview_Click(object sender, RoutedEventArgs e) => await WithBuild(async (builds, context, token) =>
    {
        var row = await builds.PreviewCraftAsync(context, Export(), _item!.VariantLabel, token);
        return Describe(row, context.Metric);
    });

    private async void Rank_Click(object sender, RoutedEventArgs e) => await WithBuild(async (builds, context, token) =>
    {
        var data = _data!;
        var template = CraftEngine.Clone(_item!);
        var filter = TargetSearch.Text.Trim();
        var all = CraftEngine.Variants(data, template.BaseClass)
            .Where(v => v.DropLevel <= template.ItemLevel)
            .OrderByDescending(v => v.Id == template.VariantId).ThenByDescending(v => v.DropLevel);
        var candidates = new List<CraftItem>();
        var bases = new List<CraftItem>();
        foreach (var v in all)
        {
            var candidate = CraftEngine.Create(data, template.BaseClass, v.Id, template.ItemLevel);
            if (!CraftEngine.SupportsModel(data, candidate)) continue;
            bases.Add(candidate);
            if (bases.Count == 3) break;
        }
        candidates.AddRange(bases);
        foreach (var baseline in bases)
        {
            var mods = CraftEngine.Available(data, baseline).Where(m =>
                    filter.Length == 0 || m.SearchText.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.MinLevel).DistinctBy(m => m.FamilyKey).Take(2);
            foreach (var mod in mods)
            {
                var candidate = CraftEngine.Clone(baseline);
                if (CraftEngine.SetAffix(data, candidate, mod)) candidates.Add(candidate);
            }
        }

        var ranked = new List<(CraftItem Item, double Score)>();
        var unavailable = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                var row = await builds.PreviewCraftAsync(context, CraftItemExport.ToPob(data, candidate), candidate.VariantLabel, token);
                if (row.CanApply && ReadScore(row, context.Metric) is { } score)
                    ranked.Add((candidate, score));
                else unavailable++;
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("did not recognise the item base", StringComparison.Ordinal))
            {
                unavailable++;
            }
        }
        var lines = ranked.OrderByDescending(x => x.Score).Take(3).Select(x =>
        {
            var mod = x.Item.Prefixes.Concat(x.Item.Suffixes).FirstOrDefault()?.Text ?? "чистая база";
            return $"{x.Item.VariantLabel} · {mod} · {context.Metric} {x.Score:N2}";
        }).ToArray();
        return lines.Length == 0 ? "PoB2 не вернул подходящих результатов."
            : $"Оценено вариантов: {ranked.Count}/{candidates.Count}. Недоступно в PoB2: {unavailable}. Лучшие по {context.Metric}:\n" + string.Join("\n", lines);
    });

    private async void Buy_Click(object sender, RoutedEventArgs e) => await WithBuild(async (builds, context, token) =>
    {
        var template = CraftEngine.Clone(_item!);
        var plan = _lastPlanInputs == PlanInputs ? _lastPlan : null;
        var current = await builds.PreviewCraftAsync(context, Export(), template.VariantLabel, token);
        var craftMetric = ReadScore(current, context.Metric);
        var candidates = builds.CraftTradeOffers(template.VariantLabel);
        var results = new List<(SmartTradeListing Listing, decimal Cost, double Score)>();
        foreach (var (listing, cost) in candidates.Take(8))
        {
            var row = await builds.PreviewCraftAsync(context, listing.Raw, listing.Name, token);
            if (row.CanApply && ReadScore(row, context.Metric) is { } score) results.Add((listing, cost, score));
        }
        if (results.Count == 0) return "В выбранной лиге умного поиска нет оценённых предложений этой базы со ссылкой и ценой.";
        var comparable = results.Where(x => craftMetric.HasValue && x.Score >= craftMetric.Value).OrderBy(x => x.Cost).ToArray();
        var best = comparable.FirstOrDefault();
        var lines = results.OrderBy(x => x.Cost).Take(4)
            .Select(x => $"{x.Listing.Name} · {x.Cost:0.###} бож. сф. · {context.Metric} {x.Score:N2}");
        var summary = $"Импортированные предложения · цена при переносе в умный поиск\n" + string.Join("\n", lines);
        if (best.Listing is null) return summary + $"\nПредложения с {context.Metric} не ниже текущего виртуального предмета отсутствуют.";
        summary += $"\nПокупка с {context.Metric} не ниже примера: {best.Cost:0.###} бож. сф.";
        if (plan?.MeanCost is not { } mean)
            return summary + "\nОценка стоимости маршрута появится после расчёта с ценами.";
        summary += $"\nМаршрут до выбранных целей: средняя оценка {Divine(mean)}, P90 {Divine(plan.P90)}. " +
            "PoB2 оценивает предметы по выбранному показателю; симуляция проверяет набор модов.";
        var fallback = comparable.FirstOrDefault(x => _targets.All(target =>
            x.Listing.Raw.Split('\n').Any(line => string.Equals(line.Trim(), target.Mod.MidpointText(),
                StringComparison.OrdinalIgnoreCase))));
        if (fallback.Listing is null || plan.Attempts.Count == 0) return summary;
        var prices = plan.Attempts.Select(a => a.Cost / (decimal)CraftPrices.Scale + (a.Win ? 0 : fallback.Cost))
            .Order().ToArray();
        var index = (int)Math.Ceiling(prices.Length * .90) - 1;
        summary += $"\nОдна попытка → покупка {fallback.Listing.Name} при неудаче: " +
            $"средняя оценка {prices.Average():0.###} бож. сф., P90 {prices[index]:0.###} бож. сф. " +
            "Покупка по импортированной цене при условии доступности объявления.";
        if (CraftPrices.TryMoney(BudgetBox.Text.Trim(), out var limit))
            summary += $" Шанс уложиться в бюджет по выборке: {prices.Count(x => x * CraftPrices.Scale <= limit) / (double)prices.Length:P2}.";
        return summary;
    });

    private async Task WithBuild(Func<HubBuildView, CraftBuildContext, CancellationToken, Task<string>> action)
    {
        if (_item is null || Builds is not { } builds || SlotChoice.SelectedEntry?.Value is not { } slot ||
            MetricChoice.SelectedEntry?.Value is not { } metric) return;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        ComparisonText.Text = "PoB2 выполняет расчёт…";
        try
        {
            var context = builds.CraftContext(slot, metric);
            var result = await action(builds, context, request.Token);
            if (!request.IsCancellationRequested) ComparisonText.Text = result;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!request.IsCancellationRequested) ComparisonText.Text = ex.Message; }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }

    private static double? ReadScore(OptimizerComparison row, string metric) => OptimizerMetric.Get(row.B.Outputs, metric);

    private static string Describe(OptimizerComparison row, string metric) =>
        !row.CanApply ? $"PoB2 отклонил предмет. {row.Note}" :
        $"{row.Label} · {metric} {row.Metrics.FirstOrDefault(m => m.Key == metric)?.Change ?? "N/A"}\n" +
        $"DPS {row.Dps} · Full DPS {row.Full} · EHP {row.Defence}" +
        (row.Note.Length == 0 ? "" : $"\n{row.Note}");
}
