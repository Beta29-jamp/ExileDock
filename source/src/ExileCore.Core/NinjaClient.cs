using System.Globalization;
using System.Net;
using System.Text.Json;

namespace ExileCore.Core;

public sealed class NinjaClient : IDisposable
{
    private const string BaseUrl = "https://poe.ninja/poe2/api/economy/";
    private static readonly (string Type, string Name)[] MarketCategories =
    {
        ("Currency", "Валюта"),
        ("Essences", "Сущности"),
        ("Delirium", "Делириум"),
        ("Breach", "Разлом"),
        ("Abyss", "Бездна"),
        ("Fragments", "Фрагменты"),
        ("Runes", "Руны"),
        ("Ritual", "Ритуал"),
        ("SoulCores", "Ядра душ"),
        ("Idols", "Идолы"),
        ("UncutGems", "Неогранённые камни"),
        ("Expedition", "Экспедиция")
    };
    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly Dictionary<string, (DateTimeOffset At, CurrencySnapshot Snapshot)> _memory = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Set by a "429 Too Many Requests" answer: until then nothing is asked.</summary>
    private DateTimeOffset _blockedUntil;
    private static readonly TimeSpan LiveFor = TimeSpan.FromMinutes(10);
    /// <summary>After a failure the source is asked again sooner than after a good answer.</summary>
    private static readonly TimeSpan FallbackFor = TimeSpan.FromMinutes(1);

