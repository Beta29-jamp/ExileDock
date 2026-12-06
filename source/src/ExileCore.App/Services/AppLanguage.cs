using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using ExileCore.Core.Localization;

namespace ExileCore.App.Services;

/// <summary>A view that shows text built from game data or from code and re-renders it when the interface language changes.</summary>
public interface ILanguageAware
{
    /// <summary>Called after the language changed; must only re-show what is already loaded (no calculation, no network).</summary>
    void OnLanguageChanged();
}

/// <summary>The switch of the interface language at run time (settings → application language).</summary>
internal static class AppLanguage
{
    /// <summary>How long the last switch took, in milliseconds (for the report).</summary>
    public static double LastSwitchMilliseconds { get; private set; }
    public static int LastRefreshedViews { get; private set; }

    /// <summary>Switches the interface and the game texts, saves the choice, and refreshes the open windows. No restart,
    /// no recalculation: the game data, builds and results stay as they are, only their display changes.</summary>
    public static bool Switch(AppServices? services, string? language)
    {
        var tag = UiLanguage.Normalize(language) ?? UiLanguage.Russian;
        if (tag == UiLanguage.Current) return false;
        var timer = Stopwatch.StartNew();
        var game = tag == UiLanguage.English ? GameLocalization.English : GameLocalization.Russian;
        GameLocalization.SetLanguage(game);
        UiLanguage.Set(tag);
        if (services is not null)
        {
            services.Settings.ApplicationLanguage = tag;
            services.Settings.GameLanguage = game;
            services.SaveSettings();
        }
        LastRefreshedViews = RefreshViews();
        services?.Tray.Retranslate();
        UiLocalizer.Refresh();
        LastSwitchMilliseconds = timer.Elapsed.TotalMilliseconds;
        return true;
    }

    /// <summary>Tells every open <see cref="ILanguageAware"/> view that the language changed.</summary>
    public static int RefreshViews()
    {
        var count = 0;
        if (System.Windows.Application.Current is null) return 0;
        var seen = new HashSet<DependencyObject>();
        foreach (var window in System.Windows.Application.Current.Windows.Cast<Window>().ToList())
            count += Visit(window, seen);
        return count;
    }

    private static int Visit(DependencyObject node, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(node)) return 0;
        var count = 0;
        if (node is ILanguageAware aware)
        {
            try
            {
                aware.OnLanguageChanged();
                count++;
            }
            catch (Exception ex)
            {
                ExileCore.Core.AppPaths.Log("language refresh " + node.GetType().Name + ": " + ex);
            }
        }
        foreach (var child in LogicalTreeHelper.GetChildren(node).Cast<object>().ToList())
            if (child is DependencyObject logical) count += Visit(logical, seen);
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                count += Visit(VisualTreeHelper.GetChild(node, i), seen);
        return count;
    }
}
