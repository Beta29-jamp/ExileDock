using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Controls;

public sealed class PickerEntry
{
    public string Name { get; init; } = "";
    public string Group { get; init; } = "";
    public string IconName { get; init; } = "";
    public string? Value { get; init; }
    /// <summary>Further text the picker's search matches, such as the original English name.</summary>
    public string Aliases { get; init; } = "";

    public BitmapSource? Icon => string.IsNullOrWhiteSpace(IconName) ? null : Services.ItemIconAtlas.Instance.Get(IconName);
    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>Kept for older bindings; an entry without an icon shows no placeholder any more.</summary>
    public Visibility DotVisibility => Visibility.Collapsed;
}

public sealed class PickerCategory
{
    public string Name { get; init; } = "";
    public string IconName { get; init; } = "";
    public BitmapSource? Icon => string.IsNullOrWhiteSpace(IconName) ? null : Services.ItemIconAtlas.Instance.Get(IconName);
    public Visibility IconVisibility => Icon is null ? Visibility.Collapsed : Visibility.Visible;
}

public partial class ItemPicker : UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable<PickerEntry>), typeof(ItemPicker),
        new FrameworkPropertyMetadata(null, OnItemsSourceChanged));

    private bool _suppressSelection;
    private bool _suppressCategory;
    private string? _selectedCategory;
    private List<PickerEntry> _allEntries = new();
    private readonly List<PickerCategory> _categories = new();
    private bool _autoTip;

    public ItemPicker()
    {
        InitializeComponent();
        UpdateSelectedVisual();
        ToolTipOpening += OnToolTipOpening;
    }

    // The full name as a tooltip, shown only when the name does not fit and the picker has no tooltip of its own.
    private void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (!_autoTip) return;
        var formatted = new FormattedText(SelectedText.Text, System.Globalization.CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface(SelectedText.FontFamily, SelectedText.FontStyle, SelectedText.FontWeight, SelectedText.FontStretch),
            SelectedText.FontSize, System.Windows.Media.Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (formatted.Width <= SelectedText.ActualWidth + 0.5) e.Handled = true;
    }

    public IEnumerable<PickerEntry>? ItemsSource
    {
        get => (IEnumerable<PickerEntry>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public bool SearchEnabled { get; set; }
    public bool ShowCategories { get; set; }

    private bool _large;
    public bool Large
    {
        get => _large;
        set
        {
            _large = value;
            ApplyScale();
        }
    }

    private void ApplyScale()
    {
        if (SelectedIconBox is null) return;
        var size = _large ? 26 : 22;
        SelectedIconBox.Width = size;
        SelectedIconBox.Height = size;
        SelectedText.FontSize = _large ? 14.5 : 12.5;
    }

    public string Placeholder { get; set; } = "Выберите…";

    public PickerEntry? SelectedEntry { get; private set; }

    public event Action<PickerEntry>? SelectionChanged;

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ItemPicker picker) picker.RebuildView();
    }

    public void SelectByName(string? name, bool notify = false)
    {
        var entry = ItemsSource?.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                    ?? ItemsSource?.FirstOrDefault(x => !string.IsNullOrWhiteSpace(name) &&
                                                        x.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        SetSelected(entry, notify);
    }

    /// <summary>Selects by the stored value, which does not change with the display language.</summary>
    public void SelectByValue(string? value, bool notify = false) =>
        SetSelected(ItemsSource?.FirstOrDefault(x => string.Equals(x.Value, value, StringComparison.OrdinalIgnoreCase)), notify);

    public void SelectFirst()
    {
        SetSelected(ItemsSource?.FirstOrDefault(), false);
    }

    private void RebuildView()
    {
        IList entries = ItemsSource as IList
                        ?? ItemsSource?.ToList()
                        ?? new List<PickerEntry>();
        _allEntries = entries.Cast<PickerEntry>().ToList();
        OptionsList.ItemsSource = _allEntries;
        RefreshCategories();

        if (SelectedEntry is not null && _allEntries.Any(e => e.Name == SelectedEntry.Name))
            SelectByName(SelectedEntry.Name);
        else if (SelectedEntry is null && _allEntries.Count > 0)
            SetSelected(_allEntries[0], false);

        UpdateSelectedVisual();
    }

    public void RefreshCategories()
    {
        _allEntries = ItemsSource?.ToList() ?? new List<PickerEntry>();
        OptionsList.ItemsSource = _allEntries;
        _categories.Clear();
        var entries = _allEntries;
        foreach (var group in entries
                     .Where(e => !string.IsNullOrWhiteSpace(e.Group))
                     .GroupBy(e => e.Group)
                     .OrderBy(g => g.Key, StringComparer.CurrentCulture))
        {
            var icon = group.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e.IconName))?.IconName ?? "";
            _categories.Add(new PickerCategory { Name = group.Key, IconName = icon });
        }
        CategoryList.ItemsSource = null;
        CategoryList.ItemsSource = _categories;
        CategoryList.Visibility = ShowCategories && _categories.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var selectedGroup = SelectedEntry?.Group;
        var category = _categories.FirstOrDefault(c => c.Name == selectedGroup) ?? _categories.FirstOrDefault();
        _suppressCategory = true;
        CategoryList.SelectedItem = category;
        _suppressCategory = false;
        _selectedCategory = category?.Name;
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text.Trim();
        var category = (CategoryList.SelectedItem as PickerCategory)?.Name;
        IEnumerable<PickerEntry> filtered = _allEntries;
        if (query.Length > 0)
            filtered = filtered.Where(e => ExileCore.Core.Localization.GameText.Matches(query, e.Name, e.Group, e.Aliases));
        else if (ShowCategories && !string.IsNullOrWhiteSpace(category))
            filtered = filtered.Where(e => string.Equals(e.Group, category, StringComparison.CurrentCulture));

        var list = filtered.ToList();
        OptionsList.ItemsSource = null;
        OptionsList.ItemsSource = list;
        NoResults.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        OptionsList.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetSelected(PickerEntry? entry, bool notify)
    {
        _suppressSelection = true;
        SelectedEntry = entry;
        OptionsList.SelectedItem = entry;
        _suppressSelection = false;
        UpdateSelectedVisual();
        if (notify && entry is not null) SelectionChanged?.Invoke(entry);
    }

    private void UpdateSelectedVisual()
    {
        if (SelectedText is null) return;
        SelectedText.Text = SelectedEntry?.Name ?? Placeholder;
        // A resource reference never throws: during shutdown a direct lookup can return a placeholder instead of a brush.
        SelectedText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, SelectedEntry is null ? "Muted" : "Text");
        var icon = SelectedEntry?.Icon;
        SelectedIcon.Source = icon;
        // Only a real icon gets a box; without one the text starts at the edge and nothing is reserved.
        SelectedIconBox.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        SelectedText.Margin = icon is null ? new Thickness(0, 0, 4, 0) : new Thickness(6, 0, 4, 0);
        if (ToolTip is null || _autoTip)
        {
            var tip = SelectedEntry?.Name;
            ToolTip = tip;
            _autoTip = tip is not null;
        }
    }

    private void Open()
    {
        if (ItemsSource is null) return;
        Pop.Width = ShowCategories ? 500 : Math.Max(ActualWidth, 260);
        PopBorder.Width = ShowCategories ? 500 : Math.Max(ActualWidth, 260);
        SearchBox.Text = "";
        if (ShowCategories)
        {
            var category = _categories.FirstOrDefault(c => c.Name == SelectedEntry?.Group) ?? _categories.FirstOrDefault();
            _suppressCategory = true;
            CategoryList.SelectedItem = category;
            _suppressCategory = false;
            _selectedCategory = category?.Name;
        }
        ApplyFilter();
        _suppressSelection = true;
        OptionsList.SelectedItem = null;
        _suppressSelection = false;
        Pop.IsOpen = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (!SearchEnabled) OptionsList.Focus();
            if (OptionsList.Items.Count > 0) OptionsList.ScrollIntoView(OptionsList.Items[0]);
        }));
    }

    private void Shell_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Pop.IsOpen) Pop.IsOpen = false;
        else Open();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCategory) return;
        _selectedCategory = (CategoryList.SelectedItem as PickerCategory)?.Name;
        if (!string.IsNullOrWhiteSpace(SearchBox.Text)) SearchBox.Text = "";
        ApplyFilter();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (OptionsList.Items.Count > 0) OptionsList.ScrollIntoView(OptionsList.Items[0]);
        }));
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Pop.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            var first = OptionsList.Items.Cast<PickerEntry>().FirstOrDefault();
            if (first is not null) SetSelected(first, true);
            Pop.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            OptionsList.Focus();
            if (OptionsList.Items.Count > 0)
                OptionsList.SelectedIndex = Math.Max(0, OptionsList.SelectedIndex);
            e.Handled = true;
        }
    }

    private void OptionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (OptionsList.SelectedItem is not PickerEntry entry) return;
        SetSelected(entry, true);
        Pop.IsOpen = false;
    }

    private void Pop_Opened(object sender, EventArgs e)
    {
        if (!SearchEnabled) return;
        SearchBox.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => SearchBox.Focus()));
    }

    private void Pop_Closed(object sender, EventArgs e)
    {
        if (SearchEnabled) SearchBox.Visibility = Visibility.Collapsed;
    }
}
