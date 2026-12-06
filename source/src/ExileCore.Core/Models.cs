using System.Globalization;

namespace ExileCore.Core;

public enum ItemRarity
{
    Normal,
    Magic,
    Rare,
    Unique,
    Currency,
    Gem,
    Other
}

public sealed class ItemMod
{
    public string Text { get; set; } = "";
    public string Kind { get; set; } = "explicit";
    public List<double> Values { get; set; } = new();
    public string? StatId { get; set; }
    public string? StatText { get; set; }
    public bool HasSingleValue { get; set; }
    public double? FilterValue { get; set; }

    public bool IsMatched => !string.IsNullOrEmpty(StatId);
}

public sealed class ParsedItem
{
    public string RawText { get; set; } = "";
    public string ItemClass { get; set; } = "";
    public string RarityText { get; set; } = "";
    public ItemRarity Rarity { get; set; } = ItemRarity.Other;
    public string Name { get; set; } = "";
    public string BaseType { get; set; } = "";
    public int? ItemLevel { get; set; }
    public int? Quality { get; set; }
    public string? Sockets { get; set; }
    public bool Corrupted { get; set; }
    public bool Unidentified { get; set; }
    public bool Desecrated { get; set; }
    public string? Note { get; set; }
    public List<ItemMod> Mods { get; set; } = new();
    public List<string> PropertyLines { get; set; } = new();

    public bool HasItem => !string.IsNullOrWhiteSpace(BaseType) || !string.IsNullOrWhiteSpace(Name);
    public bool IsUnique => Rarity == ItemRarity.Unique;
    public bool IsRare => Rarity == ItemRarity.Rare;
    public bool IsCurrency => Rarity == ItemRarity.Currency ||
                              ItemClass.Contains("Currency", StringComparison.OrdinalIgnoreCase);
    public bool IsGem => Rarity == ItemRarity.Gem || ItemClass.Contains("Gem", StringComparison.OrdinalIgnoreCase);
    public bool IsEquipment => ItemClass is not ("Stackable Currency" or "Skill Gems" or "Support Gems" or "Uncut Skill Gems" or "Uncut Support Gems");

    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name) && !string.Equals(Name, BaseType, StringComparison.OrdinalIgnoreCase))
                return Name;
            return string.IsNullOrWhiteSpace(BaseType) ? Name : BaseType;
        }
    }

    public string SearchType => string.IsNullOrWhiteSpace(BaseType) ? Name : BaseType;

    public string RarityLabel => Rarity switch
    {
        ItemRarity.Normal => "Обычный",
        ItemRarity.Magic => "Волшебный",
        ItemRarity.Rare => "Редкий",
        ItemRarity.Unique => "Уникальный",
        ItemRarity.Currency => "Валюта",
        ItemRarity.Gem => "Камень",
        _ => RarityText
    };

    public string RarityKey => Rarity switch
    {
        ItemRarity.Normal => "normal",
        ItemRarity.Magic => "magic",
        ItemRarity.Rare => "rare",
        ItemRarity.Unique => "unique",
        _ => ""
    };

    public string FormatSummary()
    {
        var parts = new List<string>();
        if (ItemLevel is > 0) parts.Add($"ilvl {ItemLevel}");
        if (Quality is > 0) parts.Add($"quality {Quality}%");
        if (!string.IsNullOrWhiteSpace(Sockets)) parts.Add($"sockets {Sockets}");
        return string.Join("  ·  ", parts);
    }

    public static string FormatNumber(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return "—";
        var abs = Math.Abs(value);
        if (abs >= 1000) return value.ToString("0", CultureInfo.InvariantCulture);
        if (abs >= 100) return value.ToString("0.#", CultureInfo.InvariantCulture);
        if (abs >= 10) return value.ToString("0.##", CultureInfo.InvariantCulture);
        if (abs >= 1) return value.ToString("0.##", CultureInfo.InvariantCulture);
        if (abs >= 0.1) return value.ToString("0.###", CultureInfo.InvariantCulture);
        if (abs >= 0.01) return value.ToString("0.####", CultureInfo.InvariantCulture);
        if (abs >= 0.001) return value.ToString("0.#####", CultureInfo.InvariantCulture);
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}

public sealed class PriceListing
{
    public string Name { get; set; } = "";
    public string Account { get; set; } = "";
    public string Character { get; set; } = "";
    public string PriceText { get; set; } = "";
    public string Currency { get; set; } = "";
    public double Amount { get; set; }
    public double? DivineValue { get; set; }
    public double? ChaosValue { get; set; }
    public string Whisper { get; set; } = "";
    public string? IconUrl { get; set; }
    public DateTimeOffset? Indexed { get; set; }
    public bool IsSynthetic { get; set; }

    public string DivineLabel => DivineValue is { } d ? $"{ParsedItem.FormatNumber(d)} divine" : "—";
    public string ChaosLabel => ChaosValue is { } c ? $"{ParsedItem.FormatNumber(c)} chaos" : "";
}

public sealed class PriceResult
{
    public ParsedItem Item { get; set; } = new();
    public List<PriceListing> Listings { get; set; } = new();
    public int Total { get; set; }
    public double? MedianDivine { get; set; }
    public double? MedianChaos { get; set; }
    public double? LowestDivine { get; set; }
    public double? HighestDivine { get; set; }
    public double? LowestChaos { get; set; }
    public double? HighestChaos { get; set; }
    /// <summary>Zero when the rate is not known.</summary>
    public double ChaosPerDivine { get; set; }
    public double ExaltedPerDivine { get; set; }
    public double? MedianExalted { get; set; }
    public double? LowestExalted { get; set; }
    public double? HighestExalted { get; set; }
    public string SourceLabel { get; set; } = "";
    public string? TradeUrl { get; set; }
    public string? Notice { get; set; }
    public string? Error { get; set; }
    public bool IsCurrencyPrice { get; set; }

    public string MedianLabel
    {
        get
        {
            if (MedianDivine is not { } d) return "Нет цены";
            if (d >= 0.1) return $"{ParsedItem.FormatNumber(d)} divine";
            if (MedianChaos is { } c && c >= 1) return $"{ParsedItem.FormatNumber(c)} chaos";
            if (MedianExalted is { } e && e >= 1) return $"{ParsedItem.FormatNumber(e)} exalted";
            if (MedianChaos is { } c2) return $"{ParsedItem.FormatNumber(c2)} chaos";
            return $"{ParsedItem.FormatNumber(d)} divine";
        }
    }

    public string RangeLabel
    {
        get
        {
            if (LowestDivine is not { } lo || HighestDivine is not { } hi) return "";
            if (MedianDivine >= 0.1 || hi >= 1)
                return $"{ParsedItem.FormatNumber(lo)} – {ParsedItem.FormatNumber(hi)} divine";
            if (LowestChaos is { } loC && loC >= 1 && HighestChaos is { } hiC)
                return $"{ParsedItem.FormatNumber(loC)} – {ParsedItem.FormatNumber(hiC)} chaos";
            if (LowestExalted is { } loE && HighestExalted is { } hiE)
                return $"{ParsedItem.FormatNumber(loE)} – {ParsedItem.FormatNumber(hiE)} exalted";
            return "";
        }
    }
}
