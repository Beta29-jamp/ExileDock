using ExileCore.Core.Localization;

namespace ExileCore.App.Services;

/// <summary>
/// Display names of game entities. Inputs are the original English names the data and the calculation core use; those
/// values stay what is saved, compared and sent — only the returned text is for the screen.
/// </summary>
internal static class GameNames
{
    // The client's own Russian class names (table Characters), for the interface without an installed pack.
    private static readonly Dictionary<string, string> Classes = new(StringComparer.Ordinal)
    {
        ["Warrior"] = "Воин", ["Witch"] = "Ведьма", ["Ranger"] = "Охотница", ["Huntress"] = "Копейщица", ["Sorceress"] = "Чародейка",
        ["Mercenary"] = "Наёмник", ["Monk"] = "Монах", ["Druid"] = "Друид"
    };

    private static GameText Text => GameLocalization.Text;

    public static string Class(string? english)
    {
        if (string.IsNullOrEmpty(english)) return english ?? "";
        if (GameLocalization.Language == GameLocalization.English) return english;
        return Text.Find(GameKind.Class, english) ?? Classes.GetValueOrDefault(english) ?? english;
    }

    public static string Ascendancy(string? english) => Text.Name(GameKind.Ascendancy, english);
    public static string Skill(string? english) => Text.Name(GameKind.Skill, english);
    public static string Gem(string? english) => Text.Name(GameKind.Gem, english);
    public static string Base(string? english) => Text.Name(GameKind.Base, english);
    public static string ItemClass(string? english) => Text.Name(GameKind.ItemClass, english);
    public static string Currency(string? english) => Text.Name(GameKind.Currency, english);
    /// <summary>An item's own name: unique, rare (composed from the game's word parts) or base.</summary>
    public static string Item(string? english) => Text.Name(GameKind.Item, english);
    public static string Passive(string? english) => Text.Name(GameKind.Passive, english);
    /// <summary>A comma-separated gem list, each name in the game's words.</summary>
    public static string GemList(string? english) => string.Join(", ",
        (english ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Gem));

    /// <summary>"Ведьма · Инферналист" from the English class and ascendancy.</summary>
    public static string Character(string? className, string? ascendancy) =>
        string.Join(" · ", new[] { Class(className), Ascendancy(ascendancy) }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
