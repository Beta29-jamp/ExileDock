using System;
using System.Windows;
using System.Windows.Media;
using Point = System.Windows.Point;

namespace ExileCore.App.Hub;

public enum ConnectorGeometryMode
{
    NativeArc,
    PolylineLegacy
}

/// <summary>
/// Connector math ported from PoB2 PassiveTree:BuildConnector/BuildArc.
/// GGG orbitX/orbitY are only used to choose the arc side; they are not
/// the arc centre and must never become a Bezier control point.
/// </summary>
public static class TreeEdgeGeometry
{
    public static ConnectorGeometryMode Mode { get; set; } =
        string.Equals(Environment.GetEnvironmentVariable("EXILECORE_CONNECTOR_MODE"), "legacy",
            StringComparison.OrdinalIgnoreCase)
            ? ConnectorGeometryMode.PolylineLegacy
            : ConnectorGeometryMode.NativeArc;

    // PoB2 constants.orbitRadii for the current PoE2 tree export.
    private static readonly double[] OrbitRadii = { 0, 82, 162, 335, 493, 662, 846, 251, 1080, 1322 };

    public static bool TryBuildArc(HubTreeNode start, HubTreeNode end, HubTreeEdge edge,
        out Point center, out double radius, out SweepDirection direction)
    {
        center = default;
        radius = 0;
        direction = SweepDirection.Clockwise;
        if (edge.Orbit is null) return false;
        if (edge.Orbit == 0 && (edge.OrbitX is null || edge.OrbitY is null)) return false;
        if (edge.OrbitX is null || edge.OrbitY is null) return false;

        // passivetree_ggg.lua: cross > 0 -> -1, otherwise +1.
        var v1x = start.X - edge.OrbitX.Value;
        var v1y = start.Y - edge.OrbitY.Value;
        var v2x = end.X - edge.OrbitX.Value;
        var v2y = end.Y - edge.OrbitY.Value;
        var cross = v1x * v2y - v1y * v2x;
        var side = cross > 0 ? -1 : 1;
        var signedOrbit = (edge.Orbit.Value + 1) * side;
        var orbit = Math.Abs(signedOrbit);
        if (orbit >= OrbitRadii.Length) return false;
        var r = OrbitRadii[orbit];
        if (!double.IsFinite(r) || r <= 0) return false;

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(dist) || dist <= 0.01 || dist >= r * 2 - 0.01) return false;

        var perp = Math.Sqrt(Math.Max(0, r * r - dist * dist / 4)) * (signedOrbit > 0 ? 1 : -1);
        var cx = start.X + dx / 2 + perp * (dy / dist);
        var cy = start.Y + dy / 2 - perp * (dx / dist);
        var ax = start.X - cx;
        var ay = start.Y - cy;
        var bx = end.X - cx;
        var by = end.Y - cy;
        var angleCross = ax * by - ay * bx;
        if (Math.Abs(angleCross) < 0.0001) return false;

        center = new Point(cx, cy);
        radius = r;
        // WPF's Y axis points down: positive cross means clockwise on screen.
        direction = angleCross > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
        return double.IsFinite(cx) && double.IsFinite(cy);
    }

    public static bool IsOrbitEdge(HubTreeEdge edge) => edge.Orbit is not null || edge.OrbitX is not null || edge.OrbitY is not null;

    /// <summary>
    /// Appends the connector. Orbit connectors are sampled from the exact
    /// PoB2 circle centre/radius, always along the short arc. Sampling avoids
    /// WPF ArcTo's ambiguous side selection while preserving the circle.
    /// </summary>
    public static void Append(StreamGeometryContext context, HubTreeNode start, HubTreeNode end, HubTreeEdge edge)
    {
        context.BeginFigure(new Point(start.X, start.Y), false, false);
        if (!TryBuildArc(start, end, edge, out var center, out var radius, out _))
        {
            context.LineTo(new Point(end.X, end.Y), true, false);
            return;
        }

        var a1 = Math.Atan2(start.Y - center.Y, start.X - center.X);
        var a2 = Math.Atan2(end.Y - center.Y, end.X - center.X);
        var delta = a2 - a1;
        while (delta > Math.PI) delta -= Math.PI * 2;
        while (delta < -Math.PI) delta += Math.PI * 2;
        if (Math.Abs(delta) < 0.0001)
        {
            context.LineTo(new Point(end.X, end.Y), true, false);
            return;
        }

        if (Mode == ConnectorGeometryMode.NativeArc)
        {
            AppendNativeArc(context, center, radius, new Point(start.X, start.Y), new Point(end.X, end.Y), delta, out _);
            return;
        }

        var steps = Math.Max(2, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 180)));
        for (var i = 1; i <= steps; i++)
        {
            var angle = a1 + delta * i / steps;
            var x = center.X + radius * Math.Cos(angle);
            var y = center.Y + radius * Math.Sin(angle);
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                context.LineTo(new Point(end.X, end.Y), true, false);
                return;
            }
            context.LineTo(new Point(x, y), true, false);
        }
    }

    private static void AppendNativeArc(StreamGeometryContext context, Point center, double radius,
        Point start, Point end, double delta, out bool used)
    {
        used = true;
        var direction = delta > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise;
        // WPF's ArcTo has an ambiguous centre for near-semicircles. Split those
        // into two short arcs at the exact expected midpoint.
        if (Math.Abs(delta) > Math.PI * 0.92)
        {
            var a1 = Math.Atan2(start.Y - center.Y, start.X - center.X);
            var midAngle = a1 + delta / 2;
            var mid = new Point(center.X + radius * Math.Cos(midAngle), center.Y + radius * Math.Sin(midAngle));
            context.ArcTo(mid, new System.Windows.Size(radius, radius), 0, false, direction, true, false);
            context.ArcTo(end, new System.Windows.Size(radius, radius), 0, false, direction, true, false);
        }
        else
        {
            context.ArcTo(end, new System.Windows.Size(radius, radius), 0, false, direction, true, false);
        }
    }
}
