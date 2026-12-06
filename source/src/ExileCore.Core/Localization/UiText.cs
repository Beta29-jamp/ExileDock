using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>
/// The language of ExileDock' own interface (a separate choice from the language of the game client and from the
/// language of the game data: the game data follow the interface, an imported item can be in either language).
/// The interface is authored in Russian; the English resources are keyed by the Russian source text.
/// </summary>
public static class UiLanguage
{
    public const string Russian = "ru-RU";
    public const string English = "en-US";

    private static string _current = Russian;

    public static string Current => _current;
    public static bool IsEnglish => _current == English;
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(_current);

    /// <summary>Raised after the language changed. Subscribers must unsubscribe (or use <see cref="Subscribe"/>).</summary>
    public static event Action? Changed;

    /// <summary>"ru", "ru-RU", "en", "en-US", "English", … to one of the two supported tags; null when unsupported.</summary>
    public static string? Normalize(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim();
        if (t.StartsWith("ru", StringComparison.OrdinalIgnoreCase) || t.StartsWith("рус", StringComparison.OrdinalIgnoreCase)) return Russian;
        if (t.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return English;
        return null;
    }

    /// <summary>The language for a new installation: the Windows display language when supported, else English.</summary>
    public static string ForNewInstallation(CultureInfo? windows = null) =>
        Normalize((windows ?? CultureInfo.InstalledUICulture).Name) ?? English;

    /// <summary>Sets the language and the culture of numbers and dates; returns false when nothing changed.</summary>
    public static bool Set(string? tag)
    {
        var normalized = Normalize(tag) ?? Russian;
        if (normalized == _current) { Apply(normalized); return false; }
        _current = normalized;
        Apply(normalized);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Sets the starting language without raising <see cref="Changed"/>.</summary>
    public static void Initialize(string? tag)
    {
        _current = Normalize(tag) ?? Russian;
        Apply(_current);
    }

    private static void Apply(string tag)
    {
        var culture = CultureInfo.GetCultureInfo(tag);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>Subscribes and returns the disposable that removes the subscription.</summary>
    public static IDisposable Subscribe(Action handler)
    {
        Changed += handler;
        return new Unsubscriber(handler);
    }

    private sealed class Unsubscriber(Action handler) : IDisposable
    {
        private Action? _handler = handler;
        public void Dispose()
        {
            if (_handler is null) return;
            Changed -= _handler;
            _handler = null;
        }
    }
}

/// <summary>
/// The English resources of the interface. A key is the Russian source text of the interface (a fixed text or a template with
/// {0}, {1} … for the values that vary); a value is the English text with the same placeholders (in any order).
/// A displayed text that matches a key is translated; one that matches a template has its values carried over.
/// </summary>
public sealed partial class UiText
{
    private static readonly string[] Separators = [" · ", " → ", " / ", "; ", ", ", ": ", " — "];
    private static readonly Regex Hole = HoleRegex();
    private static readonly Regex Cyrillic = CyrillicRegex();
    private static readonly Regex RuNumber = RuNumberRegex();

    [GeneratedRegex(@"\{(\d+)\}")] private static partial Regex HoleRegex();
    [GeneratedRegex("[Ѐ-ӿ]")] private static partial Regex CyrillicRegex();
    [GeneratedRegex(@"^[+\-−]?\d{1,3}(?:[   ]\d{3})*(?:,\d+)?(?:\s?%)?$|^[+\-−]?\d+,\d+(?:\s?%)?$")] private static partial Regex RuNumberRegex();

    /// <summary>Texts that stay as they are in every language (a language is named in its own words).</summary>
    public static readonly HashSet<string> Invariant = new(StringComparer.Ordinal) { "Русский" };

    private sealed record Template(string Source, Regex Pattern, string Fixed, string English, int Holes, string File, int Letters);

    private readonly Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly List<Template> _templates = [];
    private readonly ConcurrentDictionary<string, (string? Text, string? File)> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _missing = new(StringComparer.Ordinal);
    private readonly List<string> _duplicates = [];

    public int Count => _exact.Count + _templates.Count;
    public IReadOnlyList<string> Duplicates => _duplicates;
    /// <summary>Cyrillic texts that were shown in English mode without a translation, with how often.</summary>
    public IReadOnlyDictionary<string, int> Missing => _missing;
    public IEnumerable<KeyValuePair<string, string>> Entries =>
        _exact.Concat(_templates.Select(t => new KeyValuePair<string, string>(t.Source, t.English)));
    public IReadOnlyDictionary<string, string> FileOf => _files;

    /// <summary>The shared dictionary of the running application.</summary>
    public static UiText Shared { get; } = new();

    public static bool ContainsCyrillic(string? text) => !string.IsNullOrEmpty(text) && Cyrillic.IsMatch(text);

    /// <summary>Adds the entries of one resource file.</summary>
    public void Add(string file, IEnumerable<KeyValuePair<string, string>> entries)
    {
        foreach (var (key, value) in entries)
        {
            var source = Normalize(key);
            if (source.Length == 0) continue;
            if (_files.ContainsKey(source))
            {
                // A variant made from an entry with a leading separator gives way to a real entry of the same text.
                if (!_generated.Remove(source))
                {
                    _duplicates.Add($"{file}: «{Short(source)}» already in {_files[source]}");
                    continue;
                }
                _templates.RemoveAll(t => t.Source == source);
            }
            _files[source] = file;
            Register(source, value, file);
            // A caption that ends with a colon ("Зачарование:") is also met with its value after it.
            if (source.EndsWith(':') && !Hole.IsMatch(source) && value.EndsWith(':') && !_files.ContainsKey(source + " {0}"))
            {
                _files[source + " {0}"] = file;
                _generated.Add(source + " {0}");
                Register(source + " {0}", value + " {0}", file);
            }
            // "· roll {0}%" and "; high tier" are also met without their leading separator when a caption is split in parts.
            foreach (var lead in Leads)
                if (source.StartsWith(lead, StringComparison.Ordinal) && value.StartsWith(lead, StringComparison.Ordinal) &&
                    Normalize(source[lead.Length..]) is { Length: > 0 } stripped && !_files.ContainsKey(stripped))
                {
                    _files[stripped] = file;
                    _generated.Add(stripped);
                    Register(stripped, value[lead.Length..].TrimStart(), file);
                }
        }
        _templates.Sort((a, b) => b.Fixed.Length.CompareTo(a.Fixed.Length));
        _cache.Clear();
    }

    private readonly HashSet<string> _generated = new(StringComparer.Ordinal);
    private static readonly string[] Leads = ["· ", "; ", ", ", "— ", "• "];

    private void Register(string source, string english, string file)
    {
        if (!Hole.IsMatch(source))
        {
            _exact[source] = english;
            _folded.TryAdd(source.ToLowerInvariant(), (source, english));
        }
        else _templates.Add(Compile(source, english, file));
    }

    // Lower-case keys of the fixed texts: "ОБЗОР" and "обзор" find "Обзор".
    private readonly Dictionary<string, (string Source, string English)> _folded = new(StringComparer.Ordinal);

    private static string AdaptCase(string original, string source, string english)
    {
        var letters = original.Where(char.IsLetter).ToList();
        if (letters.Count >= 2 && letters.All(char.IsUpper)) return english.ToUpperInvariant();
        if (letters.Count > 0 && char.IsLower(letters[0]) && source.FirstOrDefault(char.IsLetter) is var first && char.IsUpper(first) && english.Length > 0 && char.IsUpper(english[0]) &&
            english.Skip(1).FirstOrDefault(char.IsLetter) is var second && (char.IsLower(second) || second == default))
            return char.ToLowerInvariant(english[0]) + english[1..];
        return english;
    }

    private static Template Compile(string source, string english, string file)
    {
        var pattern = new StringBuilder("^");
        var literal = new StringBuilder();
        var longest = "";
        var holes = 0;
        var last = 0;
        foreach (Match match in Hole.Matches(source))
        {
            var fixedPart = source[last..match.Index];
            pattern.Append(Regex.Escape(fixedPart));
            if (fixedPart.Length > longest.Length) longest = fixedPart;
            literal.Append(fixedPart);
            // A value is lazy, but the hole may run to the end of the text.
            pattern.Append($"(?<g{match.Groups[1].Value}>.*?)");
            holes++;
            last = match.Index + match.Length;
        }
        var tail = source[last..];
        pattern.Append(Regex.Escape(tail)).Append('$');
        if (tail.Length > longest.Length) longest = tail;
        literal.Append(tail);
        return new Template(source, new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant),
            longest, english, holes, file, literal.ToString().Count(char.IsLetter));
    }

    /// <summary>The key form of a text: unified line breaks, no trailing blanks.</summary>
    public static string Normalize(string text) => text.Replace("\r\n", "\n").Trim();

    /// <summary>The English text for a Russian source text, or null.</summary>
    public string? Find(string russian, bool numbersRussian = true) => Find(russian, numbersRussian, out _);

    public string? Find(string russian, bool numbersRussian, out string? file)
    {
        file = null;
        if (string.IsNullOrWhiteSpace(russian) || !ContainsCyrillic(russian)) return null;
        var key = (russian, numbersRussian) is var (r, n) && n ? r : "\u0001" + r;
        if (_cache.TryGetValue(key, out var cached)) { file = cached.File; return cached.Text; }
        var found = Resolve(russian, numbersRussian, 0, out file);
        _cache[key] = (found, file);
        return found;
    }

    private string? Resolve(string text, bool numbersRussian, int depth, out string? file)
    {
        file = null;
        var normalized = Normalize(text);
        // Surrounding blanks of the original stay around the translation.
        var lead = text[..(text.Length - text.TrimStart().Length)];
        var trail = text[text.TrimEnd().Length..];
        if (_exact.TryGetValue(normalized, out var exact))
        {
            file = _files[normalized];
            return lead + exact + trail;
        }
        if (_folded.TryGetValue(normalized.ToLowerInvariant(), out var folded))
        {
            file = _files[folded.Source];
            return lead + AdaptCase(normalized, folded.Source, folded.English) + trail;
        }
        foreach (var template in _templates)
        {
            if (normalized.Length < template.Fixed.Length || !normalized.Contains(template.Fixed, StringComparison.Ordinal)) continue;
            var match = template.Pattern.Match(normalized);
            if (!match.Success) continue;
            // A short template ("{0} из {1}") must not swallow an unrelated Russian text: its values have to be numbers,
            // names that were translated, or text without Russian letters.
            if (template.Letters < 12 && HasUntranslatedRussian(match, numbersRussian, depth)) continue;
            file = template.File;
            return lead + Fill(template.English, match, numbersRussian, depth) + trail;
        }
        if (normalized.Contains('\n'))
        {
            // A message of several lines: translate line by line (a line that has no entry stays as it is).
            var changed = false;
            string? lineFile = null;
            var lines = new List<string>();
            foreach (var line in normalized.Split('\n'))
            {
                string? f = null;
                var translated = line.Length == 0 ? null : Resolve(line, numbersRussian, depth, out f);
                if (translated is null) { lines.Add(line); continue; }
                changed = true;
                lineFile ??= f;
                lines.Add(translated);
            }
            if (changed)
            {
                file = lineFile;
                return lead + string.Join("\n", lines) + trail;
            }
        }
        // A caption made of parts joined by a separator ("slot · item · level"): translate every part, keep the rest.
        foreach (var separator in Separators)
        {
            if (!normalized.Contains(separator, StringComparison.Ordinal)) continue;
            var changedParts = false;
            string? partFile = null;
            var parts = new List<string>();
            foreach (var part in normalized.Split(separator))
            {
                string? f = null;
                var translated = part.Length == 0 || !ContainsCyrillic(part) ? null : Resolve(part, numbersRussian, depth, out f);
                if (translated is null) { parts.Add(part); continue; }
                changedParts = true;
                partFile ??= f;
                parts.Add(translated);
            }
            if (changedParts)
            {
                file = partFile;
                return lead + string.Join(separator, parts) + trail;
            }
        }
        return null;
    }

    private bool HasUntranslatedRussian(Match match, bool numbersRussian, int depth)
    {
        foreach (Group group in match.Groups)
            if (group.Name.StartsWith('g') && group.Success && ContainsCyrillic(group.Value) &&
                (depth >= 2 || Resolve(group.Value, numbersRussian, depth + 1, out _) is not { } done || ContainsCyrillic(done)))
                return true;
        return false;
    }

    private string Fill(string english, Match match, bool numbersRussian, int depth) =>
        Hole.Replace(english, hole =>
        {
            var group = match.Groups["g" + hole.Groups[1].Value];
            if (!group.Success) return hole.Value;
            var value = group.Value;
            if (numbersRussian && RuNumber.IsMatch(value)) return ToEnglishNumber(value);
            if (depth < 2 && ContainsCyrillic(value) && Resolve(value, numbersRussian, depth + 1, out _) is { } inner) return inner;
            return value;
        });

    /// <summary>"27 454" → "27,454", "162,3" → "162.3", "−5,5 %" → "−5.5 %": the same number in the English form.</summary>
    public static string ToEnglishNumber(string value)
    {
        return NumberToken.Replace(value, m =>
        {
            var whole = Regex.Replace(m.Groups["i"].Value, @"[   ]", ",");
            return m.Groups["d"].Success ? whole + "." + m.Groups["d"].Value : whole;
        }).Replace(" %", "%");
    }

    private static readonly Regex NumberToken = new(@"(?<i>\d{1,3}(?:[   ]\d{3})+|\d+)(?:,(?<d>\d+))?", RegexOptions.CultureInvariant);

    /// <summary>
    /// The text for the current language: Russian text is returned as is; in English mode a text with an entry is translated.
    /// <paramref name="numbersRussian"/> says whether the numbers in the text were formatted for Russian.
    /// </summary>
    public string Display(string? text, bool numbersRussian = true)
    {
        if (string.IsNullOrEmpty(text) || !UiLanguage.IsEnglish || !ContainsCyrillic(text)) return text ?? "";
        var found = Find(text, numbersRussian);
        if (found is not null) return found;
        if (Invariant.Contains(Normalize(text))) return text;
        _missing.AddOrUpdate(Normalize(text), 1, (_, count) => count + 1);
        return text;
    }

    /// <summary>A template formatted for the current language: Russian source, English entry when the language is English.</summary>
    public string Format(string russianTemplate, params object?[] args)
    {
        var template = russianTemplate;
        if (UiLanguage.IsEnglish)
        {
            var key = Normalize(russianTemplate);
            if (_exact.TryGetValue(key, out var exact)) template = exact;
            else
            {
                var entry = _templates.FirstOrDefault(t => t.Source == key);
                if (entry is not null) template = entry.English;
                else _missing.AddOrUpdate(key, 1, (_, count) => count + 1);
            }
        }
        return string.Format(CultureInfo.CurrentCulture, template, args);
    }

    public void ClearMissing() => _missing.Clear();

    private static string Short(string text) => text.Length <= 60 ? text : text[..60] + "…";
}
