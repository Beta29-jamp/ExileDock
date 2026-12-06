using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExileCore.App.Hub;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;

namespace ExileCore.App.Services;

/// <summary>
/// Tier lookup over the Smart Craft modifier database (the same data the craft planner uses). A tier is reported only when
/// the item's base, the modifier text and the rolled value all match a database entry; otherwise the tier stays unknown.
/// </summary>
public sealed class CraftTierResolver(CraftData data) : ITierResolver
{
    private static readonly Regex RangeText = new(@"\(\s*(-?\d+(?:\.\d+)?)\s*-\s*(-?\d+(?:\.\d+)?)\s*\)", RegexOptions.Compiled);
    private readonly Dictionary<string, List<Family>> _byProfile = new(StringComparer.Ordinal);

    private sealed record Line(string Key, double Min, double Max);
    private sealed record Tier(CraftMod Mod, List<Line> Lines);
    private sealed record Family(string Group, List<string> Keys, List<Tier> Tiers);

    public TierInfo? Resolve(PriceItem item, string baseTypeEn, ResolvedStat stat, AffixKind affix)
    {
        // Tiers describe base rolls: a value raised by quality would be read as a better tier.
        if ((stat.BaseValue ?? stat.Value) is not { } value || stat.Def.Group is not ("explicit" or "fractured" or "desecrated")) return null;
        var variant = data.Variants.Values.SelectMany(v => v).FirstOrDefault(v => v.Label.Equals(baseTypeEn, StringComparison.OrdinalIgnoreCase));
        if (variant is null) return null;
        var families = Families(variant.Profile);
        var key = Key(stat.Def.TextEn);
        var group = affix switch { AffixKind.Prefix => "prefix", AffixKind.Suffix => "suffix", _ => null };
        foreach (var family in families.Where(f => f.Keys.Contains(key) && (group is null || f.Group == group))
                     .OrderBy(f => f.Keys.Count))
        {
            var lineIndex = family.Keys.IndexOf(key);
            // Tier 1 is the best tier: the one with the highest required level.
            var ordered = family.Tiers.OrderByDescending(t => t.Mod.MinLevel).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var line = ordered[i].Lines[lineIndex];
                var lo = Math.Min(line.Min, line.Max);
                var hi = Math.Max(line.Min, line.Max);
                if (Math.Abs(value) >= Math.Abs(lo) - 1e-9 && Math.Abs(value) <= Math.Abs(hi) + 1e-9)
                    return new TierInfo(i + 1, ordered.Count, line.Min, line.Max, ordered[i].Mod.MinLevel, "Smart Craft");
            }
        }
        return null;
    }

    private List<Family> Families(string profile)
    {
        lock (_byProfile)
        {
            if (_byProfile.TryGetValue(profile, out var cached)) return cached;
            var families = new List<Family>();
            if (data.Profiles.TryGetValue(profile, out var mods))
                foreach (var group in mods.Where(m => m.Group is "prefix" or "suffix").GroupBy(m => (m.Group, m.FamilyKey)))
                {
                    var tiers = group.Select(m => new Tier(m, Lines(m.Name))).Where(t => t.Lines.Count > 0).ToList();
                    if (tiers.Count == 0) continue;
                    var keys = tiers[0].Lines.Select(l => l.Key).ToList();
                    // Only tiers written the same way form one ladder.
                    tiers = tiers.Where(t => t.Lines.Select(l => l.Key).SequenceEqual(keys)).ToList();
                    families.Add(new Family(group.Key.Group, keys, tiers));
                }
            _byProfile[profile] = families;
            return families;
        }
    }

    private static List<Line> Lines(string name) =>
        CraftMod.Clean(name).Split('\n').Select(text =>
        {
            var match = RangeText.Match(text);
            var min = match.Success ? double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
            var max = match.Success ? double.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
            if (!match.Success && Regex.Match(text, @"-?\d+(?:\.\d+)?") is { Success: true } single)
                min = max = double.Parse(single.Value, System.Globalization.CultureInfo.InvariantCulture);
            return new Line(Key(RangeText.Replace(text, "#")), min, max);
        }).Where(l => !double.IsNaN(l.Min)).ToList();

    private static string Key(string text) =>
        Regex.Replace(TextUtil.NormalizeStat(text), @"\s*\(local\)", "").Trim();
}

/// <summary>Loads the trade catalogues for the price check: live copies when the API is on, the copy shipped with the app otherwise.</summary>
public sealed class PriceSchemaProvider(TradeClient trade)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private TradeSchema? _schema;
    private DateTimeOffset _at;
    public string Source { get; private set; } = "";

    public async Task<TradeSchema> GetAsync(CancellationToken ct)
    {
        if (_schema is not null && DateTimeOffset.UtcNow - _at < TimeSpan.FromHours(12)) return _schema;
        await _gate.WaitAsync(ct);
        try
        {
            if (_schema is not null && DateTimeOffset.UtcNow - _at < TimeSpan.FromHours(12)) return _schema;
            var stats = await trade.GetStatsAsync(ct: ct);
            var statsRu = await trade.GetStatsRuAsync(ct: ct);
            var items = await trade.GetItemsAsync(ct: ct);
            Source = "каталог торговой площадки";
            if (stats.Result.Count == 0)
            {
                stats = Bundled<TradeStatsRoot>("stats-en.json") ?? stats;
                Source = "каталог, поставляемый с приложением";
            }
            statsRu ??= Bundled<TradeStatsRoot>("stats-ru.json");
            if (items.Result.Count == 0) items = Bundled<TradeItemsRoot>("items-en.json") ?? items;
            _schema = await Task.Run(() => TradeSchema.Build(stats, statsRu, items), ct);
            _schema.ClientNames = GameLocalization.ItemNames;
            _at = DateTimeOffset.UtcNow;
            return _schema;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static T? Bundled<T>(string name) where T : class
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ExileCore.Trade." + name);
            return stream is null ? null : JsonSerializer.Deserialize<T>(stream);
        }
        catch (JsonException ex)
        {
            AppPaths.Log("bundled trade catalog: " + ex.Message);
            return null;
        }
    }
}
