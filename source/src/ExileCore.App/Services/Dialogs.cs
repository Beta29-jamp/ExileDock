using System.Windows;
using ExileCore.Core.Localization;

namespace ExileCore.App.Services;

/// <summary>
/// Message boxes, file dialog captions and notifications are not part of any window's visual tree, so their texts are put
/// into the interface language here, at the moment they are shown. An English exception message passes unchanged.
/// </summary>
internal static class Dialogs
{
    /// <summary>The text in the language of the interface (Russian source text → English entry in English mode).</summary>
    public static string Text(string? text) => UiText.Shared.Display(text);

    public static MessageBoxResult Show(string text, string caption = "", MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None) =>
        System.Windows.MessageBox.Show(Text(text), Text(caption), button, icon, defaultResult);

    public static MessageBoxResult Show(Window? owner, string text, string caption = "", MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None) =>
        owner is null ? Show(text, caption, button, icon, defaultResult)
            : System.Windows.MessageBox.Show(owner, Text(text), Text(caption), button, icon, defaultResult);
}
