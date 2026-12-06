using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>A description file together with everything it includes: the file's own descriptions come first.</summary>
public sealed class StatScope
{
    private readonly Dictionary<string, StatDescription> _byStat;
    public string Name { get; }
    /// <summary>The descriptions that are in effect, the file's own before the included ones.</summary>
    public IReadOnlyList<StatDescription> Descriptions { get; }

    private StatScope(string name, IReadOnlyList<StatDescription> descriptions, Dictionary<string, StatDescription> byStat) =>
        (Name, Descriptions, _byStat) = (name, descriptions, byStat);

    /// <summary>Builds the scope of one file from all parsed files (by lower-case path), following includes.</summary>
    public static StatScope Of(string path, IReadOnlyDictionary<string, StatDescriptionFile> files)
    {
        var chain = new List<StatDescription>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var winner = new Dictionary<string, StatDescription>(StringComparer.Ordinal);
        void Add(string file)
        {
            if (!seen.Add(file) || !files.TryGetValue(file, out var parsed)) return;
            // Later definitions inside a file replace earlier ones; a file replaces what it includes.
            foreach (var include in parsed.Includes) Add(include);
            foreach (var description in parsed.Descriptions)
                foreach (var stat in description.Stats) winner[stat] = description;
            chain.InsertRange(0, parsed.Descriptions);
        }
        Add(path);
        var live = new HashSet<StatDescription>(winner.Values);
        return new StatScope(path, chain.Where(live.Contains).ToList(), winner);
    }

    public StatDescription? Find(string stat) => _byStat.GetValueOrDefault(stat);
}

public sealed record StatText(IReadOnlyList<string> Lines, IReadOnlyList<string> Undescribed);

/// <summary>Turns stat ids and raw values into game text, the way the client does it.</summary>
public static partial class StatDescriber
{
    [GeneratedRegex(@"\{(?<i>\d*)(?::(?<s>[+\-]?)d?)?\}|%(?<p>\d)%?")]
    internal static partial Regex Placeholder();

    /// <summary>0-based stat index a placeholder refers to.</summary>
    internal static int IndexOf(Match match) => match.Groups["p"].Success ? Math.Max(0, int.Parse(match.Groups["p"].Value) - 1)
        : match.Groups["i"].Value is { Length: > 0 } i ? int.Parse(i) : 0;

    public static StatText Describe(StatScope scope, IEnumerable<(string Stat, double Min, double Max)> stats, string language)
    {
        var values = new Dictionary<string, (double Min, double Max)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var (stat, min, max) in stats)
        {
            if (values.TryGetValue(stat, out var had)) values[stat] = (had.Min + min, had.Max + max);
            else { values[stat] = (min, max); order.Add(stat); }
        }
        var lines = new List<string>();
        var missing = new List<string>();
        var done = new HashSet<StatDescription>();
        foreach (var stat in order)
        {
            if (values[stat] is { Min: 0, Max: 0 }) continue;
            var description = scope.Find(stat);
            if (description is null) { missing.Add(stat); continue; }
            if (!done.Add(description)) continue;
            var raw = description.Stats.Select(s => values.GetValueOrDefault(s)).ToArray();
            var branch = description.In(language).FirstOrDefault(b => !b.GemQuality && !b.TableOnly && Accepts(b, raw));
            if (branch is null || Render(branch, raw) is not { } text) { missing.Add(stat); continue; }
            lines.AddRange(text.Split('\n').Where(l => l.Length > 0));
        }
        return new StatText(lines, missing);
    }

    internal static bool Accepts(StatBranch branch, (double Min, double Max)[] values)
    {
        for (var i = 0; i < branch.Limits.Length && i < values.Length; i++)
        {
            var limit = branch.Limits[i];
            // PoB's rule: the whole roll range must satisfy the condition.
            if (limit.Not ? !limit.Accepts(values[i].Min) : (limit.Max is { } high && values[i].Min > high) || (limit.Min is { } low && values[i].Max < low))
                return false;
        }
        return true;
    }

    private static string? Render(StatBranch branch, (double Min, double Max)[] raw)
    {
        var failed = false;
        var text = Placeholder().Replace(GameMarkup.Plain(branch.Text), match =>
        {
            var index = IndexOf(match);
            if (index >= raw.Length) { failed = true; return ""; }
            var (min, max) = raw[index];
            if (!StatFormats.TryApply(branch.Formats, index + 1, ref min) || !StatFormats.TryApply(branch.Formats, index + 1, ref max))
            {
                failed = true;
                return "";
            }
            if (min > max && branch.Formats.Any(f => f.Index == index + 1)) (min, max) = (max, min);
            return StatFormats.Range(min, max, match.Groups["s"].Value == "+");
        });
        return failed ? null : text.Replace("%%", "%");
    }
}
