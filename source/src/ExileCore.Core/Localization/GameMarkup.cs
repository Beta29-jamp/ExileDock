using System.Text;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>The markup the game writes inside its texts, turned into plain text.</summary>
public static partial class GameMarkup
{
    [GeneratedRegex(@"\[([^\[\]|]*)(?:\|([^\[\]]*))?\]")]
    private static partial Regex Keyword();

    // <enchanted>{{text}}, <grey>{{(text)}}, <size:24>{{text}}, <set:ZX>{{{0}}}
    [GeneratedRegex(@"<(?!if:|elif:)[A-Za-z_]+(?::[^<>{}]*)?>\s*\{")]
    private static partial Regex StyleOpen();

    [GeneratedRegex(@"<(?:el)?if:(?<g>[A-Z]+)>\{(?<t>[^{}]*)\}")]
    private static partial Regex Branch();

    /// <summary>
    /// "[Fire|огня]" shows "огня" and "[Fire]" shows "Fire"; style tags keep their content; line ends become "\n".
    /// </summary>
    public static string Plain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Contains('<')) text = Unstyle(text);
        // "[DNT-UNUSED] …" marks development leftovers; it is not a keyword and stays visible so they can be skipped.
        if (text.Contains('['))
            text = Keyword().Replace(text, m => m.Groups[2].Success ? m.Groups[2].Value
                : m.Groups[1].Value.StartsWith("DNT", StringComparison.Ordinal) ? m.Value : m.Groups[1].Value);
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }

    /// <summary>The keyword ids a text links to ("[Withered|истощение]" → "Withered").</summary>
    public static IEnumerable<string> Keywords(string? text) =>
        string.IsNullOrEmpty(text) ? [] : Keyword().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal);

    private static string Unstyle(string text)
    {
        // Each "<style>{" removes itself and the matching closing brace; "{{x}}" is the usual doubled form.
        for (var match = StyleOpen().Match(text); match.Success; match = StyleOpen().Match(text))
        {
            var open = match.Index + match.Length - 1;
            var depth = 0;
            var close = -1;
            for (var i = open; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) { close = i; break; }
            }
            if (close < 0) break;
            var inner = text.Substring(open + 1, close - open - 1);
            // The doubled brace of "{{x}}" wraps the content once more; a single "{0}" placeholder stays.
            if (inner.Length >= 2 && inner[0] == '{' && inner[^1] == '}' && !IsPlaceholder(inner)) inner = inner[1..^1];
            text = string.Concat(text.AsSpan(0, match.Index), inner, text.AsSpan(close + 1));
        }
        return text;
    }

    private static bool IsPlaceholder(string value) => Regex.IsMatch(value, @"^\{\d?(:[+\-]?d?)?\}$");

    /// <summary>
    /// The game stores adjective forms by grammatical gender: "&lt;if:MS&gt;{Бушующий}&lt;elif:FS&gt;{Бушующая}…". Returns
    /// the form for <paramref name="gender"/> (MS, FS, NS, MP, FP, NP), the masculine one when that form is absent.
    /// </summary>
    public static string Inflect(string text, string? gender)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("<if:", StringComparison.Ordinal)) return text;
        var forms = Branch().Matches(text);
        if (forms.Count == 0) return text;
        var chosen = forms.FirstOrDefault(m => m.Groups["g"].Value == gender) ?? forms.FirstOrDefault(m => m.Groups["g"].Value == "MS") ?? forms[0];
        var start = forms[0].Index;
        var last = forms[^1];
        var result = new StringBuilder(text[..start]).Append(chosen.Groups["t"].Value);
        result.Append(text.AsSpan(last.Index + last.Length));
        return result.ToString();
    }
}
