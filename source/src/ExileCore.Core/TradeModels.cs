using System.Text.Json.Serialization;

namespace ExileCore.Core;

public sealed class TradeLeague
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("realm")] public string Realm { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    public override string ToString() => Text;
}

public sealed class TradeLeaguesRoot
{
    [JsonPropertyName("result")] public List<TradeLeague> Result { get; set; } = new();
}

public sealed class TradeStatEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
}

public sealed class TradeStatGroup
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("entries")] public List<TradeStatEntry> Entries { get; set; } = new();
}

public sealed class TradeStatsRoot
{
    [JsonPropertyName("result")] public List<TradeStatGroup> Result { get; set; } = new();
}

public sealed class TradeItemEntry
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
}

public sealed class TradeItemGroup
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("entries")] public List<TradeItemEntry> Entries { get; set; } = new();
}

public sealed class TradeItemsRoot
{
    [JsonPropertyName("result")] public List<TradeItemGroup> Result { get; set; } = new();
}

public sealed class TradeSearchResponse
{
    public string QueryId { get; set; } = "";
    public List<string> Ids { get; set; } = new();
    public int Total { get; set; }
    public string Url { get; set; } = "";
}

public sealed class TradeFetchRoot
{
    [JsonPropertyName("result")] public List<TradeFetchEntry> Result { get; set; } = new();
}

public sealed class TradeFetchEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("listing")] public TradeListingInfo? Listing { get; set; }
    [JsonPropertyName("item")] public TradeItemInfo? Item { get; set; }
}

public sealed class TradeListingInfo
{
    [JsonPropertyName("indexed")] public DateTimeOffset? Indexed { get; set; }
    [JsonPropertyName("price")] public TradePrice? Price { get; set; }
    [JsonPropertyName("account")] public TradeAccount? Account { get; set; }
    [JsonPropertyName("whisper")] public string? Whisper { get; set; }
    [JsonPropertyName("method")] public string? Method { get; set; }
}

public sealed class TradePrice
{
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("amount")] public double Amount { get; set; }
    [JsonPropertyName("currency")] public string Currency { get; set; } = "";
}

public sealed class TradeAccount
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("lastCharacterName")] public string? LastCharacterName { get; set; }
    [JsonPropertyName("language")] public string? Language { get; set; }
    [JsonPropertyName("online")] public TradeOnline? Online { get; set; }
}

public sealed class TradeOnline
{
    [JsonPropertyName("league")] public string? League { get; set; }
    [JsonPropertyName("status")] public string? Status { get; set; }
}

public sealed class TradeItemInfo
{
    [JsonPropertyName("icon")] public string? Icon { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("typeLine")] public string? TypeLine { get; set; }
    [JsonPropertyName("baseType")] public string? BaseType { get; set; }
    [JsonPropertyName("rarity")] public string? Rarity { get; set; }
    [JsonPropertyName("ilvl")] public int? Ilvl { get; set; }
    [JsonPropertyName("note")] public string? Note { get; set; }
    [JsonPropertyName("identified")] public bool? Identified { get; set; }
    [JsonPropertyName("corrupted")] public bool? Corrupted { get; set; }
    [JsonPropertyName("fractured")] public bool? Fractured { get; set; }
    /// <summary>Mod lines; the site sends plain strings or objects with "description" depending on the endpoint version.</summary>
    [JsonPropertyName("explicitMods")] public System.Text.Json.JsonElement? ExplicitMods { get; set; }
    [JsonPropertyName("implicitMods")] public System.Text.Json.JsonElement? ImplicitMods { get; set; }
    [JsonPropertyName("fracturedMods")] public System.Text.Json.JsonElement? FracturedMods { get; set; }
    [JsonPropertyName("craftedMods")] public System.Text.Json.JsonElement? CraftedMods { get; set; }
    [JsonPropertyName("desecratedMods")] public System.Text.Json.JsonElement? DesecratedMods { get; set; }
    [JsonPropertyName("runeMods")] public System.Text.Json.JsonElement? RuneMods { get; set; }
    [JsonPropertyName("enchantMods")] public System.Text.Json.JsonElement? EnchantMods { get; set; }
    [JsonPropertyName("properties")] public System.Text.Json.JsonElement? Properties { get; set; }
    [JsonPropertyName("requirements")] public System.Text.Json.JsonElement? Requirements { get; set; }
    /// <summary>"hashes": stat id → indices of the mod lines it matched.</summary>
    [JsonPropertyName("extended")] public System.Text.Json.JsonElement? Extended { get; set; }
}

