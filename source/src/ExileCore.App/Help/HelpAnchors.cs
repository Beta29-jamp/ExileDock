using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using Control = System.Windows.Controls.Control;
using Brush = System.Windows.Media.Brush;
using Binding = System.Windows.Data.Binding;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Label = System.Windows.Controls.Label;
using Cursors = System.Windows.Input.Cursors;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ExileCore.App.Help;

/// <summary>
/// Stable help anchors: <c>help:Help.Anchor="SmartTrade.Budget"</c> on a real element. Ids never depend on Russian text
/// or screen coordinates; tutorials find the live element and read its bounds when a step is shown.
/// </summary>
public static class Help
{
    public static readonly DependencyProperty AnchorProperty = DependencyProperty.RegisterAttached(
        "Anchor", typeof(string), typeof(Help), new PropertyMetadata(null, OnAnchorChanged));

    public static string? GetAnchor(DependencyObject element) => (string?)element.GetValue(AnchorProperty);
    public static void SetAnchor(DependencyObject element, string? value) => element.SetValue(AnchorProperty, value);

    private static void OnAnchorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if (e.OldValue is string old) HelpAnchors.Unregister(old, element);
        if (e.NewValue is string id && id.Length > 0) HelpAnchors.Register(id, element);
    }
}

/// <summary>
/// HelpAnchorRegistry. Holds weak references only, so a registered view can still be collected; dead entries are
/// dropped whenever an id is resolved.
/// </summary>
public static class HelpAnchors
{
    private static readonly Dictionary<string, List<WeakReference<FrameworkElement>>> Entries = new(StringComparer.Ordinal);

    public static void Register(string id, FrameworkElement element)
    {
        if (!Entries.TryGetValue(id, out var list)) Entries[id] = list = [];
        list.RemoveAll(r => !r.TryGetTarget(out var e) || ReferenceEquals(e, element));
        list.Add(new WeakReference<FrameworkElement>(element));
    }

    public static void Unregister(string id, FrameworkElement element)
    {
        if (Entries.TryGetValue(id, out var list))
            list.RemoveAll(r => !r.TryGetTarget(out var e) || ReferenceEquals(e, element));
    }

    /// <summary>Ids with at least one live element.</summary>
    public static IReadOnlyCollection<string> Ids
    {
        get
        {
            Prune();
            return Entries.Keys.ToList();
        }
    }

    public static int LiveCount
    {
        get
        {
            Prune();
            return Entries.Values.Sum(l => l.Count);
        }
    }

    /// <summary>The element to highlight: a visible one when possible, otherwise any live one (to explain why it is hidden).</summary>
    public static FrameworkElement? Resolve(string? id)
    {
        if (id is null || !Entries.TryGetValue(id, out var list)) return null;
        FrameworkElement? fallback = null;
        foreach (var reference in list.ToList())
        {
            if (!reference.TryGetTarget(out var element))
            {
                list.Remove(reference);
                continue;
            }
            if (element.IsVisible && PresentationSource.FromVisual(element) is not null) return element;
            fallback ??= element;
        }
        return fallback;
    }

    /// <summary>The collapsed expander hiding an element, so a step can offer to open it.</summary>
    public static Expander? CollapsedExpander(DependencyObject element)
    {
        for (var current = Parent(element); current is not null; current = Parent(current))
            if (current is Expander { IsExpanded: false } expander) return expander;
        return null;
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        (element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : null)
        ?? LogicalTreeHelper.GetParent(element);

    private static void Prune()
    {
        foreach (var key in Entries.Keys.ToList())
        {
            Entries[key].RemoveAll(r => !r.TryGetTarget(out _));
            if (Entries[key].Count == 0) Entries.Remove(key);
        }
    }
}
