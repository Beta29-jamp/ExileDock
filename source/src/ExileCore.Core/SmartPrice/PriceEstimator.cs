using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ExileCore.Core.SmartPrice;

/// <summary>One listing from the market provider with its price normalised to Divine Orbs.</summary>
public sealed class MarketListing
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TypeLine { get; set; } = "";
    public double Amount { get; set; }
    public string Currency { get; set; } = "";
    public double? Divine { get; set; }
    public string Account { get; set; } = "";
    public string Character { get; set; } = "";
    public bool Online { get; set; }
    public DateTimeOffset? Indexed { get; set; }
    public string Whisper { get; set; } = "";
    public string? IconUrl { get; set; }
    public int? ItemLevel { get; set; }
    /// <summary>Character level needed to use the offered item, when the site says.</summary>
    public int? RequiredLevel { get; set; }
    public bool Corrupted { get; set; }
    /// <summary>Stat id → value read from the listing's mod lines (through the trade site's "hashes").</summary>
    public Dictionary<string, double> Stats { get; set; } = new(StringComparer.Ordinal);
    public List<string> ModLines { get; set; } = [];
    /// <summary>The mod lines with their family (explicit, crafted, implicit …) for the preview card.</summary>
    public List<ListingLine> Details { get; set; } = [];
    public int? Quality { get; set; }
    /// <summary>The quality property as the site names it, for example "Quality (Fire Modifiers)".</summary>
    public string QualityName { get; set; } = "";
    /// <summary>"~b/o" (buyout) or "~price" as the site reports it.</summary>
    public string PriceType { get; set; } = "";
    public double Similarity { get; set; } = 100;
    public bool Excluded { get; set; }
    public bool ExcludedByUser { get; set; }
    public string? ExclusionReason { get; set; }
    public bool IsOutlier { get; set; }
    public string PriceText => $"{TradeQueryBuilder.Format(Amount)} {Currency}";
}

public sealed record ListingLine(string Domain, string Text);

public enum Reliability { None, Low, Medium, High }

public sealed class PriceEstimate
{
    public int Found { get; set; }
    public int Fetched { get; set; }
    public int Used { get; set; }
    public int Duplicates { get; set; }
    public int Outliers { get; set; }
    public int NoRate { get; set; }
    public double? Min { get; set; }
    public double? Q1 { get; set; }
    public double? Median { get; set; }
    public double? WeightedMedian { get; set; }
    public double? Q3 { get; set; }
    public double? Max { get; set; }
    public double? Iqr { get; set; }
    public double? Mad { get; set; }
    public double? QuickSale { get; set; }
    public double? Market { get; set; }
    public double? NoRush { get; set; }
    public double AverageSimilarity { get; set; }
    public Reliability Reliability { get; set; }
    public int ReliabilityScore { get; set; }
    public List<string> Reasons { get; set; } = [];
    public const string Disclaimer = "Оценка основана на выставленных предметах, а не на фактических продажах.";

    public string ReliabilityLabel => Reliability switch
    {
        Reliability.High => "Высокая",
        Reliability.Medium => "Средняя",
        Reliability.Low => "Низкая",
        _ => "Нет данных"
    };
}

public static class ListingReader
{
    private static readonly Regex Number = new(@"[-+]?\d+(?:\.\d+)?", RegexOptions.Compiled);

