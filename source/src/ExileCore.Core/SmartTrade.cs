using System.Globalization;

namespace ExileCore.Core;

public enum TradeSearchMode { Manual, Smart, Similar, Upgrade }

public sealed record SmartTradeRequest(string League, string Slot, TradeSearchMode Mode, string Objective,
    string? BaseType, decimal? MaxDivine, bool KeepEhp, double? MinResistance = null,
    string? Rarity = null, int? ItemLevel = null, SmartTradeLimits? Limits = null, SmartTradeWeights? Weights = null);

public sealed record SmartTradeLimits(double? Ehp, double? Life, double? EnergyShield, double? ChaosResist);

public sealed record SmartTradeWeights(double Damage = 1, double Defence = 1, double Life = 0, double Shield = 0,
    double Resists = 0, double MaximumHit = 0, double Price = 0);

public sealed record TradeFilterHint(string Name, string? Minimum, string Source, string? VerifiedId = null);

public sealed record SmartTradePrice(decimal Amount, string Currency);
public sealed record SmartTradeRate(string League, string Currency, decimal DivinePerUnit, DateTimeOffset Observed, string Source);
public sealed record SmartTradeValue(SmartTradePrice Original, decimal? Divine, SmartTradeRate? Rate, string Availability);

public sealed record SmartTradeListing(string Raw, string Name, string BaseType, SmartTradePrice? Price,
    Uri? OfficialLink, string Source);

public interface ISmartTradeProvider
{
    string Name { get; }
}

public sealed class BrowserSmartTradeProvider : ISmartTradeProvider
{
    public string Name => "PoE 2 Trade";

    public static Uri Search(string league)
    {
        if (string.IsNullOrWhiteSpace(league) || league.Length > 100 || league.Any(char.IsControl))
            throw new ArgumentException("Выберите или введите название лиги.");
        return new Uri("https://www.pathofexile.com/trade2/search/poe2/" + Uri.EscapeDataString(league.Trim()));
    }

    /// <summary>
    /// The official search page with the prepared filters passed in the standard <c>q</c> parameter, so the site opens with
    /// them already applied. Only filters whose ids are confirmed by the site's own data (api/trade2/data/filters) are sent:
    /// online status, item category of the slot, base type, rarity, minimum item level and maximum price in Divine.
    /// Modifier hints have no verified stat ids and stay in the text for manual entry.
    /// </summary>
    public static Uri Search(SmartTradeRequest request) => new(Search(request.League).AbsoluteUri + "?q=" +
        Uri.EscapeDataString(Query(request).ToJsonString()));

    /// <summary>Category option ids of the official PoE 2 trade site for each equipment slot.</summary>
    public static string? Category(string slot) => slot switch
    {
        "Ring 1" or "Ring 2" => "accessory.ring",
        "Amulet" => "accessory.amulet",
        "Belt" => "accessory.belt",
        "Helmet" => "armour.helmet",
        "Body Armour" => "armour.chest",
        "Gloves" => "armour.gloves",
        "Boots" => "armour.boots",
        "Flask 1" => "flask.life",
        "Flask 2" => "flask.mana",
        "Charm 1" or "Charm 2" or "Charm 3" => "flask.charm",
        "Weapon 1" or "Weapon 1 Swap" => "weapon",
        // The off hand can hold a weapon, a shield, a focus or a quiver: no category, the base type narrows it.
        _ => null
    };

    public static System.Text.Json.Nodes.JsonObject Query(SmartTradeRequest request)
    {
        var query = new System.Text.Json.Nodes.JsonObject { ["status"] = new System.Text.Json.Nodes.JsonObject { ["option"] = "online" } };
        if (!string.IsNullOrWhiteSpace(request.BaseType)) query["type"] = request.BaseType.Trim();
        var type = new System.Text.Json.Nodes.JsonObject();
        if (Category(request.Slot) is { } category) type["category"] = new System.Text.Json.Nodes.JsonObject { ["option"] = category };
        var rarity = request.Rarity?.Trim().ToLowerInvariant();
        if (rarity is "normal" or "magic" or "rare" or "unique")
            type["rarity"] = new System.Text.Json.Nodes.JsonObject { ["option"] = rarity };
        if (request.ItemLevel is int level and > 0) type["ilvl"] = new System.Text.Json.Nodes.JsonObject { ["min"] = level };
        var filters = new System.Text.Json.Nodes.JsonObject();
        if (type.Count > 0) filters["type_filters"] = new System.Text.Json.Nodes.JsonObject { ["filters"] = type };
        if (request.MaxDivine is decimal max and > 0)
            filters["trade_filters"] = new System.Text.Json.Nodes.JsonObject
            {
                ["filters"] = new System.Text.Json.Nodes.JsonObject
                {
                    ["price"] = new System.Text.Json.Nodes.JsonObject { ["option"] = "divine", ["max"] = max }
                }
            };
        if (filters.Count > 0) query["filters"] = filters;
        return new System.Text.Json.Nodes.JsonObject
        {
            ["query"] = query,
            ["sort"] = new System.Text.Json.Nodes.JsonObject { ["price"] = "asc" }
        };
    }

