using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace ExileCore.Core.SmartPrice;

/// <summary>Stored by name in the settings: new profiles are added at the end.</summary>
public enum PriceProfile { Quick, Exact, CraftingBase, Custom, Broad }

public enum RangeMode { Percent, MinOnly, MaxOnly, Symmetric, Exact, Custom }

/// <summary>The price page's short item level choices; Custom is a range typed elsewhere.</summary>
public enum IlvlPolicy { Ignore, Min, Exact, Range, Custom }

public enum StatGroupKind { And, Count, Weight, Not }

public enum FilterKind { Stat, Pseudo, Property }

/// <summary>Which listings the search accepts: the trade site's own "status" options.</summary>
public enum ListingMode { InstantBuyout, InstantAndInPerson, InPersonOnline, Any }

/// <summary>The options of the trade site's filters the app offers, with their ids from the saved filter catalogue.</summary>
public static class TradeOptions
{
    public static readonly (ListingMode Mode, string Id, string Label)[] Listing =
    [
        (ListingMode.InstantBuyout, "securable", "Мгновенная покупка"),
        (ListingMode.InstantAndInPerson, "available", "Мгновенная и лично"),
        (ListingMode.InPersonOnline, "online", "Лично, продавец в сети"),
        (ListingMode.Any, "any", "Все объявления")
    ];

    public static readonly (string? Id, string Label)[] ListedWithin =
    [
        (null, "Любое время"), ("1day", "За сутки"), ("3days", "За 3 дня"), ("1week", "За неделю"), ("2weeks", "За 2 недели"),
        ("1month", "За месяц"), ("2months", "За 2 месяца")
    ];

    /// <summary>A restriction on the currency a listing asks for, not the currency prices are shown in.</summary>
    public static readonly (string? Id, string Label)[] PriceCurrency =
    [
        (null, "Любая валюта"), ("exalted_divine", "Возвышения или божественные"), ("exalted", "Сфера возвышения"),
        ("divine", "Божественная сфера"), ("chaos", "Сфера хаоса"), ("annul", "Сфера отмены")
    ];

    public static string ListingId(ListingMode mode) => Listing.First(l => l.Mode == mode).Id;
    public static string ListingLabel(ListingMode mode) => Listing.First(l => l.Mode == mode).Label;
    public static string ListedLabel(string? id) => ListedWithin.FirstOrDefault(l => l.Id == id).Label ?? id ?? "";
    public static string CurrencyLabel(string? id) => PriceCurrency.FirstOrDefault(l => l.Id == id).Label ?? id ?? "";
}

