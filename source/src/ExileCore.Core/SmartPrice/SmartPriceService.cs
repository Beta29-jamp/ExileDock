using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace ExileCore.Core.SmartPrice;

public sealed class MarketSearchResult
{
    public int Total { get; init; }
    public string QueryId { get; init; } = "";
    public string Url { get; init; } = "";
    public List<TradeFetchEntry> Entries { get; init; } = [];
    /// <summary>Listing ids the search returned and how many of them were requested.</summary>
    public int IdsReturned { get; init; }
    public int Requested { get; init; }
    /// <summary>The search answered but loading (some of) the listings failed.</summary>
    public TradeApiException? FetchError { get; init; }
}

/// <summary>What happened to the listings between the search and the screen: one count per stage.</summary>
public sealed class SearchPipeline
{
    public bool Submitted { get; set; }
    public bool ResponseReceived { get; set; }
    public int ReportedTotal { get; set; }
    public int IdsReturned { get; set; }
    public int Requested { get; set; }
    public int Fetched { get; set; }
    public int Parsed { get; set; }
    public int PriceUnavailable { get; set; }
    public Dictionary<string, int> RejectedLocally { get; set; } = new(StringComparer.Ordinal);
    public int Used { get; set; }
    public int Displayed { get; set; }

    public IEnumerable<string> Lines()
    {
        yield return $"Запрос отправлен: {(Submitted ? "да" : "нет")}";
        yield return $"Ответ поиска получен: {(ResponseReceived ? "да" : "нет")}";
        yield return $"Найдено по данным площадки: {ReportedTotal}";
        yield return $"Получено id объявлений: {IdsReturned}";
        yield return $"Запрошено объявлений: {Requested}";
        yield return $"Загружено: {Fetched}";
        yield return $"Разобрано: {Parsed}";
        yield return $"Без цены: {PriceUnavailable}";
        yield return "Отклонено локальными правилами: " +
                     (RejectedLocally.Count == 0 ? "0" : string.Join(", ", RejectedLocally.Select(r => $"{r.Key} — {r.Value}")));
        yield return "Отклонено по сходству: 0 (сходство влияет только на вес, не отсеивает)";
        yield return $"Учтено в оценке: {Used}";
        yield return $"Показано в таблице: {Displayed}";
    }
}

/// <summary>A source of market listings. Only providers the user may use are implemented: the trade site's public search.</summary>
public interface IMarketDataProvider
{
    string Name { get; }
    bool IsLive { get; }
    string SearchUrl(string league, JsonObject query);
    Task<MarketSearchResult> SearchAsync(string league, JsonObject query, int fetchLimit, CancellationToken ct);
}

/// <summary>The trade site's public search (no login, no session cookie), one request at a time under the site's rate-limit headers.</summary>
public sealed class OfficialTradeProvider(TradeClient trade) : IMarketDataProvider
{
    public const string ProviderName = "Официальная торговая площадка (публичный поиск)";
    public string Name => ProviderName;
    public bool IsLive => trade.IsLive;
    public string SearchUrl(string league, JsonObject query) => trade.SearchUrl(league, query);

    public async Task<MarketSearchResult> SearchAsync(string league, JsonObject query, int fetchLimit, CancellationToken ct)
    {
        var search = await trade.SearchAsync(league, query, ct);
        if (search.Total <= 0 || search.Ids.Count == 0)
            return new MarketSearchResult { Total = search.Total, QueryId = search.QueryId, Url = search.Url, IdsReturned = search.Ids.Count };
        var ids = PriceEstimator.SampleIds(search.Ids, fetchLimit);
        var entries = new List<TradeFetchEntry>();
        TradeApiException? failed = null;
        foreach (var batch in ids.Chunk(TradeClient.FetchBatch))
        {
            try
            {
                entries.AddRange(await trade.FetchAsync(league, batch, search.QueryId, ct));
            }
            catch (TradeApiException ex)
            {
                // Listings already loaded stay usable; the failure is reported next to them.
                failed = ex;
                break;
            }
        }
        return new MarketSearchResult
        {
            Total = search.Total, QueryId = search.QueryId, Url = search.Url, Entries = entries, IdsReturned = search.Ids.Count,
            Requested = ids.Count, FetchError = failed
        };
    }
}

