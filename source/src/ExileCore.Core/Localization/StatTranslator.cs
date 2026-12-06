using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

public enum LineStatus
{
    /// <summary>One game template produced the translation.</summary>
    Translated,
    /// <summary>Several templates read the same line and disagree on the translation: nothing is guessed.</summary>
    Ambiguous,
    NotFound
}

public sealed record LineTranslation(LineStatus Status, string? Text, IReadOnlyList<string> Stats, IReadOnlyList<string> Alternatives)
{
    public static readonly LineTranslation Missing = new(LineStatus.NotFound, null, [], []);
}

/// <summary>
/// Translates a stat line already written by the game (or by Path of Building, which writes the same text) into another
/// language through the description that produced it: the numbers are read from the line, the raw values select the
/// target language's branch, and the displayed numbers are reused as written. No value is recalculated unless the two
/// languages declare different transformations.
/// </summary>
public sealed partial class StatTranslator
{
    private sealed class Template
    {
        public required StatDescription Description { get; init; }
        public required StatBranch Branch { get; init; }
        /// <summary>Which line of the branch this template reads; -1 for the whole block.</summary>
        public required int Line { get; init; }
        public required string Plain { get; init; }
        public Regex? Compiled;
    }

    // A number as it appears in an item line: 5, +5, -0.5, (5-10), +(5-10), and "#" used by catalogues.
    private const string Value = @"[+\-]?(?:\(\s*[+\-]?\d+(?:\.\d+)?\s*-\s*[+\-]?\d+(?:\.\d+)?\s*\)|\d+(?:\.\d+)?|#)";

    [GeneratedRegex(Value + "|#")]
    private static partial Regex Numbers();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private readonly Dictionary<string, List<Template>> _index = new(StringComparer.Ordinal);
    // Templates whose placeholder holds a name (skill, item class …) cannot be keyed by numbers.
    private readonly List<Template> _named = [];
    private readonly string _from;
    private readonly string _to;
    private readonly Func<string, string, string?> _name;

    /// <param name="name">Translates a name captured by a name placeholder, given the template's own wording
    /// (which says whether it names a skill or a passive); null keeps the name as written.</param>
    public StatTranslator(StatScope scope, string from = StatDescriptionFile.English, string to = StatDescriptionFile.Russian,
        Func<string, string, string?>? name = null)
    {
        (_from, _to, _name) = (from, to, name ?? ((_, _) => null));
        foreach (var description in scope.Descriptions)
        {
            if (description.In(to).Count == 0) continue;
            foreach (var branch in description.In(from))
            {
                if (branch.TableOnly) continue;
                var plain = GameMarkup.Plain(branch.Text);
                var lines = plain.Split('\n');
                Add(new Template { Description = description, Branch = branch, Line = -1, Plain = plain });
                if (lines.Length > 1)
                    for (var i = 0; i < lines.Length; i++)
                        Add(new Template { Description = description, Branch = branch, Line = i, Plain = lines[i] });
            }
        }
    }

    private void Add(Template template)
    {
        var placeholders = StatDescriber.Placeholder().Matches(template.Plain);
        if (placeholders.Any(p => IsName(template.Branch, StatDescriber.IndexOf(p))))
        {
            // A line that is only a name would match anything.
            if (StatDescriber.Placeholder().Replace(template.Plain, "").Trim().Length >= 8) _named.Add(template);
            return;
        }
        var key = Key(StatDescriber.Placeholder().Replace(template.Plain, "0"));
        if (key.Length == 0 || key == "#") return;
        if (!_index.TryGetValue(key, out var list)) _index[key] = list = [];
        list.Add(template);
    }

    private static bool IsName(StatBranch branch, int index) => branch.Formats.Any(f => f.Index == index + 1 && !StatFormats.IsNumeric(f.Name));

    /// <summary>The line with numbers replaced, case and spacing ignored, ё read as е.</summary>
    public static string Key(string line) =>
        Numbers().Replace(Spaces().Replace(Fold(line), " ").Trim(), "#");

    private static string Fold(string text) => text.ToLowerInvariant().Replace('ё', 'е').Replace('−', '-');

