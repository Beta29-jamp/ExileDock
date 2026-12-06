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
using Size = System.Windows.Size;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ExileCore.App.Help;

/// <summary>
/// ContextHelpService. One Popup and one timer for every «?» in the application: hover opens the card after
/// <see cref="OpenDelay"/>, leaving both the icon and the card closes it after <see cref="CloseDelay"/>.
/// Opening a card reads text only; it never calculates, loads data or touches the network.
/// </summary>
public static class ContextHelp
{
    public static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(450);
    public static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(300);

    private static Popup? _popup;
    private static Border? _card;
    private static DispatcherTimer? _timer;
    private static HelpIcon? _pending;
    private static HelpIcon? _owner;
    private static bool _closing;
    private static Window? _window;

    /// <summary>Raised with the topic id whenever a card opens (diagnostics and tests).</summary>
    public static event Action<string>? Opened;

    /// <summary>Called by «Подробнее в обучении». Set by the shell; null when tutorials are not available.</summary>
    public static Action<string>? StartTutorial { get; set; }

    public static bool IsOpen => _popup?.IsOpen == true;
    public static string? OpenTopic => IsOpen ? _owner?.Topic : null;
    public static bool IsOpenFor(HelpIcon icon) => IsOpen && ReferenceEquals(_owner, icon);
    /// <summary>The card element, for tests and screenshots.</summary>
    public static FrameworkElement? Card => _card;

    internal static void HoverStarted(HelpIcon icon)
    {
        if (IsOpenFor(icon))
        {
            CancelClose();
            return;
        }
        _pending = icon;
        _closing = false;
        Restart(OpenDelay);
    }

    internal static void HoverEnded(HelpIcon icon)
    {
        if (ReferenceEquals(_pending, icon)) _pending = null;
        if (IsOpenFor(icon) && !icon.IsKeyboardFocused) ScheduleClose();
        else if (_pending is null) _timer?.Stop();
    }

    internal static void FocusLeft(HelpIcon icon, IInputElement? newFocus)
    {
        if (!IsOpenFor(icon)) return;
        if (newFocus is DependencyObject target && _card is not null && IsInside(target, _card)) return;
        if (!icon.IsMouseOver) Close();
    }

    public static void Open(HelpIcon icon, bool pinned = false)
    {
        _timer?.Stop();
        _pending = null;
        var topic = HelpContent.Instance.Topic(icon.Topic);
        if (topic is null || PresentationSource.FromVisual(icon) is null) return;
        EnsurePopup();
        _owner = icon;
        _card!.Child = BuildCard(topic, icon.Details?.Invoke());
        _popup!.PlacementTarget = icon;
        _popup.IsOpen = true;
        _closing = false;
        Watch(Window.GetWindow(icon));
        Opened?.Invoke(topic.Id);
    }

    public static void Close()
    {
        _timer?.Stop();
        _pending = null;
        _closing = false;
        if (_popup is not null) _popup.IsOpen = false;
        if (_card is not null) _card.Child = null;
        _owner = null;
        Watch(null);
    }

    private static void ScheduleClose()
    {
        _closing = true;
        Restart(CloseDelay);
    }

    private static void CancelClose()
    {
        if (!_closing) return;
        _closing = false;
        _timer?.Stop();
    }

    private static void Restart(TimeSpan delay)
    {
        _timer ??= CreateTimer();
        _timer.Stop();
        _timer.Interval = delay;
        _timer.Start();
    }

