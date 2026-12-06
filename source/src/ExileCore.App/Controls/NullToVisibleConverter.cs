using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ExileCore.App.Controls;

public sealed class NullToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is null || (value is string text && string.IsNullOrWhiteSpace(text))
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
