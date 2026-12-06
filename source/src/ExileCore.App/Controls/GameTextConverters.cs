using System.Globalization;
using System.Windows.Data;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Localization;

namespace ExileCore.App.Controls;

/// <summary>
/// Shows an English game name in the interface language: <c>{Binding Name, Converter={StaticResource GameName},
/// ConverterParameter=Currency}</c> (the parameter is a <see cref="GameKind"/>). The bound value itself is untouched.
/// </summary>
public sealed class GameNameConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text) return value;
        var kind = Enum.TryParse<GameKind>(parameter as string, out var parsed) ? parsed : GameKind.Item;
        return GameLocalization.Text.Name(kind, text);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A game name's tooltip: the full Russian name with the original underneath; nothing without a pack.</summary>
public sealed class GameNameTipConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text || text.Length == 0) return null;
        var kind = Enum.TryParse<GameKind>(parameter as string, out var parsed) ? parsed : GameKind.Item;
        var entry = GameLocalization.Text.Entry(kind, text);
        var shown = GameLocalization.Text.Find(kind, text);
        if (shown is null) return null;
        return entry?.TextRu is { Length: > 0 } description ? $"{shown}\n{text}\n\n{description}" : $"{shown}\n{text}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// The official names of a comma-separated gem list as typed in the editor ("Fireball, Fire Penetration I"). Empty
/// without a language pack. The converter parameter "Tip" gives each gem with its description for a tooltip.
/// </summary>
public sealed class GemListConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var game = GameLocalization.Text;
        var tip = parameter as string == "Tip";
        if (!game.Active || value is not string text || string.IsNullOrWhiteSpace(text)) return tip ? null : "";
        var names = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!tip) return string.Join(" · ", names.Select(GameNames.Gem));
        return string.Join("\n\n", names.Select(name => game.Entry(GameKind.Gem, name) is { } gem
            ? $"{gem.Ru} ({name}){(gem.TextRu is { Length: > 0 } about ? "\n" + about : "")}"
            : name));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A modifier text ("(10-20)% increased …", possibly several lines) in the game's words.</summary>
public sealed class GameModConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? GameDisplay.Mod(text) : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A craft modifier row: group, tier, level, weight and the modifier in the game's words.</summary>
public sealed class CraftModConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var mod = value switch { CraftMod direct => direct, CraftTarget target => target.Mod, _ => null };
        if (mod is null) return value;
        return GameDisplay.Active ? Shown(mod) : mod.Display;
    }

    /// <summary>The row text used on screen and by the modifier search.</summary>
    internal static string Shown(CraftMod mod)
    {
        if (!GameDisplay.Active) return mod.Display;
        var group = mod.Group switch { "prefix" => "префикс", "suffix" => "суффикс", var other => other };
        var level = $"ур. предм. {mod.MinLevel}";
        return $"{group} · {(mod.Tier.Length == 0 ? level : mod.Tier + " · " + level)} · вес {mod.Weight:G} · {GameDisplay.Mod(mod.CleanName)}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A currency id ("exalted", "chaos") listed as "game name · id"; the value stays the id.</summary>
public sealed class CurrencyIdConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string id && GameDisplay.Active && GameDisplay.CurrencyName(id) is var name && name != id ? $"{name} · {id}" : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A PoB2 metric key ("CombinedDPS") listed under its caption; the value stays the key.</summary>
public sealed class MetricNameConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key ? OptimizerMetric.Label(key) : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A market listing's price in the compact units; the copied text and the stored values are unchanged.</summary>
public sealed class ListingPriceConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        PriceListing listing when GameDisplay.Active && listing.Amount > 0 && listing.Currency.Length > 0 => GameDisplay.Price(listing.Amount, listing.Currency),
        PriceListing listing => listing.PriceText,
        _ => value
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>The value of a market rate row in the compact Russian units; the stored numbers are not changed.</summary>
public sealed class RateLabelConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not CurrencyRateRow row) return value;
        if (!GameDisplay.Active) return row.DivineLabel;
        return row.DivineValue >= 1 ? $"{GameDisplay.Number(row.DivineValue)} {GameDisplay.Unit("divine")}"
            : $"{GameDisplay.Number(row.ChaosValue)} {GameDisplay.Unit("chaos")}";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
