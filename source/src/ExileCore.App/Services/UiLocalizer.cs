using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TextBox = System.Windows.Controls.TextBox;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ExileCore.Core;
using ExileCore.Core.Localization;

namespace ExileCore.App.Services;

/// <summary>
/// Shows the interface in the chosen language. The interface is authored in Russian, the English resources
/// (<c>Localization/en-US/*.json</c>) are keyed by the Russian source text. In English mode a text that gets into a
/// display property (TextBlock text, content and header of controls, window title, tooltip) is replaced by its English
/// form and the Russian original is remembered; when the language changes the open windows are walked once and every
/// remembered text is restored or translated. Nothing is re-fetched and no calculation is run: only the text of
/// the shown elements changes.
/// </summary>
public static class UiLocalizer
{
    /// <summary>The source text of a translated display property and whether its numbers were Russian-formatted.</summary>
    private sealed record Origin(string Text, string Shown);

    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, Origin>> Origins = new();
    private static bool _installed;
    private static bool _applying;
    private static int _loaded;

    /// <summary>How many texts were translated or restored by the last change of language (for tests).</summary>
    public static int LastChangeCount { get; private set; }
    /// <summary>Diagnostics: how many elements were attached and how many text changes were observed.</summary>
    public static int AttachCount { get; private set; }
    public static int ObservedCount { get; private set; }
    public static string? LastError { get; private set; }
    /// <summary>Diagnostics: whether the text of the element is observed.</summary>
    public static bool IsObserved(DependencyObject element) => element.ReadLocalValue(TextProxy) != DependencyProperty.UnsetValue;

    // The display properties cannot be overridden on the type that owns them, so every element that shows a text gets a
    // one-way binding of that property to a proxy property of its own; a change of the text (from code, a style or a binding)
    // then arrives in <see cref="OnDisplayChanged"/>. The binding belongs to the element and goes away with it.
    private static readonly DependencyProperty TextProxy = Proxy(nameof(TextProxy), TextBlock.TextProperty);
    private static readonly DependencyProperty ContentProxy = Proxy(nameof(ContentProxy), ContentControl.ContentProperty);
    private static readonly DependencyProperty HeaderProxy = Proxy(nameof(HeaderProxy), HeaderedContentControl.HeaderProperty);
    private static readonly DependencyProperty ItemsHeaderProxy = Proxy(nameof(ItemsHeaderProxy), HeaderedItemsControl.HeaderProperty);
    private static readonly DependencyProperty BoxProxy = Proxy(nameof(BoxProxy), TextBox.TextProperty);
    private static readonly DependencyProperty RunProxy = Proxy(nameof(RunProxy), Run.TextProperty);
    private static readonly DependencyProperty TitleProxy = Proxy(nameof(TitleProxy), Window.TitleProperty);

