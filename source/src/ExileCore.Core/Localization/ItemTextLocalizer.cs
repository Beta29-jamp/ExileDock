using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>
/// Shows one line of an item's text (game clipboard or Path of Building format) in Russian: labels from the client's own
/// strings, rarity and item class names, rune names and modifier lines. The stored item text is never changed.
/// </summary>
public static partial class ItemTextLocalizer
{
    private static readonly Dictionary<string, (string? ClientString, string Fallback)> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Item Class"] = ("ItemDisplayStringClass", "Класс предмета"), ["Rarity"] = ("ItemDisplayStringRarity", "Редкость"),
        ["Item Level"] = ("ItemDisplayStringItemLevel", "Уровень предмета"), ["Sockets"] = ("ItemDisplayStringSockets", "Гнезда"),
        ["Quality"] = (null, "Качество"), ["Armour"] = ("ItemDisplayArmourArmour", "Броня"),
        ["Evasion"] = ("ItemDisplayArmourEvasionRating", "Уклонение"), ["Evasion Rating"] = ("ItemDisplayArmourEvasionRating", "Уклонение"),
        ["Energy Shield"] = ("ItemDisplayArmourEnergyShield", "Энергетический щит"), ["Spirit"] = ("ItemDisplaySpiritValue", "Дух"),
        ["Physical Damage"] = ("ItemDisplayWeaponPhysicalDamage", "Физический урон"),
        ["Elemental Damage"] = ("ItemDisplayWeaponElementalDamage", "Урон от стихий"),
        ["Chaos Damage"] = ("ItemDisplayWeaponChaosDamage", "Урон хаосом"),
        ["Critical Hit Chance"] = ("ItemDisplayWeaponCriticalStrikeChance", "Шанс критического удара"),
        ["Attacks per Second"] = ("ItemDisplayWeaponAttacksPerSecond", "Атак в секунду"),
        ["Block chance"] = ("ItemDisplayShieldBlockChance", "Шанс блока"), ["Reload Time"] = ("ItemDisplayWeaponReloadTime", "Время перезарядки"),
        ["Radius"] = ("ItemDisplayHarvestEffectRadius", "Радиус"), ["Limited to"] = ("JewelItemLimit", "Максимум"),
        ["Stack Size"] = ("ItemDisplayStackSize", "Размер стопки"), ["Charm Slots"] = ("ItemDisplayBeltCharmSlots", "Ячейки оберегов"),
        ["LevelReq"] = (null, "Требуется уровень"), ["Implicits"] = (null, "Собственных свойств")
    };

    private static readonly Dictionary<string, (string ClientString, string Fallback)> Flags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Corrupted"] = ("ItemPopupCorrupted", "Осквернено"), ["Twice Corrupted"] = ("ItemPopupDoubleCorrupted", "Дважды осквернено"),
        ["Mirrored"] = ("ItemPopupMirrored", "Отражено"), ["Unidentified"] = ("ItemPopupUnidentified", "Неопознано"),
        ["Fractured Item"] = ("ItemPopupFracturedItem", "Расколотый предмет"), ["Sanctified"] = ("ItemPopupSanctified", "Освящено")
    };

    private static readonly Dictionary<string, (string ClientString, string Fallback)> Rarities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Normal"] = ("ItemDisplayStringNormal", "Обычный"), ["Magic"] = ("ItemDisplayStringMagic", "Волшебный"),
        ["Rare"] = ("ItemDisplayStringRare", "Редкий"), ["Unique"] = ("ItemDisplayStringUnique", "Уникальный")
    };

    // Path of Building's line tags, shown after the line. A rune's line also carries {enchant}: the rune says it.
    private static readonly (string Tag, string Text)[] Markers =
    [
        ("{implicit}", " (собственное)"), ("{rune}", " (руна)"), ("{enchant}", " (зачарование)"), ("{crafted}", " (ремесленное)"),
        ("{fractured}", " (расколотое)"), ("{desecrated}", " (очернённое)")
    ];

    [GeneratedRegex(@"\{[a-z]+(?::[^}]*)?\}", RegexOptions.IgnoreCase)]
    private static partial Regex Braces();

    [GeneratedRegex(@"^(?<label>[A-Za-z ]+?):\s*(?<value>.*)$")]
    private static partial Regex Labelled();

    [GeneratedRegex(@"\bLevel (\d+)")]
    private static partial Regex LevelWord();

    [GeneratedRegex(@"(\d+) (Str|Dex|Int)\b")]
    private static partial Regex Attribute();

    public static string Rarity(GameText text, string rarity) =>
        text.Active && Rarities.TryGetValue(rarity.Trim(), out var r) ? text.ClientString(r.ClientString) ?? r.Fallback : rarity;

    public static string Line(GameText text, string raw, bool preferLocal = false)
    {
        if (!text.Active || string.IsNullOrWhiteSpace(raw)) return raw;
        var line = raw.Trim();
        var suffix = "";
        var rune = line.Contains("{rune}", StringComparison.OrdinalIgnoreCase);
        foreach (var (tag, label) in Markers)
            if (line.Contains(tag, StringComparison.OrdinalIgnoreCase) && !(rune && tag == "{enchant}")) suffix += label;
        line = Braces().Replace(line, "").Trim();
        line = GameMarkup.Plain(line);
        return Body(text, line, preferLocal) + suffix;
    }

    private static string Body(GameText text, string line, bool preferLocal)
    {
        if (Flags.TryGetValue(line, out var flag)) return text.ClientString(flag.ClientString)?.Trim() ?? flag.Fallback;
        if (line.StartsWith("Requires", StringComparison.OrdinalIgnoreCase))
        {
            var rest = line["Requires".Length..].TrimStart(':', ' ');
            rest = LevelWord().Replace(rest, "уровень $1");
            rest = Attribute().Replace(rest, m => $"{m.Groups[1].Value} {m.Groups[2].Value switch { "Str" => "силы", "Dex" => "ловкости", _ => "интеллекта" }}");
            return "Требуется: " + rest;
        }
        if (Labelled().Match(line) is { Success: true } match)
        {
            var label = match.Groups["label"].Value;
            var value = match.Groups["value"].Value;
            if (label.Equals("Rune", StringComparison.OrdinalIgnoreCase)) return "Руна: " + text.Name(GameKind.Base, value);
            if (Labels.TryGetValue(label, out var known))
            {
                var title = (known.ClientString is { } id ? text.ClientString(id)?.Trim().TrimEnd(':') : null) ?? known.Fallback;
                if (label.Equals("Rarity", StringComparison.OrdinalIgnoreCase)) value = Rarity(text, value);
                else if (label.Equals("Item Class", StringComparison.OrdinalIgnoreCase)) value = text.Name(GameKind.ItemClass, value);
                return $"{title}: {value}";
            }
        }
        // Item names and bases standing on their own, then modifier lines.
        return text.Find(GameKind.Item, line) ?? text.Line(line, StatContext.Item, preferLocal).Text;
    }
}