    private static DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_closing)
            {
                if (_owner is { IsMouseOver: false } && _card is { IsMouseOver: false }) Close();
                _closing = false;
            }
            else if (_pending is { IsMouseOver: true } icon) Open(icon);
        };
        return timer;
    }

    private static void EnsurePopup()
    {
        if (_popup is not null) return;
        _card = new Border();
        _card.SetResourceReference(FrameworkElement.StyleProperty, "HelpCard");
        _card.SetResourceReference(System.Windows.Documents.TextElement.FontFamilyProperty, "UiFont");
        // A popup inherits text properties from its placement target (for example a bold heading): reset them.
        System.Windows.Documents.TextElement.SetFontWeight(_card, FontWeights.Normal);
        System.Windows.Documents.TextElement.SetFontStyle(_card, FontStyles.Normal);
        _card.MouseEnter += (_, _) => CancelClose();
        _card.MouseLeave += (_, _) => { if (_owner is { IsMouseOver: false, IsKeyboardFocused: false }) ScheduleClose(); };
        _card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            var owner = _owner;
            Close();
            owner?.Focus();
            e.Handled = true;
        };
        AutomationProperties.SetAutomationId(_card, "HelpCard");
        _popup = new Popup
        {
            Child = _card, AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = Place, PopupAnimation = PopupAnimation.None
        };
    }

    /// <summary>Below and to the right of the icon first; WPF keeps the card inside the work area of the monitor.</summary>
    private static CustomPopupPlacement[] Place(Size popup, Size target, Point offset) => PopupFit.Order(_owner, popup, target,
    [
        new(new Point(-8, target.Height + 6), PopupPrimaryAxis.Horizontal),
        new(new Point(-8, -popup.Height - 6), PopupPrimaryAxis.Horizontal),
        new(new Point(target.Width + 6, -8), PopupPrimaryAxis.Vertical),
        new(new Point(-popup.Width - 6, -8), PopupPrimaryAxis.Vertical)
    ]);

    // Escape anywhere in the window, window moves and deactivation close the card.
    private static void Watch(Window? window)
    {
        if (ReferenceEquals(window, _window)) return;
        if (_window is not null)
        {
            _window.PreviewKeyDown -= WindowKey;
            _window.LocationChanged -= WindowMoved;
            _window.Deactivated -= WindowMoved;
        }
        _window = window;
        if (_window is null) return;
        _window.PreviewKeyDown += WindowKey;
        _window.LocationChanged += WindowMoved;
        _window.Deactivated += WindowMoved;
    }

    private static void WindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !IsOpen) return;
        Close();
        e.Handled = true;
    }

    private static void WindowMoved(object? sender, EventArgs e) => Close();

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var current = element; current is not null;
             current = current is Visual ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (ReferenceEquals(current, container)) return true;
        return false;
    }

    /// <summary>Название · Что это? · Что нужно сделать? · Пример · Результат · Важно · Частые ошибки · Подробнее в обучении.</summary>
    internal static FrameworkElement BuildCard(HelpTopic topic, string? details = null)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text(topic.Title, "HelpTitle"));
        var unavailable = topic.When is not null && HelpConditions.Evaluate(topic.When) == false && topic.Otherwise is not null;
        if (unavailable) panel.Children.Add(Box(topic.Otherwise!, "HelpWarning"));
        AddPart(panel, "Что это?", topic.What);
        if (!string.IsNullOrWhiteSpace(details)) panel.Children.Add(Text(details, "HelpText"));
        AddPart(panel, "Что нужно сделать?", topic.Do);
        if (topic.Example is { } example) panel.Children.Add(Box("Пример: " + example, "HelpExample"));
        AddPart(panel, "Результат", topic.Result);
        if (topic.Warning is { } warning) panel.Children.Add(Box("Важно: " + warning, "HelpWarning"));
        AddPart(panel, "Частые ошибки", topic.Mistakes);
        if (topic.Tutorial is { } tutorial && StartTutorial is { } start && HelpContent.Instance.Tutorial(tutorial) is not null)
        {
            var more = new Button { Content = "Подробнее в обучении →", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            more.SetResourceReference(FrameworkElement.StyleProperty, "LinkButton");
            AutomationProperties.SetAutomationId(more, "HelpCardTutorial");
            more.Click += (_, _) =>
            {
                Close();
                start(tutorial);
            };
            panel.Children.Add(more);
        }
        return panel;
    }

    private static void AddPart(Panel panel, string label, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        panel.Children.Add(Text(label, "HelpLabel"));
        panel.Children.Add(Text(text, "HelpText"));
    }

    private static TextBlock Text(string text, string style)
    {
        var block = new TextBlock { Text = text };
        block.SetResourceReference(FrameworkElement.StyleProperty, style);
        return block;
    }

    private static Border Box(string text, string style)
    {
        var border = new Border { Child = Text(text, "HelpText") };
        border.SetResourceReference(FrameworkElement.StyleProperty, style);
        return border;
    }
}
