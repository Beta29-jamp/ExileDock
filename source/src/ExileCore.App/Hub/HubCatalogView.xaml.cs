using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileCore.App.Controls;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class HubCatalogView : UserControl, ExileCore.App.Services.ILanguageAware
{
    private readonly List<HubBuildSummary> _all = new();
    private bool _loaded;

    public HubCatalogView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            LoadCatalog();
        };
    }

    private string? _classKey;
    private bool _wired;

    /// <summary>The filters and the list with the names of the game in the language that was just chosen.</summary>
    public void OnLanguageChanged()
    {
        if (!_loaded) return;
        var ascendancy = AscFilter.SelectedEntry?.Value;
        LoadCatalog();
        if (_classKey is { Length: > 0 }) ClassFilter.SelectByName(Services.GameNames.Class(_classKey));
        if (!string.IsNullOrEmpty(ascendancy)) AscFilter.SelectByValue(ascendancy);
    }

    private void LoadCatalog()
    {
        var catalog = HubData.LoadBuildCatalog();
        _all.Clear();
        _all.AddRange(catalog.Builds);
        AsOfText.Text = string.IsNullOrWhiteSpace(catalog.AsOf) ? "" : "на " + catalog.AsOf;

        var classes = _all.Select(b => b.ClassRu).Distinct().OrderBy(x => x).ToList();
        classes.Insert(0, "Все классы");
        ClassFilter.ItemsSource = classes.Select(x => new PickerEntry { Name = x }).ToList();
        if (!_wired) ClassFilter.SelectionChanged += _ => ApplyFilter();
        ClassFilter.RefreshCategories();
        ClassFilter.SelectByName("Все классы");

        var asc = _all.Where(b => !string.IsNullOrWhiteSpace(b.Ascendancy))
            .DistinctBy(b => b.Ascendancy)
            .Select(b => new PickerEntry { Name = b.AscendancyRu, Value = b.Ascendancy, Aliases = b.Ascendancy })
            .OrderBy(x => x.Name, StringComparer.CurrentCulture).ToList();
        asc.Insert(0, new PickerEntry { Name = "Все восхождения" });
        AscFilter.ItemsSource = asc;
        if (!_wired) AscFilter.SelectionChanged += _ => ApplyFilter();
        _wired = true;
        AscFilter.RefreshCategories();
        AscFilter.SelectByName("Все восхождения");

        ApplyFilter();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (ClassFilter is null || AscFilter is null) return;
        var query = (SearchBox.Text ?? "").Trim();
        var cls = ClassFilter.SelectedEntry?.Name;
        _classKey = _all.FirstOrDefault(b => b.ClassRu == cls)?.ClassName;
        var asc = AscFilter.SelectedEntry?.Value;

        var filtered = _all.Where(b =>
            (string.IsNullOrWhiteSpace(query) ||
             b.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             b.Author.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrEmpty(cls) || cls == "Все классы" || b.ClassRu == cls) &&
            (string.IsNullOrEmpty(asc) || b.Ascendancy == asc))
            .ToList();

        for (var i = 0; i < filtered.Count; i++) filtered[i].Rank = i + 1;
        BuildList.ItemsSource = filtered;
        CountText.Text = filtered.Count == _all.Count
            ? $"{filtered.Count} билдов"
            : $"{filtered.Count} из {_all.Count}";
    }

    private void Row_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HubBuildSummary build)
            OpenUrl(build.Url);
    }

    private void OpenBuild_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.Tag is string url)
            OpenUrl(url);
    }

    private static void OpenUrl(string url)
    {
        if (!ExileCore.Core.ExternalLinks.TryNormalize(url, out var safe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ExileCore.Core.AppPaths.Log("catalog open: " + ex);
        }
    }
}
