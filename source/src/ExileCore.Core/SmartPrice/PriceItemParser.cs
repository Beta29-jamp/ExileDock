using System.Globalization;
using System.Text.RegularExpressions;

namespace ExileCore.Core.SmartPrice;

/// <summary>
/// Parses item text copied from the Path of Exile 2 client, English or Russian, plain (Ctrl+C) or advanced (Ctrl+Alt+C).
/// Labels come from the game client strings (the Russian ones were checked against the open Exiled Exchange 2 data,
/// MIT licence). Nothing is translated: the text is only split into its parts; matching to trade stats happens later
/// against the trade site's own English and Russian stat catalogues, which share stat ids.
/// </summary>
public static class PriceItemParser
{
    private sealed record Labels(string Lang, string ItemClass, string Rarity, string ItemLevel, string Quality, string Sockets,
        string StackSize, string GemLevel, string Requires, string Physical, string Elemental, string Fire, string Cold, string Lightning,
        string Chaos, string Crit, string Aps, string Armour, string Evasion, string EnergyShield, string Block, string Spirit,
        string Reload, string WaystoneTier, string Corrupted, string TwiceCorrupted, string Unidentified, string Mirrored,
        string Sanctified, string FracturedItem, string Unmodifiable, string Desecrated, string GrantsSkill,
        string Prefix, string Suffix, string Implicit, string Unique, string TierWord, string RankWord,
        Dictionary<string, ItemRarity> Rarities);

