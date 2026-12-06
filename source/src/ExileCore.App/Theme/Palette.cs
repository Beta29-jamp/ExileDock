using System.Windows.Media;

namespace ExileCore.App.Theme;

/// <summary>
/// The UI 2.0 colours for code that builds brushes itself. The values are the same as Theme/Tokens.xaml;
/// markup uses the resource keys, code uses these names. Brushes are created once and frozen.
/// </summary>
internal static class Palette
{
    public const string ApplicationBackground = "#141414";
    public const string SidebarBackground = "#191919";
    public const string PanelBackground = "#202020";
    public const string SecondaryPanelBackground = "#252525";
    public const string ControlBackground = "#292929";
    public const string HoverBackground = "#303030";
    public const string SelectedBackground = "#393126";
    public const string BorderDefault = "#404040";
    public const string BorderSubtle = "#333333";
    public const string BorderSelected = "#9E8453";
    public const string AccentGold = "#D5B579";
    public const string AccentGoldLight = "#E2C47D";
    public const string AccentGoldDark = "#9E8453";
    public const string TextPrimary = "#E5E5E5";
    public const string TextSecondary = "#A0A0A0";
    public const string TextMuted = "#777777";
    public const string TextDisabled = "#626262";
    public const string Success = "#91C89C";
    public const string SuccessDark = "#699E79";
    public const string Danger = "#DF8A7F";
    public const string DangerDark = "#B56D67";
    public const string Warning = "#E2C47D";
    public const string Information = "#8FAACA";
    public const string Caution = "#D9955A";
    public const string DangerSurface = "#2A1D1B";
    public const string WarningSurface = "#2B2619";
    public const string SuccessSurface = "#1C261F";
    public const string Strength = "#DC8A78";
    public const string Dexterity = "#91C89C";
    public const string Intelligence = "#89B7DF";
    public const string Chaos = "#AD8BC6";
    public const string RarityNormal = "#C8C8C8";
    public const string RarityMagic = "#9CAFFD";
    public const string RarityRare = "#E6D277";
    public const string RarityUnique = "#D29455";

    private static readonly Dictionary<string, SolidColorBrush> Brushes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A shared frozen brush for one of the palette values.</summary>
    public static SolidColorBrush Brush(string hex)
    {
        lock (Brushes)
        {
            if (Brushes.TryGetValue(hex, out var brush)) return brush;
            brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            Brushes[hex] = brush;
            return brush;
        }
    }
}
