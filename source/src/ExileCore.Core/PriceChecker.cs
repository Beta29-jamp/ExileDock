using System.Globalization;
using System.Text.Json.Nodes;

namespace ExileCore.Core;

public sealed class PriceChecker : IDisposable
{
    private readonly TradeClient _trade;
    private readonly NinjaClient _ninja;
    private readonly SemaphoreSlim _statsGate = new(1, 1);
    private StatIndex? _statIndex;
    private DateTimeOffset _statsAt = DateTimeOffset.MinValue;

    public PriceChecker(TradeClient trade, NinjaClient ninja)
    {
        _trade = trade;
        _ninja = ninja;
    }

    public TradeClient Trade => _trade;
    public NinjaClient Ninja => _ninja;

    public async Task<StatIndex> EnsureStatsAsync(CancellationToken ct = default)
    {
        if (_statIndex is not null && DateTimeOffset.UtcNow - _statsAt < TimeSpan.FromHours(12))
            return _statIndex;
        await _statsGate.WaitAsync(ct);
        try
        {
            if (_statIndex is not null && DateTimeOffset.UtcNow - _statsAt < TimeSpan.FromHours(12))
                return _statIndex;
            var data = await _trade.GetStatsAsync(ct: ct);
            _statIndex = StatIndex.Build(data);
            _statsAt = DateTimeOffset.UtcNow;
            return _statIndex;
        }
        finally
        {
            _statsGate.Release();
        }
    }

    public async Task<CurrencySnapshot> GetCurrencyAsync(string league, bool force = false, CancellationToken ct = default)
        => await _ninja.GetCurrencyAsync(league, force, ct);