public sealed record PricePrediction(double Divine, double Low, double High, string Model);

/// <summary>Place for a future price model. No model ships with the app, so nothing is predicted.</summary>
public interface IPricePredictionProvider
{
    bool IsAvailable { get; }
    string Status { get; }
    Task<PricePrediction?> PredictAsync(PriceItem item, IReadOnlyList<FilterRow> rows, CancellationToken ct);
}

public sealed class NoPricePredictionProvider : IPricePredictionProvider
{
    public bool IsAvailable => false;
    public string Status => "Модель прогноза цены не подключена — показана только оценка по объявлениям.";
    public Task<PricePrediction?> PredictAsync(PriceItem item, IReadOnlyList<FilterRow> rows, CancellationToken ct) =>
        Task.FromResult<PricePrediction?>(null);
}

public sealed record RefinementSuggestion(string Label, string Explanation, Func<PriceQueryState, PriceQueryState> Apply);

public sealed record SensitivityRow(string Label, double? MedianWithout, double? Delta, int Found);

public enum PriceRunStatus
{
    Ok, NoListings, ProviderUnavailable, Error, Cancelled, Manual,
    RateLimited, AuthRequired, InvalidQuery, FetchFailed, ParseFailed, AllRejected,
    /// <summary>The item's name or base could not be told for the search, so nothing was sent.</summary>
    UnknownItem
}

