namespace ExileCore.Core.SmartPrice;

public enum ModSource { Explicit, Implicit, Fractured, Crafted, Enchant, Rune, Desecrated, Corruption, Skill }

public enum AffixKind { Unknown, Prefix, Suffix, Unique, Implicit, Other }

/// <summary>One property line of a modifier, with every number it contains and the roll range when the text shows it.</summary>
public sealed class ModLine
{
    public string Text { get; set; } = "";
    /// <summary>Line without "(min-max)" ranges and source markers; used for stat matching.</summary>
    public string Clean { get; set; } = "";
    public List<double> Values { get; set; } = [];
    /// <summary>Roll ranges written by the advanced item text, one per value ("+139(100-150)").</summary>
    public List<(double Min, double Max)?> Ranges { get; set; } = [];
    /// <summary>Values after quality, when they differ from the written ones; set by <see cref="CatalystQuality.Apply"/>.</summary>
    public List<double>? EffectiveValues { get; set; }
    /// <summary>The numbers the item really has: what the trade site compares.</summary>
    public IReadOnlyList<double> Effective => EffectiveValues ?? Values;
    /// <summary>Percent added to the written values (0 when nothing was added).</summary>
    public double QualityApplied { get; set; }
    public ValueOrigin Origin { get; set; }
    public bool Unscalable { get; set; }
    public string? ValueNote { get; set; }

    /// <summary>The line with the effective numbers instead of the written ones, without roll ranges.</summary>
    public string DisplayText()
    {
        var text = Clean.Length > 0 ? Clean : Text;
        if (EffectiveValues is not { } effective) return text;
        var index = 0;
        return System.Text.RegularExpressions.Regex.Replace(text, @"(?<sign>[-+]?)\d+(?:[.,]\d+)?", m =>
        {
            if (index >= effective.Count) return m.Value;
            var value = effective[index++];
            var sign = m.Groups["sign"].Value == "+" && value >= 0 ? "+" : "";
            return sign + value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        });
    }
}

/// <summary>
/// A modifier of the item. In the advanced text (Ctrl+Alt+C) one affix can have several lines (hybrid); in the plain text
/// every line is its own modifier and the affix it belongs to is unknown.
/// </summary>
public sealed class PriceMod
{
    public List<ModLine> Lines { get; set; } = [];
    public ModSource Source { get; set; } = ModSource.Explicit;
    public AffixKind Affix { get; set; } = AffixKind.Unknown;
    /// <summary>Affix name from the advanced text, for example «of the Whelpling».</summary>
    public string? AffixName { get; set; }
    /// <summary>Tier written by the game in the advanced text (1 is the best).</summary>
    public int? GameTier { get; set; }
    /// <summary>True when the advanced text wrote a "{ … }" header for the modifier: affix kind, tags and increase are known.</summary>
    public bool HasHeader { get; set; }
    /// <summary>Modifier tags from the header ("Elemental", "Fire", "Resistance").</summary>
    public List<string> Tags { get; set; } = [];
    /// <summary>"N% Increased" of the header: how much the game raises this modifier.</summary>
    public double? HeaderIncrease { get; set; }
    public bool Unscalable { get; set; }
    public bool IsHybrid => Lines.Count > 1;
    public string Text => string.Join(" / ", Lines.Select(l => l.Text));
}

public sealed class WeaponDamage
{
    public double PhysicalMin { get; set; }
    public double PhysicalMax { get; set; }
    public double ElementalMin { get; set; }
    public double ElementalMax { get; set; }
    public double ChaosMin { get; set; }
    public double ChaosMax { get; set; }
    public double? AttacksPerSecond { get; set; }
    public double? CriticalChance { get; set; }
    public double? ReloadTime { get; set; }

    public double? PhysicalDps => AttacksPerSecond is { } aps && PhysicalMax > 0 ? (PhysicalMin + PhysicalMax) / 2 * aps : null;
    public double? ElementalDps => AttacksPerSecond is { } aps && ElementalMax > 0 ? (ElementalMin + ElementalMax) / 2 * aps : null;
    public double? ChaosDps => AttacksPerSecond is { } aps && ChaosMax > 0 ? (ChaosMin + ChaosMax) / 2 * aps : null;
    public double? TotalDps => AttacksPerSecond is null ? null : (PhysicalDps ?? 0) + (ElementalDps ?? 0) + (ChaosDps ?? 0);
}

