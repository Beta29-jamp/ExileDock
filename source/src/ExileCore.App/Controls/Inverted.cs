using System.Globalization;
using System.Windows.Data;

namespace ExileCore.App.Controls;

/// <summary>True for false and back, for a box that shows the opposite of a "excluded" flag.</summary>
public sealed class Inverted : IValueConverter
{
    public static Inverted Instance { get; } = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b && !b;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b && !b;
}
