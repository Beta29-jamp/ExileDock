using System.Globalization;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>One condition of a description branch on the raw value of one stat: "#", "5", "1|#", "!0".</summary>
public sealed record StatLimit(long? Min, long? Max, bool Not)
{
    public static readonly StatLimit Any = new(null, null, false);

    public static StatLimit Parse(string text)
    {
        if (text == "#") return Any;
        if (text.StartsWith('!')) return new StatLimit(Number(text[1..]), null, true);
        var bar = text.IndexOf('|');
        if (bar < 0) { var exact = Number(text); return new StatLimit(exact, exact, false); }
        return new StatLimit(Number(text[..bar]), Number(text[(bar + 1)..]), false);
    }

    private static long? Number(string text) => text == "#" ? null : long.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    public bool Accepts(double value) => Not
        ? value != Min
        : (Min is null || value >= Min) && (Max is null || value <= Max);

    public override string ToString() => Not ? "!" + Min : Min == Max ? Min?.ToString(CultureInfo.InvariantCulture) ?? "#"
        : $"{Min?.ToString(CultureInfo.InvariantCulture) ?? "#"}|{Max?.ToString(CultureInfo.InvariantCulture) ?? "#"}";
}

/// <summary>A value transformation named by the description, applied to the stat at 1-based <see cref="Index"/>.</summary>
public sealed record StatFormat(string Name, int Index);

/// <summary>One text of a description in one language, with the conditions that select it.</summary>
public sealed class StatBranch
{
    public StatLimit[] Limits { get; init; } = [];
    /// <summary>The text as the game stores it, "\n" between lines.</summary>
    public string Text { get; init; } = "";
    public StatFormat[] Formats { get; init; } = [];
    public bool GemQuality { get; init; }
    public bool TableOnly { get; init; }
}

public sealed class StatDescription
{
    public string[] Stats { get; init; } = [];
    public Dictionary<string, List<StatBranch>> Languages { get; init; } = new(StringComparer.Ordinal);
    public IReadOnlyList<StatBranch> In(string language) => Languages.TryGetValue(language, out var branches) ? branches : [];
}

/// <summary>A parsed .csd file: its descriptions and the files it includes (as virtual paths, lower case).</summary>
public sealed partial class StatDescriptionFile
{
    public const string English = "English";
    public const string Russian = "Russian";

    public string Path { get; init; } = "";
    public List<string> Includes { get; init; } = [];
    public List<StatDescription> Descriptions { get; init; } = [];

    // Condition words, the quoted text (to the last quote), then the transformations.
    [GeneratedRegex("^(?<c>[^\"]*)\"(?<t>.*)\"(?<f>[^\"]*)$")]
    private static partial Regex BranchLine();

    /// <summary>Reads a .csd file; only the wanted languages are kept ("English" is the unnamed first block).</summary>
    public static StatDescriptionFile Parse(string path, string content, params string[] languages)
    {
        var wanted = new HashSet<string>(languages.Length == 0 ? [English, Russian] : languages, StringComparer.Ordinal);
        var file = new StatDescriptionFile { Path = path };
        var lines = content.TrimStart('﻿').Split('\n').Select(l => l.Trim()).ToList();
        var position = 0;
        string? Peek()
        {
            while (position < lines.Count && lines[position].Length == 0) position++;
            return position < lines.Count ? lines[position] : null;
        }
        while (Peek() is { } line)
        {
            position++;
            if (line.StartsWith("include ", StringComparison.Ordinal))
            {
                var first = line.IndexOf('"');
                var last = line.LastIndexOf('"');
                if (last > first) file.Includes.Add(line[(first + 1)..last].Replace('\\', '/').ToLowerInvariant());
                continue;
            }
            if (line != "description" && !line.StartsWith("description ", StringComparison.Ordinal) && !line.StartsWith("description\t", StringComparison.Ordinal))
                continue; // no_description, no_identifiers and other directives carry no text
            var header = Peek();
            if (header is null) break;
            position++;
            var words = header.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2 || !int.TryParse(words[0], out var statCount) || words.Length < statCount + 1)
                throw new InvalidDataException($"{path}:{position}: a description needs its stat ids");
            var description = new StatDescription { Stats = words.Skip(1).Take(statCount).ToArray() };
            var language = English;
            while (true)
            {
                var countLine = Peek();
                if (countLine is null || !int.TryParse(countLine, out var count)) break;
                position++;
                var branches = new List<StatBranch>(count);
                for (var i = 0; i < count; i++)
                {
                    var text = Peek() ?? throw new InvalidDataException($"{path}: unexpected end of file");
                    position++;
                    if (!wanted.Contains(language)) continue;
                    branches.Add(Branch(text, statCount, $"{path}:{position}"));
                }
                if (wanted.Contains(language)) description.Languages[language] = branches;
                var next = Peek();
                if (next is null || !next.StartsWith("lang ", StringComparison.Ordinal)) break;
                position++;
                language = next[5..].Trim().Trim('"');
            }
            file.Descriptions.Add(description);
        }
        return file;
    }

    private static StatBranch Branch(string line, int stats, string where)
    {
        var match = BranchLine().Match(line);
        if (!match.Success) throw new InvalidDataException(where + ": not a description line");
        var conditions = match.Groups["c"].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var limits = new List<StatLimit>(stats);
        bool quality = false, table = false;
        foreach (var word in conditions)
        {
            if (word == "gem_quality") quality = true;
            else if (word == "table_only") table = true;
            else if (limits.Count < stats) limits.Add(StatLimit.Parse(word));
        }
        var formats = new List<StatFormat>();
        var tail = match.Groups["f"].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tail.Length; i++)
        {
            var name = tail[i];
            if (name == "reminderstring") { i++; continue; }
            var index = 0;
            while (i + 1 < tail.Length && int.TryParse(tail[i + 1], out var n)) { index = n; i++; }
            if (name is not ("canonical_line" or "canonical_stat")) formats.Add(new StatFormat(name, index));
        }
        return new StatBranch
        {
            Limits = limits.ToArray(), Text = match.Groups["t"].Value.Replace("\\n", "\n"), Formats = formats.ToArray(),
            GemQuality = quality, TableOnly = table
        };
    }
}
