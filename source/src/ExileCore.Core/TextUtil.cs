using System.Globalization;
using System.Text.RegularExpressions;

namespace ExileCore.Core;

public static class TextUtil
{
    private static readonly Regex NumberRegex = new(@"[-+]?\d+(?:[.,]\d+)?", RegexOptions.Compiled);
    private static readonly Regex BracketRegex = new(@"\[([^\]|]+)\|([^\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex BracketPlainRegex = new(@"\[([^\]]+)\]", RegexOptions.Compiled);
    private static readonly Regex SpacesRegex = new(@"\s+", RegexOptions.Compiled);

    public static List<double> ExtractNumbers(string text)
    {
        var values = new List<double>();
        foreach (Match m in NumberRegex.Matches(text))
        {
            var raw = m.Value.Replace(',', '.');
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                values.Add(v);
        }
        return values;
    }

    /// <summary>Canonical form used to match clipboard lines against trade stat templates.</summary>
    public static string NormalizeStat(string text)
    {
        text = text.Replace('−', '-').Replace('–', '-').Replace('—', '-');
        text = BracketRegex.Replace(text, "$2");
        text = BracketPlainRegex.Replace(text, "$1");
        text = Regex.Replace(text, @"(?<![\w])-(?=\d)", "-");
        text = Regex.Replace(text, @"\+(?=\d|#)", "");
        text = Regex.Replace(text, @"(?<![#\w])-?\d+(?:[.,]\d+)?", "#");
        text = text.Replace("−", "-");
        text = Regex.Replace(text, @"\s*%\s*", "%");
        text = SpacesRegex.Replace(text, " ").Trim().TrimEnd('.').ToLowerInvariant();
        text = text.Replace("’", "'");
        return text;
    }

    public static string CleanModLine(string line)
    {
        line = line.Trim();
        line = Regex.Replace(line, @"\s*\((?:implicit|rune|crafted|fractured|desecrated|enchant|enchantment|augmented|scourge|synthesised)\)\s*$", "",
            RegexOptions.IgnoreCase);
        return line.Trim();
    }

    public static string StripTradeMarkup(string text)
    {
        text = Regex.Replace(text, @"\[([^\]|]+)\|([^\]]+)\]", "$2");
        text = Regex.Replace(text, @"\[([^\]]+)\]", "$1");
        return text;
    }

    public static string KindFromLine(string line)
    {
        var m = Regex.Match(line, @"\((implicit|rune|crafted|fractured|desecrated|enchant|enchantment)\)\s*$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() switch
        {
            "enchantment" => "enchant",
            var s => s
        } : "explicit";
    }
}
