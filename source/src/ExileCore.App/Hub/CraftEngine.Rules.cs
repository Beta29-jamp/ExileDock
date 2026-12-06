using System.Globalization;
using System.Text.RegularExpressions;

namespace ExileCore.App.Hub;

public static partial class CraftEngine
{
    internal static bool Meets(CraftMod mod, CraftTarget target) =>
        mod.Group == target.Group && mod.FamilyKey == target.FamilyKey && mod.MinLevel >= target.MinLevel;

    internal static CraftOmenRule? FindOmen(CraftData data, string? id, CraftAction action) => id is null ? null :
        data.OmenRules.FirstOrDefault(row => row.Id == id && row.Action == action.ToString() && row.Side is "prefix" or "suffix");

    internal static double? NextAffixChance(CraftData data, CraftItem item, CraftAction action,
        IReadOnlyList<CraftTarget> targets, string? omenId = null)
    {
        if (!SupportsModel(data, item) || item.Corrupted || item.Mirrored || targets.Count == 0) return null;
        var omen = FindOmen(data, omenId, action);
        if (omenId is not null && omen is null) return null;
        var state = Clone(item);
        state.Rarity = (item.Rarity, action) switch
        {
            ("normal", CraftAction.Transmutation) => "magic",
            ("magic", CraftAction.Augmentation) => "magic",
            ("magic", CraftAction.Regal) => "rare",
            ("rare", CraftAction.Exalted) => "rare",
            _ => ""
        };
        if (state.Rarity.Length == 0) return null;
        var missing = targets.Where(t => !item.Prefixes.Concat(item.Suffixes).Any(a => Meets(a.Mod, t))).ToArray();
        var total = 0d;
        var matching = 0d;
        foreach (var candidate in Eligible(data, state, omen?.Side))
        {
            total += candidate.Weight;
            if (missing.All(target => Meets(candidate, target))) matching += candidate.Weight;
        }
        return total > 0 ? matching / total : null;
    }

    internal static CraftActionResult ApplyEssence(CraftData data, CraftItem item, string currency)
    {
        if (item.Rarity != "magic" || item.Corrupted || item.Mirrored || !SupportsModel(data, item))
            return Failure("Для этой эссенции нужна изменяемая волшебная база с известными правилами.");
        var type = FindVariant(data, item)!.ItemClass;
        var matching = data.EssenceRules.Where(r => r.Currency == currency && r.ItemClasses.Contains(type)).ToArray();
        if (matching is not [var rule] || !data.Affixes.TryGetValue(rule.ModId, out var mod) || mod.MinLevel > item.ItemLevel)
            return Failure("Для класса или уровня нет подтверждённого фиксированного исхода.");
        var chosen = mod.Group == "prefix" ? item.Prefixes : item.Suffixes;
        if (chosen.Count >= 3 || item.Prefixes.Concat(item.Suffixes)
                .Any(a => a.Mod.Exclusions.Intersect(mod.Exclusions, StringComparer.Ordinal).Any()))
            return Failure("Эссенция конфликтует с уже установленным модификатором.");
        chosen.Add(new() { Mod = mod, Text = mod.MidpointText() });
        item.Rarity = "rare";
        item.Spent++;
        return new() { Ok = true, Message = rule.Name };
    }

    internal static bool SetAffix(CraftData data, CraftItem item, CraftMod mod, double fraction = .5)
    {
        var variant = FindVariant(data, item);
        if (variant is null || variant.UnsupportedCapacity || item.Corrupted || item.Mirrored ||
            fraction is < 0 or > 1 || (item.Count > 0 && data.ModelBlocked.Contains(variant.Profile)) ||
            !Available(data, item).Any(a => a.Id == mod.Id)) return false;
        var chosen = mod.Group == "prefix" ? item.Prefixes : item.Suffixes;
        if (chosen.Count >= 3) return false;
        chosen.Add(new() { Mod = mod, Text = mod.MidpointText(fraction) });
        item.Rarity = "rare";
        return true;
    }
}

internal static partial class CraftRoll
{
    [GeneratedRegex(@"\((-?\d+(?:\.\d+)?)-(-?\d+(?:\.\d+)?)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Ranges();

    public static string MidpointText(this CraftMod mod, double fraction = .5) =>
        Ranges().Replace(mod.CleanName, match =>
        {
            var start = match.Groups[1].Value;
            var end = match.Groups[2].Value;
            var low = double.Parse(start, CultureInfo.InvariantCulture);
            var high = double.Parse(end, CultureInfo.InvariantCulture);
            var value = low + (high - low) * fraction;
            return (!start.Contains('.') && !end.Contains('.') ? Math.Round(value) : value)
                .ToString("0.####", CultureInfo.InvariantCulture);
        });
}
