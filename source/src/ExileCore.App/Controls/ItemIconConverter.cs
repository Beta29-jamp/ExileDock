using System.Globalization;
using System.Windows.Data;
using ExileCore.App.Services;

namespace ExileCore.App.Controls;

public sealed class ItemIconConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => ItemIconAtlas.Instance.Get(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