    public static MarketListing From(TradeFetchEntry entry, CurrencySnapshot? rates)
    {
        var listing = new MarketListing { Id = entry.Id };
        if (entry.Listing is { } l)
        {
            listing.Amount = l.Price?.Amount ?? 0;
            listing.Currency = l.Price?.Currency ?? "";
            listing.Divine = l.Price is { Amount: > 0 } p ? rates?.CurrencyToDivine(p.Currency, p.Amount) : null;
            listing.Account = l.Account?.Name ?? "";
            listing.Character = l.Account?.LastCharacterName ?? "";
            listing.Online = l.Account?.Online is not null;
            listing.Indexed = l.Indexed;
            listing.Whisper = l.Whisper ?? "";
            listing.PriceType = l.Price?.Type ?? "";
        }
        if (entry.Item is { } item)
        {
            listing.Name = item.Name ?? "";
            listing.TypeLine = item.TypeLine ?? item.BaseType ?? "";
            listing.IconUrl = item.Icon;
            listing.ItemLevel = item.Ilvl;
            listing.Corrupted = item.Corrupted == true;
            var groups = new (string Group, JsonElement? Mods)[]
            {
                ("explicit", item.ExplicitMods), ("implicit", item.ImplicitMods), ("fractured", item.FracturedMods),
                ("crafted", item.CraftedMods), ("desecrated", item.DesecratedMods), ("rune", item.RuneMods), ("enchant", item.EnchantMods)
            };
            var lines = groups.ToDictionary(g => g.Group, g => Lines(g.Mods));
            listing.ModLines = lines.Values.SelectMany(x => x).ToList();
            listing.Details = groups.SelectMany(g => Details(g.Group, g.Mods)).ToList();
            // Newer responses carry the stat id on each mod object ("hash": "stat.explicit.stat_…"); use it directly.
            foreach (var (_, mods) in groups)
            {
                if (mods is not { ValueKind: JsonValueKind.Array } array) continue;
                foreach (var mod in array.EnumerateArray())
                    if (mod.ValueKind == JsonValueKind.Object && mod.TryGetProperty("hash", out var hash) && hash.GetString() is { Length: > 5 } h &&
                        mod.TryGetProperty("description", out var description))
                    {
                        var values = Numbers(Clean(description.GetString() ?? "")).ToList();
                        if (values.Count == 0) continue;
                        var key = h.StartsWith("stat.") ? h[5..] : h;
                        // The same stat can come from two modifiers; the site compares their sum.
                        listing.Stats[key] = listing.Stats.GetValueOrDefault(key) + (values.Count >= 2 ? AverageFirstPair(values) : values[0]);
                    }
            }
            if (listing.Stats.Count == 0 && item.Extended is { ValueKind: JsonValueKind.Object } ext && ext.TryGetProperty("hashes", out var hashes) &&
                hashes.ValueKind == JsonValueKind.Object)
            {
                foreach (var group in hashes.EnumerateObject())
                {
                    if (!lines.TryGetValue(group.Name, out var groupLines) || group.Value.ValueKind != JsonValueKind.Array) continue;
                    foreach (var pair in group.Value.EnumerateArray())
                    {
                        if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2) continue;
                        var id = pair[0].GetString();
                        if (string.IsNullOrEmpty(id) || pair[1].ValueKind != JsonValueKind.Array) continue;
                        var values = new List<double>();
                        foreach (var index in pair[1].EnumerateArray())
                            if (index.TryGetInt32(out var i) && i >= 0 && i < groupLines.Count)
                                values.AddRange(Numbers(groupLines[i]));
                        if (values.Count > 0) listing.Stats[id] = values.Count >= 2 && id.Contains("stat_") ? AverageFirstPair(values) : values[0];
                    }
                }
            }
            if (item.Properties is { ValueKind: JsonValueKind.Array } props) ReadProperties(props, listing);
            if (item.Requirements is { ValueKind: JsonValueKind.Array } needs) listing.RequiredLevel = RequiredLevelOf(needs);
        }
        return listing;
    }

    private static IEnumerable<ListingLine> Details(string group, JsonElement? mods)
    {
        if (mods is not { ValueKind: JsonValueKind.Array } array) yield break;
        foreach (var mod in array.EnumerateArray())
        {
            if (mod.ValueKind == JsonValueKind.String) { yield return new ListingLine(group, Clean(mod.GetString() ?? "")); continue; }
            if (mod.ValueKind != JsonValueKind.Object || !mod.TryGetProperty("description", out var d)) continue;
            var domain = mod.TryGetProperty("domain", out var found) && found.GetString() is { Length: > 0 } name ? name : group;
            yield return new ListingLine(domain, Clean(d.GetString() ?? ""));
        }
    }

    private static double AverageFirstPair(List<double> values) => values.Count >= 2 ? (values[0] + values[1]) / 2 : values[0];

    private static List<string> Lines(JsonElement? mods)
    {
        var list = new List<string>();
        if (mods is not { ValueKind: JsonValueKind.Array } array) return list;
        foreach (var mod in array.EnumerateArray())
        {
            if (mod.ValueKind == JsonValueKind.String) list.Add(Clean(mod.GetString() ?? ""));
            else if (mod.ValueKind == JsonValueKind.Object && mod.TryGetProperty("description", out var d)) list.Add(Clean(d.GetString() ?? ""));
        }
        return list;
    }

    private static string Clean(string text) => Regex.Replace(text, @"\[(?:[^\]|]*\|)?([^\]]+)\]", "$1");

    private static IEnumerable<double> Numbers(string line) =>
        Number.Matches(line).Select(m => double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture));

    private static int? RequiredLevelOf(JsonElement requirements)
    {
        foreach (var entry in requirements.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("name", out var name) ||
                Clean(name.GetString() ?? "") is not ("Level" or "Уровень") || !entry.TryGetProperty("values", out var values) ||
                values.ValueKind != JsonValueKind.Array || values.GetArrayLength() == 0) continue;
            var first = values[0];
            if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 &&
                Numbers(first[0].GetString() ?? "").Select(n => (int?)n).FirstOrDefault() is { } level)
                return level;
        }
        return null;
    }

    private static void ReadProperties(JsonElement props, MarketListing listing)
    {
        foreach (var prop in props.EnumerateArray())
        {
            if (!prop.TryGetProperty("name", out var nameEl) || !prop.TryGetProperty("values", out var values) ||
                values.ValueKind != JsonValueKind.Array || values.GetArrayLength() == 0) continue;
            var name = Clean(nameEl.GetString() ?? "");
            var first = values[0];
            if (first.ValueKind != JsonValueKind.Array || first.GetArrayLength() == 0) continue;
            var text = first[0].GetString() ?? "";
            var nums = Numbers(text).ToList();
            if (nums.Count == 0) continue;
            if (name == "Quality" || name.StartsWith("Quality (", StringComparison.Ordinal))
            {
                listing.Quality = (int)nums[0];
                listing.QualityName = name;
                continue;
            }
            var key = name switch
            {
                "Armour" => "equipment_filters/ar", "Evasion Rating" => "equipment_filters/ev", "Energy Shield" => "equipment_filters/es",
                "Spirit" => "equipment_filters/spirit", "Block chance" => "equipment_filters/block", _ => null
            };
            if (key is not null) listing.Stats[key] = nums[0];
        }
    }
}

