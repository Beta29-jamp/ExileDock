using System.Globalization;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Gear;

public sealed record ParsedRules(IReadOnlyList<MetricFloor> Floors, IReadOnlyList<MetricCeiling> Ceilings,
    IReadOnlyList<MetricRetention> Retain, IReadOnlyList<SoftPreference> Wishes);

/// <summary>
/// One rule per line: "FullDPS &gt;= 2000000" (required), "ManaCost &lt;= 120" (required),
/// "TotalEHP -5%" (may drop by at most 5% of the baseline), "Life ~ 4000" (preference only).
/// </summary>
public static partial class GearRuleText
{
    [GeneratedRegex(@"^(?<metric>[A-Za-z][A-Za-z0-9.]*)\s*(?:(?<op>>=|<=|~)\s*(?<value>-?[\d\s_]+(?:[.,]\d+)?)|-\s*(?<loss>\d+(?:[.,]\d+)?)\s*%)$")]
    private static partial Regex Line();

    public static ParsedRules Parse(string? text, IReadOnlyCollection<string> knownMetrics)
    {
        var floors = new List<MetricFloor>();
        var ceilings = new List<MetricCeiling>();
        var retain = new List<MetricRetention>();
        var wishes = new List<SoftPreference>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim().Replace("≥", ">=").Replace("≤", "<=").Replace('−', '-');
            if (line.Length == 0) continue;
            var match = Line().Match(line);
            if (!match.Success) throw new FormatException($"Не понято ограничение «{line}».");
            var metric = knownMetrics.FirstOrDefault(m =>
                m.Equals(match.Groups["metric"].Value, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException($"Неизвестный показатель «{match.Groups["metric"].Value}».");
            if (match.Groups["loss"].Success) retain.Add(new(metric, Number(match.Groups["loss"].Value)));
            else
            {
                var value = Number(match.Groups["value"].Value);
                switch (match.Groups["op"].Value)
                {
                    case ">=": floors.Add(new(metric, value)); break;
                    case "<=": ceilings.Add(new(metric, value)); break;
                    default: wishes.Add(new(metric, value)); break;
                }
            }
        }
        return new(floors, ceilings, retain, wishes);

        static double Number(string value) =>
            double.TryParse(value.Replace(" ", "").Replace("_", "").Replace(',', '.'),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                ? number : throw new FormatException($"Не число: «{value}».");
    }

    /// <summary>"Slot: text" binds a requirement to a slot; a plain line may be satisfied by any slot.</summary>
    public static IReadOnlyList<RequiredText> ParseRequired(string? text, IReadOnlyCollection<string> slots) =>
        (text ?? "").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).Select(line =>
        {
            var colon = line.IndexOf(':');
            var slot = colon < 0 ? null : slots.FirstOrDefault(s =>
                s.Equals(line[..colon].Trim(), StringComparison.OrdinalIgnoreCase));
            return slot is null ? new RequiredText(line) : new RequiredText(line[(colon + 1)..].Trim(), slot);
        }).Where(r => r.Text.Length > 0).ToArray();
}
