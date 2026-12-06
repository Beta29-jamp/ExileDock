using System.Globalization;

namespace ExileCore.Core.SmartPrice;

/// <summary>The numeric properties of an item's header that a search can limit.</summary>
public enum ItemFilterKind { ItemLevel, RequiredLevel, Quality }

/// <summary>
/// A search condition on one number of the item header. The item keeps its own value; this only says what the listings
/// must have. A disabled filter or an empty bound is not sent.
/// </summary>
public sealed class NumberFilter
{
    public bool Enabled { get; set; }
    public int? Min { get; set; }
    public int? Max { get; set; }
    /// <summary>Set by the user: a profile switch keeps it.</summary>
    public bool IsManual { get; set; }
    /// <summary>True when the filter limits the search.</summary>
    public bool IsActive => Enabled && (Min is not null || Max is not null);
    public NumberFilter Clone() => (NumberFilter)MemberwiseClone();

    /// <summary>"80–85", "от 80", "до 60" or "ровно 80".</summary>
    public string Describe(string unit = "") => (Min, Max) switch
    {
        ({ } a, { } b) when a == b => $"ровно {a}{unit}",
        ({ } a, { } b) => $"{a}–{b}{unit}",
        ({ } a, null) => $"от {a}{unit}",
        (null, { } b) => $"до {b}{unit}",
        _ => "без ограничения"
    };
}

/// <summary>Which rarity the listings must have: an option id of the trade site's rarity filter, or "any".</summary>
public sealed class RarityFilter
{
    public const string Any = "any";
    public bool Enabled { get; set; }
    public string Option { get; set; } = Any;
    public bool IsManual { get; set; }
    /// <summary>The option the query carries, or null when rarity does not limit the search.</summary>
    public string? Active => Enabled && Option != Any ? Option : null;
    public RarityFilter Clone() => (RarityFilter)MemberwiseClone();
}

/// <summary>The header filters: their defaults per profile, validation and the user's changes.</summary>
public static class ItemFilters
{
    /// <summary>The rarity options of the saved trade filter catalogue (filters-en.json), with "any" for no filter.</summary>
    public static readonly (string Id, string Label, string Condition)[] Rarities =
    [
        (RarityFilter.Any, "Любая", "любая"), ("normal", "Обычная", "обычный"), ("magic", "Магическая", "волшебный"),
        ("rare", "Редкая", "редкий"), ("unique", "Уникальная", "уникальный"), ("uniquefoil", "Уникальная (фольга)", "уникальный (фольга)"),
        ("nonunique", "Не уникальная", "не уникальный")
    ];

    public static string RarityLabel(string id) => Rarities.FirstOrDefault(r => r.Id == id).Label ?? id;
    public static string RarityCondition(string id) => Rarities.FirstOrDefault(r => r.Id == id).Condition ?? id;

    public static string Name(ItemFilterKind kind) => kind switch
    {
        ItemFilterKind.ItemLevel => "Уровень предмета", ItemFilterKind.RequiredLevel => "Требуемый уровень", _ => "Качество"
    };

    public static NumberFilter Of(PriceQueryState state, ItemFilterKind kind) => kind switch
    {
        ItemFilterKind.ItemLevel => state.ItemLevel, ItemFilterKind.RequiredLevel => state.RequiredLevel, _ => state.Quality
    };

    /// <summary>The item's own value, which the filter never changes.</summary>
    public static int? Original(PriceItem item, ItemFilterKind kind) => kind switch
    {
        ItemFilterKind.ItemLevel => item.ItemLevel, ItemFilterKind.RequiredLevel => item.RequiredLevel, _ => item.Quality
    };

    private static (int Low, int High) Limits(ItemFilterKind kind) => kind == ItemFilterKind.ItemLevel ? (1, 100) : (0, 100);

    /// <summary>Why these bounds cannot be searched, or null.</summary>
    public static string? Problem(ItemFilterKind kind, int? min, int? max)
    {
        var (low, high) = Limits(kind);
        if (min < low || min > high || max < low || max > high)
            return $"{Name(kind)}: допустимо от {low.ToString(CultureInfo.InvariantCulture)} до {high}.";
        return min > max ? $"{Name(kind)}: минимум больше максимума." : null;
    }

