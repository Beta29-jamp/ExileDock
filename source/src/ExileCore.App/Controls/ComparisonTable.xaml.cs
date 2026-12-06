using System.Collections;
using System.Globalization;
using System.Windows;
using ExileCore.App.Hub;
using ExileCore.App.Theme;

namespace ExileCore.App.Controls;

/// <summary>A row of the shared comparison table. Colour reflects the direction of improvement of the metric.</summary>
internal sealed record ComparisonRow(string Name, string Before, string After, string Change, string Color);

/// <summary>
/// The shared comparison panel. It shows values produced by the build comparison service; it never computes
/// characteristics itself. A missing value stays "—" and is never shown as zero.
/// </summary>
public partial class ComparisonTable : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows), typeof(IEnumerable),
        typeof(ComparisonTable), new PropertyMetadata(null, (d, _) => ((ComparisonTable)d).UpdateEmpty()));

    public ComparisonTable()
    {
        InitializeComponent();
        UpdateEmpty();
    }

    public IEnumerable? Rows
    {
        get => (IEnumerable?)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    private void UpdateEmpty()
    {
        if (Empty is not null) Empty.Visibility = Rows?.GetEnumerator().MoveNext() == true ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The headline metrics first, then other changed values, from a PoB2 comparison of two builds.</summary>
    internal static IReadOnlyList<ComparisonRow> From(OptimizerComparison comparison, int limit = 14)
    {
        string[] headline = ["FullDPS", "CombinedDPS", "TotalEHP", "Life", "EnergyShield", "PhysicalMaximumHitTaken",
            "FireResist", "ColdResist", "LightningResist", "ChaosResist", "Str", "Dex", "Int", "ManaCost"];
        return comparison.Metrics
            .Where(m => m.Absolute is not null and not 0 || headline.Contains(m.Key) && (m.Before != "—" || m.After != "—"))
            .OrderBy(m => Array.IndexOf(headline, m.Key) is var i and >= 0 ? i : headline.Length)
            .Take(limit)
            .Select(m => new ComparisonRow(m.Name, m.Before, m.After, Change(m),
                m.Quality > 0 ? Palette.Success : m.Quality < 0 ? Palette.Danger : Palette.TextSecondary))
            .ToList();
    }

    private static string Change(OptimizerMetric metric)
    {
        if (metric.Absolute is not double absolute || absolute == 0) return "—";
        var sign = absolute > 0 ? "+" : "−";
        var magnitude = Math.Abs(absolute);
        var text = sign + (magnitude >= 100 ? magnitude.ToString("#,0", CultureInfo.CurrentCulture) : magnitude.ToString("0.##", CultureInfo.CurrentCulture));
        if (metric.PercentagePoints) return text + " п.п.";
        return metric.Relative is double relative && double.IsFinite(relative)
            ? $"{text} ({(relative >= 0 ? "+" : "−")}{Math.Abs(relative):0.#%})" : text;
    }
}
