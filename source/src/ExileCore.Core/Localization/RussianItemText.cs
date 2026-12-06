using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <param name="Text">The item in the English client's format.</param>
/// <param name="Unrecognised">Modifier lines that could not be matched to a game template; they stay as written.</param>
/// <param name="BaseFound">False when the base type could not be identified.</param>
public sealed record ConvertedItem(string Text, IReadOnlyList<string> Unrecognised, bool BaseFound);

/// <summary>
/// Rewrites an item copied from the Russian client into the English client's text, so the calculation core — which only
/// reads English — gets the same item. Names and modifiers are matched through the language pack; nothing is guessed:
/// an unmatched line is kept and reported.
/// </summary>
public static partial class RussianItemText
{
    public static bool IsRussian(string? text) =>
        text is not null && (text.Contains("Класс предмета:", StringComparison.Ordinal) || text.Contains("Редкость:", StringComparison.Ordinal));

    private static readonly (string Russian, string English)[] Labels =
    [
        ("Класс предмета:", "Item Class:"), ("Редкость:", "Rarity:"), ("Уровень предмета:", "Item Level:"), ("Гнезда:", "Sockets:"),
        ("Гнёзда:", "Sockets:"), ("Размер стопки:", "Stack Size:"), ("Требуется:", "Requires:"), ("Физический урон:", "Physical Damage:"),
        ("Урон от стихий:", "Elemental Damage:"), ("Урон от огня:", "Fire Damage:"), ("Урон от холода:", "Cold Damage:"),
        ("Урон от молнии:", "Lightning Damage:"), ("Урон от хаоса:", "Chaos Damage:"), ("Шанс крит. попадания:", "Critical Hit Chance:"),
        ("Атак в секунду:", "Attacks per Second:"), ("Броня:", "Armour:"), ("Уклонение:", "Evasion Rating:"),
        ("Энергетический щит:", "Energy Shield:"), ("Шанс блока:", "Block chance:"), ("Дух:", "Spirit:"),
        ("Время перезарядки:", "Reload Time:"), ("Уровень путевого камня:", "Waystone Tier:"), ("Уровень:", "Level:"),
        ("Дарует умение:", "Grants Skill:")
    ];