    private List<(string Text, StatDescription Description)> Matches(string line)
    {
        var found = new List<(string, StatDescription)>();
        var text = Spaces().Replace(line.Replace("\r", "").Replace('−', '-'), m => m.Value.Contains('\n') ? "\n" : " ").Trim();
        if (text.Length == 0) return found;
        var folded = text.ToLowerInvariant().Replace('ё', 'е');
        if (_index.TryGetValue(Key(text), out var candidates))
            foreach (var template in candidates)
                if (Read(template, text, folded) is { } result) found.Add((result, template.Description));
        if (found.Count == 0)
            foreach (var template in _named)
                if (Read(template, text, folded) is { } result) found.Add((result, template.Description));
        return found;
    }

    /// <summary>Every translation a template gives for the line, with the stats that template describes.</summary>
    public IReadOnlyList<(string Text, IReadOnlyList<string> Stats)> Candidates(string line) =>
        Matches(line).Select(m => (m.Text, (IReadOnlyList<string>)m.Description.Stats)).ToList();

    /// <param name="preferLocal">Weapons and armour read their own ("local_") stats first.</param>
    public LineTranslation Translate(string line, bool preferLocal = false)
    {
        var found = Matches(line);
        if (found.Count == 0) return LineTranslation.Missing;
        var local = found.Where(f => f.Description.Stats.Any(s => s.StartsWith("local_", StringComparison.Ordinal)) == preferLocal).ToList();
        if (local.Count > 0) found = local;
        // When wordings differ, a general stat speaks for the line rather than the private stat of one unique or content type.
        if (found.Select(f => f.Text).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            var best = found.Min(f => Specialisation(f.Description));
            found = found.Where(f => Specialisation(f.Description) == best).ToList();
        }
        var distinct = found.Select(f => f.Text).Distinct(StringComparer.Ordinal).ToList();
        var stats = found[0].Description.Stats;
        return distinct.Count == 1
            ? new LineTranslation(LineStatus.Translated, distinct[0], stats, [])
            : new LineTranslation(LineStatus.Ambiguous, null, stats, distinct);
    }

    private static readonly string[] Private = ["unique_", "map_", "monster_", "heist_", "sanctum_", "expedition_", "atlas_", "dummy_", "old_"];

    private static int Specialisation(StatDescription description) =>
        description.Stats.Count(s => Private.Any(p => s.StartsWith(p, StringComparison.Ordinal)));

    private static Regex Pattern(Template template)
    {
        var pattern = new StringBuilder("^");
        var literal = template.Plain.ToLowerInvariant().Replace('ё', 'е').Replace('−', '-');
        var position = 0;
        var seen = new HashSet<int>();
        foreach (Match placeholder in StatDescriber.Placeholder().Matches(literal))
        {
            pattern.Append(Literal(literal[position..placeholder.Index]));
            var index = StatDescriber.IndexOf(placeholder);
            var group = "p" + index;
            if (!seen.Add(index)) pattern.Append(@"\k<").Append(group).Append('>');
            else pattern.Append("(?<").Append(group).Append('>').Append(IsName(template.Branch, index) ? ".+?" : Value).Append(')');
            position = placeholder.Index + placeholder.Length;
        }
        pattern.Append(Literal(literal[position..])).Append('$');
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        static string Literal(string value) =>
            string.Join(@"\s+", value.Replace("%%", "%").Split([' ', '\t'], StringSplitOptions.None).Select(Regex.Escape))
                .Replace("\\n", @"\n");
    }

