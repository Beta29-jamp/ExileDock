using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using Brush = System.Windows.Media.Brush;
using Binding = System.Windows.Data.Binding;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Label = System.Windows.Controls.Label;
using Cursors = System.Windows.Input.Cursors;
using System.Windows.Automation.Provider;
using Control = System.Windows.Controls.Control;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace ExileCore.App.Help;

/// <summary>
/// The contextual «?». Hover (about 450 ms), click, Enter, Space or F1 opens the help card of <see cref="Topic"/>;
/// Escape closes it. Works whether learning mode is on or off. One shared card and one shared timer serve every icon.
/// </summary>
public sealed class HelpIcon : Control
{
    public static readonly DependencyProperty TopicProperty = DependencyProperty.Register(
        nameof(Topic), typeof(string), typeof(HelpIcon), new PropertyMetadata(null, OnTopicChanged));

    static HelpIcon()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(HelpIcon), new FrameworkPropertyMetadata(typeof(HelpIcon)));
    }

    public string? Topic
    {
        get => (string?)GetValue(TopicProperty);
        set => SetValue(TopicProperty, value);
    }

    /// <summary>
    /// Facts about what is on screen now (for example how a price was calculated), read each time the card opens and
    /// shown under the topic's text. It must not start any work such as a network request.
    /// </summary>
    internal Func<string?>? Details { get; set; }

    private static void OnTopicChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HelpIcon icon && e.NewValue is string topic)
            AutomationProperties.SetAutomationId(icon, "Help-" + topic);
    }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        ContextHelp.HoverStarted(this);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ContextHelp.HoverEnded(this);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        // The icon may sit inside a clickable label: the click opens help and does nothing else.
        e.Handled = true;
        Focus();
        ContextHelp.Open(this, pinned: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space or Key.F1)
        {
            ContextHelp.Open(this, pinned: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ContextHelp.IsOpenFor(this))
        {
            ContextHelp.Close();
            e.Handled = true;
        }
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        ContextHelp.FocusLeft(this, e.NewFocus);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new HelpIconPeer(this);

    /// <summary>Screen readers get «Справка: title»; the text is read only when they ask, so nothing loads at startup.</summary>
    private sealed class HelpIconPeer(HelpIcon owner) : FrameworkElementAutomationPeer(owner), IInvokeProvider
    {
        protected override string GetNameCore()
        {
            var name = base.GetNameCore();
            if (!string.IsNullOrEmpty(name)) return name;
            var topic = HelpContent.Instance.Topic(owner.Topic);
            return "Справка: " + (topic?.Title ?? owner.Topic);
        }

        protected override string GetHelpTextCore() => HelpContent.Instance.Topic(owner.Topic)?.What ?? "";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetClassNameCore() => nameof(HelpIcon);
        protected override bool IsKeyboardFocusableCore() => true;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

        public void Invoke() => ContextHelp.Open(owner, pinned: true);
    }
}

/// <summary>An inline hint shown only in learning mode (with «Показывать дополнительные пояснения» on). Text comes from the topic.</summary>
public sealed class LearningHint : ContentControl
{
    public static readonly DependencyProperty TopicProperty = DependencyProperty.Register(
        nameof(Topic), typeof(string), typeof(LearningHint), new PropertyMetadata(null));

    static LearningHint()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(LearningHint), new FrameworkPropertyMetadata(typeof(LearningHint)));
    }

    public LearningHint()
    {
        // Weak binding to the shared service: hints never keep their views alive.
        SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(LearningService.HintsVisibility))
        {
            Source = LearningService.Instance, Mode = System.Windows.Data.BindingMode.OneWay
        });
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && Content is null) Content = Build();
        };
    }

    public string? Topic
    {
        get => (string?)GetValue(TopicProperty);
        set => SetValue(TopicProperty, value);
    }

    private object Build()
    {
        var topic = HelpContent.Instance.Topic(Topic);
        var panel = new StackPanel();
        if (topic is null) return panel;
        var showOther = topic.When is not null && HelpConditions.Evaluate(topic.When) == false && topic.Otherwise is not null;
        panel.Children.Add(new TextBlock
        {
            Text = topic.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Foreground = (System.Windows.Media.Brush)FindResource("AccentGold")
        });
        panel.Children.Add(new TextBlock
        {
            Text = showOther ? topic.Otherwise : topic.Do ?? topic.What, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0),
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary"), FontSize = (double)FindResource("FontSecondary")
        });
        if (topic.Example is { } example)
            panel.Children.Add(new TextBlock
            {
                Text = "Пример: " + example, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0),
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary"), FontSize = (double)FindResource("FontCaption")
            });
        AutomationProperties.SetName(this, topic.Title);
        return panel;
    }
}
