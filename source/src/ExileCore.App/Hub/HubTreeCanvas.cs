using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ExileCore.App.Hub.Gpu;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace ExileCore.App.Hub;

public sealed class TreeRingItem
{
    public string ClassName { get; init; } = "";
    public int FrameIndex { get; init; }
    public string Name { get; init; } = "";
    public bool IsStart { get; init; }
    public double AngleDegrees { get; init; }
    public List<HubTreeNode> Nodes { get; init; } = new();
}

public sealed class TreeRingGroup
{
    public string Name { get; init; } = "";
    public List<TreeRingItem> Items { get; init; } = new();
}

public sealed class HubTreeCanvas : FrameworkElement
{
    public HubTreeCanvas()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
    }

    private static readonly Brush Bg = Frozen("#070C13");
    private static readonly Pen EdgePen = FrozenPen("#302C21", 18);
    private static readonly Pen ActiveEdgePen = FrozenPen("#8C713D", 30);
    private static readonly Pen ActiveEdgeCorePen = FrozenPen("#F7E8BB", 9);
    private static readonly Pen PathPen = FrozenPen("#D7B46B", 48);
    private static readonly Brush FallbackFill = Frozen("#26384A");
    private static readonly Brush FallbackBorder = Frozen("#3E5670");

    private HubTreeData? _data;
    private TreeAssetAtlas? _atlas;
    private readonly HashSet<int> _allocated = new();
    private readonly HashSet<string> _highlight = new(StringComparer.Ordinal);
    private readonly Dictionary<int, List<int>> _adj = new();
    private readonly Dictionary<int, List<int>> _allAdj = new();
    private List<HubTreeNode> _visibleNodes = new();
    private readonly Dictionary<int, HubTreeNode> _nodeById = new();
    private List<(HubTreeNode A, HubTreeNode B)> _visibleEdges = new();
    private List<HubTreeEdge> _visibleEdgeData = new();
    private List<TreeRingGroup> _groups = new();
    private readonly List<(HubTreeNode Node, double X, double Y, double Radius)> _ascHitboxes = new();
    private readonly Dictionary<(int X, int Y), List<HubTreeNode>> _spatial = new();
    private const double SpatialCell = 1000.0;
    private double _centerX;
    private double _centerY;
    private double _treeRadius = 1;
    private double _ringRadius = 1;
    private string? _selectedClass;
    private string? _selectedAscName;
    private List<HubTreeNode> _mainClassStarts = [];
    private StreamGeometry? _edgeGeometry;
    private StreamGeometry? _allocatedGeometry;
    private StreamGeometry? _pathGeometry;
    private Vector4[]? _gpuRoute;
    private readonly Dictionary<(int, int), HubTreeEdge> _routeEdges = new();
    private DrawingGroup? _staticScene;
    private double _fitScale = 1;
    private bool _sceneDirty = true;
    private bool _gpuRendering;
    internal int WpfRenderCalls { get; private set; }
    private double _scale = 0.02;
    private double _offsetX;
    private double _offsetY;
    private bool _fitPending = true;
    private Point _dragStart;
    private double _dragOffsetX;
    private double _dragOffsetY;
    private bool _dragging;
    private bool _moved;
    private string? _hoverId;
    private string? _focusedId;
    private int[] _path = Array.Empty<int>();

    public event Action<HubTreeNode, bool>? NodeToggled;
    internal HashSet<int> BlockedPathNodes { get; set; } = [];
    public event Action<HubTreeNode?, int>? NodeHovered;

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    public HubTreeData? Data => _data;
    public double Zoom => _scale;
    internal TreeCamera GpuCamera => new((float)_scale, new((float)_offsetX, (float)_offsetY));
    internal HubTreeNode? HoveredNode => _hoverId is { } id ? _data?.Nodes.GetValueOrDefault(id) : null;
    internal Vector4[] GpuRoute => _gpuRoute ??= BuildGpuRoute();

    internal Vector4[] GpuSearchRings()
    {
        var rings = new List<Vector4>(_highlight.Count);
        foreach (var node in _visibleNodes.Concat(_ascHitboxes.Select(hit => hit.Node)))
        {
            if (!_highlight.Contains(node.Id)) continue;
            var marker = NodeHoverVisual(node);
            rings.Add(new(marker.Position, marker.Radius, 34));
        }
        return rings.ToArray();
    }

    internal TreeHover? HoverGpuNode(Vector2? world)
    {
        var node = world is { } point ? HitTest(new Point(point.X, point.Y)) : null;
        SetHoveredNode(node);
        return node is null ? null : NodeHoverVisual(node);
    }

    internal TreeHover NodeHoverVisual(HubTreeNode node)
    {
        if (!string.IsNullOrWhiteSpace(node.AscendancyId))
        {
            var hit = _ascHitboxes.Find(h => h.Node == node);
            if (hit.Node is not null)
                return new(new((float)hit.X, (float)hit.Y), (float)(hit.Radius - 8), 12);
        }
        return new(new((float)node.X, (float)node.Y), (float)(NodeVisualSize(node) * 0.62), 32);
    }

    internal void ToggleGpuNode(Vector2 world, bool right)
    {
        if (HitTest(new Point(world.X, world.Y)) is { } node) ToggleNode(node, right);
    }

    internal HashSet<int> AvailableGpuNodes() => AvailableNodes();

    internal void SetCameraTransform(TreeCamera camera)
    {
        (_scale, _offsetX, _offsetY) = (camera.Zoom, camera.Offset.X, camera.Offset.Y);
        InvalidateVisual();
    }

    internal Task<TreeRenderScene> PrepareGpuSceneAsync()
    {
        var data = _data ?? throw new InvalidOperationException("Tree data has not loaded.");
        var nodes = _visibleNodes;
        var edges = _visibleEdgeData;
        var groups = _groups;
        var adjacency = _allAdj.ToDictionary(p => p.Key, p => p.Value.ToList());
        var allocated = _allocated.ToHashSet();
        var available = AvailableNodes();
        var (x, y, tree, ring) = (_centerX, _centerY, _treeRadius, _ringRadius);
        var (className, ascendancy) = (_selectedClass, _selectedAscName);
        return Task.Run(() => TreeSceneBuilder.Build(data, nodes, edges, groups, adjacency, allocated, available,
            x, y, tree, ring, className, ascendancy));
    }

    public void SetData(HubTreeData data) => SetData(data, TreeAssetAtlas.Load(), false);

    internal void SetData(HubTreeData data, TreeAssetAtlas atlas, bool useGpu)
    {
        _data = data;
        _atlas = atlas;
        _gpuRendering = useGpu;
        BuildScene();
        BuildAdjacency();
        BuildAscendancyHitboxes();
        if (!useGpu)
        {
            BuildEdgeGeometry();
            BuildAllocatedGeometry();
        }
        _fitPending = true;
        _sceneDirty = true;
        InvalidateVisual();
    }

    internal void UseWpfFallback()
    {
        if (!_gpuRendering) return;
        _gpuRendering = false;
        BuildEdgeGeometry();
        BuildAllocatedGeometry();
        UpdatePath();
        _sceneDirty = true;
        InvalidateVisual();
    }

    public void SetSelectedClass(string? className, string? ascendancyName)
    {
        if (string.Equals(_selectedClass, className, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_selectedAscName, ascendancyName, StringComparison.OrdinalIgnoreCase)) return;
        _selectedClass = className;
        _selectedAscName = ascendancyName;
        _sceneDirty = true;
        InvalidateVisual();
    }

    public void SetAllocated(IEnumerable<int> nodes)
    {
        var incoming = new HashSet<int>(nodes);
        if (_allocated.SetEquals(incoming))
        {
            UpdatePath();
            return;
        }
        _allocated.Clear();
        foreach (var node in incoming) _allocated.Add(node);
        if (!_gpuRendering) BuildAllocatedGeometry();
        UpdatePath();
        _sceneDirty = true;
        InvalidateVisual();
    }

    public IReadOnlyCollection<int> Allocated => _allocated;
    public int PathLength => _path.Length;

    public void SetHighlight(IEnumerable<string> ids)
    {
        _highlight.Clear();
        foreach (var id in ids) _highlight.Add(id);
        InvalidateVisual();
    }

    public void FitView()
    {
        if (_data is null || ActualWidth < 20 || ActualHeight < 20) return;
        var radius = Math.Max(100, _ringRadius * 1.13);
        _scale = Math.Min((ActualWidth - 30) / (2 * radius), (ActualHeight - 30) / (2 * radius));
        _scale = Math.Clamp(_scale, 0.0001, 0.25);
        _offsetX = ActualWidth / 2 - _centerX * _scale;
        _offsetY = ActualHeight / 2 - _centerY * _scale;
        _fitScale = _scale;
        _fitPending = false;
        InvalidateVisual();
    }

    public void ZoomBy(double factor)
    {
        if (_data is null) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var before = ToTree(center);
        _scale = Math.Clamp(_scale * factor, Math.Min(0.003, _fitScale), 0.35);
        _offsetX = center.X - before.X * _scale;
        _offsetY = center.Y - before.Y * _scale;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_gpuRendering) return;
        dc.DrawRectangle(Bg, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_data is null)
        {
            var text = new FormattedText("Загрузка дерева…", CultureInfo.CurrentCulture,
                System.Windows.FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Frozen("#8F9CAB"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(20, 20));
            return;
        }

        WpfRenderCalls++;
        if (_fitPending) FitView();
        if (_sceneDirty) BuildStaticScene();
        dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, _offsetX, _offsetY));
        if (_staticScene is not null)
            dc.DrawDrawing(_staticScene);
        DrawPath(dc);
        DrawHighlights(dc);
        dc.Pop();
    }

    private void DrawCentralPortrait(DrawingContext dc)
    {
        if (_data is null || _atlas is null || string.IsNullOrWhiteSpace(_selectedClass)) return;
        var classInfo = _data.Classes.FirstOrDefault(c => string.Equals(c.Name, _selectedClass, StringComparison.OrdinalIgnoreCase));
        var index = 0;
        if (classInfo is not null && !string.IsNullOrWhiteSpace(_selectedAscName))
        {
            for (var i = 0; i < classInfo.Ascendancies.Count; i++)
                if (string.Equals(classInfo.Ascendancies[i].Name, _selectedAscName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(classInfo.Ascendancies[i].Id, _selectedAscName, StringComparison.OrdinalIgnoreCase))
                {
                    index = i + 1;
                    break;
                }
        }
        var size = _treeRadius * 0.26;
        DrawClassPortrait(dc, _selectedClass, index, _centerX, _centerY, size, 0.9, false);
    }

    private void BuildStaticScene()
    {
        var group = new DrawingGroup();
        using (var g = group.Open())
        {
            DrawOrbitDecorations(g);
            DrawCentralPortrait(g);
            DrawPortraits(g);
            if (_edgeGeometry is not null) g.DrawGeometry(null, EdgePen, _edgeGeometry);
            if (_allocatedGeometry is not null) g.DrawGeometry(null, ActiveEdgePen, _allocatedGeometry);
            if (_allocatedGeometry is not null) g.DrawGeometry(null, ActiveEdgeCorePen, _allocatedGeometry);
            DrawNodes(g);
        }
        group.Freeze();
        _staticScene = group;
        _sceneDirty = false;
    }

    private void DrawHighlights(DrawingContext dc)
    {
        var ids = new HashSet<int>();
        foreach (var id in _path) ids.Add(id);
        if (int.TryParse(_hoverId, out var hoverId)) ids.Add(hoverId);
        if (int.TryParse(_focusedId, out var focusedId)) ids.Add(focusedId);
        foreach (var id in _highlight)
            if (int.TryParse(id, out var parsed)) ids.Add(parsed);

        var pathSet = new HashSet<int>(_path);
        foreach (var id in ids)
        {
            if (!_nodeById.TryGetValue(id, out var node)) continue;
            var isPath = pathSet.Contains(id);
            var isHovered = id == hoverId || id == focusedId;
            var isSearch = _highlight.Contains(node.Id);
            if (!isPath && !isHovered && !isSearch) continue;

            var size = NodeVisualSize(node);
            var point = new Point(node.X, node.Y);
            if (isSearch) dc.DrawEllipse(null, SearchPen, point, size * 0.62, size * 0.62);
            if (isPath) dc.DrawEllipse(null, PathHighlightPen, point, size * 0.58, size * 0.58);
            if (isHovered) dc.DrawEllipse(null, HoverPen, point, size * 0.62, size * 0.62);
        }
    }

    private static readonly Pen SearchPen = FrozenPen("#53E1FF", 34);
    private static readonly Pen PathHighlightPen = FrozenPen("#E8C77C", 30);
    private static readonly Pen HoverPen = FrozenPen("#F2E6D3", 32);

    private double NodeVisualSize(HubTreeNode node)
    {
        var iconSize = 0.0;
        var frameSize = 0.0;
        if (_atlas is not null && _atlas.TryGetSkill(node, out var skill, out var icon))
            iconSize = icon.W / skill.AtlasScale * 1.35;
        if (_atlas is not null && _atlas.TryGetFrame(FrameKey(node, _allocated.Contains(node.NumericId), false), out var frame, out var frameSprite))
            frameSize = frameSprite.W / frame.AtlasScale * 1.35;
        var size = Math.Max(iconSize, frameSize);
        return size <= 0 ? node.IsKeystone ? 220 : node.IsNotable ? 170 : 130 : size;
    }

    private void DrawOrbitDecorations(DrawingContext dc)
    {
        var pen = new Pen(Frozen("#1C2A3A"), 18) { DashStyle = new DashStyle(new[] { 4.0, 8.0 }, 0) };
        pen.Freeze();
        dc.DrawEllipse(null, pen, new Point(_centerX, _centerY), _ringRadius, _ringRadius);
    }

    private void DrawPortraits(DrawingContext dc)
    {
        if (_data is null || _atlas is null || _groups.Count == 0) return;
        var size = Math.Max(12, _ringRadius * 0.19);
        foreach (var group in _groups)
        {
            foreach (var item in group.Items)
            {
                var radians = item.AngleDegrees * Math.PI / 180.0;
                var x = _centerX + _ringRadius * Math.Sin(radians);
                var y = _centerY - _ringRadius * Math.Cos(radians);
                var active = !string.IsNullOrWhiteSpace(_selectedAscName) &&
                             (string.Equals(item.Name, _selectedAscName, StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(item.Name, _selectedAscName?.Replace(" ", ""), StringComparison.OrdinalIgnoreCase));
                DrawClassPortrait(dc, group.Name, item.FrameIndex, x, y, size, active ? 1.0 : 0.55);
                if (item.Nodes.Count > 0 && size > 40) DrawAscendancyInside(dc, item, x, y, size);
            }
        }
    }

    private void DrawAscendancyInside(DrawingContext dc, TreeRingItem item, double x, double y, double size)
    {
        if (_data is null) return;
        var minX = item.Nodes.Min(n => n.X);
        var maxX = item.Nodes.Max(n => n.X);
        var minY = item.Nodes.Min(n => n.Y);
        var maxY = item.Nodes.Max(n => n.Y);
        var range = Math.Max(1, Math.Max(maxX - minX, maxY - minY));
        var scale = size * 0.62 / range;
        var cx = (minX + maxX) / 2;
        var cy = (minY + maxY) / 2;
        dc.PushClip(new EllipseGeometry(new Point(x, y), size * 0.46, size * 0.46));
        foreach (var node in item.Nodes)
        {
            foreach (var otherId in _allAdj.GetValueOrDefault(node.NumericId, new List<int>()))
            {
                var other = item.Nodes.FirstOrDefault(n => n.NumericId == otherId);
                if (other is null) continue;
                var ax = x + (node.X - cx) * scale;
                var ay = y + (node.Y - cy) * scale;
                var bx = x + (other.X - cx) * scale;
                var by = y + (other.Y - cy) * scale;
                dc.DrawLine(new Pen(Frozen("#4A3D2A"), 3), new Point(ax, ay), new Point(bx, by));
            }
        }
        foreach (var node in item.Nodes)
        {
            var nx = x + (node.X - cx) * scale;
            var ny = y + (node.Y - cy) * scale;
            var allocated = _allocated.Contains(node.NumericId);
            var frameKey = FrameKey(node, allocated, false);
            var nodeSize = 0.0;
            var frameSize = 0.0;
            if (_atlas is not null && _atlas.TryGetSkill(node, out var skill, out var sprite))
                nodeSize = sprite.W / skill.AtlasScale * 1.35 * scale;
            if (_atlas is not null && _atlas.TryGetFrame(frameKey, out var frameImage, out var frameSprite))
                frameSize = frameSprite.W / frameImage.AtlasScale * 1.35 * scale;
            if (nodeSize <= 0) nodeSize = (node.IsKeystone ? 136 : node.IsNotable ? 98 : 68) * 1.35 * scale;
            if (frameSize <= 0) frameSize = nodeSize * 1.22;
            var iconOpacity = allocated ? 1.0 : 0.40;
            var frameOpacity = allocated ? 1.0 : 0.50;

            if (_atlas is not null && _atlas.TryGetSkill(node, out skill, out sprite))
            {
                dc.PushClip(new EllipseGeometry(new Point(nx, ny), nodeSize * 0.46, nodeSize * 0.46));
                dc.PushOpacity(iconOpacity);
                dc.DrawImage(skill.Sprite(sprite), new Rect(nx - nodeSize / 2, ny - nodeSize / 2, nodeSize, nodeSize));
                dc.Pop();
                dc.Pop();
            }
            if (_atlas is not null && _atlas.TryGetFrame(frameKey, out frameImage, out frameSprite))
            {
                dc.PushOpacity(frameOpacity);
                dc.DrawImage(frameImage.Sprite(frameSprite),
                    new Rect(nx - frameSize / 2, ny - frameSize / 2, frameSize, frameSize));
                dc.Pop();
            }
        }
        dc.Pop();
    }

    private void BuildAscendancyHitboxes()
    {
        _ascHitboxes.Clear();
        var size = Math.Max(12, _ringRadius * 0.19);
        if (size <= 40 || _atlas is null) return;
        foreach (var item in _groups.SelectMany(group => group.Items).Where(item => item.Nodes.Count > 0))
        {
            var theta = item.AngleDegrees * Math.PI / 180;
            var x = _centerX + _ringRadius * Math.Sin(theta);
            var y = _centerY - _ringRadius * Math.Cos(theta);
            var minX = item.Nodes.Min(n => n.X);
            var maxX = item.Nodes.Max(n => n.X);
            var minY = item.Nodes.Min(n => n.Y);
            var maxY = item.Nodes.Max(n => n.Y);
            var scale = size * 0.62 / Math.Max(1, Math.Max(maxX - minX, maxY - minY));
            foreach (var node in item.Nodes)
            {
                var icon = _atlas.TryGetSkill(node, out var skill, out var sprite) ? sprite.W / skill.AtlasScale :
                    node.IsKeystone ? 136 : node.IsNotable ? 98 : 68;
                var frame = _atlas.TryGetFrame(FrameKey(node, false, false), out var image, out var frameSprite)
                    ? frameSprite.W / image.AtlasScale : icon * 1.22;
                _ascHitboxes.Add((node, x + (node.X - (minX + maxX) / 2) * scale,
                    y + (node.Y - (minY + maxY) / 2) * scale, Math.Max(icon, frame) * 1.35 * scale * 0.62 + 8));
            }
        }
    }

    private void DrawClassPortrait(DrawingContext dc, string className, int index, double x, double y, double size, double opacity, bool showBorder = true)
    {
        if (_atlas is null) return;
        if (_atlas.TryGetClassFrame(className, index, out var image, out var sprite))
        {
            dc.PushClip(new EllipseGeometry(new Point(x, y), size * 0.48, size * 0.48));
            dc.PushOpacity(opacity);
            dc.DrawImage(image.Sprite(sprite), new Rect(x - size / 2, y - size / 2, size, size));
            dc.Pop();
            dc.Pop();
        }
        else
        {
            dc.DrawEllipse(Frozen("#17131A"), null, new Point(x, y), size * 0.47, size * 0.47);
            var text = new FormattedText(className.Length >= 2 ? className[..2].ToUpperInvariant() : className,
                CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
                new Typeface("Georgia"), size * 0.18, Frozen("#D8BC83"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
        }
        if (showBorder)
        {
            dc.DrawEllipse(null, FrozenPen(opacity > 0.8 ? "#FFD98C" : "#6E5937", Math.Max(1, size * 0.018)),
                new Point(x, y), size * 0.49, size * 0.49);
        }
    }

    private void DrawPath(DrawingContext dc)
    {
        if (_pathGeometry is not null) dc.DrawGeometry(null, PathPen, _pathGeometry);
    }

    private void DrawNodes(DrawingContext dc)
    {
        if (_data is null) return;
        var available = AvailableNodes();
        foreach (var node in _visibleNodes)
        {
            var allocated = _allocated.Contains(node.NumericId);
            var isAvailable = !allocated && available.Contains(node.NumericId);
            var frameKey = FrameKey(node, allocated, isAvailable);
            var iconSize = 0.0;
            var frameSize = 0.0;
            var point = new Point(node.X, node.Y);

            if (_atlas is not null && !node.IsAscendancyStart && _atlas.TryGetSkill(node, out var skill, out var sprite))
                iconSize = sprite.W / skill.AtlasScale * 1.35;
            if (_atlas is not null && _atlas.TryGetFrame(frameKey, out var frameImage, out var frameSprite))
                frameSize = frameSprite.W / frameImage.AtlasScale * 1.35;
            if (iconSize <= 0) iconSize = node.IsKeystone ? 180 : node.IsNotable ? 140 : 110;
            if (frameSize <= 0) frameSize = iconSize * 1.2;

            var iconOpacity = allocated ? 1.0 : isAvailable ? 0.62 : 0.45;
            var frameOpacity = allocated ? 1.0 : isAvailable ? 0.78 : 0.55;

            if (_atlas is not null && !node.IsAscendancyStart && _atlas.TryGetSkill(node, out skill, out sprite))
            {
                dc.DrawImage(skill.Sprite(sprite, iconOpacity, 0.48),
                    new Rect(point.X - iconSize / 2, point.Y - iconSize / 2, iconSize, iconSize));
            }
            else
            {
                dc.PushOpacity(iconOpacity);
                dc.DrawEllipse(FallbackFill, null, point, iconSize * 0.48, iconSize * 0.48);
                dc.Pop();
            }

            if (_atlas is not null && _atlas.TryGetFrame(frameKey, out frameImage, out frameSprite))
            {
                dc.DrawImage(frameImage.Sprite(frameSprite, frameOpacity),
                    new Rect(point.X - frameSize / 2, point.Y - frameSize / 2, frameSize, frameSize));
            }
            else
            {
                dc.DrawEllipse(null, FrozenPen(allocated ? "#E8C77C" : "#3E5670", 28), point,
                    frameSize * 0.5, frameSize * 0.5);
            }

        }
    }

    internal static string FrameKey(HubTreeNode node, bool allocated, bool available)
    {
        if (node.IsAscendancyStart) return "frame:AscendancyStartNode";
        var state = allocated ? "Allocated" : available ? "CanAllocate" : "Unallocated";
        if (node.IsJewelSocket) return "frame:JewelFrame" + state;
        if (!string.IsNullOrWhiteSpace(node.AscendancyId))
            return "frame:" + (node.IsNotable ? "AscendancyFrameNotable" : "AscendancyFrameNormal") + state;
        if (node.IsKeystone) return "frame:KeystoneFrame" + state;
        if (node.IsNotable) return "frame:NotableFrame" + state;
        return allocated ? "frame:PSSkillFrameActive" : "frame:PSSkillFrame";
    }

    private HashSet<int> AvailableNodes()
    {
        var available = new HashSet<int>();
        foreach (var id in _allocated.Concat(MainStartNodes()))
        {
            if (_adj.TryGetValue(id, out var neighbours))
                foreach (var next in neighbours)
                    if (!_allocated.Contains(next) && _nodeById.TryGetValue(next, out var node) &&
                        node.ClassStartIndex.Count == 0 && node.ClassesStart.Count == 0)
                        available.Add(next);
        }
        return available;
    }

    private IEnumerable<int> MainStartNodes()
    {
        if (_data is null || string.IsNullOrWhiteSpace(_selectedClass)) return _mainClassStarts.Select(n => n.NumericId);
        var index = _data.Classes.FindIndex(c => string.Equals(c.Name, _selectedClass, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return [];
        return _mainClassStarts.Where(n => n.ClassStartIndex.Contains(index) ||
            n.ClassesStart.Contains(_selectedClass, StringComparer.OrdinalIgnoreCase)).Select(n => n.NumericId);
    }

    private void BuildScene()
    {
        if (_data is null) return;
        var main = _data.Nodes.Values
            .Where(n => string.IsNullOrWhiteSpace(n.AscendancyId) && !n.IsAscendancyStart && !n.IsMastery)
            .ToList();
        var starts = main.Where(n => n.ClassStartIndex.Count > 0 || n.ClassesStart.Count > 0).ToList();
        _mainClassStarts = starts;
        if (starts.Count > 0)
        {
            _centerX = starts.Average(n => n.X);
            _centerY = starts.Average(n => n.Y);
        }
        else
        {
            _centerX = Median(main.Select(n => n.X));
            _centerY = Median(main.Select(n => n.Y));
        }
        _visibleNodes = main;
        _nodeById.Clear();
        foreach (var node in main) _nodeById[node.NumericId] = node;
        var visibleIds = _visibleNodes.Select(n => n.NumericId).ToHashSet();
        _visibleEdges = new List<(HubTreeNode, HubTreeNode)>();
        _visibleEdgeData = new List<HubTreeEdge>();
        foreach (var edge in _data.Edges)
        {
            if (edge.HideConnection) continue;
            if (!int.TryParse(edge.From, out var from) || !int.TryParse(edge.To, out var to)) continue;
            if (!visibleIds.Contains(from) || !visibleIds.Contains(to)) continue;
            var a = _data.Nodes.GetValueOrDefault(edge.From);
            var b = _data.Nodes.GetValueOrDefault(edge.To);
            if (a is not null && b is not null)
            {
                _visibleEdges.Add((a, b));
                _visibleEdgeData.Add(edge);
            }
        }
        _treeRadius = Math.Max(1, _visibleNodes.Select(n =>
            Math.Sqrt((n.X - _centerX) * (n.X - _centerX) + (n.Y - _centerY) * (n.Y - _centerY)))
            .DefaultIfEmpty(1).Max());
        _spatial.Clear();
        foreach (var node in _visibleNodes)
        {
            var key = ((int)Math.Floor(node.X / SpatialCell), (int)Math.Floor(node.Y / SpatialCell));
            if (!_spatial.TryGetValue(key, out var list)) _spatial[key] = list = new List<HubTreeNode>();
            list.Add(node);
        }
        _groups = BuildRingGroups();
        _ringRadius = Math.Max(_treeRadius * 1.27, 100);
    }

    private List<TreeRingGroup> BuildRingGroups()
    {
        if (_data is null) return new();
        var preset = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["Sorceress1"] = 0, ["Sorceress2"] = 12, ["Sorceress3"] = 24,
            ["Monk1"] = 48, ["Monk2"] = 60, ["Monk3"] = 72,
            ["Ranger1"] = 96, ["Ranger3"] = 108,
            ["Huntress1"] = 120, ["Huntress2"] = 132, ["Huntress3"] = 144,
            ["Mercenary1"] = 168, ["Mercenary2"] = 180, ["Mercenary3"] = 192,
            ["Warrior1"] = 228, ["Warrior2"] = 240, ["Warrior3"] = 252,
            ["Druid1"] = 294, ["Druid2"] = 306,
            ["Witch1"] = 324, ["Witch2"] = 336, ["Witch3"] = 348
        };

        var result = new List<TreeRingGroup>();
        foreach (var cls in _data.Classes)
        {
            if (string.IsNullOrWhiteSpace(cls.Name)) continue;
            var items = new List<TreeRingItem>();
            for (var i = 0; i < cls.Ascendancies.Count; i++)
            {
                var asc = cls.Ascendancies[i];
                if (string.IsNullOrWhiteSpace(asc.Id) ||
                    string.IsNullOrWhiteSpace(asc.Name) ||
                    string.IsNullOrWhiteSpace(asc.Image)) continue;
                var nodes = _data.Nodes.Values
                    .Where(n => string.Equals(n.AscendancyId, asc.Id, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (nodes.Count == 0) continue;
                items.Add(new TreeRingItem
                {
                    ClassName = cls.Name,
                    FrameIndex = i + 1,
                    Name = asc.Name,
                    Nodes = nodes,
                    AngleDegrees = preset.GetValueOrDefault(asc.Id, 0)
                });
            }
            if (items.Count > 0) result.Add(new TreeRingGroup { Name = cls.Name, Items = items });
        }
        return result;
    }

    private static double Median(IEnumerable<double> values)
    {
        var list = values.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (list.Count == 0) return 0;
        return list[list.Count / 2];
    }

    private static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(x => x).ToList();
        var index = Math.Clamp((int)Math.Floor((sorted.Count - 1) * percentile), 0, sorted.Count - 1);
        return sorted[index];
    }

    private void BuildAdjacency()
    {
        _adj.Clear();
        _allAdj.Clear();
        _routeEdges.Clear();
        if (_data is not null)
        {
            foreach (var edge in _data.Edges)
            {
                if (!int.TryParse(edge.From, out var from) || !int.TryParse(edge.To, out var to)) continue;
                if (!_allAdj.TryGetValue(from, out var allFrom)) _allAdj[from] = allFrom = new List<int>();
                allFrom.Add(to);
                if (!_allAdj.TryGetValue(to, out var allTo)) _allAdj[to] = allTo = new List<int>();
                allTo.Add(from);
            }
        }
        for (var i = 0; i < _visibleEdges.Count; i++)
        {
            var (a, b) = _visibleEdges[i];
            _routeEdges.TryAdd((Math.Min(a.NumericId, b.NumericId), Math.Max(a.NumericId, b.NumericId)), _visibleEdgeData[i]);
            if (!_adj.TryGetValue(a.NumericId, out var list)) _adj[a.NumericId] = list = new List<int>();
            list.Add(b.NumericId);
            if (!_adj.TryGetValue(b.NumericId, out var reverse)) _adj[b.NumericId] = reverse = new List<int>();
            reverse.Add(a.NumericId);
        }
    }

    private void BuildEdgeGeometry()
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        if (_data is not null)
        {
            foreach (var edge in _visibleEdgeData)
            {
                var a = _data.Nodes.GetValueOrDefault(edge.From);
                var b = _data.Nodes.GetValueOrDefault(edge.To);
                if (a is null || b is null) continue;
                TreeEdgeGeometry.Append(context, a, b, edge);
            }
        }
        geometry.Freeze();
        _edgeGeometry = geometry;
    }

    private void BuildAllocatedGeometry()
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        if (_data is not null)
        {
            foreach (var edge in _visibleEdgeData)
            {
                var a = _data.Nodes.GetValueOrDefault(edge.From);
                var b = _data.Nodes.GetValueOrDefault(edge.To);
                if (a is null || b is null) continue;
                if (!_allocated.Contains(a.NumericId) || !_allocated.Contains(b.NumericId)) continue;
                TreeEdgeGeometry.Append(context, a, b, edge);
            }
        }
        geometry.Freeze();
        _allocatedGeometry = geometry;
    }

    private void UpdatePath()
    {
        _path = Array.Empty<int>();
        _pathGeometry = null;
        _gpuRoute = null;
        if (_data is null || _hoverId is null) return;
        var target = _data.Nodes.GetValueOrDefault(_hoverId);
        if (target is null || target.NumericId == 0) return;

        _path = FindPath(target);
        if (_gpuRendering) return;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var segment in GpuRoute)
            {
                context.BeginFigure(new Point(segment.X, segment.Y), false, false);
                context.LineTo(new Point(segment.Z, segment.W), true, false);
            }
        }
        geometry.Freeze();
        _pathGeometry = geometry;
    }

    internal int[] FindPath(HubTreeNode target)
    {
        var asc = target.AscendancyId;
        var isAscendancy = !string.IsNullOrWhiteSpace(asc);
        var ascNodes = isAscendancy ? _ascHitboxes.Where(h => h.Node.AscendancyId == asc)
            .ToDictionary(h => h.Node.NumericId, h => h.Node) : null;
        var sources = _allocated.Where(id => isAscendancy ? ascNodes!.ContainsKey(id) : _nodeById.ContainsKey(id)).ToList();
        sources.AddRange(isAscendancy
            ? ascNodes!.Values.Where(n => n.IsAscendancyStart).Select(n => n.NumericId)
            : MainStartNodes());

        var queue = new Queue<int>();
        var parent = new Dictionary<int, int>();
        var visited = new HashSet<int>();
        foreach (var source in sources)
        {
            if (visited.Add(source)) queue.Enqueue(source);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current == target.NumericId) break;
            if (!(isAscendancy ? _allAdj : _adj).TryGetValue(current, out var neighbours)) continue;
            foreach (var next in neighbours)
            {
                if (isAscendancy && !ascNodes!.ContainsKey(next)) continue;
                if (next != target.NumericId && BlockedPathNodes.Contains(next)) continue;
                if (!visited.Add(next)) continue;
                parent[next] = current;
                queue.Enqueue(next);
            }
        }

        if (!visited.Contains(target.NumericId)) return [];
        var path = new List<int>();
        var cursor = target.NumericId;
        path.Add(cursor);
        while (parent.TryGetValue(cursor, out var previous))
        {
            path.Add(previous);
            cursor = previous;
        }
        path.Reverse();
        return path.ToArray();
    }

    internal HashSet<int> ConnectedNodes(HashSet<int> allocated)
    {
        var visited = new HashSet<int>();
        var pending = new Queue<int>();
        var ascendancies = _ascHitboxes.Where(h => allocated.Contains(h.Node.NumericId))
            .Select(h => h.Node.AscendancyId).ToHashSet();
        foreach (var root in MainStartNodes().Concat(_ascHitboxes.Where(h => h.Node.IsAscendancyStart &&
            ascendancies.Contains(h.Node.AscendancyId))
            .Select(h => h.Node.NumericId)))
            if (visited.Add(root)) pending.Enqueue(root);
        while (pending.TryDequeue(out var current))
        {
            if (!_allAdj.TryGetValue(current, out var links)) continue;
            foreach (var id in links)
                if (allocated.Contains(id) && visited.Add(id)) pending.Enqueue(id);
        }
        return visited;
    }

    private Vector4[] BuildGpuRoute()
    {
        if (_path.Length < 2) return [];
        var segments = new List<Vector4>(_path.Length - 1);
        for (var i = 1; i < _path.Length; i++)
        {
            var from = _path[i - 1];
            var to = _path[i];
            if (!_nodeById.TryGetValue(from, out var a) || !_nodeById.TryGetValue(to, out var b))
            {
                var first = _ascHitboxes.Find(hit => hit.Node.NumericId == from);
                var second = _ascHitboxes.Find(hit => hit.Node.NumericId == to);
                if (first.Node is not null && second.Node is not null)
                    Add(new((float)first.X, (float)first.Y), new((float)second.X, (float)second.Y));
                continue;
            }
            var start = new Vector2((float)a.X, (float)a.Y);
            var end = new Vector2((float)b.X, (float)b.Y);
            var key = (Math.Min(from, to), Math.Max(from, to));
            if (_routeEdges.TryGetValue(key, out var edge) &&
                TreeEdgeGeometry.TryBuildArc(a, b, edge, out var center, out var radius, out _))
            {
                var angle = Math.Atan2(a.Y - center.Y, a.X - center.X);
                var delta = Math.IEEERemainder(Math.Atan2(b.Y - center.Y, b.X - center.X) - angle, Math.Tau);
                var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (2 * Math.Acos(1 - 0.7 / radius))));
                var previous = start;
                for (var step = 1; step <= steps; step++)
                {
                    var theta = angle + delta * step / steps;
                    var next = step == steps ? end : new Vector2((float)(center.X + radius * Math.Cos(theta)),
                        (float)(center.Y + radius * Math.Sin(theta)));
                    Add(previous, next);
                    previous = next;
                }
            }
            else Add(start, end);
        }
        return segments.ToArray();

        void Add(Vector2 a, Vector2 b)
        {
            if (a != b) segments.Add(new(a.X, a.Y, b.X, b.Y));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        _dragStart = e.GetPosition(this);
        _dragOffsetX = _offsetX;
        _dragOffsetY = _offsetY;
        _dragging = CaptureMouse();
        _moved = false;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        if (_dragging && e.LeftButton == MouseButtonState.Pressed)
        {
            var dx = pos.X - _dragStart.X;
            var dy = pos.Y - _dragStart.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 4) _moved = true;
            if (_moved)
            {
                _offsetX = _dragOffsetX + dx;
                _offsetY = _dragOffsetY + dy;
                InvalidateVisual();
            }
            return;
        }

        SetHoveredNode(HitTest(ToTree(pos)));
    }

    private void SetHoveredNode(HubTreeNode? node)
    {
        var id = node?.Id;
        if (string.Equals(id, _hoverId, StringComparison.Ordinal)) return;
        _hoverId = id;
        UpdatePath();
        NodeHovered?.Invoke(node, _path.Length);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_moved) return;
        var node = HitTest(ToTree(e.GetPosition(this)));
        if (node is null) return;
        ToggleNode(node);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (HitTest(ToTree(e.GetPosition(this))) is { AttributeOptions: not null } node)
            ToggleNode(node, true);
    }

    private void ToggleNode(HubTreeNode node, bool right = false)
    {
        _focusedId = node.Id;
        NodeToggled?.Invoke(node, right);
        UpdatePath();
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHoveredNode(null);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_data is null) return;
        var pos = e.GetPosition(this);
        var before = ToTree(pos);
        var factor = e.Delta > 0 ? 1.2 : 1 / 1.2;
        _scale = Math.Clamp(_scale * factor, Math.Min(0.003, _fitScale), 0.35);
        _offsetX = pos.X - before.X * _scale;
        _offsetY = pos.Y - before.Y * _scale;
        InvalidateVisual();
        e.Handled = true;
    }

    private Point ToTree(Point screen) => new((screen.X - _offsetX) / _scale, (screen.Y - _offsetY) / _scale);

    private HubTreeNode? HitTest(Point treePoint)
    {
        if (_data is null) return null;
        HubTreeNode? best = null;
        var bestDistance = double.MaxValue;
        foreach (var hit in _ascHitboxes)
        {
            var dx = hit.X - treePoint.X;
            var dy = hit.Y - treePoint.Y;
            var distance = dx * dx + dy * dy;
            if (distance <= hit.Radius * hit.Radius && distance < bestDistance)
            {
                bestDistance = distance;
                best = hit.Node;
            }
        }
        if (best is not null) return best;
        var cellX = (int)Math.Floor(treePoint.X / SpatialCell);
        var cellY = (int)Math.Floor(treePoint.Y / SpatialCell);
        for (var gx = cellX - 1; gx <= cellX + 1; gx++)
        for (var gy = cellY - 1; gy <= cellY + 1; gy++)
        {
            if (!_spatial.TryGetValue((gx, gy), out var candidates)) continue;
            foreach (var node in candidates)
            {
                var dx = node.X - treePoint.X;
                var dy = node.Y - treePoint.Y;
                var distance = dx * dx + dy * dy;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = node;
            }
        }
        if (best is null) return null;
        var radius = best is null ? 0 : NodeHitRadius(best);
        return bestDistance <= radius * radius ? best : null;
    }

    private double NodeHitRadius(HubTreeNode node)
    {
        var iconSize = 0.0;
        var frameSize = 0.0;
        if (_atlas is not null && _atlas.TryGetSkill(node, out var skill, out var icon))
            iconSize = icon.W / skill.AtlasScale * 1.35;
        if (_atlas is not null && _atlas.TryGetFrame(FrameKey(node, _allocated.Contains(node.NumericId), false), out var frame, out var frameSprite))
            frameSize = frameSprite.W / frame.AtlasScale * 1.35;
        var size = Math.Max(iconSize, frameSize);
        if (size <= 0) size = node.IsKeystone ? 220 : node.IsNotable ? 170 : 130;
        return size * 0.55 + 10;
    }

    private static Brush Frozen(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(string color, double thickness)
    {
        var pen = new Pen(Frozen(color), thickness);
        pen.Freeze();
        return pen;
    }
}




