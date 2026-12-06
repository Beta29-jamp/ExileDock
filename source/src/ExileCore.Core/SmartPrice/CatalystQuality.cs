namespace ExileCore.Core.SmartPrice;

/// <summary>Where the value a search uses came from.</summary>
public enum ValueOrigin
{
    /// <summary>Written by the item text; the game already shows quality in it (plain description).</summary>
    AsDisplayed,
    /// <summary>The advanced description marks the modifier "N% Increased": the written value is the base roll.</summary>
    HeaderIncrease,
    /// <summary>Catalyst quality applied because the modifier's tags match it and the value is still inside its base roll range.</summary>
    CatalystTag,
    /// <summary>The game marks the value as one quality cannot change.</summary>
    Unscalable
}

/// <summary>
/// Catalyst quality of rings, amulets and jewels: a typed quality enhances the magnitude of modifiers that carry its tag.
/// <para>Sources: the catalyst list (poe2db.tw/us/Catalysts) for which tag each quality enhances; the advanced item
/// description writes the base roll and "— N% Increased" in the modifier header (the format the open-source Exiled
/// Exchange 2 parser reads); the increased value is rounded down (PoE Overlay II 0.15.0 changelog).</para>
/// </summary>
public static class CatalystQuality
{
    private sealed record Kind(string Id, string Label, string[] Words);

    // Stems that appear both in the quality line ("Quality (Fire Modifiers)", «Качество (свойства огня)») and in the
    // modifier tags ("Fire", «Огонь»).
    private static readonly Kind[] Kinds =
    [
        new("life", "здоровья", ["life", "здоров"]),
        new("defences", "защиты", ["defence", "defense", "armour", "evasion", "energy shield", "защит", "брон", "уклон", "энергетическ"]),
        new("mana", "маны", ["mana", "ман"]),
        new("physical", "физического урона", ["physical", "физическ"]),
        new("fire", "огня", ["fire", "огн", "огон"]),
        new("cold", "холода", ["cold", "холод"]),
        new("lightning", "молнии", ["lightning", "молни"]),
        new("chaos", "хаоса", ["chaos", "хаос"]),
        new("attack", "атак", ["attack", "атак"]),
        new("caster", "чар", ["caster", "чар", "заклинател"]),
        new("speed", "скорости", ["speed", "скорост"]),
        new("attribute", "характеристик", ["attribute", "характеристик", "атрибут"]),
        new("minion", "приспешников", ["minion", "приспешник"])
    ];

    /// <summary>The catalyst kind named by the text inside "Quality (…)", or null for an unknown or untyped quality.</summary>
    public static string? KindOf(string? qualityText) =>
        string.IsNullOrWhiteSpace(qualityText) ? null : Kinds.FirstOrDefault(k => Contains(qualityText, k))?.Id;

    public static string Label(string kind) => Kinds.FirstOrDefault(k => k.Id == kind)?.Label ?? kind;

    /// <summary>True when one of the modifier's tags belongs to the quality kind.</summary>
    public static bool Applies(string kind, IEnumerable<string> tags) =>
        Kinds.FirstOrDefault(k => k.Id == kind) is { } found && tags.Any(tag => Contains(tag, found));

    private static bool Contains(string text, Kind kind) => kind.Words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Value increased by <paramref name="percent"/>, rounded down toward zero; decimal values keep two places.</summary>
    public static double Boost(double value, double percent)
    {
        var scale = Math.Abs(value - Math.Round(value)) > 1e-9 ? 100.0 : 1.0;
        var raised = value + value * percent / 100.0;
        return Math.Truncate((raised + Math.Sign(raised) * 1e-9) * scale) / scale;
    }

    /// <summary>
    /// Sets the effective value of every line. A value is raised only when it is still a base value: the plain description
    /// already shows the final number, and a number above its roll range is not raised a second time.
    /// </summary>
    public static void Apply(PriceItem item)
    {
        var category = ItemCategories.Of(item).Kind;
        var jewellery = category is PriceCategoryKind.Ring or PriceCategoryKind.Amulet or PriceCategoryKind.Jewel or PriceCategoryKind.Unknown;
        foreach (var mod in item.Mods)
            foreach (var line in mod.Lines)
            {
                line.EffectiveValues = null;
                line.QualityApplied = 0;
                line.Origin = ValueOrigin.AsDisplayed;
                line.ValueNote = null;
                if (line.Unscalable || mod.Unscalable)
                {
                    line.Origin = ValueOrigin.Unscalable;
                    continue;
                }
                if (!mod.HasHeader || line.Values.Count == 0) continue;

                double percent = 0;
                var origin = ValueOrigin.AsDisplayed;
                if (mod.HeaderIncrease is { } header && Math.Abs(header) > 1e-9)
                {
                    percent = header;
                    origin = ValueOrigin.HeaderIncrease;
                }
                else if (jewellery && item.CatalystKind is { } kind && item.Quality is > 0 && Applies(kind, mod.Tags))
                {
                    if (line.Ranges.Count == line.Values.Count && line.Ranges.All(r => r is not null))
                    {
                        percent = item.Quality.Value;
                        origin = ValueOrigin.CatalystTag;
                        line.ValueNote = "Качество применено по тегам модификатора: в заголовке нет пометки усиления.";
                    }
                    else line.ValueNote = "Неясно, учтено ли уже качество: значение оставлено как в описании.";
                }
                if (percent == 0) continue;
                // A number beyond its roll range is not a base roll: raising it again would apply the quality twice.
                if (AboveRange(line))
                {
                    line.ValueNote = "Значение выше диапазона ролла — считается уже усиленным, повторно не увеличено.";
                    continue;
                }
                line.EffectiveValues = line.Values.Select(v => Boost(v, percent)).ToList();
                line.QualityApplied = percent;
                line.Origin = origin;
            }
    }

    private static bool AboveRange(ModLine line)
    {
        for (var i = 0; i < line.Values.Count && i < line.Ranges.Count; i++)
        {
            if (line.Ranges[i] is not { } range) continue;
            var top = Math.Max(Math.Abs(range.Min), Math.Abs(range.Max));
            if (Math.Abs(line.Values[i]) > top + 1e-9) return true;
        }
        return false;
    }
}
