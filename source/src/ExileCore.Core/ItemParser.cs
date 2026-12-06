using System.Text.RegularExpressions;

namespace ExileCore.Core;

public static class ItemParser
{
    private static readonly Regex ItemLevelRegex = new(@"^\s*Item Level:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex QualityRegex = new(@"^\s*Quality:\s*\+?(\d+)%", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex SocketsRegex = new(@"^[ \t]*Sockets:[ \t]*(\S[^\n]*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex NoteRegex = new(@"^[ \t]*Note:[ \t]*(\S[^\n]*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static readonly string[] MetadataPrefixes =
    {
        "item class:", "rarity:", "quality:", "physical damage:", "elemental damage:", "fire damage:",
        "cold damage:", "lightning damage:", "chaos damage:", "critical hit chance:", "attacks per second:",
        "requires:", "sockets:", "item level:", "stack size:", "level:", "map tier:", "waystone tier:",
        "area level:", "note:", "radius:", "limited to:", "granted skill:", "gem level:", "experience:",
        "armour:", "evasion rating:", "energy shield:", "ward:", "block chance:", "spirit:", "mana:",
        "life:", "reload time:", "critical strike chance:", "weapon range:", "projectile speed:",
        "chance to block:", "chance to evade:", "source:", "price:", "quantity:", "item quantity:",
        "item rarity:", "monster level:", "pack size:", "magic monsters:", "rare monsters:"
    };

    private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase)
    {
        "corrupted", "mirrored", "split", "unidentified", "identified", "desecrated", "synthesised",
        "synthesized", "fractured", "can roll soul modifiers (rune)", "unmodifiable", "foil"
    };

    /// <summary>Finds the base type inside a magic item name. Set by the host, which owns the base list.</summary>
    public static Func<string, string?>? MagicBaseResolver { get; set; }

    public static ParsedItem Parse(string rawText)
    {
        var item = new ParsedItem { RawText = rawText ?? "" };
        if (string.IsNullOrWhiteSpace(rawText)) return item;

        var text = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n', ' ', '\t');
        var blocks = SplitBlocks(text);
        if (blocks.Count == 0) return item;

        var header = blocks[0].Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var nameLines = new List<string>();

        foreach (var line in header)
        {
            if (line.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase))
                item.ItemClass = line["Item Class:".Length..].Trim();
            else if (line.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase))
                item.RarityText = line["Rarity:".Length..].Trim();
            else
                nameLines.Add(line);
        }

        if (string.IsNullOrWhiteSpace(item.RarityText)) return item;
        item.Rarity = ParseRarity(item.RarityText);
        if (nameLines.Count > 0)
        {
            if (item.Rarity is ItemRarity.Rare or ItemRarity.Unique && nameLines.Count >= 2)
            {
                item.Name = nameLines[0];
                item.BaseType = nameLines[^1];
            }
            else
            {
                item.BaseType = nameLines[^1];
                item.Name = item.Rarity is ItemRarity.Normal or ItemRarity.Currency or ItemRarity.Gem
                    ? item.BaseType
                    : nameLines[0];
            }
        }

        if (item.Rarity == ItemRarity.Magic && item.BaseType.Length > 0 &&
            MagicBaseResolver?.Invoke(item.BaseType) is { Length: > 0 } magicBase)
            item.BaseType = magicBase;

        var ilvl = ItemLevelRegex.Match(text);
        if (ilvl.Success && int.TryParse(ilvl.Groups[1].Value, out var level)) item.ItemLevel = level;
        var quality = QualityRegex.Match(text);
        if (quality.Success && int.TryParse(quality.Groups[1].Value, out var q)) item.Quality = q;
        var sockets = SocketsRegex.Match(text);
        if (sockets.Success) item.Sockets = sockets.Groups[1].Value.Trim();
        var note = NoteRegex.Match(text);
        if (note.Success) item.Note = note.Groups[1].Value.Trim();

        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (t.Equals("Corrupted", StringComparison.OrdinalIgnoreCase)) item.Corrupted = true;
            if (t.Equals("Unidentified", StringComparison.OrdinalIgnoreCase)) item.Unidentified = true;
            if (t.Equals("Desecrated", StringComparison.OrdinalIgnoreCase)) item.Desecrated = true;
        }

        foreach (var block in blocks.Skip(1))
        {
            var blockLines = block.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (blockLines.Count == 0) continue;

            var looksLikeProperties = blockLines.All(IsMetadataOrFlag);
            if (looksLikeProperties) continue;

            foreach (var rawLine in blockLines)
            {
                if (IsMetadataOrFlag(rawLine)) continue;
                var kind = TextUtil.KindFromLine(rawLine);
                var clean = TextUtil.CleanModLine(rawLine);
                if (clean.Length < 2) continue;
                if (clean.StartsWith("Note:", StringComparison.OrdinalIgnoreCase)) continue;
                if (clean.Contains(':') && MetadataPrefixes.Any(p => clean.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var numbers = TextUtil.ExtractNumbers(clean);
                var mod = new ItemMod
                {
                    Text = clean,
                    Kind = kind,
                    Values = numbers
                };
                var normalized = TextUtil.NormalizeStat(clean);
                var placeholders = Regex.Matches(normalized, "#").Count;
                var numbersForFilter = numbers.Where(n => n > 0).ToList();
                mod.HasSingleValue = placeholders == 1 && numbersForFilter.Count == 1;
                mod.FilterValue = mod.HasSingleValue ? numbersForFilter[0] : null;
                if (!item.Mods.Any(m => m.Kind == kind && string.Equals(m.Text, clean, StringComparison.OrdinalIgnoreCase)))
                    item.Mods.Add(mod);
            }
        }

        // Property lines are useful in the UI even when they are not mods.
        item.PropertyLines = blocks.Skip(1)
            .SelectMany(b => b.Split('\n'))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l.Contains(':') && !l.StartsWith("Item Level:", StringComparison.OrdinalIgnoreCase)
                        && !l.StartsWith("Note:", StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .ToList();

        return item;
    }

    public static List<string> SplitBlocks(string text)
    {
        var result = new List<string>();
        var current = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Trim() is "--------" or "-------- ")
            {
                if (current.Count > 0)
                {
                    result.Add(string.Join('\n', current));
                    current.Clear();
                }
            }
            else current.Add(line.TrimEnd());
        }
        if (current.Count > 0) result.Add(string.Join('\n', current));
        return result;
    }

    private static bool IsMetadataOrFlag(string line)
    {
        var t = line.Trim();
        if (t.Length == 0) return true;
        if (Flags.Contains(t)) return true;
        if (MetadataPrefixes.Any(p => t.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        if (t.StartsWith("--------", StringComparison.Ordinal)) return true;
        return false;
    }

    private static ItemRarity ParseRarity(string rarity) => rarity.Trim().ToLowerInvariant() switch
    {
        "normal" => ItemRarity.Normal,
        "magic" => ItemRarity.Magic,
        "rare" => ItemRarity.Rare,
        "unique" => ItemRarity.Unique,
        "currency" => ItemRarity.Currency,
        "gem" => ItemRarity.Gem,
        _ => ItemRarity.Other
    };
}