public sealed class TradeApiException : Exception
{
    public int StatusCode { get; }
    public int? ErrorCode { get; }
    public TimeSpan? RetryAfter { get; }

    public TradeApiException(string message, int statusCode = 0, int? errorCode = null, TimeSpan? retryAfter = null)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        RetryAfter = retryAfter;
    }
}

/// <summary>How much a set of rates can be trusted.</summary>
public enum RateFreshness
{
    /// <summary>Received from the source now.</summary>
    Live,
    /// <summary>The last confirmed answer, less than a day old.</summary>
    Cached,
    /// <summary>The last confirmed answer, older than a day.</summary>
    Stale,
    /// <summary>No confirmed rates at all: nothing is converted.</summary>
    Unavailable
}

/// <summary>
/// One set of exchange rates of one league. The reference currency is the Divine Orb. A rate that the source did not give is
/// absent: no built-in number stands in for it.
/// </summary>
public sealed class CurrencySnapshot
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);
    public string Source { get; set; } = "poe.ninja";
    public string League { get; set; } = "";
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    public bool IsFallback { get; set; }
    public Dictionary<string, double> DivineById { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, double> DivineByName { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> NameById { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> IdByName { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<CurrencyCategory> Categories { get; set; } = new();

    public double? ChaosPerDivine => DivineById.TryGetValue("chaos", out var c) && c > 0 ? 1d / c : null;

    public double? ExaltedPerDivine => DivineById.TryGetValue("exalted", out var e) && e > 0 ? 1d / e : null;

    /// <summary>True when the source's answer holds at least one rate.</summary>
    public bool HasRates => DivineById.Keys.Any(k => !k.Equals("divine", StringComparison.OrdinalIgnoreCase));

    public RateFreshness Freshness(DateTimeOffset now) => !HasRates ? RateFreshness.Unavailable
        : !IsFallback ? RateFreshness.Live
        : now - Updated > StaleAfter ? RateFreshness.Stale : RateFreshness.Cached;

    /// <summary>A short line for the interface that never presents a cached or missing rate as a current one.</summary>
    public string StatusLine(DateTimeOffset now) => Freshness(now) switch
    {
        RateFreshness.Live => "курсы актуальны",
        RateFreshness.Cached => $"нет связи · курсы из кэша от {Updated.LocalDateTime:dd.MM HH:mm}",
        RateFreshness.Stale => $"нет связи · устаревшие курсы от {Updated.LocalDateTime:dd.MM HH:mm}",
        _ => "курсы недоступны"
    };

    public double? LookupDivine(string currencyIdOrName)
    {
        if (string.IsNullOrWhiteSpace(currencyIdOrName)) return null;
        // The reference currency is worth one of itself even without any market data.
        if (currencyIdOrName.Equals("divine", StringComparison.OrdinalIgnoreCase) ||
            currencyIdOrName.Equals("Divine Orb", StringComparison.OrdinalIgnoreCase)) return 1;
        if (DivineById.TryGetValue(currencyIdOrName, out var byId)) return byId;
        return DivineByName.TryGetValue(currencyIdOrName, out var byName) ? byName : null;
    }

    public double? CurrencyToDivine(string currency, double amount)
    {
        var rate = LookupDivine(currency);
        return rate is { } r ? amount * r : null;
    }

    public double? DivineToChaos(double divine) => divine * ChaosPerDivine; // null without a chaos rate
}

public sealed class CurrencyCategory
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string IconName { get; set; } = "";
    public List<CurrencyRateRow> Rows { get; set; } = new();
    public int Count => Rows.Count;
}