public static class PriceEstimator
{
    /// <summary>Similarity 0–100 of a listing to the item over the active filter rows.</summary>
    public static double Similarity(MarketListing listing, IReadOnlyList<FilterRow> rows, PriceItem item)
    {
        double total = 0, weight = 0;
        foreach (var row in rows)
        {
            if (row.Value is not { } mine || row.Kind == FilterKind.Pseudo) continue;
            var w = Math.Max(0.5, row.Score);
            weight += w;
            if (ValueOf(listing, row.TradeId) is not { } theirs) { total += w * 0.5; continue; }
            var scale = Math.Max(Math.Abs(mine), 1);
            total += w * Math.Max(0, 1 - Math.Abs(theirs - mine) / scale);
        }
        if (item.ItemLevel is { } ilvl && listing.ItemLevel is { } other)
        {
            weight += 1;
            total += Math.Max(0, 1 - Math.Abs(other - ilvl) / 20.0);
        }
        if (listing.Corrupted != item.Corrupted)
        {
            weight += 1;
        }
        return weight <= 0 ? 100 : Math.Round(100 * total / weight);
    }

    /// <summary>
    /// The listing's number for a filter. An explicit filter also matches crafted, desecrated and fractured modifiers of
    /// the same stat (as the trade site does).
    /// </summary>
    public static double? ValueOf(MarketListing listing, string tradeId)
    {
        if (!tradeId.StartsWith("explicit.", StringComparison.Ordinal))
            return listing.Stats.TryGetValue(tradeId, out var single) ? single : null;
        var stat = tradeId["explicit.".Length..];
        double? total = null;
        foreach (var family in new[] { "explicit.", "crafted.", "desecrated.", "fractured." })
            if (listing.Stats.TryGetValue(family + stat, out var value)) total = (total ?? 0) + value;
        return total;
    }