public sealed class SmartPriceResult
{
    public PriceItem Item { get; set; } = new();
    public PriceQueryState State { get; set; } = new();
    public TradeQuery Query { get; set; } = new();
    public string CacheKey { get; set; } = "";
    public bool FromCache { get; set; }
    public PriceRunStatus Status { get; set; }
    public string? Message { get; set; }
    public string Provider { get; set; } = "";
    public string TradeUrl { get; set; } = "";
    public List<MarketListing> Listings { get; set; } = [];
    public PriceEstimate Estimate { get; set; } = new();
    public List<RefinementSuggestion> Suggestions { get; set; } = [];
    public PricePrediction? Prediction { get; set; }
    public string PredictionStatus { get; set; } = "";
    public double ChaosPerDivine { get; set; }
    public double ExaltedPerDivine { get; set; }
    public bool RatesFallback { get; set; }
    public TimeSpan Elapsed { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Log { get; set; } = [];
    public SearchPipeline Pipeline { get; set; } = new();
    public string League { get; set; } = "";
}

/// <summary>Runs a price check: query → provider → listings → estimate. Results are cached by the full search state.</summary>
public sealed class SmartPriceService(IMarketDataProvider provider, Func<string, CancellationToken, Task<CurrencySnapshot>> rates,
    IPricePredictionProvider? prediction = null)
{
    private readonly ConcurrentDictionary<string, SmartPriceResult> _cache = new(StringComparer.Ordinal);
    public TimeSpan CacheTtl { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>An empty answer is repeated sooner: new listings appear all the time.</summary>
    public TimeSpan EmptyCacheTtl { get; set; } = TimeSpan.FromMinutes(1);
    public int FetchLimit { get; set; } = 20;
    public IMarketDataProvider Provider => provider;
    public IPricePredictionProvider Prediction { get; } = prediction ?? new NoPricePredictionProvider();

    /// <summary>
    /// Cache key from everything that changes the answer: provider, league, the item's full semantic state, the exact
    /// query body and the fetch limit. Items with the same base but other modifiers never share a key.
    /// </summary>
    public string CacheKey(string league, PriceItem item, TradeQuery query, TradeSchema? schema = null) =>
        TradeQueryBuilder.Sha(string.Join("\u001f", provider.Name, "poe2", league, schema is null ? "" : $"{schema.Count}/{schema.LoadedAt.Ticks}",
            item.SemanticKey(), query.Json, FetchLimit));

    public void ClearCache() => _cache.Clear();
    public int CacheCount => _cache.Count;

    public async Task<SmartPriceResult> CheckAsync(PriceItem item, PriceQueryState state, TradeSchema? schema, string league,
        CancellationToken ct, bool bypassCache = false)
    {
        var started = DateTimeOffset.UtcNow;
        var query = TradeQueryBuilder.Build(item, state, schema);
        var key = CacheKey(league, item, query, schema);
        var result = new SmartPriceResult
        {
            Item = item, State = state.Clone(), Query = query, CacheKey = key, Provider = provider.Name,
            TradeUrl = provider.SearchUrl(league, query.Body), PredictionStatus = Prediction.Status, League = league
        };
        result.Log.Add($"Запрос {query.Hash}: {query.Json}");
        if (!bypassCache && _cache.TryGetValue(key, out var cached) &&
            DateTimeOffset.UtcNow - cached.At < (cached.Status == PriceRunStatus.Ok ? CacheTtl : EmptyCacheTtl))
        {
            cached.FromCache = true;
            return cached;
        }
        if (query.Problem is { } problem)
        {
            result.Status = PriceRunStatus.UnknownItem;
            result.Message = problem;
            return result;
        }
        CurrencySnapshot? snapshot = null;
        try
        {
            snapshot = await rates(league, ct);
            result.ChaosPerDivine = snapshot.ChaosPerDivine ?? 0;
            result.ExaltedPerDivine = snapshot.ExaltedPerDivine ?? 0;
            result.RatesFallback = snapshot.IsFallback;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { result.Log.Add("Курсы недоступны: " + ex.Message); }

        if (!provider.IsLive)
        {
            result.Status = PriceRunStatus.ProviderUnavailable;
            result.Message = "Поиск через API торговой площадки выключен. Откройте поиск кнопкой TRADE — фильтры уже подставлены — " +
                             "или вставьте цены вручную.";
            return result;
        }
        var pipeline = result.Pipeline;
        try
        {
            pipeline.Submitted = true;
            var search = await provider.SearchAsync(league, query.Body, FetchLimit, ct);
            pipeline.ResponseReceived = true;
            pipeline.ReportedTotal = search.Total;
            pipeline.IdsReturned = search.IdsReturned > 0 ? search.IdsReturned : search.Entries.Count;
            pipeline.Requested = search.Requested > 0 ? search.Requested : search.Entries.Count;
            pipeline.Fetched = search.Entries.Count;
            if (!string.IsNullOrEmpty(search.Url)) result.TradeUrl = search.Url;
            foreach (var entry in search.Entries)
            {
                if (entry.Listing is null || entry.Item is null) continue;
                pipeline.Parsed++;
                if (entry.Listing.Price is not { Amount: > 0 }) { pipeline.PriceUnavailable++; continue; }
                result.Listings.Add(ListingReader.From(entry, snapshot));
            }
            result.Estimate = PriceEstimator.Estimate(result.Listings, search.Total, state.Active.ToList(), item, result.RatesFallback);
            CountOutcome(result);
            (result.Status, result.Message) = Judge(search, result, state);
            result.Log.Add($"Найдено {search.Total}, загружено {search.Entries.Count}, учтено {result.Estimate.Used}.");
            if (search.FetchError is { } failed) result.Log.Add($"Ошибка загрузки объявлений {failed.StatusCode}: {failed.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.Status = PriceRunStatus.Cancelled;
            throw;
        }
        catch (TradeApiException ex)
        {
            result.Status = StatusOf(ex);
            result.Message = ex.RetryAfter is { } wait && result.Status == PriceRunStatus.RateLimited
                ? $"{ex.Message} Повторить можно через {Math.Ceiling(wait.TotalSeconds)} с."
                : ex.Message;
            result.Log.Add($"Ошибка площадки {ex.StatusCode}: {ex.Message}");
        }
        catch (System.Text.Json.JsonException ex)
        {
            result.Status = PriceRunStatus.ParseFailed;
            result.Message = "Ответ торговой площадки не разобран: её формат мог измениться.";
            result.Log.Add("Разбор ответа: " + ex.Message);
        }
        catch (Exception ex)
        {
            result.Status = PriceRunStatus.Error;
            result.Message = ex.Message;
            result.Log.Add("Ошибка: " + ex.Message);
        }
        result.Suggestions = Suggest(result);
        if (Prediction.IsAvailable)
            result.Prediction = await Prediction.PredictAsync(item, state.Active.ToList(), ct);
        result.Elapsed = DateTimeOffset.UtcNow - started;
        if (result.Status is PriceRunStatus.Ok or PriceRunStatus.NoListings) _cache[key] = result;
        return result;
    }

    /// <summary>Re-estimates after the user excluded or restored listings; no new request.</summary>
    public static void Reestimate(SmartPriceResult result)
    {
        result.Estimate = PriceEstimator.Estimate(result.Listings, result.Estimate.Found, result.State.Active.ToList(), result.Item,
            result.RatesFallback);
        CountOutcome(result);
    }

    private static void CountOutcome(SmartPriceResult result)
    {
        result.Pipeline.RejectedLocally = result.Listings.Where(l => l.Excluded)
            .GroupBy(l => l.ExclusionReason?.StartsWith("нет курса", StringComparison.Ordinal) == true ? "нет курса валюты" : l.ExclusionReason ?? "исключено")
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        result.Pipeline.Used = result.Estimate.Used;
        result.Pipeline.Displayed = result.Listings.Count;
    }

    /// <summary>The outcome of a search that answered: every way to end without a price has its own status.</summary>
    private static (PriceRunStatus, string?) Judge(MarketSearchResult search, SmartPriceResult result, PriceQueryState state)
    {
        if (search.Total == 0)
            return (PriceRunStatus.NoListings, "Площадка не нашла объявлений с этими фильтрами. Они не ослаблены автоматически" +
                (state.Listing == ListingMode.InPersonOnline ? "; лоты мгновенной покупки в режиме «лично» не ищутся." : "."));
        if (search.Entries.Count == 0)
            return (PriceRunStatus.FetchFailed, $"Найдено {search.Total}, но объявления не загрузились" +
                (search.FetchError is { } error ? ": " + error.Message : "."));
        if (result.Listings.Count == 0)
            return result.Pipeline.Parsed == 0
                ? (PriceRunStatus.ParseFailed, "Объявления получены, но не разобраны.")
                : (PriceRunStatus.AllRejected, "Объявления получены, но ни в одном нет цены.");
        if (result.Estimate.Used == 0)
            return (PriceRunStatus.AllRejected, "Объявления получены, но ни одно не прошло отбор: " +
                string.Join(", ", result.Pipeline.RejectedLocally.Select(r => $"{r.Key} — {r.Value}")) + ".");
        return (PriceRunStatus.Ok, search.FetchError is { } partial ? "Загружена только часть объявлений: " + partial.Message : null);
    }

    private static PriceRunStatus StatusOf(TradeApiException ex) => ex.StatusCode switch
    {
        429 => PriceRunStatus.RateLimited,
        401 => PriceRunStatus.AuthRequired,
        400 => PriceRunStatus.InvalidQuery,
        403 or 503 or 0 => PriceRunStatus.ProviderUnavailable,
        _ => PriceRunStatus.Error
    };

    public SmartPriceResult FromManual(PriceItem item, PriceQueryState state, TradeSchema? schema, string league, string text,
        CurrencySnapshot? snapshot)
    {
        var query = TradeQueryBuilder.Build(item, state, schema);
        var result = new SmartPriceResult
        {
            Item = item, State = state.Clone(), Query = query, Provider = "Ручной ввод", Status = PriceRunStatus.Manual,
            TradeUrl = provider.SearchUrl(league, query.Body), RatesFallback = snapshot?.IsFallback ?? true,
            ChaosPerDivine = snapshot?.ChaosPerDivine ?? 0, ExaltedPerDivine = snapshot?.ExaltedPerDivine ?? 0
        };
        result.Listings = PriceEstimator.ParseManual(text, snapshot);
        result.Estimate = PriceEstimator.Estimate(result.Listings, result.Listings.Count, [], item, result.RatesFallback);
        result.Estimate.Reasons.Insert(0, "Цены введены вручную.");
        return result;
    }

    /// <summary>Suggestions only; the search is changed when the user picks one.</summary>
    public static List<RefinementSuggestion> Suggest(SmartPriceResult result)
    {
        var list = new List<RefinementSuggestion>();
        var state = result.State;
        var active = state.Active.ToList();
        var found = result.Estimate.Found;
        if (found < 3 && state.Listing != ListingMode.InstantAndInPerson && state.Listing != ListingMode.Any)
            list.Add(new RefinementSuggestion("Мгновенная и лично", "Искать оба вида торговли.", s =>
            {
                var c = s.Clone(); c.Listing = ListingMode.InstantAndInPerson; return c;
            }));
        if (found < 3 && state.ListedWithin is not null)
            list.Add(new RefinementSuggestion("Любое время", "Учитывать и старые объявления.", s =>
            {
                var c = s.Clone(); c.ListedWithin = null; return c;
            }));
        if (found < 3 && active.Any(r => r.TradeId.StartsWith("fractured.", StringComparison.Ordinal)))
            list.Add(new RefinementSuggestion("Расколотые — как обычные", "Искать эти свойства любого происхождения.", s =>
            {
                var c = s.Clone();
                foreach (var r in c.Rows.Where(r => r.TradeId.StartsWith("fractured.", StringComparison.Ordinal)))
                    r.TradeId = "explicit." + r.TradeId["fractured.".Length..];
                return c;
            }));
        if (found < 3 && active.Count > 0)
        {
            if (state.Profile == PriceProfile.Quick)
                list.Add(new RefinementSuggestion("Широкий −10%", "Ослабить числовые границы на 10%.", s =>
                {
                    var c = s.Clone(); c.Profile = PriceProfile.Broad; c.WidenPercent = 10; RangeCalculator.Apply(c); return c;
                }));
            else if (state.RangeMode == RangeMode.Percent && state.RangePercent > 70)
                list.Add(new RefinementSuggestion($"Диапазон {state.RangePercent - 10}%", "Расширить допуск значений.", s =>
                {
                    var c = s.Clone(); c.RangePercent -= 10; RangeCalculator.Apply(c); return c;
                }));
            var weakest = active.Where(r => r.Kind != FilterKind.Property).OrderBy(r => r.Score).FirstOrDefault();
            if (weakest is not null && active.Count > 1)
                list.Add(new RefinementSuggestion($"Без «{Short(weakest.Label)}»", "Убрать наименее важный фильтр.", s =>
                {
                    var c = s.Clone(); c.Profile = PriceProfile.Custom;
                    foreach (var r in c.Rows.Where(r => r.Key == weakest.Key)) r.Enabled = false;
                    return c;
                }));
            var andRows = active.Where(r => r.Group == StatGroupKind.And && r.Kind != FilterKind.Property).ToList();
            if (andRows.Count >= 3)
                list.Add(new RefinementSuggestion($"Любые {andRows.Count - 1} из {andRows.Count}", "Группа COUNT: совпадение не всех модов.", s =>
                {
                    var c = s.Clone(); c.Profile = PriceProfile.Custom;
                    foreach (var r in c.Rows.Where(r => andRows.Any(a => a.Key == r.Key))) r.Group = StatGroupKind.Count;
                    c.CountMin = andRows.Count - 1;
                    return c;
                }));
            if (state.RequiredLevel.IsActive)
                list.Add(new RefinementSuggestion("Без требуемого уровня", "Не ограничивать требуемый уровень.", s =>
                {
                    var c = s.Clone(); c.RequiredLevel.Enabled = false; c.RequiredLevel.IsManual = true; return c;
                }));
            if (state.Quality.IsActive)
                list.Add(new RefinementSuggestion("Без качества", "Не ограничивать качество.", s =>
                {
                    var c = s.Clone(); c.Quality.Enabled = false; c.Quality.IsManual = true; return c;
                }));
            if (state.ItemLevel.IsActive)
                list.Add(new RefinementSuggestion("Без уровня предмета", "Не учитывать ilvl.", s =>
                {
                    var c = s.Clone(); c.ItemLevel.Enabled = false; c.ItemLevel.IsManual = true; return c;
                }));
        }
        else if (found > 200)
        {
            if (state.RangeMode == RangeMode.Percent && state.RangePercent < 100)
                list.Add(new RefinementSuggestion($"Диапазон {Math.Min(100, state.RangePercent + 5)}%", "Сузить допуск значений.", s =>
                {
                    var c = s.Clone(); c.RangePercent = Math.Min(100, c.RangePercent + 5); RangeCalculator.Apply(c); return c;
                }));
            var next = state.Rows.Where(r => r.Resolved && !r.Enabled && r.Score >= 3).OrderByDescending(r => r.Score).FirstOrDefault();
            if (next is not null)
                list.Add(new RefinementSuggestion($"Добавить «{Short(next.Label)}»", "Добавить следующий по важности мод.", s =>
                {
                    var c = s.Clone(); c.Profile = PriceProfile.Custom;
                    foreach (var r in c.Rows.Where(r => r.Key == next.Key)) r.Enabled = true;
                    return c;
                }));
        }
        return list;
    }

    /// <summary>
    /// Optional: how much each active filter moves the median. Runs one extra search per filter through the same rate
    /// limiter, so it is started by the user only.
    /// </summary>
    public async Task<List<SensitivityRow>> AnalyzeSensitivityAsync(SmartPriceResult baseline, TradeSchema? schema, string league,
        IProgress<string>? progress, CancellationToken ct)
    {
        var rows = new List<SensitivityRow>();
        foreach (var row in baseline.State.Active.Where(r => r.Kind != FilterKind.Property).ToList())
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Без «{Short(row.Label)}»…");
            var state = baseline.State.Clone();
            foreach (var r in state.Rows.Where(r => r.Key == row.Key)) r.Enabled = false;
            var result = await CheckAsync(baseline.Item, state, schema, league, ct);
            var median = result.Estimate.Market;
            rows.Add(new SensitivityRow(row.Label, median, median is { } m && baseline.Estimate.Market is { } b ? m - b : null,
                result.Estimate.Found));
        }
        return rows;
    }

    private static string Short(string text) => text.Length > 40 ? text[..39] + "…" : text;
}

/// <summary>Drops results of searches that were replaced by a newer one.</summary>
public sealed class StaleGuard
{
    private int _version;
    public int Next() => Interlocked.Increment(ref _version);
    public bool IsCurrent(int version) => Volatile.Read(ref _version) == version;
}

/// <summary>Runs the last call after a quiet period; earlier calls are cancelled.</summary>
public sealed class Debouncer(TimeSpan delay)
{
    private CancellationTokenSource? _cts;

    public async Task<bool> WaitAsync(CancellationToken outer = default)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        Interlocked.Exchange(ref _cts, cts)?.Cancel();
        try
        {
            await Task.Delay(delay, cts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