    public NinjaClient(string? cacheDir = null, HttpMessageHandler? transport = null)
    {
        _cacheDir = cacheDir ?? AppPaths.CacheDir;
        Directory.CreateDirectory(_cacheDir);
        var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All };
        _http = new HttpClient(transport ?? handler) { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ExileDock/1.1 (Windows; local PoE2 companion)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    private const string LeaguesUrl = "https://poe.ninja/poe2/api/data/index-state";

    /// <summary>Current economy leagues; the last successful answer is reused offline. Empty when unknown.</summary>
    public async Task<IReadOnlyList<TradeLeague>> GetLeaguesAsync(CancellationToken ct = default)
    {
        var cachePath = Path.Combine(_cacheDir, "ninja-leagues.json");
        try
        {
            // Startup waits for this answer, so it gets less time than a price request.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(6));
            using var response = await _http.GetAsync(LeaguesUrl, limit.Token);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"poe.ninja: {(int)response.StatusCode}");
            var body = await response.Content.ReadAsStringAsync(limit.Token);
            var leagues = LeagueCatalog.ParseNinja(body);
            if (leagues.Count == 0) throw new InvalidOperationException("poe.ninja returned no leagues");
            try { AppPaths.WriteJsonFile(cachePath, body); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppPaths.Log("poe.ninja league cache write: " + ex.Message);
            }
            return leagues;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            AppPaths.Log("poe.ninja leagues: " + ex.Message);
        }
        try
        {
            return File.Exists(cachePath) ? LeagueCatalog.ParseNinja(await File.ReadAllTextAsync(cachePath, ct)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppPaths.Log("poe.ninja league cache read: " + ex.Message);
            return [];
        }
    }

    public async Task<CurrencySnapshot> GetCurrencyAsync(string league, bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!force && _memory.TryGetValue(league, out var hit) &&
                DateTimeOffset.UtcNow - hit.At < (hit.Snapshot.IsFallback ? FallbackFor : LiveFor))
                return hit.Snapshot;

            var safeLeague = string.Join("_", league.Split(Path.GetInvalidFileNameChars()));
            var cachePath = Path.Combine(_cacheDir, $"ninja-currency-{safeLeague}.json");
            try
            {
                var url = $"{BaseUrl}exchange/current/overview?league={Uri.EscapeDataString(league)}&type=Currency";
                using var response = await GetPoliteAsync(url, ct);
                var body = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException($"poe.ninja: {(int)response.StatusCode}");
                var snapshot = Parse(body, league);
                if (snapshot.DivineById.Count == 0) throw new InvalidOperationException("poe.ninja returned no rates");
                await LoadCategoriesAsync(snapshot, league, ct);
                try
                {
                    await Task.Run(() => AppPaths.WriteJsonFile(cachePath, body), ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppPaths.Log("poe.ninja cache write: " + ex.Message);
                }
                _memory[league] = (DateTimeOffset.UtcNow, snapshot);
                return snapshot;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                if (File.Exists(cachePath))
                {
                    try
                    {
                        var snapshot = Parse(await File.ReadAllTextAsync(cachePath, ct), league);
                        if (snapshot.DivineById.Count > 0)
                        {
                            snapshot.IsFallback = true;
                            snapshot.Updated = File.GetLastWriteTime(cachePath);
                            await LoadCategoriesAsync(snapshot, league, ct);
                            _memory[league] = (DateTimeOffset.UtcNow, snapshot);
                            return snapshot;
                        }
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        // an unreadable cache is the same as no cache
                    }
                }
                var none = Unavailable(league);
                _memory[league] = (DateTimeOffset.UtcNow, none);
                return none;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public static CurrencySnapshot Parse(string body, string league)
    {
        var snapshot = new CurrencySnapshot { League = league };
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var idToName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("items", out var topItems) && topItems.ValueKind == JsonValueKind.Array)
            ReadItems(topItems, idToName, snapshot);
        if (root.TryGetProperty("core", out var core) && core.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            ReadItems(items, idToName, snapshot);

        if (root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
        {
            foreach (var line in lines.EnumerateArray())
            {
                var id = GetString(line, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (!line.TryGetProperty("primaryValue", out var value) || !value.TryGetDouble(out var divine)) continue;
                if (divine <= 0 || !double.IsFinite(divine)) continue;
                snapshot.DivineById[id] = divine;
                if (idToName.TryGetValue(id, out var name))
                    snapshot.DivineByName[name] = divine;
            }
        }
        return snapshot;
    }

    private static void ReadItems(JsonElement items, Dictionary<string, string> idToName, CurrencySnapshot snapshot)
    {
        foreach (var item in items.EnumerateArray())
        {
            var id = GetString(item, "id");
            var name = GetString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;
            idToName[id] = name;
            snapshot.NameById[id] = name;
            snapshot.IdByName[name] = id;
        }
    }

    private async Task LoadCategoriesAsync(CurrencySnapshot snapshot, string league, CancellationToken ct)
    {
        var tasks = MarketCategories.Select(async definition =>
        {
            try
            {
                if (definition.Type == "Currency")
                    return BuildCategory(definition, snapshot);
                var url = $"{BaseUrl}exchange/current/overview?league={Uri.EscapeDataString(league)}&type={definition.Type}";
                using var response = await GetPoliteAsync(url, ct);
                if (!response.IsSuccessStatusCode) return null;
                var body = await response.Content.ReadAsStringAsync(ct);
                var categorySnapshot = Parse(body, league);
                return BuildCategory(definition, categorySnapshot);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return null;
            }
        });
        var categories = await Task.WhenAll(tasks);
        snapshot.Categories = categories.Where(c => c is { Rows.Count: > 0 }).Cast<CurrencyCategory>().ToList();
        if (snapshot.Categories.Count == 0 && snapshot.HasRates)
            snapshot.Categories.Add(BuildCategory(("Currency", "Валюта"), snapshot));
    }

    private static CurrencyCategory BuildCategory((string Type, string Name) definition, CurrencySnapshot data)
    {
        var rows = data.DivineById
            .Select(pair => new CurrencyRateRow
            {
                Id = pair.Key,
                Name = data.NameById.TryGetValue(pair.Key, out var name) ? name : PrettyName(pair.Key),
                DivineValue = pair.Value,
                ChaosValue = pair.Value * (data.ChaosPerDivine ?? 0)
            })
            .OrderByDescending(r => r.DivineValue)
            .ToList();
        var iconName = definition.Type == "Currency"
            ? "Divine Orb"
            : rows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Name))?.Name ?? "";
        return new CurrencyCategory
        {
            Id = definition.Type,
            Name = definition.Name,
            IconName = iconName,
            Rows = rows
        };
    }

    public static IReadOnlyList<CurrencyRateRow> TopRows(CurrencySnapshot snapshot, int take = 12)
    {
        var names = snapshot.NameById;
        var order = new[] { "divine", "exalted", "chaos", "alch", "regal", "vaal", "annul", "artificer", "chance", "transmutation", "augmentation", "alteration", "mirror", "hinekoras-lock" };
        var rows = new List<CurrencyRateRow>();
        foreach (var id in order)
        {
            if (!snapshot.DivineById.TryGetValue(id, out var divine)) continue;
            if (rows.Any(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) continue;
            var name = names.TryGetValue(id, out var n) ? n : PrettyName(id);
            rows.Add(new CurrencyRateRow
            {
                Id = id,
                Name = name,
                DivineValue = divine,
                ChaosValue = divine * (snapshot.ChaosPerDivine ?? 0)
            });
        }
        foreach (var pair in snapshot.DivineById.OrderByDescending(p => p.Value))
        {
            if (rows.Count >= take) break;
            if (rows.Any(r => r.Id.Equals(pair.Key, StringComparison.OrdinalIgnoreCase))) continue;
            var name = names.TryGetValue(pair.Key, out var n) ? n : PrettyName(pair.Key);
            rows.Add(new CurrencyRateRow
            {
                Id = pair.Key,
                Name = name,
                DivineValue = pair.Value,
                ChaosValue = pair.Value * (snapshot.ChaosPerDivine ?? 0)
            });
        }
        return rows.OrderByDescending(r => r.DivineValue).Take(take).ToList();
    }

    private static string PrettyName(string id) => id switch
    {
        "mirror" => "Mirror of Kalandra",
        "hinekoras-lock" => "Hinekora's Lock",
        "annul" => "Orb of Annulment",
        "chance" => "Orb of Chance",
        "vaal" => "Vaal Orb",
        "alch" => "Orb of Alchemy",
        "regal" => "Regal Orb",
        "transmutation" => "Orb of Transmutation",
        "augmentation" => "Orb of Augmentation",
        "alteration" => "Orb of Alteration",
        "artificer" => "Artificer's Orb",
        "divine" => "Divine Orb",
        "chaos" => "Chaos Orb",
        "exalted" => "Exalted Orb",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(id.Replace('-', ' '))
    };

    /// <summary>What is known when the source cannot be reached and nothing was cached: nothing.</summary>
    public static CurrencySnapshot Unavailable(string league) => new() { League = league, IsFallback = true };

    /// <summary>One request; after "429" the client keeps quiet for the time the server asked for.</summary>
    private async Task<HttpResponseMessage> GetPoliteAsync(string url, CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow < _blockedUntil) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            var wait = retry?.Delta ?? (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromMinutes(1));
            _blockedUntil = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 5, 900));
            AppPaths.Log($"poe.ninja: 429, no requests until {_blockedUntil:HH:mm:ss}Z");
        }
        return response;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public void Dispose() => _http.Dispose();
}

public sealed class CurrencyRateRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double DivineValue { get; set; }
    public double ChaosValue { get; set; }

    public string DivineLabel => DivineValue >= 1 || ChaosValue <= 0
        ? $"{ParsedItem.FormatNumber(DivineValue)} div"
        : $"{ParsedItem.FormatNumber(ChaosValue)} chaos";
}
