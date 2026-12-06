using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExileCore.Core;

/// <summary>
/// The official PoE 2 trade API, used the way the site's own public endpoints allow: no account, no POESESSID, no
/// browser automation and no attempt to get around Cloudflare. Every response carries the server's rate-limit rules
/// (X-Rate-Limit-*); the client waits before a request that would exceed them and honours Retry-After after a 429.
/// </summary>
public sealed class TradeClient : IDisposable
{
    public const string LiveUnavailable = "Поиск объявлений через API выключен. Откройте PoE 2 Trade или импортируйте предмет в Smart Trade.";
    private const string BaseUrl = "https://www.pathofexile.com";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _cacheDir;
    private readonly bool _live;
    private readonly HttpClient? _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Earliest moment the next request of each endpoint kind may go out, from the server's own rate-limit state.
    private readonly Dictionary<string, DateTimeOffset> _nextAllowed = new(StringComparer.Ordinal);

    /// <param name="live">False keeps the client offline (only the local catalog), as tests and isolated tools need.</param>
    public TradeClient(string? cacheDir = null, bool live = true)
    {
        _cacheDir = cacheDir ?? AppPaths.CacheDir;
        _live = live;
        if (!live) return;
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        var version = typeof(TradeClient).Assembly.GetName().Version?.ToString(3) ?? "2";
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"ExileDock/{version} (Windows; Path of Exile 2 price check)");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public bool IsLive => _live;

    public string LeagueUrl(string league, string queryId) =>
        BrowserSmartTradeProvider.Search(league).AbsoluteUri + "/" + Uri.EscapeDataString(queryId);

    public string MarketUrl(string league, string? type = null) => BrowserSmartTradeProvider.Search(league).AbsoluteUri;

    /// <summary>The official search page with the query passed in the site's standard <c>q</c> parameter, opened in the browser.</summary>
    public string SearchUrl(string league, JsonObject query) =>
        BrowserSmartTradeProvider.Search(league).AbsoluteUri + "?q=" + Uri.EscapeDataString(query.ToJsonString());

    public async Task<List<TradeLeague>> GetLeaguesAsync(CancellationToken ct = default)
    {
        var root = await GetCatalogAsync<TradeLeaguesRoot>("/api/trade2/data/leagues", "leagues.json", TimeSpan.FromHours(1), false, ct)
            .ConfigureAwait(false);
        return root?.Result.Where(l => l.Realm == "poe2").ToList() ?? [];
    }

    public async Task<TradeStatsRoot> GetStatsAsync(bool force = false, CancellationToken ct = default) =>
        await GetCatalogAsync<TradeStatsRoot>("/api/trade2/data/stats", "stats.json", TimeSpan.FromHours(12), force, ct).ConfigureAwait(false) ?? new();

    public async Task<TradeItemsRoot> GetItemsAsync(bool force = false, CancellationToken ct = default) =>
        await GetCatalogAsync<TradeItemsRoot>("/api/trade2/data/items", "items.json", TimeSpan.FromHours(12), force, ct).ConfigureAwait(false) ?? new();

    /// <summary>Russian texts of the same catalogues (same ids), used to read item text copied from the Russian client.</summary>
    public async Task<TradeStatsRoot?> GetStatsRuAsync(bool force = false, CancellationToken ct = default) =>
        await GetCatalogAsync<TradeStatsRoot>("/api/trade2/data/stats", "stats-ru.json", TimeSpan.FromHours(12), force, ct, RuUrl).ConfigureAwait(false);

    public async Task<TradeItemsRoot?> GetItemsRuAsync(bool force = false, CancellationToken ct = default) =>
        await GetCatalogAsync<TradeItemsRoot>("/api/trade2/data/items", "items-ru.json", TimeSpan.FromHours(12), force, ct, RuUrl).ConfigureAwait(false);

    private const string RuUrl = "https://ru.pathofexile.com";

    public async Task<TradeSearchResponse> SearchAsync(string league, JsonObject query, CancellationToken ct = default)
    {
        if (!_live) throw new TradeApiException(LiveUnavailable);
        ct.ThrowIfCancellationRequested();
        var url = $"{BaseUrl}/api/trade2/search/poe2/{Uri.EscapeDataString(league.Trim())}";
        var body = await SendAsync("search", () => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(query.ToJsonString(), Encoding.UTF8, "application/json")
        }, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var result = new TradeSearchResponse
        {
            QueryId = root.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
            Total = root.TryGetProperty("total", out var total) && total.TryGetInt32(out var t) ? t : 0
        };
        if (root.TryGetProperty("result", out var ids) && ids.ValueKind == JsonValueKind.Array)
            foreach (var item in ids.EnumerateArray())
                if (item.GetString() is { Length: > 0 } value) result.Ids.Add(value);
        result.Url = result.QueryId.Length > 0 ? LeagueUrl(league, result.QueryId) : SearchUrl(league, query);
        return result;
    }