    private static readonly DependencyProperty ScopeProperty = DependencyProperty.RegisterAttached("Scope", typeof(bool), typeof(UiLocalizer),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, (d, e) => { if (e.NewValue is true) Attach(d); }));

    /// <summary>Opens the scope of the localizer on a window (or any root): everything inside it is observed.</summary>
    public static void Enable(DependencyObject root) => root.SetValue(ScopeProperty, true);

    private static DependencyProperty Proxy(string name, DependencyProperty source) => DependencyProperty.RegisterAttached(
        name, typeof(object), typeof(UiLocalizer), new PropertyMetadata(null, (d, e) => OnDisplayChanged(d, source, e.NewValue)));

    /// <summary>Hooks the display properties of every element that is loaded from now on.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        LoadResources();
        // Every window opens the scope: the inherited property then tells every element that joins the window (and every
        // inline of its text) to attach, without a Loaded handler (WPF raises Loaded only for elements that ask for it).
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => Enable((Window)sender)));
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipOpeningEvent,
            new ToolTipEventHandler((sender, _) => TranslateToolTip((FrameworkElement)sender)));
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ContextMenuOpeningEvent,
            new ContextMenuEventHandler((sender, _) => { if (((FrameworkElement)sender).ContextMenu is { } menu) Walk(menu, new HashSet<DependencyObject>()); }));
    }

    /// <summary>Starts the observation of the display properties of one element (idempotent).</summary>
    public static void Attach(DependencyObject element)
    {
        AttachCount++;
        switch (element)
        {
            case TextBlock: Bind(element, TextProxy, TextBlock.TextProperty); break;
            case Run: Bind(element, RunProxy, Run.TextProperty); break;
            case TextBox: Bind(element, BoxProxy, TextBox.TextProperty); break;
            case Window: Bind(element, TitleProxy, Window.TitleProperty); Bind(element, ContentProxy, ContentControl.ContentProperty); break;
            case HeaderedContentControl: Bind(element, HeaderProxy, HeaderedContentControl.HeaderProperty); Bind(element, ContentProxy, ContentControl.ContentProperty); break;
            case ContentControl: Bind(element, ContentProxy, ContentControl.ContentProperty); break;
            case HeaderedItemsControl: Bind(element, ItemsHeaderProxy, HeaderedItemsControl.HeaderProperty); break;
        }
    }

    private static void Bind(DependencyObject element, DependencyProperty proxy, DependencyProperty source)
    {
        if (element.ReadLocalValue(proxy) != DependencyProperty.UnsetValue) return;
        BindingOperations.SetBinding(element, proxy, new System.Windows.Data.Binding { Path = new PropertyPath(source), Source = element, Mode = BindingMode.OneWay });
    }

    /// <summary>Loads the English resource files of the running assembly (idempotent).</summary>
    public static void LoadResources(Assembly? assembly = null)
    {
        if (Interlocked.Exchange(ref _loaded, 1) == 1) return;
        assembly ??= typeof(UiLocalizer).Assembly;
        const string prefix = "ExileCore.Localization.en-US.";
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            try
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
                UiText.Shared.Add(name[prefix.Length..^".json".Length], entries);
            }
            catch (Exception ex) when (ex is JsonException or System.IO.IOException)
            {
                AppPaths.Log("english resource " + name + ": " + ex.Message);
            }
        }
    }

    // ---------------------------------------------------------------- the hook

    private static void OnDisplayChanged(DependencyObject d, DependencyProperty property, object? value)
    {
        ObservedCount++;
        if (_applying) return;
        // What the user types is never translated: only a read-only box shows the texts of the application.
        if (d is TextBox { IsReadOnly: false }) return;
        try
        {
            // A value set from the outside replaces whatever was translated before.
            if (Origins.TryGetValue(d, out var known)) known.Remove(property);
            if (!UiLanguage.IsEnglish || value is not string text || !UiText.ContainsCyrillic(text)) return;
            // A text that was shown before the switch carries Russian numbers; one set afterwards was made in the English culture.
            Translate(d, property, text, numbersRussian: false);
        }
        catch (Exception ex)
        {
            // A change notification must never fail the binding of the element: the text then simply stays as it is.
            LastError = ex.ToString();
            AppPaths.Log("ui localizer: " + ex);
        }
    }

    private static bool Translate(DependencyObject d, DependencyProperty property, string text, bool numbersRussian)
    {
        var english = UiText.Shared.Display(text, numbersRussian);
        if (ReferenceEquals(english, text) || english == text) return false;
        var map = Origins.GetOrCreateValue(d);
        map[property] = new Origin(text, english);
        SetShown(d, property, english);
        return true;
    }

    private static void SetShown(DependencyObject d, DependencyProperty property, string value)
    {
        var before = _applying;
        _applying = true;
        try
        {
            d.SetCurrentValue(property, value);
        }
        finally
        {
            _applying = before;
        }
    }

    private static void TranslateToolTip(FrameworkElement element)
    {
        if (!UiLanguage.IsEnglish) return;
        if (element.ToolTip is string text && UiText.ContainsCyrillic(text))
        {
            var english = UiText.Shared.Display(text, numbersRussian: true);
            if (english != text)
            {
                Origins.GetOrCreateValue(element)[ToolTipService.ToolTipProperty] = new Origin(text, english);
                element.SetCurrentValue(ToolTipService.ToolTipProperty, english);
            }
        }
        else if (element.ToolTip is DependencyObject tip)
            Walk(tip, new HashSet<DependencyObject>());
    }

    // ---------------------------------------------------------------- change of language

    /// <summary>Re-applies the language to the open windows. Returns the number of changed texts.</summary>
    public static int Refresh()
    {
        var visited = new HashSet<DependencyObject>();
        LastChangeCount = 0;
        var windows = System.Windows.Application.Current is null ? [] : System.Windows.Application.Current.Windows.Cast<Window>().ToList();
        foreach (var window in windows)
        {
            Enable(window);
            Walk(window, visited);
        }
        return LastChangeCount;
    }

    /// <summary>Walks one element and its descendants (used for popups, menus and tooltips as well).</summary>
    public static void Apply(DependencyObject root) => Walk(root, new HashSet<DependencyObject>());

    private static readonly DependencyProperty[] Properties =
    [
        TextBlock.TextProperty, TextBox.TextProperty, ContentControl.ContentProperty, HeaderedContentControl.HeaderProperty,
        HeaderedItemsControl.HeaderProperty, Run.TextProperty, Window.TitleProperty
    ];

    private static void Walk(DependencyObject node, HashSet<DependencyObject> visited)
    {
        if (!visited.Add(node)) return;
        ApplyTo(node);
        foreach (var child in LogicalTreeHelper.GetChildren(node).Cast<object>().ToList())
            if (child is DependencyObject logical) Walk(logical, visited);
        if (node is Visual or Visual3D)
        {
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i), visited);
        }
        if (node is FrameworkElement element)
        {
            if (element.ToolTip is DependencyObject tip) Walk(tip, visited);
            if (element.ContextMenu is { } menu) Walk(menu, visited);
        }
        if (node is GridView view)
            foreach (var column in view.Columns) Walk(column, visited);
        if (node is DataGrid grid)
            foreach (var column in grid.Columns) Walk(column, visited);
    }

    private static void ApplyTo(DependencyObject node)
    {
        foreach (var property in Properties)
        {
            if (!(node.GetType() is var type && IsOwnedBy(property, type))) continue;
            Change(node, property);
        }
        if (node is GridViewColumn) Change(node, GridViewColumn.HeaderProperty);
        if (node is DataGridColumn) Change(node, DataGridColumn.HeaderProperty);
        if (node is FrameworkElement { ToolTip: string } element) Change(element, ToolTipService.ToolTipProperty);
    }

    private static bool IsOwnedBy(DependencyProperty property, Type type) => property == TextBlock.TextProperty ? typeof(TextBlock).IsAssignableFrom(type)
        : property == ContentControl.ContentProperty ? typeof(ContentControl).IsAssignableFrom(type)
        : property == HeaderedContentControl.HeaderProperty ? typeof(HeaderedContentControl).IsAssignableFrom(type)
        : property == HeaderedItemsControl.HeaderProperty ? typeof(HeaderedItemsControl).IsAssignableFrom(type)
        : property == Run.TextProperty ? typeof(Run).IsAssignableFrom(type)
        : property == TextBox.TextProperty ? typeof(TextBox).IsAssignableFrom(type)
        : property == Window.TitleProperty && typeof(Window).IsAssignableFrom(type);

    private static void Change(DependencyObject node, DependencyProperty property)
    {
        if (node is TextBox { IsReadOnly: false }) return;
        Origins.TryGetValue(node, out var map);
        Origin? origin = null;
        map?.TryGetValue(property, out origin);
        var current = node.GetValue(property) as string;
        if (UiLanguage.IsEnglish)
        {
            // Already shown in English by the hook, or a Russian text that was there before the switch.
            if (origin is not null && current == origin.Shown) return;
            if (current is null || !UiText.ContainsCyrillic(current)) return;
            var english = UiText.Shared.Display(current, numbersRussian: true);
            if (english == current) return;
            Origins.GetOrCreateValue(node)[property] = new Origin(current, english);
            Write(node, property, english);
            LastChangeCount++;
        }
        else if (origin is not null)
        {
            map!.Remove(property);
            if (current == origin.Shown)
            {
                Write(node, property, origin.Text);
                LastChangeCount++;
            }
        }
    }

    private static void Write(DependencyObject node, DependencyProperty property, string value)
    {
        var before = _applying;
        _applying = true;
        try
        {
            if (property == ToolTipService.ToolTipProperty && node is FrameworkElement element) element.SetCurrentValue(ToolTipService.ToolTipProperty, value);
            else node.SetCurrentValue(property, value);
        }
        finally
        {
            _applying = before;
        }
    }

    /// <summary>The Russian source of a translated element property, or the current text when it was not translated.</summary>
    public static string SourceOf(DependencyObject node, DependencyProperty property) =>
        Origins.TryGetValue(node, out var map) && map.TryGetValue(property, out var origin) ? origin.Text : node.GetValue(property) as string ?? "";
}