    /// <summary>The user changed a filter. Invalid bounds are refused and leave the state as it was.</summary>
    public static bool Set(PriceQueryState state, ItemFilterKind kind, bool enabled, int? min, int? max)
    {
        if (Problem(kind, min, max) is not null) return false;
        var filter = Of(state, kind);
        if (filter.Enabled == enabled && filter.Min == min && filter.Max == max) return true;
        filter.Enabled = enabled;
        filter.Min = min;
        filter.Max = max;
        filter.IsManual = true;
        return true;
    }

    public static void SetRarity(PriceQueryState state, bool enabled, string option)
    {
        if (Rarities.All(r => r.Id != option) || state.Rarity.Enabled == enabled && state.Rarity.Option == option) return;
        state.Rarity.Enabled = enabled;
        state.Rarity.Option = option;
        state.Rarity.IsManual = true;
    }

    /// <summary>
    /// What a profile asks of the header. Boxes hold the item's own values even while a filter is off, so switching it on
    /// searches for items like this one. Filters the user changed are kept.
    /// </summary>
    public static void ApplyDefaults(PriceQueryState state, PriceItem item, PriceProfile profile)
    {
        if (profile == PriceProfile.Custom) return;
        var strict = profile is PriceProfile.Exact or PriceProfile.CraftingBase;
        if (!state.Rarity.IsManual)
        {
            var option = item.Rarity switch
            {
                ItemRarity.Unique => "unique",
                ItemRarity.Normal => profile == PriceProfile.CraftingBase ? "nonunique" : "normal",
                ItemRarity.Magic => profile == PriceProfile.CraftingBase ? "nonunique" : "magic",
                ItemRarity.Rare => profile == PriceProfile.CraftingBase ? "nonunique" : "rare",
                _ => profile == PriceProfile.CraftingBase ? "nonunique" : RarityFilter.Any
            };
            state.Rarity = new RarityFilter { Option = option, Enabled = option != RarityFilter.Any };
        }
        if (!state.ItemLevel.IsManual)
            state.ItemLevel = new NumberFilter { Enabled = strict && item.ItemLevel is not null, Min = item.ItemLevel };
        if (!state.RequiredLevel.IsManual)
            state.RequiredLevel = new NumberFilter { Max = item.RequiredLevel };
        if (!state.Quality.IsManual)
            state.Quality = new NumberFilter { Min = item.Quality };
    }

    /// <summary>Forgets the user's changes of the header.</summary>
    public static void Reset(PriceQueryState state) =>
        state.ItemLevel.IsManual = state.RequiredLevel.IsManual = state.Quality.IsManual = state.Rarity.IsManual = false;

    public static bool AnyManual(PriceQueryState state) =>
        state.ItemLevel.IsManual || state.RequiredLevel.IsManual || state.Quality.IsManual || state.Rarity.IsManual;

    // ---------- the price page's short item level choice ----------

    /// <summary>The item level filter as one of the price page's choices.</summary>
    public static IlvlPolicy PolicyOf(PriceQueryState state, PriceItem item)
    {
        var f = state.ItemLevel;
        if (!f.IsActive) return IlvlPolicy.Ignore;
        if (item.ItemLevel is not { } level) return IlvlPolicy.Custom;
        if (f.Min == level && f.Max is null) return IlvlPolicy.Min;
        if (f.Min == level && f.Max == level) return IlvlPolicy.Exact;
        return f.Min == Math.Max(1, level - 2) && f.Max == Math.Min(100, level + 2) ? IlvlPolicy.Range : IlvlPolicy.Custom;
    }

    public static void SetPolicy(PriceQueryState state, PriceItem item, IlvlPolicy policy)
    {
        if (item.ItemLevel is not { } level || policy == IlvlPolicy.Custom) return;
        var (enabled, min, max) = policy switch
        {
            IlvlPolicy.Min => (true, (int?)level, (int?)null),
            IlvlPolicy.Exact => (true, level, level),
            IlvlPolicy.Range => (true, Math.Max(1, level - 2), Math.Min(100, level + 2)),
            _ => (false, level, (int?)null)
        };
        Set(state, ItemFilterKind.ItemLevel, enabled, min, max);
    }
}
