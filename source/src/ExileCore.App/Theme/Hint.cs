using System.Windows;

namespace ExileCore.App.Theme;

/// <summary>Placeholder text of a text box, shown by the shared TextBox template while the box is empty.</summary>
public static class Hint
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string),
        typeof(Hint), new FrameworkPropertyMetadata(null));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);
    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);
}
