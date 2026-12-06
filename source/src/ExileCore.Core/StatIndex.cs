namespace ExileCore.Core;

public sealed class MatchedMod
{
    public ItemMod Mod { get; set; } = new();
    public TradeStatEntry Stat { get; set; } = new();
    public double? MinValue { get; set; }
    public double Weight { get; set; }
}

public sealed class StatIndex
{
    private readonly Dictionary<string, List<TradeStatEntry>> _byText = new(StringComparer.Ordinal);
    private readonly List<TradeStatEntry> _all = new();

    public int Count => _all.Count;

    public static StatIndex Build(TradeStatsRoot data)
    {
        var index = new StatIndex();
        foreach (var group in data.Result)
        {
            foreach (var entry in group.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Text)) continue;
                var key = TextUtil.NormalizeStat(entry.Text);
                if (key.Length == 0) continue;
                if (!index._byText.TryGetValue(key, out var list))
                    index._byText[key] = list = new List<TradeStatEntry>();
                list.Add(entry);
                index._all.Add(entry);
            }
        }
        return index;
    }

    public List<MatchedMod> MatchAll(IEnumerable<ItemMod> mods)
    {
        var result = new List<MatchedMod>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in mods.OrderBy(KindPriority))
        {
            var entry = Match(mod);
            if (entry is null) continue;
            if (!seen.Add(entry.Id)) continue;
            mod.StatId = entry.Id;
            mod.StatText = entry.Text;
            result.Add(new MatchedMod
            {
                Mod = mod,
                Stat = entry,
                MinValue = BuildMin(mod),
                Weight = WeightOf(entry, mod)
            });
        }
        return result
            .OrderByDescending(m => m.Weight)
            .ThenByDescending(m => m.MinValue ?? 0)
            .ToList();
    }

    private static int KindPriority(ItemMod mod) => mod.Kind switch
    {
        "explicit" => 0,
        "implicit" => 1,
        "crafted" => 2,
        "fractured" => 3,
        "desecrated" => 4,
        "enchant" => 5,
        _ => 9
    };

    public TradeStatEntry? Match(ItemMod mod)
    {
        var key = TextUtil.NormalizeStat(mod.Text);
        if (key.Length == 0) return null;

        if (_byText.TryGetValue(key, out var candidates))
        {
            var preferred = candidates.FirstOrDefault(c => string.Equals(c.Type, mod.Kind, StringComparison.OrdinalIgnoreCase));
            return preferred ?? candidates.FirstOrDefault(c => c.Type is "explicit" or "implicit" or "rune" or "crafted" or "fractured" or "desecrated" or "enchant")
                   ?? candidates[0];
        }

        // Tolerate punctuation / plural variations. Keep this conservative to avoid wrong stat filters.
        if (key.Length < 14) return null;
        TradeStatEntry? best = null;
        var bestScore = 0.0;
        var tokens = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var entry in _all)
        {
            if (!string.Equals(entry.Type, mod.Kind, StringComparison.OrdinalIgnoreCase) &&
                !(mod.Kind == "explicit" && entry.Type is "fractured" or "desecrated" or "crafted"))
                continue;
            var candidateKey = TextUtil.NormalizeStat(entry.Text);
            if (Math.Abs(candidateKey.Length - key.Length) > 10) continue;
            var score = Similarity(tokens, candidateKey.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (score > bestScore)
            {
                bestScore = score;
                best = entry;
            }
        }
        return bestScore >= 0.88 ? best : null;
    }

    private static double BuildMin(ItemMod mod)
    {
        if (mod.FilterValue is not { } value || value <= 0) return 0;
        // Values on items can exceed the displayed tier range slightly; 78% keeps comparables while cutting junk rolls.
        var min = Math.Floor(value * 0.78);
        return Math.Max(1, min);
    }

    private static double WeightOf(TradeStatEntry entry, ItemMod mod)
    {
        var text = entry.Text.ToLowerInvariant();
        double weight = 1;
        if (text.Contains("maximum life")) weight += 3;
        if (text.Contains("resistance")) weight += 2.5;
        if (text.Contains("increased physical damage") || text.Contains("increased armour") || text.Contains("increased energy shield")) weight += 2;
        if (text.Contains("attack speed") || text.Contains("cast speed") || text.Contains("movement speed")) weight += 1.5;
        if (text.Contains("critical")) weight += 1;
        if (text.Contains("to all attributes") || text.Contains("to strength") || text.Contains("to dexterity") || text.Contains("to intelligence")) weight += 1;
        if (mod.Kind == "rune") weight -= 1;
        if (text.StartsWith("grants skill")) weight -= 2;
        return weight;
    }

    private static double Similarity(string[] a, string[] b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var setB = new HashSet<string>(b, StringComparer.Ordinal);
        var intersection = a.Count(setB.Contains);
        return (2.0 * intersection) / (a.Length + b.Length);
    }
}
