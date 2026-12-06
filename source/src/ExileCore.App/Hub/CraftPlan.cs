using System.Globalization;
using System.Text;

namespace ExileCore.App.Hub;

internal sealed record CraftPrices(int Base, IReadOnlyDictionary<CraftAction, int> Actions)
{
    // Millidivines make budget boundaries deterministic, including decimal prices.
    public const int Scale = 1000;

    public static bool TryMoney(string text, out int amount)
    {
        amount = 0;
        if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || value is < 0 or > 100000)
            return false;
        var units = value * Scale;
        if (units != decimal.Truncate(units)) return false;
        amount = (int)units;
        return true;
    }
}

internal readonly record struct CraftAttempt(int Cost, bool Win);

internal sealed record CraftPlanResult(int Trials, int Successes, int Steps, int Seed,
    double Low, double High, double? BudgetChance, bool BudgetResolved, double? MeanCost,
    int? P50, int? P90, int? P99, int Censored, IReadOnlyList<(int Cost, int Count)> Distribution, IReadOnlyList<CraftAttempt> Attempts)
{
    public double Chance => (double)Successes / Trials;
}

internal static class CraftPlan
{
    public static IReadOnlyList<CraftAction> Route(string key) => key switch
    {
        "alchemy" => [CraftAction.Alchemy, CraftAction.Exalted, CraftAction.Exalted],
        "recovery" => [CraftAction.Transmutation, CraftAction.Augmentation, CraftAction.Regal,
            CraftAction.Exalted, CraftAction.Exalted, CraftAction.Exalted, CraftAction.Chaos],
        _ => [CraftAction.Transmutation, CraftAction.Augmentation, CraftAction.Regal,
            CraftAction.Exalted, CraftAction.Exalted, CraftAction.Exalted]
    };

    public static CraftPlanResult Run(CraftData data, CraftItem template, IReadOnlyList<CraftTarget> targets,
        IReadOnlyList<CraftAction> route, int trials, int seed, CraftPrices? prices, int? budget,
        CancellationToken cancellation)
    {
        if (!CraftEngine.SupportsModel(data, template) || targets.Count == 0 || route.Count == 0)
            throw new InvalidOperationException("Для этой базы или цели расчёт недоступен.");
        if (trials is < 100 or > 10000) throw new ArgumentOutOfRangeException(nameof(trials));
        if (prices is not null && (prices.Base < 0 || route.Any(a => !prices.Actions.TryGetValue(a, out var cost) || cost < 0)))
            throw new ArgumentException("Укажите цену базы и всех шагов маршрута.");

        var normal = CraftEngine.Create(data, template.BaseClass, template.VariantId, template.ItemLevel);
        var random = new Random(seed);
        var costs = new List<CraftAttempt>(trials);
        var steps = 0;
        var wins = 0;
        for (var trial = 0; trial < trials; trial++)
        {
            cancellation.ThrowIfCancellationRequested();
            var item = CraftEngine.Clone(normal);
            var cost = prices?.Base ?? 0;
            foreach (var action in route)
            {
                if (action == CraftAction.Chaos && !CanRecover(item, targets)) break;
                if (!CraftEngine.Apply(data, item, action, random, rollValues: false).Ok) break;
                steps++;
                if (prices is not null) cost = checked(cost + prices.Actions[action]);
                if (CraftEngine.Matches(item, targets)) break;
            }

            var win = CraftEngine.Matches(item, targets);
            if (win) wins++;
            costs.Add(new(cost, win));
        }

        var chance = (double)wins / trials;
        const double z = 1.95996398454005;
        var denominator = 1 + z * z / trials;
        var center = (chance + z * z / (2 * trials)) / denominator;
        var margin = z * Math.Sqrt((chance * (1 - chance) + z * z / (4 * trials)) / trials) / denominator;
        if (prices is null)
            return new(trials, wins, steps, seed, Math.Max(0, center - margin), Math.Min(1, center + margin),
                null, false, null, null, null, null, 0, [], []);

        // Bootstrap complete independent attempts, including the price of failed attempts. The
        // most the report can observe is 256 restarts. Unresolved mass is explicitly retained.
        const int maxAttempts = 256;
        var totals = new List<int>(trials);
        var withinBudget = 0;
        var unresolvedBudget = 0;
        for (var trial = 0; trial < trials; trial++)
        {
            cancellation.ThrowIfCancellationRequested();
            long spent = 0;
            var success = false;
            for (var restart = 0; restart < maxAttempts && wins > 0; restart++)
            {
                var outcome = costs[random.Next(costs.Count)];
                spent += outcome.Cost;
                if (!outcome.Win) continue;
                success = true;
                if (budget is { } limit && spent <= limit) withinBudget++;
                if (spent <= int.MaxValue) totals.Add((int)spent);
                break;
            }
            if (!success && budget is { } ceiling && spent <= ceiling) unresolvedBudget++;
        }

        totals.Sort();
        int? Quantile(double percentile)
        {
            var index = (int)Math.Ceiling(trials * percentile) - 1;
            return index < totals.Count ? totals[index] : null;
        }

        var distribution = totals.GroupBy(x => x).Select(g => (g.Key, g.Count())).ToArray();
        return new(trials, wins, steps, seed, Math.Max(0, center - margin), Math.Min(1, center + margin),
            budget is not null && wins > 0 ? (double)withinBudget / trials : null, unresolvedBudget == 0,
            wins > 0 ? costs.Average(x => x.Cost) / chance : null,
            Quantile(.50), Quantile(.90), Quantile(.99), trials - totals.Count, distribution, costs);
    }

    private static bool CanRecover(CraftItem item, IReadOnlyList<CraftTarget> targets)
    {
        var matched = targets.Count(target => item.Prefixes.Concat(item.Suffixes)
            .Any(affix => CraftEngine.Meets(affix.Mod, target)));
        // Recovery has one reroll left. Restart if more than one target is missing.
        return item.Rarity == "rare" && item.Count == 6 && matched == targets.Count - 1;
    }
}

internal static class CraftItemExport
{
    public static string ToPob(CraftData data, CraftItem item)
    {
        if (CraftEngine.FindVariant(data, item) is not { } variant)
            throw new InvalidOperationException("База предмета отсутствует в срезе данных.");
        var result = new StringBuilder();
        result.AppendLine($"Rarity: {item.Rarity.ToUpperInvariant()}");
        if (item.Rarity == "rare") result.AppendLine("ExileDock Craft");
        result.AppendLine(variant.Label);
        result.AppendLine($"Item Level: {item.ItemLevel}");
        if (item.Quality > 0) result.AppendLine($"Quality: {item.Quality}");
        var implicits = Lines(item.Implicit).ToArray();
        result.AppendLine($"Implicits: {implicits.Length}");
        foreach (var line in implicits) result.AppendLine(line);
        foreach (var affix in item.Prefixes.Concat(item.Suffixes))
            foreach (var line in Lines(affix.Text)) result.AppendLine(line);
        if (item.Corrupted) result.AppendLine("Corrupted");
        if (item.Mirrored) result.AppendLine("Mirrored");
        return result.ToString();
    }

    private static IEnumerable<string> Lines(string value) =>
        value.Replace("\r", "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