    private string? Read(Template template, string text, string folded)
    {
        var match = (template.Compiled ??= Pattern(template)).Match(folded);
        if (!match.Success) return null;
        var from = template.Branch;
        var count = template.Description.Stats.Length;
        // Captured text as written (folding keeps every position) and the raw values behind the numbers.
        var written = new string?[count];
        var raw = new (double Min, double Max)?[count];
        for (var i = 0; i < count; i++)
        {
            var group = match.Groups["p" + i];
            if (!group.Success) continue;
            written[i] = text.Substring(group.Index, group.Length);
            if (IsName(from, i) || Parse(written[i]!) is not { } shown) continue;
            double min = shown.Min, max = shown.Max;
            if (!StatFormats.TryInvert(from.Formats, i + 1, ref min) || !StatFormats.TryInvert(from.Formats, i + 1, ref max)) return null;
            raw[i] = min <= max ? (min, max) : (max, min);
        }
        // The line must be one this branch would write: its own condition has to hold for the values read.
        for (var i = 0; i < count && i < from.Limits.Length; i++)
            if (raw[i] is { } value && !Lossy(from, i) && !Holds(from.Limits[i], value)) return null;

        var targets = template.Description.In(_to).Where(b => !b.TableOnly && b.GemQuality == from.GemQuality).ToList();
        var lines = GameMarkup.Plain(from.Text).Split('\n').Length;
        bool Fits(StatBranch b, bool strict)
        {
            if (template.Line >= 0 && GameMarkup.Plain(b.Text).Split('\n').Length != lines) return false;
            for (var i = 0; i < count && i < b.Limits.Length; i++)
            {
                if (raw[i] is { } value) { if (!Holds(b.Limits[i], value)) return false; }
                else if (strict && i < from.Limits.Length && b.Limits[i] != from.Limits[i]) return false;
            }
            return true;
        }
        var target = targets.FirstOrDefault(b => Fits(b, true)) ?? targets.FirstOrDefault(b => Fits(b, false));
        if (target is null) return null;
        var wording = GameMarkup.Plain(target.Text);
        if (template.Line >= 0) wording = wording.Split('\n')[template.Line];
        var failed = false;
        var result = StatDescriber.Placeholder().Replace(wording, placeholder =>
        {
            var i = StatDescriber.IndexOf(placeholder);
            if (i >= count || written[i] is not { } shown) { failed = true; return ""; }
            if (IsName(target, i) || IsName(from, i)) return _name(shown, from.Text) ?? shown;
            var sign = placeholder.Groups["s"].Value == "+";
            if (SameTransformation(from, target, i))
                return sign && !shown.StartsWith('+') && !shown.StartsWith('-') && shown != "#" ? "+" + shown : shown;
            if (raw[i] is not { } value) { failed = true; return ""; }
            double min = value.Min, max = value.Max;
            if (Lossy(from, i) || !StatFormats.TryApply(target.Formats, i + 1, ref min) || !StatFormats.TryApply(target.Formats, i + 1, ref max))
            {
                failed = true;
                return "";
            }
            return StatFormats.Range(Math.Min(min, max), Math.Max(min, max), sign);
        });
        return failed ? null : result.Replace("%%", "%");
    }

    private static bool Lossy(StatBranch branch, int index) => branch.Formats.Any(f => f.Index == index + 1 && StatFormats.IsLossy(f.Name));

    private static bool SameTransformation(StatBranch a, StatBranch b, int index) =>
        a.Formats.Where(f => f.Index == index + 1).Select(f => f.Name).SequenceEqual(b.Formats.Where(f => f.Index == index + 1).Select(f => f.Name));

    private static bool Holds(StatLimit limit, (double Min, double Max) value) =>
        limit.Not ? limit.Accepts(value.Min) : (limit.Max is not { } high || value.Min <= high) && (limit.Min is not { } low || value.Max >= low);

    private static (double Min, double Max)? Parse(string shown)
    {
        if (shown.Contains('#')) return null;
        var negated = shown.StartsWith("-(", StringComparison.Ordinal);
        var body = shown.TrimStart('+');
        if (negated) body = body[1..];
        if (body.StartsWith('('))
        {
            var inner = body.Trim('(', ')');
            var dash = inner.IndexOf('-', 1);
            if (dash < 0) return null;
            if (!Number(inner[..dash], out var a) || !Number(inner[(dash + 1)..], out var b)) return null;
            return negated ? (-b, -a) : (a, b);
        }
        return Number(body, out var n) ? (n, n) : null;

        static bool Number(string s, out double value) =>
            double.TryParse(s.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }
}