    public static PriceEstimate Estimate(List<MarketListing> listings, int found, IReadOnlyList<FilterRow> activeRows, PriceItem item,
        bool ratesFromFallback = false, DateTimeOffset? now = null)
    {
        var estimate = new PriceEstimate { Found = found, Fetched = listings.Count };
        var at = now ?? DateTimeOffset.UtcNow;
        foreach (var l in listings)
        {
            l.Excluded = l.ExcludedByUser;
            l.ExclusionReason = l.ExcludedByUser ? "исключено вручную" : null;
            l.IsOutlier = false;
            l.Similarity = Similarity(l, activeRows, item);
            if (!l.Excluded && l.Divine is not > 0) { l.Excluded = true; l.ExclusionReason = "нет курса для валюты " + l.Currency; estimate.NoRate++; }
        }
        // Several listings from one account usually come from one seller: keep the cheapest.
        foreach (var group in listings.Where(l => !l.Excluded && l.Account.Length > 0).GroupBy(l => l.Account, StringComparer.OrdinalIgnoreCase))
            foreach (var extra in group.OrderBy(l => l.Divine).Skip(1))
            {
                extra.Excluded = true;
                extra.ExclusionReason = "повтор продавца";
                estimate.Duplicates++;
            }
        var clean = listings.Where(l => !l.Excluded).ToList();
        if (clean.Count >= 4)
        {
            // Prices are log-normal: fences in log space catch price-fixing bait and fantasy prices alike.
            var logs = clean.Select(l => Math.Log(l.Divine!.Value)).OrderBy(x => x).ToList();
            var q1 = Quantile(logs, 0.25);
            var q3 = Quantile(logs, 0.75);
            var iqr = Math.Max(q3 - q1, Math.Log(1.25));
            foreach (var l in clean)
            {
                var x = Math.Log(l.Divine!.Value);
                if (x < q1 - 1.5 * iqr || x > q3 + 1.5 * iqr)
                {
                    l.Excluded = true;
                    l.IsOutlier = true;
                    l.ExclusionReason = x < q1 ? "подозрительно низкая цена" : "подозрительно высокая цена";
                    estimate.Outliers++;
                }
            }
            clean = listings.Where(l => !l.Excluded).ToList();
        }
        estimate.Used = clean.Count;
        if (clean.Count > 0)
        {
            var prices = clean.Select(l => l.Divine!.Value).OrderBy(x => x).ToList();
            estimate.Min = prices[0];
            estimate.Max = prices[^1];
            estimate.Q1 = Quantile(prices, 0.25);
            estimate.Median = Quantile(prices, 0.5);
            estimate.Q3 = Quantile(prices, 0.75);
            estimate.Iqr = estimate.Q3 - estimate.Q1;
            var median = estimate.Median.Value;
            estimate.Mad = Quantile(prices.Select(p => Math.Abs(p - median)).OrderBy(x => x).ToList(), 0.5);
            var weighted = clean.Select(l => (l.Divine!.Value, Weight(l, at))).ToList();
            estimate.WeightedMedian = WeightedMedian(weighted);
            estimate.AverageSimilarity = Math.Round(clean.Average(l => l.Similarity));
            estimate.Market = estimate.WeightedMedian;
            // Quartiles of two or three prices are interpolations between them, not prices anyone asked: show the real ends.
            estimate.QuickSale = clean.Count >= 4 ? estimate.Q1 : estimate.Min;
            estimate.NoRush = clean.Count >= 4 ? estimate.Q3 : estimate.Max;
        }
        Rate(estimate, clean, activeRows, ratesFromFallback, at);
        return estimate;
    }

    private static double Weight(MarketListing l, DateTimeOffset now)
    {
        var age = l.Indexed is { } t ? (now - t).TotalDays : 7;
        var fresh = age <= 3 ? 1 : age <= 14 ? 0.75 : 0.5;
        return Math.Max(0.05, l.Similarity / 100.0) * fresh;
    }

