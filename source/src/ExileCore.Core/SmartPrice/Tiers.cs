namespace ExileCore.Core.SmartPrice;

/// <summary>Tier of a modifier in the local crafting database: 1 is the best tier available for this base.</summary>
public sealed record TierInfo(int Tier, int TierCount, double Min, double Max, int MinLevel, string Source)
{
    public string Label => $"T{Tier} из {TierCount}";
}

/// <summary>Looks up tiers in a modifier database. The app implements it over the Smart Craft data; Core stays data-free.</summary>
public interface ITierResolver
{
    TierInfo? Resolve(PriceItem item, string baseTypeEn, ResolvedStat stat, AffixKind affix);
}

public static class RollQuality
{
    /// <summary>Position of the value inside its roll range, 0 (worst) … 1 (best); null when no range is known.</summary>
    public static double? Of(double? value, double? min, double? max)
    {
        if (value is not { } v || min is not { } lo || max is not { } hi) return null;
        if (Math.Abs(hi - lo) < 1e-9) return 1;
        var low = Math.Min(lo, hi);
        var high = Math.Max(lo, hi);
        var q = (Math.Abs(v) - Math.Abs(low)) / (Math.Abs(high) - Math.Abs(low));
        if (low < 0 && high <= 0) q = (Math.Abs(v) - Math.Abs(high)) / (Math.Abs(low) - Math.Abs(high));
        return Math.Clamp(q, 0, 1);
    }

    public static string Describe(double? quality) => quality switch
    {
        null => "—",
        >= 0.9 => "отличный",
        >= 0.66 => "хороший",
        >= 0.33 => "средний",
        _ => "низкий"
    };
}