/// <summary>One row of the modifier table: a trade stat, a pseudo stat or an item property (DPS, armour, ...).</summary>
public sealed class FilterRow
{
    public string Key { get; set; } = "";
    public FilterKind Kind { get; set; }
    /// <summary>Trade stat id (stats) or "filter group/filter" (properties, e.g. "equipment_filters/pdps").</summary>
    public string TradeId { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>English catalogue text of the stat (rules work on it for Russian items too).</summary>
    public string TextEn { get; set; } = "";
    /// <summary>The item line as written.</summary>
    public string ItemText { get; set; } = "";
    /// <summary>The item line with effective values (quality included).</summary>
    public string ShownText { get; set; } = "";
    /// <summary>The value the search compares: effective, quality included.</summary>
    public double? Value { get; set; }
    /// <summary>The value as written by the item text (the base roll in the advanced description).</summary>
    public double? BaseValue { get; set; }
    public double QualityApplied { get; set; }
    public string? ValueNote { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    /// <summary>The user typed the bounds: profiles widen them instead of recomputing from the item.</summary>
    public bool IsManual { get; set; }
    public double? ManualMin { get; set; }
    public double? ManualMax { get; set; }
    public bool Enabled { get; set; }
    public StatGroupKind Group { get; set; } = StatGroupKind.And;
    public double Weight { get; set; } = 1;
    /// <summary>Importance score 0…10 used for automatic selection.</summary>
    public double Score { get; set; }
    public string Reason { get; set; } = "";
    public ModSource Source { get; set; }
    public AffixKind Affix { get; set; }
    public TierInfo? Tier { get; set; }
    public int? GameTier { get; set; }
    public double? RollQuality { get; set; }
    public (double Min, double Max)? RollRange { get; set; }
    public bool Resolved { get; set; } = true;
    /// <summary>A total shown for information: the trade site has no filter for it.</summary>
    public bool InfoOnly { get; set; }
    /// <summary>Rows (keys) a pseudo total already includes.</summary>
    public List<string> ContributorKeys { get; set; } = [];
    public bool Negative => Value is < 0;
    public string? Problem { get; set; }
    public List<string> Alternatives { get; set; } = [];

    public bool Selectable => Resolved && !InfoOnly;
    public FilterRow Clone() => (FilterRow)MemberwiseClone();

    public string TierLabel => Tier?.Label ?? (GameTier is { } t ? $"T{t}" : "—");
    public string RollLabel => RollQuality is { } q ? $"{Math.Round(q * 100)}%" : "—";
    public string SourceLabel => Source switch
    {
        ModSource.Implicit => "собственное",
        ModSource.Fractured => "расколотое",
        ModSource.Crafted => "ремесленное",
        ModSource.Enchant => "улучшение",
        ModSource.Corruption => "осквернение",
        ModSource.Rune => "руна",
        ModSource.Desecrated => "очернённое",
        _ => Kind switch { FilterKind.Pseudo => "сумма", FilterKind.Property => "свойство", _ => Affix switch
        {
            AffixKind.Prefix => "префикс", AffixKind.Suffix => "суффикс", AffixKind.Unique => "уникальное", _ => "явное"
        } }
    };
}

/// <summary>Everything that defines a search. Two different states always give different query hashes.</summary>
public sealed class PriceQueryState
{
    public PriceProfile Profile { get; set; } = PriceProfile.Quick;
    public RangeMode RangeMode { get; set; } = RangeMode.Percent;
    public int RangePercent { get; set; } = 100;
    /// <summary>The Broad profile loosens every bound by this percent.</summary>
    public int WidenPercent { get; set; }
    /// <summary>Conditions on the item header; see <see cref="ItemFilters"/>.</summary>
    public RarityFilter Rarity { get; set; } = new();
    public NumberFilter ItemLevel { get; set; } = new();
    public NumberFilter RequiredLevel { get; set; } = new();
    public NumberFilter Quality { get; set; } = new();
    public int MaxAutoMods { get; set; } = 4;
    public ListingMode Listing { get; set; } = ListingMode.InstantBuyout;
    public string? ListedWithin { get; set; }
    public string? PriceCurrency { get; set; }
    public double? PriceMin { get; set; }
    public double? PriceMax { get; set; }
    public bool MatchCorrupted { get; set; } = true;
    public bool IncludeBaseType { get; set; } = true;
    public int? CountMin { get; set; }
    public double? WeightMin { get; set; }
    public List<FilterRow> Rows { get; set; } = [];
    /// <summary>Rows the user chose by hand for Quick and Broad; null while the automatic choice is used.</summary>
    public HashSet<string>? Selection { get; set; }

    public PriceQueryState Clone()
    {
        var copy = (PriceQueryState)MemberwiseClone();
        copy.Rows = Rows.Select(r => r.Clone()).ToList();
        copy.Rarity = Rarity.Clone();
        copy.ItemLevel = ItemLevel.Clone();
        copy.RequiredLevel = RequiredLevel.Clone();
        copy.Quality = Quality.Clone();
        copy.Selection = Selection is null ? null : new HashSet<string>(Selection, StringComparer.Ordinal);
        return copy;
    }

    public IEnumerable<FilterRow> Active => Rows.Where(r => r.Enabled && r.Selectable);
}

public static class RangeCalculator
{
    private static double Floor(double x) => Math.Abs(x) >= 10 || x == Math.Floor(x) ? Math.Floor(x) : Math.Floor(x * 10 + 1e-9) / 10;
    private static double Ceil(double x) => Math.Abs(x) >= 10 || x == Math.Ceiling(x) ? Math.Ceiling(x) : Math.Ceiling(x * 10 - 1e-9) / 10;

    /// <summary>Min/max for a value under the chosen range mode. Negative values are mirrored so "90%" always means "close to the item".</summary>
    public static (double? Min, double? Max) For(double? value, RangeMode mode, int percent)
    {
        if (value is not { } v) return (null, null);
        var p = Math.Clamp(percent, 1, 100) / 100.0;
        return mode switch
        {
            RangeMode.Exact => (v, v),
            RangeMode.MinOnly => v >= 0 ? (Floor(v), null) : (null, Ceil(v)),
            RangeMode.MaxOnly => v >= 0 ? (null, Ceil(v)) : (Floor(v), null),
            RangeMode.Symmetric => (Floor(v - Math.Abs(v) * (1 - p)), Ceil(v + Math.Abs(v) * (1 - p))),
            _ => v >= 0 ? (Floor(v * p + 1e-9), null) : (null, Ceil(v * p - 1e-9))
        };
    }

    /// <summary>
    /// A bound loosened by a percent of itself: a minimum goes down, a maximum goes up. Small whole numbers (skill levels,
    /// charges, free affixes) are kept: 90% of "+3 levels" is not a looser search but a different item.
    /// </summary>
    public static double? Widen(double? bound, bool lower, int percent)
    {
        if (bound is not { } b || percent <= 0) return bound;
        if (Math.Abs(b) <= 5 && b == Math.Floor(b)) return b;
        var delta = Math.Abs(b) * percent / 100.0;
        return lower ? Floor(b - delta + 1e-9) : Ceil(b + delta - 1e-9);
    }

    public static void Apply(PriceQueryState state)
    {
        foreach (var row in state.Rows) Apply(state, row);
    }

    public static void Apply(PriceQueryState state, FilterRow row)
    {
        if (row.IsManual)
        {
            row.Min = Widen(row.ManualMin, true, state.WidenPercent);
            row.Max = Widen(row.ManualMax, false, state.WidenPercent);
            return;
        }
        if (state.RangeMode == RangeMode.Custom) return;
        var (min, max) = For(row.Value, state.RangeMode, state.RangePercent);
        if (state.RangeMode == RangeMode.Exact) (row.Min, row.Max) = (min, max);
        else (row.Min, row.Max) = (Widen(min, true, state.WidenPercent), Widen(max, false, state.WidenPercent));
    }
}

public sealed class TradeQuery
{
    public JsonObject Body { get; init; } = new();
    public string Hash { get; init; } = "";
    public string Json => Body.ToJsonString();
    public List<string> Notes { get; init; } = [];
    /// <summary>Why this search must not be sent: it would look for something else than the item. Null when it is fine.</summary>
    public string? Problem { get; init; }
    /// <summary>Conditions of the search besides the chosen modifiers, in words: nothing is added silently.</summary>
    public List<(string Name, string Value)> Conditions { get; init; } = [];
}

/// <summary>Builds the official trade search body from the item and the query state. Nothing is dropped silently.</summary>
public static class TradeQueryBuilder
{
    public static TradeQuery Build(PriceItem item, PriceQueryState state, TradeSchema? schema)
    {
        var notes = new List<string>();
        var conditions = new List<(string, string)>();
        var query = new JsonObject
        {
            ["status"] = new JsonObject { ["option"] = TradeOptions.ListingId(state.Listing) }
        };
        conditions.Add(("Тип торговли", TradeOptions.ListingLabel(state.Listing)));
        // The site expects its English names. A Russian one that cannot be told for certain is left out, never guessed.
        var russian = item.Language == "ru";
        var type = (russian ? schema?.TradeType(item) : item.BaseType) ?? "";
        string? problem = null;
        var rarity = state.Rarity.Active;
        // A unique item is found by its name, unless the user asks for another rarity.
        var byName = item.IsUnique && rarity is null or "unique" or "uniquefoil";
        if (byName)
        {
            var name = (russian ? schema?.TradeName(item) : item.Name) ?? "";
            if (name.Length > 0) { query["name"] = name; conditions.Add(("Название", name)); }
            else if (russian) problem = RussianName;
            if (type.Length > 0) query["type"] = type;
        }
        else if (type.Length > 0 && (state.IncludeBaseType || !HasCategory(item)))
            query["type"] = type;
        if (query.ContainsKey("type")) conditions.Add(("Базовый тип", type));
        if (russian && type.Length == 0 && item.BaseType.Length > 0)
        {
            if (byName || HasCategory(item)) notes.Add(byName ? RussianBaseByName : RussianBaseByCategory);
            else problem ??= RussianBase;
        }

        var stats = new JsonArray();
        var and = new JsonArray();
        var count = new JsonArray();
        var weight = new JsonArray();
        var not = new JsonArray();
        var filters = new JsonObject();
        foreach (var row in state.Active)
        {
            if (row.Kind == FilterKind.Property)
            {
                AddProperty(filters, row);
                continue;
            }
            var filter = new JsonObject { ["id"] = row.TradeId, ["disabled"] = false };
            var value = new JsonObject();
            if (row.Group == StatGroupKind.Weight)
                value["weight"] = Num(row.Weight);
            else if (row.Group != StatGroupKind.Not)
            {
                if (row.Min is { } min) value["min"] = Num(min);
                if (row.Max is { } max) value["max"] = Num(max);
            }
            if (value.Count > 0) filter["value"] = value;
            (row.Group switch
            {
                StatGroupKind.Count => count, StatGroupKind.Weight => weight, StatGroupKind.Not => not, _ => and
            }).Add(filter);
        }
        stats.Add(new JsonObject { ["type"] = "and", ["filters"] = and });
        if (count.Count > 0)
        {
            var min = Math.Clamp(state.CountMin ?? Math.Max(1, count.Count - 1), 1, count.Count);
            stats.Add(new JsonObject { ["type"] = "count", ["filters"] = count, ["value"] = new JsonObject { ["min"] = min } });
        }
        if (weight.Count > 0)
        {
            var group = new JsonObject { ["type"] = "weight", ["filters"] = weight };
            var weightMin = state.WeightMin ?? state.Active.Where(r => r.Group == StatGroupKind.Weight)
                .Sum(r => r.Weight * Math.Abs(r.Min ?? r.Value ?? 0));
            if (weightMin > 0) group["value"] = new JsonObject { ["min"] = Num(Math.Floor(weightMin)) };
            stats.Add(group);
            notes.Add("Взвешенные группы площадка может отклонить без входа в аккаунт («Query is too complex»).");
        }
        if (not.Count > 0) stats.Add(new JsonObject { ["type"] = "not", ["filters"] = not });
        query["stats"] = stats;

        var typeFilters = new JsonObject();
        if (rarity is not null)
        {
            typeFilters["rarity"] = new JsonObject { ["option"] = rarity };
            conditions.Add(("Редкость", ItemFilters.RarityCondition(rarity)));
        }
        RarityNotes(item, state, rarity, notes);
        if (!query.ContainsKey("type") && !byName && ItemCategories.Of(item).TradeCategory is { } category)
        {
            typeFilters["category"] = new JsonObject { ["option"] = category };
            conditions.Add(("Категория", ItemCategories.Of(item).Label));
        }
        if (state.ItemLevel.IsActive)
        {
            typeFilters["ilvl"] = Range(state.ItemLevel);
            conditions.Add(("Уровень предмета", state.ItemLevel.Describe()));
        }
        if (state.Quality.IsActive)
        {
            typeFilters["quality"] = Range(state.Quality);
            conditions.Add(("Качество", state.Quality.Describe("%")));
            if (item.CatalystKind is not null) notes.Add("Тип качества катализатора площадка не фильтрует — только процент.");
        }
        if (typeFilters.Count > 0) filters["type_filters"] = Wrap(typeFilters);
        if (state.RequiredLevel.IsActive)
        {
            filters["req_filters"] = Wrap(new JsonObject { ["lvl"] = Range(state.RequiredLevel) });
            conditions.Add(("Требуемый уровень", state.RequiredLevel.Describe()));
        }

        var misc = new JsonObject();
        // Corrupted and modifiable items have different prices; they are mixed only when the user turns this off.
        if (state.MatchCorrupted && !item.IsCurrency)
        {
            misc["corrupted"] = new JsonObject { ["option"] = item.Corrupted ? "true" : "false" };
            conditions.Add(("Осквернение", item.Corrupted ? "только осквернённые" : "без осквернённых"));
        }
        if (item.Mirrored) { misc["mirrored"] = new JsonObject { ["option"] = "true" }; conditions.Add(("Отражённый", "да")); }
        if (item.Sanctified) { misc["sanctified"] = new JsonObject { ["option"] = "true" }; conditions.Add(("Освящённый", "да")); }
        if (item.FracturedItem && state.Profile is PriceProfile.Exact or PriceProfile.CraftingBase)
        {
            misc["fractured_item"] = new JsonObject { ["option"] = "true" };
            conditions.Add(("Расколотый", "да"));
        }
        if (item.IsGem && item.GemLevel is { } gemLevel)
        {
            misc["gem_level"] = new JsonObject { ["min"] = gemLevel };
            conditions.Add(("Уровень камня", $"от {gemLevel}"));
        }
        if (item.Unidentified) { misc["identified"] = new JsonObject { ["option"] = "false" }; conditions.Add(("Опознан", "нет")); }
        if (misc.Count > 0) filters["misc_filters"] = Wrap(misc);
        if (item.WaystoneTier is { } tier)
        {
            filters["map_filters"] = Wrap(new JsonObject { ["map_tier"] = new JsonObject { ["min"] = tier, ["max"] = tier } });
            conditions.Add(("Уровень путевого камня", tier.ToString(CultureInfo.InvariantCulture)));
        }

        var trade = new JsonObject();
        if (state.ListedWithin is { Length: > 0 } listed) trade["indexed"] = new JsonObject { ["option"] = listed };
        conditions.Add(("Время размещения", TradeOptions.ListedLabel(state.ListedWithin)));
        if (state.PriceCurrency is not null || state.PriceMin is not null || state.PriceMax is not null)
        {
            var price = new JsonObject();
            if (state.PriceCurrency is { } currency) price["option"] = currency;
            if (state.PriceMin is { } low) price["min"] = Num(low);
            if (state.PriceMax is { } high) price["max"] = Num(high);
            trade["price"] = price;
        }
        conditions.Add(("Валюта цены", TradeOptions.CurrencyLabel(state.PriceCurrency)));
        if (state.PriceMin is not null || state.PriceMax is not null)
            conditions.Add(("Цена", (state.PriceMin is { } from ? $"от {Format(from)}" : "") + (state.PriceMax is { } to ? $" до {Format(to)}" : "")));
        if (trade.Count > 0) filters["trade_filters"] = Wrap(trade);
        if (filters.Count > 0) query["filters"] = filters;

        var body = new JsonObject { ["query"] = query, ["sort"] = new JsonObject { ["price"] = "asc" } };
        if (problem is not null) notes.Add(problem);
        return new TradeQuery { Body = body, Hash = Sha(body.ToJsonString()), Notes = notes, Conditions = conditions, Problem = problem };
    }

    private const string PackHint = " Нужен русский языковой пакет: «Обновления» → «Русская локализация», затем перезапуск.";
    private const string RussianName = "Английское название этого уникального предмета не определено, поэтому поиск не отправлен." + PackHint;
    private const string RussianBase = "Английская база этого предмета не определена, поэтому поиск не отправлен." + PackHint;
    private const string RussianBaseByName = "Базовый тип не определён: поиск только по названию." + PackHint;
    private const string RussianBaseByCategory = "Базовый тип не определён: поиск по категории предмета." + PackHint;

    private static bool HasCategory(PriceItem item) => ItemCategories.Of(item).TradeCategory is not null;

    /// <summary>Warnings for a rarity the chosen modifiers cannot meet. Nothing is removed from the search.</summary>
    private static void RarityNotes(PriceItem item, PriceQueryState state, string? rarity, List<string> notes)
    {
        if (item.IsUnique && rarity is not (null or "unique" or "uniquefoil"))
            notes.Add("Редкость изменена: название уникального предмета в поиске не используется.");
        if (!item.IsUnique && rarity is "unique" or "uniquefoil")
            notes.Add("Уникальные предметы ищутся по названию: свойства этого предмета у них, скорее всего, не совпадут.");
        var explicitRows = state.Active.Where(r => r.Kind == FilterKind.Stat &&
                                                   r.Source is ModSource.Explicit or ModSource.Crafted or ModSource.Fractured or ModSource.Desecrated).ToList();
        if (rarity == "normal" && explicitRows.Count > 0)
            notes.Add("У обычных предметов нет явных свойств: с такой редкостью выбранные свойства не найдутся.");
        if (rarity == "magic" && (explicitRows.Count > 2 || explicitRows.Count(r => r.Affix == AffixKind.Prefix) > 1 ||
                                  explicitRows.Count(r => r.Affix == AffixKind.Suffix) > 1))
            notes.Add("У волшебного предмета не больше одного префикса и одного суффикса — выбранные свойства вместе не найдутся.");
    }

    private static void AddProperty(JsonObject filters, FilterRow row)
    {
        var parts = row.TradeId.Split('/');
        if (parts.Length != 2) return;
        if (filters[parts[0]] is not JsonObject group) filters[parts[0]] = group = Wrap(new JsonObject());
        var inner = (JsonObject)group["filters"]!;
        var range = new JsonObject();
        if (row.Min is { } min) range["min"] = Num(min);
        if (row.Max is { } max) range["max"] = Num(max);
        inner[parts[1]] = range;
    }

    private static JsonObject Range(NumberFilter filter)
    {
        var range = new JsonObject();
        if (filter.Min is { } min) range["min"] = min;
        if (filter.Max is { } max) range["max"] = max;
        return range;
    }
    private static JsonObject Wrap(JsonObject inner) => new() { ["filters"] = inner };
    private static JsonNode Num(double value) =>
        Math.Abs(value - Math.Round(value)) < 1e-9 ? JsonValue.Create((long)Math.Round(value)) : JsonValue.Create(Math.Round(value, 2));

    public static string Sha(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

    public static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