    private static void Rate(PriceEstimate e, List<MarketListing> clean, IReadOnlyList<FilterRow> rows, bool fallbackRates, DateTimeOffset now)
    {
        if (clean.Count == 0)
        {
            e.Reliability = Reliability.None;
            e.Reasons.Add(e.Found == 0 ? "Похожих предметов не найдено." : "Нет объявлений с распознанной ценой.");
            return;
        }
        var score = 100;
        if (clean.Count < 3) { score -= 45; e.Reasons.Add($"Мало объявлений: {clean.Count}."); }
        else if (clean.Count < 8) { score -= 20; e.Reasons.Add($"Объявлений немного: {clean.Count}."); }
        else e.Reasons.Add($"Достаточно объявлений: {clean.Count}.");
        if (e.Median is > 0 && e.Iqr is { } iqr && iqr / e.Median.Value > 1)
        {
            score -= 20;
            e.Reasons.Add("Цены сильно разбросаны (межквартильный размах больше медианы).");
        }
        if (clean.Count < 4) e.Reasons.Add("Для малой выборки диапазон — от самой низкой до самой высокой цены, выбросы не отсеиваются.");
        if (e.Min is > 0 && e.Max is { } max && max / e.Min.Value > 20)
        {
            score -= 20;
            e.Reasons.Add($"Цены отличаются более чем в {Math.Floor(max / e.Min.Value):0} раз.");
        }
        if (e.AverageSimilarity < 70) { score -= 15; e.Reasons.Add($"Найденные предметы похожи на проверяемый лишь на {e.AverageSimilarity}%."); }
        var stale = clean.Count(l => l.Indexed is { } t && (now - t).TotalDays > 14);
        if (stale * 2 > clean.Count) { score -= 10; e.Reasons.Add("Больше половины объявлений старше двух недель."); }
        if (e.Outliers > 0) e.Reasons.Add($"Исключено выбросов: {e.Outliers}.");
        if (e.Duplicates > 0) e.Reasons.Add($"Исключено повторов одного продавца: {e.Duplicates}.");
        if (rows.Count == 0) { score -= 15; e.Reasons.Add("Поиск без фильтров по модификаторам."); }
        if (fallbackRates) { score -= 10; e.Reasons.Add("Курсы валют взяты из резервного кэша."); }
        if (e.Found > e.Fetched && e.Fetched > 0) e.Reasons.Add($"Проанализировано {e.Fetched} из {e.Found} найденных объявлений.");
        // One or two asking prices are never a reliable market, however similar the items are.
        if (clean.Count < 3) score = Math.Min(score, 30);
        e.ReliabilityScore = Math.Clamp(score, 0, 100);
        e.Reliability = e.ReliabilityScore >= 70 ? Reliability.High : e.ReliabilityScore >= 40 ? Reliability.Medium : Reliability.Low;
    }

    public static double Quantile(IReadOnlyList<double> sorted, double q)
    {
        if (sorted.Count == 0) return double.NaN;
        if (sorted.Count == 1) return sorted[0];
        var pos = (sorted.Count - 1) * q;
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    public static double WeightedMedian(IEnumerable<(double Value, double Weight)> values)
    {
        var list = values.Where(v => v.Weight > 0).OrderBy(v => v.Value).ToList();
        if (list.Count == 0) return double.NaN;
        var half = list.Sum(v => v.Weight) / 2;
        double acc = 0;
        foreach (var (value, weight) in list)
        {
            acc += weight;
            if (acc >= half - 1e-12) return value;
        }
        return list[^1].Value;
    }

    /// <summary>
    /// Which ids to fetch: the cheapest ones plus an even sample of the rest, so the estimate is not built from the bottom
    /// of the price list only.
    /// </summary>
    public static List<string> SampleIds(IReadOnlyList<string> ids, int limit)
    {
        if (ids.Count <= limit) return ids.ToList();
        var head = Math.Max(1, limit / 2);
        var result = ids.Take(head).ToList();
        var rest = ids.Skip(head).ToList();
        var need = limit - head;
        for (var i = 0; i < need; i++)
        {
            var index = (int)Math.Round(i * (rest.Count - 1) / (double)Math.Max(1, need - 1));
            if (!result.Contains(rest[index])) result.Add(rest[index]);
        }
        return result;
    }

    /// <summary>Manual fallback: one price per line, "12 divine", "350 exalted", "4.5 div".</summary>
    public static List<MarketListing> ParseManual(string text, CurrencySnapshot? rates)
    {
        var list = new List<MarketListing>();
        var i = 0;
        foreach (var raw in text.Split('\n'))
        {
            var m = Regex.Match(raw.Trim(), @"^(?<amount>\d+(?:[.,]\d+)?)\s*(?<cur>[A-Za-zА-Яа-яё\-' ]+)$");
            if (!m.Success) continue;
            var amount = double.Parse(m.Groups["amount"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            var currency = NormalizeCurrency(m.Groups["cur"].Value.Trim());
            list.Add(new MarketListing
            {
                Id = "manual-" + i++, Amount = amount, Currency = currency, Divine = rates?.CurrencyToDivine(currency, amount),
                Account = "", Name = "ручной ввод"
            });
        }
        return list;
    }

    public static string NormalizeCurrency(string text) => text.ToLowerInvariant() switch
    {
        "div" or "divine" or "divines" or "divine orb" or "дивайн" or "див" => "divine",
        "ex" or "exa" or "exalted" or "exalts" or "exalted orb" or "экз" or "экзальт" => "exalted",
        "c" or "chaos" or "chaos orb" or "хаос" => "chaos",
        var other => other
    };
}
