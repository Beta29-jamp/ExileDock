using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ExileCore.App.Help;

/// <summary>
/// A caption with its contextual «?»: the text wraps inside the available width and the icon stays beside the first line
/// at the end of the widest line, so it never drops onto a line of its own and two neighbouring captions of different
/// length keep the same height rule. Replaces the older text with an inline icon in one text block.
/// <para>The text takes the shape of <see cref="TextStyle"/> (a TextBlock style such as FieldLabel); the margin of that style
/// becomes the margin of the label unless the label has its own.</para>
/// </summary>
public sealed class LabelWithHelp : Panel
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(LabelWithHelp), new PropertyMetadata("", (d, e) => ((LabelWithHelp)d)._text.Text = (string?)e.NewValue ?? ""));

    public static readonly DependencyProperty TopicProperty = DependencyProperty.Register(
        nameof(Topic), typeof(string), typeof(LabelWithHelp), new PropertyMetadata(null, (d, e) => ((LabelWithHelp)d)._icon.Topic = (string?)e.NewValue));

    public static readonly DependencyProperty TextStyleProperty = DependencyProperty.Register(
        nameof(TextStyle), typeof(Style), typeof(LabelWithHelp), new PropertyMetadata(null, OnTextStyleChanged));

    private const double Gap = 5;
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0) };
    private readonly HelpIcon _icon = new() { Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };

    public LabelWithHelp()
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(_text);
        Children.Add(_icon);
    }

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? Topic { get => (string?)GetValue(TopicProperty); set => SetValue(TopicProperty, value); }
    public Style? TextStyle { get => (Style?)GetValue(TextStyleProperty); set => SetValue(TextStyleProperty, value); }

    public double FontSize { get => _text.FontSize; set => _text.FontSize = value; }
    public FontWeight FontWeight { get => _text.FontWeight; set => _text.FontWeight = value; }
    public Brush? Foreground { get => _text.Foreground; set => _text.Foreground = value; }
    public TextWrapping TextWrapping { get => _text.TextWrapping; set => _text.TextWrapping = value; }

    /// <summary>The icon, for tests that look for the topic of a label.</summary>
    internal HelpIcon Icon => _icon;

    private static void OnTextStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var label = (LabelWithHelp)d;
        label._text.Style = (Style?)e.NewValue;
        if (e.NewValue is Style style && label.ReadLocalValue(MarginProperty) == DependencyProperty.UnsetValue &&
            StyleMargin(style) is { } margin)
            label.Margin = margin;
    }

    private static Thickness? StyleMargin(Style? style)
    {
        for (var current = style; current is not null; current = current.BasedOn)
            foreach (var setter in current.Setters.OfType<Setter>())
                if (setter.Property == MarginProperty && setter.Value is Thickness thickness) return thickness;
        return null;
    }

    protected override Size MeasureOverride(Size available)
    {
        _icon.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var reserved = _icon.DesiredSize.Width + Gap;
        var room = double.IsInfinity(available.Width) ? double.PositiveInfinity : Math.Max(0, available.Width - reserved);
        _text.Measure(new Size(room, double.PositiveInfinity));
        var width = _text.DesiredSize.Width + reserved;
        var height = Math.Max(_text.DesiredSize.Height, _icon.DesiredSize.Height);
        return new Size(Math.Min(width, double.IsInfinity(available.Width) ? width : available.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var reserved = _icon.DesiredSize.Width + Gap;
        var textWidth = Math.Max(0, Math.Min(_text.DesiredSize.Width, finalSize.Width - reserved));
        _text.Arrange(new Rect(0, 0, textWidth, finalSize.Height));
        // Centre of the first line: the icon follows it when the caption wraps.
        var line = _text.FontSize * _text.FontFamily.LineSpacing;
        var top = Math.Max(0, (Math.Min(line, finalSize.Height) - _icon.DesiredSize.Height) / 2);
        _icon.Arrange(new Rect(textWidth + Gap, top, _icon.DesiredSize.Width, _icon.DesiredSize.Height));
        return finalSize;
    }
}
