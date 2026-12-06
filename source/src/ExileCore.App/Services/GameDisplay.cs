using System.Text.RegularExpressions;
using ExileCore.Core;
using ExileCore.Core.Localization;
using ExileCore.Core.SmartPrice;

namespace ExileCore.App.Services;

/// <summary>
/// Texts of items, modifiers and prices as the screen shows them. Without a language pack everything stays exactly as
/// before; trade queries, notes to paste into the game and saved data never come through here.
/// </summary>
internal static partial class GameDisplay
{
    private static GameText Text => GameLocalization.Text;
    public static bool Active => Text.Active;

    /// <summary>A modifier line or block; weapons and armour read their own stats first.</summary>
    public static string Mod(string? text, bool preferLocal = false)
    {
        if (!Active || string.IsNullOrEmpty(text)) return text ?? "";
        // A summed row lists its source lines joined by " + ".
        var parts = Joined().Split(text);
        return parts.Length == 1 ? Text.Block(text, StatContext.Item, preferLocal)
            : string.Join(" + ", parts.Select(p => Text.Block(p, StatContext.Item, preferLocal)));
    }

    [GeneratedRegex(@" \+ (?=[+\-]?\(?\d)")]
    private static partial Regex Joined();

    public static bool PrefersLocal(PriceItem? item) => item is not null && ItemCategories.Of(item) is var c && (c.IsWeapon || c.IsArmour);

    /// <summary>A price number with a decimal comma when the interface shows Russian game texts.</summary>
    public static string Number(double value) => Active ? Comma(ParsedItem.FormatNumber(value)) : ParsedItem.FormatNumber(value);

    /// <summary>Turns the decimal point of an already formatted display number into a comma.</summary>
    public static string Comma(string number) => Active ? DecimalPoint().Replace(number, ",") : number;

    [GeneratedRegex(@"(?<=\d)\.(?=\d)")]
    private static partial Regex DecimalPoint();

    // Trade and market currency ids with the game's item names; ids themselves never change.
    private static readonly Dictionary<string, string> Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["divine"] = "Divine Orb", ["exalted"] = "Exalted Orb", ["chaos"] = "Chaos Orb", ["mirror"] = "Mirror of Kalandra",
        ["alch"] = "Orb of Alchemy", ["regal"] = "Regal Orb", ["vaal"] = "Vaal Orb", ["annul"] = "Orb of Annulment",
        ["chance"] = "Orb of Chance", ["transmute"] = "Orb of Transmutation", ["transmutation"] = "Orb of Transmutation",
        ["aug"] = "Orb of Augmentation", ["augmentation"] = "Orb of Augmentation", ["alteration"] = "Orb of Alteration",
        ["artificer"] = "Artificer's Orb", ["artificers"] = "Artificer's Orb", ["gcp"] = "Gemcutter's Prism",
        ["greater-exalted-orb"] = "Greater Exalted Orb", ["perfect-exalted-orb"] = "Perfect Exalted Orb",
        ["greater-chaos-orb"] = "Greater Chaos Orb", ["perfect-chaos-orb"] = "Perfect Chaos Orb"
    };

    /// <summary>The compact unit after a number: "бож. сф.", "сф. возв.", "сф. хаоса" (the full name goes in a tooltip).</summary>
    public static string Unit(string currency)
    {
        if (!Active) return currency switch { "exalted" => ExileCore.Core.Localization.UiLanguage.IsEnglish ? "exalt" : "ex", "chaos" => "chaos", "divine" => "div", _ => currency };
        return currency.ToLowerInvariant() switch
        {
            "divine" => "бож. сф.", "exalted" => "сф. возв.", "chaos" => "сф. хаоса",
            _ => CurrencyName(currency)
        };
    }

    /// <summary>The full name of a currency id ("Сфера возвышения"); the id itself when the game name is unknown.</summary>
    public static string CurrencyName(string currency) =>
        Currencies.TryGetValue(currency, out var english) ? Text.Name(GameKind.Currency, english) : currency;

    /// <summary>The English item name behind a currency id (icons are keyed by it).</summary>
    public static string CurrencyItem(string currency) => Currencies.GetValueOrDefault(currency, currency);

    /// <summary>"15 бож. сф." for a listing price.</summary>
    public static string Price(double amount, string currency) =>
        Active ? $"{Comma(TradeQueryBuilder.Format(amount))} {Unit(currency)}" : $"{TradeQueryBuilder.Format(amount)} {currency}";
}