    private static readonly Dictionary<string, string> Flags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Осквернено"] = "Corrupted", ["Дважды осквернено"] = "Twice Corrupted", ["Неопознано"] = "Unidentified", ["Отражено"] = "Mirrored",
        ["Освящено"] = "Sanctified", ["Расколотый предмет"] = "Fractured Item", ["Неизменяемый"] = "Unmodifiable", ["Очернено"] = "Desecrated"
    };

    private static readonly Dictionary<string, string> Rarities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Обычный"] = "Normal", ["Волшебный"] = "Magic", ["Редкий"] = "Rare", ["Уникальный"] = "Unique", ["Валюта"] = "Currency",
        ["Камень"] = "Gem"
    };

    // "Качество (свойства огня)" — the catalyst's modifier family in both languages.
    private static readonly (string Russian, string English)[] QualityKinds =
    [
        ("огня", "Fire"), ("холода", "Cold"), ("молнии", "Lightning"), ("здоровья", "Life"), ("маны", "Mana"), ("защит", "Defence"),
        ("физ", "Physical"), ("хаоса", "Chaos"), ("атак", "Attack"), ("чар", "Caster"), ("скорост", "Speed"), ("характеристик", "Attribute"),
        ("сопротивлен", "Resistance"), ("приспешник", "Minion")
    ];

    [GeneratedRegex(@"(?<![\d.])(?<n>[+\-]?\d+(?:\.\d+)?)(?<r>\(\s*[+\-]?\d+(?:\.\d+)?\s*-\s*[+\-]?\d+(?:\.\d+)?\s*\))")]
    private static partial Regex Rolled();

    [GeneratedRegex(@"\s*\((?<t>implicit|rune|crafted|fractured|desecrated|enchant|enchantment|augmented)\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Marker();

    public static ConvertedItem ToEnglish(GameText game, string russian)
    {
        var lines = russian.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
        var output = new List<string>(lines.Count);
        var unknown = new List<string>();
        var rarity = "";
        var itemClass = "";
        var section = 0;
        var names = new List<int>();
        var headers = new List<(int At, List<string> Stats)>();
        string? baseType = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) { output.Add(line); continue; }
            if (line.StartsWith("---", StringComparison.Ordinal)) { section++; output.Add(line); continue; }
            if (line.StartsWith("Класс предмета:", StringComparison.Ordinal))
            {
                var shown = line["Класс предмета:".Length..].Trim();
                itemClass = game.OriginalName(GameKind.ItemClass, shown) ?? shown;
                output.Add("Item Class: " + itemClass);
                continue;
            }
            if (line.StartsWith("Редкость:", StringComparison.Ordinal))
            {
                var shown = line["Редкость:".Length..].Trim();
                rarity = Rarities.GetValueOrDefault(shown, shown);
                output.Add("Rarity: " + rarity);
                continue;
            }
            // The first block after the rarity holds the name lines.
            if (section == 0) { names.Add(output.Count); output.Add(line); continue; }
            if (line.StartsWith('{')) headers.Add((output.Count, []));
            var stats = headers.Count > 0 ? headers[^1].Stats : null;
            output.Add(Body(game, line, itemClass, unknown, stats));
        }
        // A header's affix name is told apart by the stats of the lines under it, so headers are finished last.
        foreach (var (at, stats) in headers) output[at] = Names(game, output[at], stats);
        // Name block: the last line is the base (rare and unique items put their own name above it).
        if (names.Count > 0)
        {
            var at = names[^1];
            var shown = output[at];
            baseType = game.OriginalName(GameKind.Base, shown) ?? Within(game, shown);
            if (baseType is not null) output[at] = baseType;
            if (names.Count > 1 && rarity == "Unique" && game.OriginalName(GameKind.Unique, output[names[0]]) is { } unique) output[names[0]] = unique;
        }
        return new ConvertedItem(string.Join("\n", output), unknown, baseType is not null);
    }

    // A magic item's name wraps the base in affix words; the longest base name inside it is the base.
    private static string? Within(GameText game, string name) => game.OriginalNames(GameKind.Base)
        .Where(pair => name.Contains(pair.Key, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(pair => pair.Key.Length)
        .Select(pair => pair.Value)
        .FirstOrDefault();

    private static string Body(GameText game, string line, string itemClass, List<string> unknown, List<string>? stats)
    {
        if (Flags.TryGetValue(line, out var flag)) return flag;
        if (line.StartsWith('{')) return Header(line);
        if (line.StartsWith("Качество", StringComparison.Ordinal) && line.Contains(':'))
        {
            var colon = line.IndexOf(':');
            var head = line[..colon];
            var kind = QualityKinds.FirstOrDefault(k => head.Contains(k.Russian, StringComparison.OrdinalIgnoreCase)).English;
            return (head.Contains('(') && kind is not null ? $"Quality ({kind} Modifiers)" : "Quality") + line[colon..];
        }
        foreach (var (ru, en) in Labels)
            if (line.StartsWith(ru, StringComparison.Ordinal))
            {
                var value = line[ru.Length..].Trim();
                if (en == "Requires:")
                    value = value.Replace("Уровень", "Level").Replace("уровень", "Level").Replace("Сил", "Str").Replace("Лов", "Dex").Replace("Инт", "Int");
                return en + " " + value;
            }
        if (line.StartsWith("Руна:", StringComparison.Ordinal)) return "Rune: " + (game.OriginalName(GameKind.Base, line[5..].Trim()) ?? line[5..].Trim());

        var marker = "";
        var body = line;
        while (Marker().Match(body) is { Success: true } found)
        {
            marker = " (" + found.Groups["t"].Value + ")" + marker;
            body = body[..found.Index];
        }
        // The advanced description writes the roll range after the number: translate the plain line, then put them back.
        var ranges = Rolled().Matches(body).Select(m => (Number: m.Groups["n"].Value, Range: m.Groups["r"].Value)).ToList();
        var plain = Rolled().Replace(body, "${n}");
        var local = ItemClassIsLocal(itemClass);
        if (game.ReadRussian(plain, local) is not { Status: LineStatus.Translated, Text: { } english } read)
        {
            if (Regex.IsMatch(line, "[А-Яа-яЁё]")) unknown.Add(line);
            return line;
        }
        stats?.AddRange(read.Stats);
        var from = 0;
        foreach (var (number, range) in ranges)
        {
            var at = english.IndexOf(number.TrimStart('+'), from, StringComparison.Ordinal);
            if (at < 0) continue;
            var end = at + number.TrimStart('+').Length;
            english = english.Insert(end, range);
            from = end + range.Length;
        }
        return english + marker;
    }

    private static bool ItemClassIsLocal(string itemClass) =>
        SmartPrice.ItemCategories.Of(new SmartPrice.PriceItem { ItemClass = itemClass, BaseType = "" }) is var c && (c.IsWeapon || c.IsArmour);

    // "{ Префикс "Пылающий" (Уровень: 1) — Урон — 20% увеличение }": the words the English parser reads.
    private static string Header(string line)
    {
        var text = line;
        text = Regex.Replace(text, @"^\{\s*Мастерски\s+", "{ Crafted ");
        text = text.Replace("Собственное свойство", "Implicit Modifier").Replace("Уникальное свойство", "Unique Modifier");
        text = Regex.Replace(text, @"(\{\s*(?:[A-Za-z ]+)?)Префикс", "$1Prefix Modifier");
        text = Regex.Replace(text, @"(\{\s*(?:[A-Za-z ]+)?)Суффикс", "$1Suffix Modifier");
        text = text.Replace("(Уровень: ", "(Tier: ").Replace("(Ранг: ", "(Rank: ");
        return Regex.Replace(text, @"(\d+)% увеличение(\s*\})", "$1% Increased$2");
    }

    [GeneratedRegex("(?<kind>Prefix|Suffix) Modifier \"(?<name>[^\"]+)\"")]
    private static partial Regex Affix();

    // The calculation core finds the modifier by its affix name and scales it with catalyst quality by its tags
    // ("— Damage, Fire"), so both have to be the English words.
    private static string Names(GameText game, string header, IReadOnlyCollection<string> stats)
    {
        var parts = header.TrimEnd('}', ' ').Split(" — ");
        parts[0] = Affix().Replace(parts[0], found =>
            game.EnglishAffix(found.Groups["name"].Value, found.Groups["kind"].Value == "Suffix", stats) is { } name
                ? $"{found.Groups["kind"].Value} Modifier \"{name}\""
                : found.Value);
        for (var i = 1; i < parts.Length; i++)
            if (!parts[i].EndsWith("% Increased", StringComparison.Ordinal))
                parts[i] = string.Join(", ", parts[i].Split(',', StringSplitOptions.TrimEntries).Select(tag => game.EnglishModTag(tag) ?? tag));
        return string.Join(" — ", parts) + " }";
    }
}