    private static readonly Labels En = new("en", "Item Class:", "Rarity:", "Item Level:", "Quality:", "Sockets:", "Stack Size:", "Level:",
        "Requires:", "Physical Damage:", "Elemental Damage:", "Fire Damage:", "Cold Damage:", "Lightning Damage:", "Chaos Damage:",
        "Critical Hit Chance:", "Attacks per Second:", "Armour:", "Evasion Rating:", "Energy Shield:", "Block chance:", "Spirit:",
        "Reload Time:", "Waystone Tier:", "Corrupted", "Twice Corrupted", "Unidentified", "Mirrored", "Sanctified", "Fractured Item",
        "Unmodifiable", "Desecrated", "Grants Skill:", "Prefix Modifier", "Suffix Modifier", "Implicit Modifier", "Unique Modifier",
        "Tier", "Rank",
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Normal"] = ItemRarity.Normal, ["Magic"] = ItemRarity.Magic, ["Rare"] = ItemRarity.Rare, ["Unique"] = ItemRarity.Unique,
            ["Currency"] = ItemRarity.Currency, ["Gem"] = ItemRarity.Gem
        });

    private static readonly Labels Ru = new("ru", "Класс предмета:", "Редкость:", "Уровень предмета:", "Качество:", "Гнезда:",
        "Размер стопки:", "Уровень:", "Требуется:", "Физический урон:", "Урон от стихий:", "Урон от огня:", "Урон от холода:",
        "Урон от молнии:", "Урон от хаоса:", "Шанс крит. попадания:", "Атак в секунду:", "Броня:", "Уклонение:", "Энергетический щит:",
        "Шанс блока:", "Дух:", "Время перезарядки:", "Уровень путевого камня:", "Осквернено", "Дважды осквернено", "Неопознано",
        "Отражено", "Освящено", "Расколотый предмет", "Неизменяемый", "Очернено", "Дарует умение:", "Префикс", "Суффикс",
        "Собственное свойство", "Уникальное свойство", "Уровень", "Ранг",
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Обычный"] = ItemRarity.Normal, ["Волшебный"] = ItemRarity.Magic, ["Редкий"] = ItemRarity.Rare,
            ["Уникальный"] = ItemRarity.Unique, ["Валюта"] = ItemRarity.Currency, ["Камень"] = ItemRarity.Gem
        });

    private static readonly Regex Number = new(@"[-+]?\d+(?:[.,]\d+)?", RegexOptions.Compiled);
    private static readonly Regex RollRange = new(@"\(([-+]?\d+(?:[.,]\d+)?)\s*-\s*([-+]?\d+(?:[.,]\d+)?)\)", RegexOptions.Compiled);
    private static readonly Regex SourceMarker = new(
        @"\s*\((implicit|rune|crafted|fractured|desecrated|enchant|enchantment|augmented)\)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Header = new(@"^\{\s*(?<body>.+?)\s*\}$", RegexOptions.Compiled);

    public static PriceItem Parse(string? rawText)
    {
        var item = new PriceItem { RawText = rawText ?? "" };
        if (string.IsNullOrWhiteSpace(rawText)) return item;
        var text = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ', '\t');
        var fromPob = !text.Contains("--------") && Regex.IsMatch(text, @"^Rarity:", RegexOptions.Multiline);
        if (fromPob) text = FromPob(text);
        var labels = text.Contains(Ru.Rarity, StringComparison.Ordinal) || text.Contains(Ru.ItemClass, StringComparison.Ordinal) ? Ru : En;
        item.Language = labels.Lang;
        var blocks = ItemParser.SplitBlocks(text).Select(b => b.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList())
            .Where(b => b.Count > 0).ToList();
        if (blocks.Count == 0) return item;

        var names = new List<string>();
        foreach (var line in blocks[0])
        {
            if (line.StartsWith(labels.ItemClass, StringComparison.OrdinalIgnoreCase)) item.ItemClass = line[labels.ItemClass.Length..].Trim();
            else if (line.StartsWith(labels.Rarity, StringComparison.OrdinalIgnoreCase)) item.RarityText = line[labels.Rarity.Length..].Trim();
            else names.Add(line);
        }
        if (item.RarityText.Length == 0) return item;
        if (fromPob && Regex.IsMatch(rawText, @"^\s*Catalyst(Quality)?\s*:", RegexOptions.Multiline))
            item.Notes.Add("Текст Path of Building с катализатором: значения взяты как записаны, качество к ним не добавлено.");
        item.Rarity = labels.Rarities.TryGetValue(item.RarityText, out var rarity) ? rarity : ItemRarity.Other;
        if (names.Count >= 2 && item.Rarity is ItemRarity.Rare or ItemRarity.Unique)
        {
            item.Name = names[0];
            item.BaseType = names[^1];
        }
        else if (names.Count > 0)
        {
            item.BaseType = names[^1];
            item.Name = names[0];
        }
        if (item.Rarity == ItemRarity.Magic && ItemParser.MagicBaseResolver?.Invoke(item.BaseType) is { Length: > 0 } magicBase)
            item.BaseType = magicBase;

        foreach (var block in blocks.Skip(1)) ParseBlock(item, block, labels);
        CatalystQuality.Apply(item);
        if (item.CatalystKind is not null && !item.Advanced)
            item.Notes.Add("Обычное описание: значения уже включают качество катализатора, тиры по ним не определяются.");
        return item;
    }

    // A unique's closing story: a block of its own after the modifiers, with no header, number or source mark.
    private static bool IsFlavour(PriceItem item, List<string> lines, Labels labels) =>
        item.Rarity == ItemRarity.Unique && item.Mods.Count > 0 && lines.Count > 0 &&
        lines.All(line => !Header.IsMatch(line) && !line.Any(char.IsDigit) && !SourceMarker.IsMatch(line) &&
                          !line.StartsWith(labels.GrantsSkill, StringComparison.OrdinalIgnoreCase) && !IsFlag(line, labels));

    private static bool IsFlag(string line, Labels labels) => TryFlag(new PriceItem(), line, labels);

    private static void ParseBlock(PriceItem item, List<string> lines, Labels labels)
    {
        if (IsFlavour(item, lines, labels)) return;
        PriceMod? group = null;
        foreach (var line in lines)
        {
            if (Header.Match(line) is { Success: true } header)
            {
                group = ParseHeader(header.Groups["body"].Value, labels);
                item.Mods.Add(group);
                item.Advanced = true;
                continue;
            }
            if (TryProperty(item, line, labels)) { group = null; continue; }
            if (TryFlag(item, line, labels)) { group = null; continue; }
            if (line.StartsWith(labels.GrantsSkill, StringComparison.OrdinalIgnoreCase))
            {
                item.GrantedSkills.Add(line[labels.GrantsSkill.Length..].Trim());
                continue;
            }
            if (line.StartsWith("Note:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Примечание:", StringComparison.OrdinalIgnoreCase))
                continue;
            // Flavour text and descriptions have no numbers and no stat shape; they are kept apart, not priced.
            var modLine = ParseLine(line, out var source);
            if (group is not null)
            {
                group.Lines.Add(modLine);
                if (source is { } marked) group.Source = marked;
                continue;
            }
            item.Mods.Add(new PriceMod { Lines = [modLine], Source = source ?? ModSource.Explicit, Affix = AffixKind.Unknown });
        }
    }

    // "Quality: +20% (augmented)", "Quality (Fire Modifiers): +20%", «Качество (свойства огня): +20%».
    private static readonly Regex QualityLine = new(@"^(?:Quality|Качество)\s*(?:\((?<kind>[^)]*)\))?\s*:\s*\+?(?<value>\d+)\s*%?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PobKey = new(@"^(Unique ID|Item Level|LevelReq|Level|Quality|Sockets|Implicits|Item Class|Selected Variant|Variant|League|Has Alt Variant|Radius|Limited to|Requires|Armour|Evasion|Energy Shield|Ward|Spirit|Block|Prefix|Suffix|Catalyst|CatalystQuality|Talisman Tier|Rune|Influence|Crafted|Note|Source|Upgrade|Corrupted Implicit)\s*:", RegexOptions.Compiled);
    private static readonly Regex PobMarkup = new(@"\{(?<tag>[a-zA-Z]+)(?::[^}]*)?\}", RegexOptions.Compiled);

    /// <summary>
    /// Path of Building item text (no "--------" blocks, "Implicits: N", "{crafted}" markers) rewritten into the game's layout,
    /// so items from the Equipment page are parsed by the same code as copied items.
    /// </summary>
    internal static string FromPob(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var header = new List<string>();
        var props = new List<string>();
        var implicits = new List<string>();
        var explicits = new List<string>();
        var flags = new List<string>();
        var names = new List<string>();
        var implicitCount = 0;
        var i = 0;
        for (; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase))
            {
                header.Add(line);
                continue;
            }
            if (header.Count > 0 && names.Count < 2 && !PobKey.IsMatch(line) && !line.StartsWith('{') && !Regex.IsMatch(line, @"\d"))
            {
                names.Add(line);
                continue;
            }
            break;
        }
        for (; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line is "Corrupted" or "Mirrored" or "Fractured Item" or "Unidentified" or "Sanctified") { flags.Add(line); continue; }
            if (PobKey.Match(line) is { Success: true } key)
            {
                var name = key.Groups[1].Value;
                var value = line[(line.IndexOf(':') + 1)..].Trim();
                if (name == "Implicits") { implicitCount = int.TryParse(value, out var n) ? n : 0; continue; }
                if (name == "Item Level") props.Add("Item Level: " + value);
                else if (name == "Quality") props.Add("Quality: +" + value.TrimStart('+').TrimEnd('%') + "%");
                else if (name is "Armour" or "Evasion" or "Energy Shield" or "Spirit")
                    props.Add((name == "Evasion" ? "Evasion Rating" : name) + ": " + value);
                continue;
            }
            var source = "";
            foreach (Match tag in PobMarkup.Matches(line))
                source = tag.Groups["tag"].Value.ToLowerInvariant() switch
                {
                    "crafted" => " (crafted)", "fractured" => " (fractured)", "desecrated" => " (desecrated)", "rune" => " (rune)",
                    "enchant" => " (enchant)", _ => source
                };
            var mod = PobMarkup.Replace(line, "").Trim();
            if (mod.Length == 0) continue;
            if (implicitCount > 0) { implicits.Add(mod + " (implicit)"); implicitCount--; }
            else explicits.Add(mod + source);
        }
        var blocks = new List<IEnumerable<string>> { header.Concat(names) };
        if (props.Count > 0) blocks.Add(props);
        if (implicits.Count > 0) blocks.Add(implicits);
        if (explicits.Count > 0) blocks.Add(explicits);
        if (flags.Count > 0) blocks.Add(flags);
        return string.Join("\n--------\n", blocks.Select(b => string.Join("\n", b)));
    }

    private static readonly Regex Increase = new(@"^(?<value>\d+(?:[.,]\d+)?)%\s+(?<way>Increased|Reduced|увеличение|уменьшение)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex UnscalableMark = new(@"\s*—\s*(Unscalable Value|Неизменяемое значение)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static PriceMod ParseHeader(string body, Labels labels)
    {
        // "{ Prefix Modifier "Virile" (Tier: 4) — Life — 20% Increased }" / «{ Префикс "…" (Уровень: 4) — Здоровье — 20% увеличение }»
        var parts = body.Split('—').Select(p => p.Trim()).ToList();
        var head = parts[0].Split(" - ")[0];
        var mod = new PriceMod { HasHeader = true };
        foreach (var part in parts.Skip(1))
        {
            if (Increase.Match(part) is { Success: true } increase)
            {
                var percent = ParseNumber(increase.Groups["value"].Value);
                var way = increase.Groups["way"].Value;
                var down = way.Equals("Reduced", StringComparison.OrdinalIgnoreCase) || way.Equals("уменьшение", StringComparison.OrdinalIgnoreCase);
                mod.HeaderIncrease = down ? -percent : percent;
            }
            else if (part.Equals("Unscalable Value", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("Неизменяемое значение", StringComparison.OrdinalIgnoreCase))
                mod.Unscalable = true;
            else mod.Tags.AddRange(part.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        // The affix name in quotes must not decide the kind. "Desecrated Prefix Modifier" is still a prefix.
        var lowered = Regex.Replace(head, "\"[^\"]*\"", "").ToLowerInvariant();
        bool Has(string word) => lowered.Contains(word, StringComparison.Ordinal);
        mod.Affix = Has("prefix") || Has("префикс") ? AffixKind.Prefix
            : Has("suffix") || Has("суффикс") ? AffixKind.Suffix
            : Has("implicit") || Has("собственное свойство") ? AffixKind.Implicit
            : Has("unique") || Has("уникальное свойство") ? AffixKind.Unique
            : AffixKind.Other;
        if (mod.Affix == AffixKind.Implicit) mod.Source = ModSource.Implicit;
        if (Regex.Match(head, "\"(?<name>[^\"]*)\"") is { Success: true } name) mod.AffixName = name.Groups["name"].Value;
        if (Regex.Match(head, $@"\((?:{labels.TierWord}|{labels.RankWord}):\s*(?<tier>\d+)\)") is { Success: true } tier)
            mod.GameTier = int.Parse(tier.Groups["tier"].Value, CultureInfo.InvariantCulture);
        if (Has("fractured") || Has("расколот")) mod.Source = ModSource.Fractured;
        else if (Has("desecrated") || Has("очерн")) mod.Source = ModSource.Desecrated;
        else if (Has("crafted") || Has("ремесл")) mod.Source = ModSource.Crafted;
        else if (Has("corruption") || Has("осквернен")) mod.Source = ModSource.Corruption;
        else if (Has("enhancement") || Has("улучшение")) mod.Source = ModSource.Enchant;
        return mod;
    }

    internal static ModLine ParseLine(string line, out ModSource? source)
    {
        source = null;
        var text = line.Trim();
        var unscalable = UnscalableMark.IsMatch(text);
        if (unscalable) text = UnscalableMark.Replace(text, "");
        if (SourceMarker.Match(text) is { Success: true } marker)
        {
            source = marker.Groups[1].Value.ToLowerInvariant() switch
            {
                "implicit" => ModSource.Implicit, "rune" => ModSource.Rune, "crafted" => ModSource.Crafted,
                "fractured" => ModSource.Fractured, "desecrated" => ModSource.Desecrated, "enchant" or "enchantment" => ModSource.Enchant,
                _ => null
            };
            text = SourceMarker.Replace(text, "");
        }
        var ranges = new List<(double, double)?>();
        // Each "(min-max)" belongs to the number right before it.
        var withoutRanges = RollRange.Replace(text, m =>
        {
            ranges.Add((ParseNumber(m.Groups[1].Value), ParseNumber(m.Groups[2].Value)));
            return "\u0001";
        });
        var values = new List<double>();
        var rangeByValue = new List<(double, double)?>();
        var rangeIndex = 0;
        foreach (Match number in Number.Matches(withoutRanges))
        {
            values.Add(ParseNumber(number.Value));
            var after = number.Index + number.Length;
            var hasRange = after < withoutRanges.Length && withoutRanges[after] == '\u0001';
            rangeByValue.Add(hasRange && rangeIndex < ranges.Count ? ranges[rangeIndex++] : null);
        }
        return new ModLine
        {
            Text = text, Clean = withoutRanges.Replace("\u0001", ""), Values = values, Ranges = rangeByValue, Unscalable = unscalable
        };
    }

    private static double ParseNumber(string value) =>
        double.Parse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static bool TryFlag(PriceItem item, string line, Labels labels)
    {
        bool Is(string label) => line.Trim().Equals(label.Trim(), StringComparison.OrdinalIgnoreCase);
        if (Is(labels.TwiceCorrupted)) { item.Corrupted = item.TwiceCorrupted = true; return true; }
        if (Is(labels.Corrupted)) { item.Corrupted = true; return true; }
        if (line.StartsWith(labels.Unidentified, StringComparison.OrdinalIgnoreCase)) { item.Unidentified = true; return true; }
        if (Is(labels.Mirrored)) { item.Mirrored = true; return true; }
        if (Is(labels.Sanctified)) { item.Sanctified = true; return true; }
        if (Is(labels.FracturedItem)) { item.FracturedItem = true; return true; }
        if (Is(labels.Unmodifiable)) { item.Unmodifiable = true; return true; }
        if (Is(labels.Desecrated)) { item.Desecrated = true; return true; }
        return false;
    }

    private static bool TryProperty(PriceItem item, string line, Labels labels)
    {
        string? After(string label) => line.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? line[label.Length..].Trim() : null;
        double? First(string? value) => value is null ? null : Number.Match(value) is { Success: true } m ? ParseNumber(m.Value) : null;
        IEnumerable<(double Min, double Max)> Pairs(string value) => Regex.Matches(value, @"(\d+(?:[.,]\d+)?)\s*-\s*(\d+(?:[.,]\d+)?)")
            .Select(m => (ParseNumber(m.Groups[1].Value), ParseNumber(m.Groups[2].Value)));
        WeaponDamage Weapon() => item.Weapon ??= new WeaponDamage();

        if (After(labels.ItemLevel) is { } ilvl) { item.ItemLevel = (int?)First(ilvl); return true; }
        if (QualityLine.Match(line) is { Success: true } quality)
        {
            item.Quality = int.Parse(quality.Groups["value"].Value, CultureInfo.InvariantCulture);
            if (quality.Groups["kind"].Success)
            {
                item.QualityKind = quality.Groups["kind"].Value.Trim();
                item.CatalystKind = CatalystQuality.KindOf(item.QualityKind);
                if (item.CatalystKind is null) item.Notes.Add($"Неизвестный тип качества «{item.QualityKind}»: значения не изменены.");
            }
            return true;
        }
        if (After(labels.Sockets) is { } sockets)
        {
            item.Sockets = sockets;
            item.SocketCount = sockets.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            return true;
        }
        if (After(labels.StackSize) is { } stack) { item.StackSize = (int?)First(stack); return true; }
        if (After(labels.WaystoneTier) is { } tier) { item.WaystoneTier = (int?)First(tier); return true; }
        if (After(labels.Requires) is { } requires)
        {
            if (Regex.Match(requires, @"\d+") is { Success: true } level) item.RequiredLevel = int.Parse(level.Value, CultureInfo.InvariantCulture);
            return true;
        }
        if (After(labels.Physical) is { } physical && Pairs(physical).FirstOrDefault() is var p && p.Max > 0)
        {
            Weapon().PhysicalMin = p.Min;
            Weapon().PhysicalMax = p.Max;
            return true;
        }
        foreach (var label in new[] { labels.Elemental, labels.Fire, labels.Cold, labels.Lightning })
            if (After(label) is { } elemental)
            {
                foreach (var (min, max) in Pairs(elemental))
                {
                    Weapon().ElementalMin += min;
                    Weapon().ElementalMax += max;
                }
                return true;
            }
        if (After(labels.Chaos) is { } chaos && Pairs(chaos).FirstOrDefault() is var c && c.Max > 0)
        {
            Weapon().ChaosMin = c.Min;
            Weapon().ChaosMax = c.Max;
            return true;
        }
        if (After(labels.Aps) is { } aps) { Weapon().AttacksPerSecond = First(aps); return true; }
        if (After(labels.Crit) is { } crit) { Weapon().CriticalChance = First(crit); return true; }
        if (After(labels.Reload) is { } reload) { Weapon().ReloadTime = First(reload); return true; }
        if (After(labels.Armour) is { } armour) { item.Armour = First(armour); return true; }
        if (After(labels.Evasion) is { } evasion) { item.Evasion = First(evasion); return true; }
        if (After(labels.EnergyShield) is { } es) { item.EnergyShield = First(es); return true; }
        if (After(labels.Block) is { } block) { item.Block = First(block); return true; }
        if (After(labels.Spirit) is { } spirit) { item.Spirit = First(spirit); return true; }
        // Gem level ("Level: 20") only on gems; "Level" also starts other labels, so check it last and only for gems.
        if (item.Rarity == ItemRarity.Gem && After(labels.GemLevel) is { } gem) { item.GemLevel = (int?)First(gem); return true; }
        // Waystone and tablet properties are written as "Name: +12%"; keep them by label.
        var mapLike = ItemCategories.Of(item.ItemClass).Kind is PriceCategoryKind.Waystone or PriceCategoryKind.Tablet || item.WaystoneTier is not null;
        if (mapLike && line.Contains(':') && line.IndexOf(':') < 40 && Number.IsMatch(line[(line.IndexOf(':') + 1)..]) &&
            !line.Contains("% to", StringComparison.Ordinal) && Regex.IsMatch(line, @"^[^\d+\-{(][^:(]*:\s*[+\-]?\d"))
        {
            item.MapProperties[line[..line.IndexOf(':')].Trim()] = First(line[(line.IndexOf(':') + 1)..]) ?? 0;
            return true;
        }
        return false;
    }
}