    public async Task<PriceResult> CheckAsync(ParsedItem item, string league, bool useValueFilters = true, CancellationToken ct = default)
    {
        var result = new PriceResult { Item = item, SourceLabel = "PoE 2 Trade", TradeUrl = _trade.MarketUrl(league) };
        var snapshot = await _ninja.GetCurrencyAsync(league, ct: ct);
        result.ChaosPerDivine = snapshot.ChaosPerDivine ?? 0;
        result.ExaltedPerDivine = snapshot.ExaltedPerDivine ?? 0;

        if (item.IsCurrency)
        {
            var rate = snapshot.LookupDivine(item.SearchType) ?? snapshot.LookupDivine(item.Name);
            if (rate is { } divine)
            {
                var chaos = snapshot.DivineToChaos(divine);
                result.MedianDivine = divine;
                result.MedianChaos = chaos;
                result.LowestDivine = divine;
                result.HighestDivine = divine;
                result.LowestChaos = chaos;
                result.HighestChaos = chaos;
                result.MedianExalted = divine * snapshot.ExaltedPerDivine;
                result.LowestExalted = result.MedianExalted;
                result.HighestExalted = result.MedianExalted;
                result.Total = 1;
                result.IsCurrencyPrice = true;
                result.SourceLabel = snapshot.IsFallback ? "poe.ninja (курс из кэша)" : "poe.ninja";
                result.Notice = snapshot.IsFallback
                    ? "Курс из резервного кэша — проверьте цену на trade."
                    : snapshot.ChaosPerDivine is { } perDivine ? $"Курс: 1 divine = {ParsedItem.FormatNumber(perDivine)} chaos" : null;
                result.Listings.Add(new PriceListing
                {
                    Name = item.DisplayName,
                    Account = "poe.ninja",
                    PriceText = $"1 {item.DisplayName}",
                    Currency = "divine",
                    Amount = 1,
                    DivineValue = divine,
                    ChaosValue = chaos,
                    IsSynthetic = true
                });
                return result;
            }
        }

        var matched = new List<MatchedMod>();
        if (!item.IsUnique && !item.Unidentified && item.Mods.Count > 0)
        {
            try
            {
                var stats = await EnsureStatsAsync(ct);
                matched = stats.MatchAll(item.Mods)
                    .Where(m => m.Mod.Kind != "rune" && !m.Stat.Text.StartsWith("Grants Skill", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                AppPaths.Log("trade stats unavailable: " + ex.Message);
            }
        }

        item.Mods.ForEach(m =>
        {
            var hit = matched.FirstOrDefault(x => ReferenceEquals(x.Mod, m));
            m.StatId = hit?.Stat.Id;
            m.StatText = hit?.Stat.Text;
        });

        var plans = BuildPlans(item, matched, useValueFilters);
        // Without a live listing search the TRADE button still opens the site with this item's query already filled in.
        if (plans.Count > 0) result.TradeUrl = _trade.SearchUrl(league, BuildQuery(item, plans[0], matched));
        Exception? lastError = null;
        TradeSearchResponse? search = null;
        SearchPlan? usedPlan = null;
        List<TradeFetchEntry> fetched = new();
        var attemptedQueries = new HashSet<string>(StringComparer.Ordinal);

        foreach (var plan in plans)
        {
            try
            {
                var query = BuildQuery(item, plan, matched);
                if (!attemptedQueries.Add(query.ToJsonString())) continue;
                var response = await _trade.SearchAsync(league, query, ct);
                if (response.Total <= 0 || response.Ids.Count == 0)
                {
                    lastError = null;
                    continue;
                }

                var entries = await _trade.FetchAsync(league, response.Ids, response.QueryId, ct);
                var priced = entries.Where(e => e.Listing?.Price is not null && e.Listing.Price.Amount > 0).ToList();
                if (priced.Count == 0)
                {
                    search = response;
                    usedPlan = plan;
                    fetched = entries;
                    continue;
                }

                search = response;
                usedPlan = plan;
                fetched = entries;
                break;
            }
            catch (TradeApiException ex)
            {
                lastError = ex;
                if (ex.StatusCode != 400) break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                break;
            }
        }

        if (search is null)
        {
            result.Error = lastError?.Message ?? "Подходящих предложений не найдено. Попробуйте открыть поиск на trade.";
            return result;
        }

        result.Total = search.Total;
        result.TradeUrl = search.Url;
        result.Notice = usedPlan?.Label;
        result.SourceLabel = "официальный trade";

        var listings = new List<PriceListing>();
        foreach (var entry in fetched)
        {
            var listing = entry.Listing;
            var price = listing?.Price;
            if (listing is null || price is null || price.Amount <= 0) continue;
            var divine = snapshot.CurrencyToDivine(price.Currency, price.Amount);
            var chaos = divine is { } d ? snapshot.DivineToChaos(d) : null;
            listings.Add(new PriceListing
            {
                Name = entry.Item?.Name is { Length: > 0 } n ? n : entry.Item?.TypeLine ?? item.DisplayName,
                Account = listing.Account?.Name ?? "—",
                Character = listing.Account?.LastCharacterName ?? "",
                PriceText = $"{ParsedItem.FormatNumber(price.Amount)} {price.Currency}",
                Currency = price.Currency,
                Amount = price.Amount,
                DivineValue = divine,
                ChaosValue = chaos,
                Whisper = listing.Whisper ?? "",
                IconUrl = entry.Item?.Icon,
                Indexed = listing.Indexed
            });
        }

        result.Listings = listings
            .OrderBy(l => l.DivineValue ?? double.MaxValue)
            .ThenBy(l => l.Amount)
            .Take(10)
            .ToList();

        var known = result.Listings.Where(l => l.DivineValue is > 0).Select(l => l.DivineValue!.Value).OrderBy(v => v).ToList();
        if (known.Count > 0)
        {
            result.MedianDivine = Median(known);
            result.MedianChaos = snapshot.DivineToChaos(result.MedianDivine.Value);
            result.MedianExalted = result.MedianDivine.Value * snapshot.ExaltedPerDivine;
            result.LowestDivine = known.First();
            result.HighestDivine = known.Last();
            result.LowestChaos = snapshot.DivineToChaos(result.LowestDivine.Value);
            result.HighestChaos = snapshot.DivineToChaos(result.HighestDivine.Value);
            result.LowestExalted = result.LowestDivine.Value * snapshot.ExaltedPerDivine;
            result.HighestExalted = result.HighestDivine.Value * snapshot.ExaltedPerDivine;
        }
        else
        {
            result.Error = "Объявления найдены, но цена не распознана. Откройте поиск на trade.";
        }

        if (result.Listings.Count == 0 && result.Error is null)
            result.Error = "Нет предложений с ценой. Попробуйте более широкий поиск на trade.";

        return result;
    }

    public async Task<PriceResult> SearchCustomAsync(string league, string type, string rarity, double? maxDivine, CancellationToken ct = default)
    {
        var item = new ParsedItem
        {
            BaseType = type.Trim(),
            Name = type.Trim(),
            ItemClass = "",
            RarityText = rarity,
            Rarity = ParseRarity(rarity)
        };
        var result = new PriceResult { Item = item, SourceLabel = "PoE 2 Trade", TradeUrl = _trade.MarketUrl(league) };
        var snapshot = await _ninja.GetCurrencyAsync(league, ct: ct);
        result.ChaosPerDivine = snapshot.ChaosPerDivine ?? 0;
        result.ExaltedPerDivine = snapshot.ExaltedPerDivine ?? 0;

        var query = BuildCustomQuery(type.Trim(), rarity, maxDivine);
        result.TradeUrl = _trade.SearchUrl(league, query);
        var search = await _trade.SearchAsync(league, query, ct);
        result.Total = search.Total;
        result.TradeUrl = search.Url;
        if (search.Total == 0) return result;

        var fetched = await _trade.FetchAsync(league, search.Ids, search.QueryId, ct);
        var listings = new List<PriceListing>();
        foreach (var entry in fetched)
        {
            var price = entry.Listing?.Price;
            if (price is null || price.Amount <= 0) continue;
            var divine = snapshot.CurrencyToDivine(price.Currency, price.Amount);
            listings.Add(new PriceListing
            {
                Name = entry.Item?.Name is { Length: > 0 } n ? n : entry.Item?.TypeLine ?? type,
                Account = entry.Listing?.Account?.Name ?? "—",
                Character = entry.Listing?.Account?.LastCharacterName ?? "",
                PriceText = $"{ParsedItem.FormatNumber(price.Amount)} {price.Currency}",
                Currency = price.Currency,
                Amount = price.Amount,
                DivineValue = divine,
                ChaosValue = divine is { } d ? snapshot.DivineToChaos(d) : null,
                Whisper = entry.Listing?.Whisper ?? "",
                IconUrl = entry.Item?.Icon,
                Indexed = entry.Listing?.Indexed
            });
        }
        result.Listings = listings.OrderBy(l => l.DivineValue ?? double.MaxValue).Take(10).ToList();
        var known = result.Listings.Where(l => l.DivineValue is > 0).Select(l => l.DivineValue!.Value).OrderBy(v => v).ToList();
        if (known.Count > 0)
        {
            result.MedianDivine = Median(known);
            result.MedianChaos = snapshot.DivineToChaos(result.MedianDivine.Value);
            result.MedianExalted = result.MedianDivine.Value * snapshot.ExaltedPerDivine;
            result.LowestDivine = known.First();
            result.HighestDivine = known.Last();
            result.LowestChaos = snapshot.DivineToChaos(result.LowestDivine.Value);
            result.HighestChaos = snapshot.DivineToChaos(result.HighestDivine.Value);
            result.LowestExalted = result.LowestDivine.Value * snapshot.ExaltedPerDivine;
            result.HighestExalted = result.HighestDivine.Value * snapshot.ExaltedPerDivine;
        }
        result.Notice = maxDivine is > 0 && double.IsFinite(maxDivine.Value)
            ? $"До {ParsedItem.FormatNumber(maxDivine.Value)} divine"
            : null;
        return result;
    }

    private static List<SearchPlan> BuildPlans(ParsedItem item, List<MatchedMod> matched, bool useValueFilters)
    {
        var plans = new List<SearchPlan>();
        if (item.IsUnique)
        {
            plans.Add(new SearchPlan("Уникальный предмет", true, 0));
            return plans;
        }

        if (matched.Count > 0 && !item.Unidentified)
        {
            if (useValueFilters)
            {
                plans.Add(new SearchPlan($"По {Math.Min(matched.Count, 8)} модам с учётом значений", true, 8));
                plans.Add(new SearchPlan($"По {Math.Min(matched.Count, 6)} модам", false, 6));
            }
            else
            {
                plans.Add(new SearchPlan($"По {Math.Min(matched.Count, 8)} модам", false, 8));
            }
            plans.Add(new SearchPlan("По 3 ключевым модам", false, 3));
        }
        plans.Add(new SearchPlan("Только по базовому типу", false, 0));
        return plans;
    }

    private static JsonObject BuildQuery(ParsedItem item, SearchPlan plan, List<MatchedMod> matched)
    {
        var filters = new JsonArray();
        foreach (var m in matched.Take(plan.MaxStats))
        {
            var filter = new JsonObject
            {
                ["id"] = m.Stat.Id,
                ["disabled"] = false
            };
            if (plan.UseValues && m.MinValue is > 0 && double.IsFinite(m.MinValue.Value))
                filter["value"] = new JsonObject { ["min"] = Math.Floor(m.MinValue.Value) };
            filters.Add(filter);
        }

        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = "online" }
        };
        if (!string.IsNullOrWhiteSpace(item.SearchType)) query["type"] = item.SearchType;
        if (item.IsUnique && !string.IsNullOrWhiteSpace(item.Name) && !item.Name.Equals(item.BaseType, StringComparison.OrdinalIgnoreCase))
            query["name"] = item.Name;
        query["stats"] = new JsonArray
        {
            new JsonObject { ["type"] = "and", ["filters"] = filters }
        };

        var rarity = item.RarityKey;
        if (rarity is "normal" or "magic" or "rare" or "unique")
        {
            query["filters"] = new JsonObject
            {
                ["type_filters"] = new JsonObject
                {
                    ["filters"] = new JsonObject
                    {
                        ["rarity"] = new JsonObject { ["option"] = rarity }
                    }
                }
            };
        }

        return new JsonObject
        {
            ["query"] = query,
            ["sort"] = new JsonObject { ["price"] = "asc" }
        };
    }

