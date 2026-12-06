using System.Windows;
using System.Windows.Controls.Primitives;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace ExileCore.App.Help;

/// <summary>
/// Chooses where a help or tutorial card goes next to an element: the side that leaves the least of the card outside
/// the window, with the card slid along the element so it stays inside when possible. WPF still keeps the card on the
/// monitor work area.
/// </summary>
internal static class PopupFit
{
    /// <param name="popup">Card size from the placement callback (device pixels).</param>
    /// <param name="target">Element size from the placement callback (device pixels).</param>
    /// <param name="sides">Candidate offsets relative to the element, in device pixels, in order of preference.</param>
    public static CustomPopupPlacement[] Order(FrameworkElement? element, Size popup, Size target, IReadOnlyList<CustomPopupPlacement> sides)
    {
        if (element is not { IsVisible: true } || Window.GetWindow(element) is not { IsVisible: true } window || target.Width <= 0)
            return [.. sides];
        Rect bounds;
        try { bounds = element.TransformToVisual(window).TransformBounds(new Rect(element.RenderSize)); }
        catch (InvalidOperationException) { return [.. sides]; }
        var scale = target.Width / Math.Max(1, bounds.Width);
        var width = popup.Width / scale;
        var height = popup.Height / scale;
        var results = new List<(CustomPopupPlacement Placement, double Overflow, int Index)>();
        for (var i = 0; i < sides.Count; i++)
        {
            var side = sides[i];
            var x = bounds.X + side.Point.X / scale;
            var y = bounds.Y + side.Point.Y / scale;
            // Slide along the element (vertically for left/right, horizontally for above/below) to stay inside the window.
            if (side.PrimaryAxis == PopupPrimaryAxis.Vertical) y = Math.Clamp(y, 0, Math.Max(0, window.ActualHeight - height));
            else x = Math.Clamp(x, 0, Math.Max(0, window.ActualWidth - width));
            var overflow = Math.Max(0, -x) + Math.Max(0, x + width - window.ActualWidth) + Math.Max(0, -y) + Math.Max(0, y + height - window.ActualHeight);
            var point = new Point((x - bounds.X) * scale, (y - bounds.Y) * scale);
            results.Add((new CustomPopupPlacement(point, side.PrimaryAxis), overflow, i));
        }
        return results.OrderBy(r => r.Overflow > 0.5 ? r.Overflow : 0).ThenBy(r => r.Index).Select(r => r.Placement).ToArray();
    }
}