    public static Uri? ValidateLink(string? link)
    {
        if (!Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IdnHost.Equals("www.pathofexile.com", StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || !uri.AbsolutePath.StartsWith("/trade2/search/poe2/", StringComparison.Ordinal) ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        return uri;
    }

    public static string Describe(SmartTradeRequest request, IEnumerable<TradeFilterHint> modifiers)
    {
        var category = request.Slot.Split(' ')[0] switch
        {
            "Ring" => "Ring", "Flask" => "Flask", "Charm" => "Charm",
            "Weapon" => null, _ => request.Slot
        };
        var lines = new List<string> { $"Лига: {request.League}", $"Слот: {request.Slot}", "Статус: Online" };
        if (category is not null) lines.Add("Категория поиска: " + category);
        if (!string.IsNullOrWhiteSpace(request.BaseType)) lines.Add("База: " + request.BaseType);
        if (!string.IsNullOrWhiteSpace(request.Rarity)) lines.Add("Редкость: " + request.Rarity);
        if (request.ItemLevel is int level) lines.Add("Мин. уровень предмета: " + level);
        if (request.MaxDivine is decimal max) lines.Add($"Макс. цена: {max} бож. сф.");
        lines.Add("«PoE 2 Trade ↗» откроет сайт с этими фильтрами: категория, база, редкость, уровень предмета и цена.");
        var hints = modifiers.ToList();
        if (hints.Count > 0)
        {
            lines.Add("Модификаторы ниже добавь на сайте вручную (Stat Filters):");
            lines.AddRange(hints.Select(m => $"{m.Name}{(m.Minimum is null ? "" : " ≥ " + m.Minimum)} · {m.Source}"));
        }
        return string.Join(Environment.NewLine, lines);
    }
}

public interface ISmartTradeListingProvider : ISmartTradeProvider
{
    SmartTradeListing Import(string text, SmartTradePrice? price, string? url);
}

public sealed class ClipboardSmartTradeProvider : ISmartTradeListingProvider
{
    public string Name => "Ручной импорт";

    public SmartTradeListing Import(string text, SmartTradePrice? price, string? url)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 32_768 || text.Contains('\0'))
            throw new FormatException("Вставьте текст одного предмета PoE 2 объёмом до 32 КиБ.");
        var lines = text.ReplaceLineEndings("\n").Trim().Split('\n');
        if (lines.Count(line => line.TrimStart().StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase)) != 1)
            throw new FormatException("Ожидается один предмет в формате PoE 2 с полем Rarity.");
        var market = lines.FirstOrDefault(line => line.StartsWith("Note: ~price ", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("Note: ~b/o ", StringComparison.OrdinalIgnoreCase));
        if (price is null && market?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, _, var quantity, var currency] &&
            decimal.TryParse(quantity, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount > 0)
            price = new(amount, currency);
        var raw = string.Join("\n", lines.Where(line => !line.StartsWith("Note:", StringComparison.OrdinalIgnoreCase)));
        var parsed = ParseItem(raw);
        if (!parsed.HasItem || parsed.IsCurrency || string.IsNullOrWhiteSpace(parsed.BaseType))
            throw new FormatException("Это не предмет экипировки.");
        var link = BrowserSmartTradeProvider.ValidateLink(url);
        if (!string.IsNullOrWhiteSpace(url) && link is null)
            throw new FormatException("Допустима ссылка на поиск официального PoE 2 Trade.");
        return new(raw, parsed.Name, parsed.BaseType, price, link, Name);
    }

    public static ParsedItem ParseItem(string raw)
    {
        var text = raw.ReplaceLineEndings("\n");
        var lines = text.Split('\n').ToList();
        if (!lines.Any(line => line.Trim().All(c => c == '-') && line.Trim().Length >= 4))
        {
            var metadata = lines.FindIndex(line => line.StartsWith("Implicits:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Item Level:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Quality:", StringComparison.OrdinalIgnoreCase));
            if (metadata >= 1) lines.Insert(metadata, "--------");
        }
        return ItemParser.Parse(string.Join("\n", lines));
    }
}

public static class SmartTradeCurrency
{
    public static string Key(string name) => name.Trim().ToLowerInvariant() switch
    {
        "div" or "divine orb" => "divine",
        "ex" or "exalted orb" => "exalted",
        "chaos orb" => "chaos",
        var value => value
    };

    public static SmartTradeValue Normalize(SmartTradePrice price, string league, IEnumerable<SmartTradeRate> rates,
        DateTimeOffset now)
    {
        if (price.Amount <= 0) return new(price, null, null, "Некорректная цена");
        var key = Key(price.Currency);
        if (key == "divine") return new(price, price.Amount, null, "Исходная цена");
        var rate = rates.Where(r => string.Equals(r.League, league, StringComparison.OrdinalIgnoreCase) &&
            Key(r.Currency) == key && r.DivinePerUnit > 0 && r.Observed <= now)
            .OrderByDescending(r => r.Observed).FirstOrDefault();
        if (rate is null) return new(price, null, null, "Курс для этой лиги отсутствует");
        if (now - rate.Observed > TimeSpan.FromHours(24)) return new(price, null, rate, "Курс старше 24 ч");
        try { return new(price, price.Amount * rate.DivinePerUnit, rate, "Курс: " + rate.Source); }
        catch (OverflowException) { return new(price, null, rate, "Цена вне диапазона"); }
    }
}

public sealed record SmartTradeSearchEntry(SmartTradeRequest Request, DateTimeOffset Created, string? Label);

public static class SmartTradeJournal
{
    public static T[] Read<T>(string file)
    {
        try
        {
            return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<T[]>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            AppPaths.Log("smart trade journal load: " + ex.Message);
            AppPaths.PreserveUnreadable(file);
            return [];
        }
    }

    public static void Write<T>(string file, IEnumerable<T> records) =>
        AppPaths.WriteJsonFile(file, System.Text.Json.JsonSerializer.Serialize(records.Take(30)));
}