    /// <summary>Market search query in the official trade format (base type, rarity, maximum price in Divine).</summary>
    public static JsonObject MarketQuery(string type, string rarity, double? maxDivine) => BuildCustomQuery(type, rarity, maxDivine);

    private static JsonObject BuildCustomQuery(string type, string rarity, double? maxDivine)
    {
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = "online" },
            ["stats"] = new JsonArray { new JsonObject { ["type"] = "and", ["filters"] = new JsonArray() } }
        };
        if (!string.IsNullOrWhiteSpace(type)) query["type"] = type;
        var filters = new JsonObject();
        if (!string.IsNullOrWhiteSpace(rarity) && rarity != "any")
        {
            filters["type_filters"] = new JsonObject
            {
                ["filters"] = new JsonObject { ["rarity"] = new JsonObject { ["option"] = rarity } }
            };
        }
        if (maxDivine is > 0 && double.IsFinite(maxDivine.Value))
        {
            filters["trade_filters"] = new JsonObject
            {
                ["filters"] = new JsonObject
                {
                    ["price"] = new JsonObject
                    {
                        ["option"] = "divine",
                        ["max"] = maxDivine.Value
                    }
                }
            };
        }
        if (filters.Count > 0) query["filters"] = filters;
        return new JsonObject
        {
            ["query"] = query,
            ["sort"] = new JsonObject { ["price"] = "asc" }
        };
    }

    private static ItemRarity ParseRarity(string rarity) => rarity.ToLowerInvariant() switch
    {
        "normal" => ItemRarity.Normal,
        "magic" => ItemRarity.Magic,
        "rare" => ItemRarity.Rare,
        "unique" => ItemRarity.Unique,
        _ => ItemRarity.Other
    };

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var mid = values.Count / 2;
        return values.Count % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
    }

    public void Dispose()
    {
        _statsGate.Dispose();
    }

    private sealed record SearchPlan(string Label, bool UseValues, int MaxStats);
}