/// <summary>Everything the price check knows about an item. Built from the game's clipboard text (Russian or English).</summary>
public sealed class PriceItem
{
    public string RawText { get; set; } = "";
    public string Language { get; set; } = "en";
    public string ItemClass { get; set; } = "";
    public string RarityText { get; set; } = "";
    public ItemRarity Rarity { get; set; } = ItemRarity.Other;
    public string Name { get; set; } = "";
    public string BaseType { get; set; } = "";
    public int? ItemLevel { get; set; }
    public int? Quality { get; set; }
    /// <summary>Text inside "Quality (…)", for example "Fire Modifiers".</summary>
    public string? QualityKind { get; set; }
    /// <summary>Catalyst kind of a typed quality (see <see cref="CatalystQuality"/>).</summary>
    public string? CatalystKind { get; set; }
    /// <summary>Notes about the import that change how much a value can be trusted.</summary>
    public List<string> Notes { get; set; } = [];
    public int? RequiredLevel { get; set; }
    public int? StackSize { get; set; }
    public int? GemLevel { get; set; }
    public int? WaystoneTier { get; set; }
    public int SocketCount { get; set; }
    public string? Sockets { get; set; }
    public double? Armour { get; set; }
    public double? Evasion { get; set; }
    public double? EnergyShield { get; set; }
    public double? Block { get; set; }
    public double? Spirit { get; set; }
    public WeaponDamage? Weapon { get; set; }
    public Dictionary<string, double> MapProperties { get; set; } = new(StringComparer.Ordinal);
    public bool Corrupted { get; set; }
    public bool TwiceCorrupted { get; set; }
    public bool Mirrored { get; set; }
    public bool Sanctified { get; set; }
    public bool Unidentified { get; set; }
    public bool Unmodifiable { get; set; }
    public bool FracturedItem { get; set; }
    public bool Desecrated { get; set; }
    /// <summary>True when the text came from the advanced description (Ctrl+Alt+C): affix kinds, tiers and ranges are known.</summary>
    public bool Advanced { get; set; }
    public List<PriceMod> Mods { get; set; } = [];
    public List<string> GrantedSkills { get; set; } = [];
    public List<string> UnparsedLines { get; set; } = [];

    public bool IsUnique => Rarity == ItemRarity.Unique;
    public bool IsRare => Rarity == ItemRarity.Rare;
    public bool IsCurrency => Rarity == ItemRarity.Currency || ItemClass.Contains("Currency", StringComparison.OrdinalIgnoreCase) ||
                              ItemClass.Contains("Валюта", StringComparison.OrdinalIgnoreCase);
    public bool IsGem => Rarity == ItemRarity.Gem;
    /// <summary>Neither corrupted, mirrored, sanctified nor marked unmodifiable.</summary>
    public bool CanBeModified => !Corrupted && !Mirrored && !Sanctified && !Unmodifiable;

    /// <summary>
    /// Prefix, suffix and crafted counts of a rare or magic item, or null when the text does not say which affix every
    /// modifier is (plain description, or a header without "Prefix"/"Suffix"): free slots are never guessed.
    /// </summary>
    public (int Prefixes, int Suffixes, int Crafted)? Affixes()
    {
        if (!Advanced || Rarity is not (ItemRarity.Rare or ItemRarity.Magic)) return null;
        var affixes = Mods.Where(m => m.Source is not (ModSource.Implicit or ModSource.Rune or ModSource.Enchant or ModSource.Corruption or ModSource.Skill))
            .ToList();
        if (affixes.Any(m => m.Affix is not (AffixKind.Prefix or AffixKind.Suffix))) return null;
        return (affixes.Count(m => m.Affix == AffixKind.Prefix), affixes.Count(m => m.Affix == AffixKind.Suffix),
            affixes.Count(m => m.Source == ModSource.Crafted));
    }
    public bool HasItem => BaseType.Length > 0 || Name.Length > 0;
    public string DisplayName => Name.Length > 0 && !Name.Equals(BaseType, StringComparison.OrdinalIgnoreCase) ? Name : BaseType;

    /// <summary>The older item model used by the overlay and the item card (works for Russian text too).</summary>
    public ParsedItem ToParsedItem() => new()
    {
        RawText = RawText, ItemClass = ItemClass, RarityText = RarityText, Rarity = Rarity, Name = Name, BaseType = BaseType,
        ItemLevel = ItemLevel, Quality = Quality, Sockets = Sockets, Corrupted = Corrupted, Unidentified = Unidentified, Desecrated = Desecrated,
        Mods = Mods.SelectMany(m => m.Lines.Select(l => new ItemMod
        {
            Text = l.DisplayText(), Values = l.Effective.ToList(), Kind = m.Source.ToString().ToLowerInvariant()
        })).ToList()
    };

    /// <summary>Stable text of the item's semantic state: two items with the same base but other modifiers never share it.</summary>
    public string SemanticKey()
    {
        var parts = new List<string>
        {
            ItemClass, Rarity.ToString(), Name, BaseType, ItemLevel?.ToString() ?? "", Quality?.ToString() ?? "", CatalystKind ?? "",
            SocketCount.ToString(),
            $"{Corrupted}{TwiceCorrupted}{Mirrored}{Sanctified}{Unidentified}{FracturedItem}{Desecrated}",
            $"{Armour}|{Evasion}|{EnergyShield}|{Block}|{Spirit}|{Weapon?.PhysicalDps}|{Weapon?.ElementalDps}|{GemLevel}|{WaystoneTier}"
        };
        parts.AddRange(Mods.Select(m => $"{m.Source}:{m.Affix}:{m.GameTier}:" + string.Join("&",
            m.Lines.Select(l => l.Clean + "=" + string.Join(",", l.Values) + ">" + string.Join(",", l.Effective)))));
        return string.Join("\n", parts);
    }
}
