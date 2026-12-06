using System.Globalization;

namespace ExileCore.Core.Localization;

/// <summary>
/// The value transformations the description files name, with the arithmetic of Path of Building's StatDescriber (the
/// app's calculation core uses the same). Transformations that turn a number into a name (item class, passive, skill)
/// are not numeric and are reported as such instead of being approximated.
/// </summary>
public static class StatFormats
{
    private static readonly Dictionary<string, (Func<double, double> Apply, Func<double, double> Invert, bool Lossy)> Numeric = Build();

    private static Dictionary<string, (Func<double, double>, Func<double, double>, bool)> Build()
    {
        var map = new Dictionary<string, (Func<double, double>, Func<double, double>, bool)>(StringComparer.Ordinal);
        void Add(string name, Func<double, double> apply, Func<double, double> invert, bool lossy = false) => map[name] = (apply, invert, lossy);
        void Scale(string name, double factor) => Add(name, v => v * factor, v => v / factor);
        void Rounded(string name, double divisor, int digits) => Add(name, v => Round(v / divisor, digits), v => v * divisor, true);
        Scale("negate", -1);
        Add("invert_chance", v => 100 - v, v => 100 - v);
        Scale("negate_and_double", -2);
        Scale("double", 2);
        Rounded("divide_by_two_0dp", 2, 0);
        Scale("divide_by_three", 1 / 3.0);
        Scale("divide_by_four", 0.25);
        Scale("divide_by_five", 0.2);
        Scale("divide_by_six", 1 / 6.0);
        Rounded("divide_by_ten_0dp", 10, 0);
        Rounded("divide_by_ten_1dp", 10, 1);
        Rounded("divide_by_ten_1dp_if_required", 10, 1);
        Scale("divide_by_twelve", 1 / 12.0);
        Rounded("divide_by_fifteen_0dp", 15, 0);
        Scale("divide_by_twenty", 0.05);
        Add("divide_by_twenty_then_double_0dp", v => Round(v / 20, 0) * 2, v => v * 10, true);
        Scale("divide_by_fifty", 0.02);
        Scale("divide_by_one_hundred", 0.01);
        Rounded("divide_by_one_hundred_0dp", 100, 0);
        Rounded("divide_by_one_hundred_1dp", 100, 1);
        Rounded("divide_by_one_hundred_2dp", 100, 2);
        Rounded("divide_by_one_hundred_2dp_if_required", 100, 2);
        Scale("divide_by_one_hundred_and_negate", -0.01);
        Scale("divide_by_one_thousand", 0.001);
        Rounded("divide_by_ten_thousand_1dp", 10000, 1);
        Add("per_minute_to_per_second", v => Math.Floor(v / 60 * 10 + 1e-9) / 10, v => v * 60, true);
        Rounded("per_minute_to_per_second_0dp", 60, 0);
        Rounded("per_minute_to_per_second_1dp", 60, 1);
        Rounded("per_minute_to_per_second_2dp", 60, 2);
        Rounded("per_minute_to_per_second_2dp_if_required", 60, 2);
        Scale("milliseconds_to_seconds", 0.001);
        Scale("milliseconds_to_seconds_halved", 0.0005);
        Rounded("milliseconds_to_seconds_0dp", 1000, 0);
        Rounded("milliseconds_to_seconds_1dp", 1000, 1);
        Rounded("milliseconds_to_seconds_2dp", 1000, 2);
        Rounded("milliseconds_to_seconds_2dp_if_required", 1000, 2);
        Scale("deciseconds_to_seconds", 0.1);
        Scale("30%_of_value", 0.3);
        Scale("60%_of_value", 0.6);
        Add("one_hundred_divide_by_value", v => v == 0 ? 0 : Round(100 / v, 2), v => v == 0 ? 0 : 100 / v, true);
        Add("multiplicative_damage_modifier", v => 100 + v, v => v - 100);
        Add("multiplicative_permyriad_damage_modifier", v => 100 + v / 100, v => (v - 100) * 100);
        Scale("times_one_point_five", 1.5);
        Scale("multiply_by_four", 4);
        Scale("multiply_by_four_and_negate", -4);
        Scale("multiply_by_ten", 10);
        Scale("times_twenty", 20);
        Scale("multiply_by_one_hundred", 100);
        Add("plus_two_hundred", v => v + 200, v => v - 200);
        Add("add_one", v => v + 1, v => v - 1);
        Add("subtract_one", v => v - 1, v => v + 1);
        return map;
    }

    private static double Round(double value, int digits) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    public static bool IsNumeric(string name) => Numeric.ContainsKey(name);
    public static bool IsLossy(string name) => Numeric.TryGetValue(name, out var f) && f.Lossy;

    /// <summary>Applies the transformations naming this 1-based index, in order. False when one is not numeric.</summary>
    public static bool TryApply(IEnumerable<StatFormat> formats, int index, ref double value)
    {
        foreach (var format in formats.Where(f => f.Index == index))
        {
            if (!Numeric.TryGetValue(format.Name, out var f)) return false;
            value = f.Apply(value);
        }
        return true;
    }

    /// <summary>The raw stat value behind a displayed number. False when a transformation is not numeric.</summary>
    public static bool TryInvert(IEnumerable<StatFormat> formats, int index, ref double value)
    {
        foreach (var format in formats.Where(f => f.Index == index).Reverse())
        {
            if (!Numeric.TryGetValue(format.Name, out var f)) return false;
            value = f.Invert(value);
        }
        return true;
    }

    /// <summary>A number as game texts write it: a decimal point, at most two decimals, no trailing zeros.</summary>
    public static string Number(double value, bool sign)
    {
        var rounded = Round(value, 2);
        if (rounded == 0) rounded = 0; // no "-0"
        var text = rounded.ToString("0.##", CultureInfo.InvariantCulture);
        return sign && rounded >= 0 ? "+" + text : text;
    }

    /// <summary>A single value or a roll range, as Path of Building writes it: "(5-10)", "+(5-10)", "-(5-10)".</summary>
    public static string Range(double min, double max, bool sign)
    {
        if (min == max) return Number(min, sign);
        if (sign && max < 0) return $"-({Number(-min, false)}-{Number(-max, false)})";
        return (sign ? "+" : "") + $"({Number(min, false)}-{Number(max, false)})";
    }
}