    public async Task<List<TradeFetchEntry>> FetchAsync(string league, IReadOnlyList<string> ids, string queryId, CancellationToken ct = default)
    {
        if (!_live) throw new TradeApiException(LiveUnavailable);
        var entries = new List<TradeFetchEntry>();
        // The site returns at most ten listings per request; more ids go out as further requests under the same limits.
        foreach (var batch in ids.Chunk(FetchBatch))
        {
            var url = $"{BaseUrl}/api/trade2/fetch/{string.Join(',', batch.Select(Uri.EscapeDataString))}?query={Uri.EscapeDataString(queryId)}";
            var body = await SendAsync("fetch", () => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
            entries.AddRange(JsonSerializer.Deserialize<TradeFetchRoot>(body, JsonOptions)?.Result ?? []);
        }
        return entries;
    }

    public const int FetchBatch = 10;

    /// <summary>One request at a time; waits for the window the server announced for this endpoint kind.</summary>
    private async Task<string> SendAsync(string kind, Func<HttpRequestMessage> create, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_nextAllowed.TryGetValue(kind, out var next) && next > DateTimeOffset.UtcNow)
            {
                var wait = next - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.FromSeconds(20))
                    throw new TradeApiException($"Лимит запросов trade API: следующий запрос через {Math.Ceiling(wait.TotalSeconds)} с.", 429, null, wait);
                await Task.Delay(wait, ct).ConfigureAwait(false);
            }
            using var request = create();
            using var response = await _http!.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            _nextAllowed[kind] = NextAllowed(response);
            if (!response.IsSuccessStatusCode) throw BuildApiError(response, body);
            return body;
        }
        catch (HttpRequestException ex)
        {
            throw new TradeApiException("Нет связи с сайтом Path of Exile: " + ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TradeApiException("Сайт Path of Exile не ответил вовремя. Повторите позже.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reads X-Rate-Limit-{rule} ("max:period:penalty", …) and X-Rate-Limit-{rule}-State ("hits:period:restricted", …).
    /// When a window is one request from its limit, or the server reports a restriction, the next request waits it out.
    /// </summary>
    internal static DateTimeOffset NextAllowed(HttpResponseMessage response)
    {
        var now = DateTimeOffset.UtcNow;
        var next = now;
        if (response.Headers.RetryAfter?.Delta is { } retry) next = Max(next, now + retry);
        if (!response.Headers.TryGetValues("X-Rate-Limit-Rules", out var rules)) return next;
        foreach (var rule in string.Join(',', rules).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!response.Headers.TryGetValues($"X-Rate-Limit-{rule}", out var limitValues) ||
                !response.Headers.TryGetValues($"X-Rate-Limit-{rule}-State", out var stateValues)) continue;
            var limits = Parse(string.Join(',', limitValues));
            var states = Parse(string.Join(',', stateValues));
            foreach (var (max, period, _) in limits)
            {
                var state = states.FirstOrDefault(s => s.Second == period);
                if (state.Third > 0) next = Max(next, now + TimeSpan.FromSeconds(state.Third));
                else if (state.First >= max - 1) next = Max(next, now + TimeSpan.FromSeconds(period));
            }
        }
        return next;

        static List<(int First, int Second, int Third)> Parse(string text) =>
            text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => part.Split(':'))
                .Where(p => p.Length == 3 && p.All(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
                .Select(p => (int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture),
                    int.Parse(p[2], CultureInfo.InvariantCulture)))
                .ToList();
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>Trade data (leagues, stats, items): fresh local copy first, then the API, then any older local copy.</summary>
    private async Task<T?> GetCatalogAsync<T>(string path, string filename, TimeSpan ttl, bool force, CancellationToken ct,
        string host = BaseUrl) where T : class
    {
        ct.ThrowIfCancellationRequested();
        var file = Path.Combine(_cacheDir, filename);
        var cached = await ReadCatalogAsync<T>(file, ct).ConfigureAwait(false);
        var fresh = File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < ttl;
        if (!_live || (cached is not null && fresh && !force)) return cached;
        try
        {
            var body = await SendAsync("data", () => new HttpRequestMessage(HttpMethod.Get, host + path), ct).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<T>(body, JsonOptions);
            if (result is null) return cached;
            try
            {
                Directory.CreateDirectory(_cacheDir);
                AppPaths.WriteJsonFile(file, body);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppPaths.Log("trade catalog write: " + ex.Message);
            }
            return result;
        }
        catch (Exception ex) when ((ex is TradeApiException or JsonException) && !ct.IsCancellationRequested)
        {
            AppPaths.Log($"trade catalog {filename}: {ex.Message}");
            return cached;
        }
    }

    private static async Task<T?> ReadCatalogAsync<T>(string file, CancellationToken ct) where T : class
    {
        try
        {
            if (!File.Exists(file)) return null;
            await using var stream = File.OpenRead(file);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppPaths.Log("trade local catalog: " + ex.Message);
            return null;
        }
    }

    private static TradeApiException BuildApiError(HttpResponseMessage response, string body)
    {
        var status = (int)response.StatusCode;
        int? code = null;
        var message = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                if (error.TryGetProperty("code", out var c) && c.TryGetInt32(out var parsed)) code = parsed;
                if (error.TryGetProperty("message", out var m)) message = m.GetString() ?? "";
            }
        }
        catch (JsonException)
        {
            // Cloudflare page or empty body.
        }
        if (status == 429)
            return new TradeApiException("Лимит запросов trade API исчерпан. Подождите и повторите.", status, code,
                response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10));
        if (status == 403)
            return new TradeApiException("Сайт Path of Exile сейчас не принимает запросы ExileDock (защита Cloudflare). " +
                "Откройте поиск кнопкой TRADE — он откроется в браузере с этим предметом.", status, code);
        if (message.Contains("Unknown item base type", StringComparison.OrdinalIgnoreCase))
            return new TradeApiException("Этот базовый тип не найден в текущей лиге.", status, code);
        if (string.IsNullOrWhiteSpace(message))
            return new TradeApiException(status >= 500 ? "Сервер Path of Exile временно недоступен." : $"Trade API вернул ошибку {status}.", status, code);
        return new TradeApiException(message switch
        {
            "Invalid query" => "Некорректный поисковый запрос.",
            "Too many requests" => "Слишком много запросов. Подождите.",
            _ => message
        }, status, code);
    }

    public void Dispose()
    {
        _http?.Dispose();
        _gate.Dispose();
    }
}
