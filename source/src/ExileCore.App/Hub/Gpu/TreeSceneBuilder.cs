using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ExileCore.App.Hub.Gpu;

// Translates the existing planner layout into world-space triangles and atlas UVs.
internal sealed class TreeSceneBuilder
{
    private const int AtlasWidth = 4096;
    private readonly List<TreeVertex> _vertices = [];
    private readonly List<uint> _indices = [];
    private readonly List<TreeBatch> _batches = [];
    private readonly Dictionary<BitmapSource, (int X, int Y)> _textures = new(ReferenceEqualityComparer.Instance);
    private int _atlasX = 2, _atlasY, _shelfHeight = 1;
    private int _start;
    private Vector2 _min = new(float.PositiveInfinity), _max = new(float.NegativeInfinity);
    private int _sprites, _connectors;
    private readonly Dictionary<int, uint> _allocationSlots;
    private readonly int[] _allocationNodes;
    private readonly uint[] _initialAllocation;
    private readonly List<TreePortraitChoice> _portraits = [];
    private const int PortraitSlot = -1;
    internal static int AttributeSlot(int node) => int.MinValue + node;
    private uint _allocation, _otherAllocation, _requiredState;

    private TreeSceneBuilder(IEnumerable<int> nodeIds, IEnumerable<int> attributeIds, HashSet<int> allocated, HashSet<int> available)
    {
        // Slot zero is reserved for geometry drawn in all states.
        _allocationNodes = nodeIds.Where(id => id > 0).Distinct().Prepend(0)
            .Concat(attributeIds.Select(AttributeSlot)).Append(PortraitSlot).ToArray();
        _allocationSlots = _allocationNodes.Select((id, index) => (id, index))
            .ToDictionary(entry => entry.id, entry => (uint)entry.index);
        _initialAllocation = _allocationNodes.Select(id => allocated.Contains(id) ? 2u : available.Contains(id) ? 1u : 0u).ToArray();
    }

    public static TreeRenderScene Build(HubTreeData data, IReadOnlyList<HubTreeNode> nodes,
        IReadOnlyList<HubTreeEdge> edges, IReadOnlyList<TreeRingGroup> groups,
        IReadOnlyDictionary<int, List<int>> adjacency, HashSet<int> allocated, HashSet<int> available,
        double centerX, double centerY, double treeRadius, double ringRadius, string? className, string? ascendancy)
    {
        var builder = new TreeSceneBuilder(nodes.Select(n => n.NumericId)
            .Concat(groups.SelectMany(g => g.Items).SelectMany(i => i.Nodes).Select(n => n.NumericId)),
            nodes.Where(n => n.AttributeOptions is not null).Select(n => n.NumericId), allocated, available);
        var atlas = TreeAssetAtlas.LoadUncached();
        var center = Point(centerX, centerY);

        // Reserve the largest page first. The original atlas rectangles are kept intact.
        if (atlas.Skills is { } skills) builder.Place(skills.Image);
        if (atlas.Frames is { } frames) builder.Place(frames.Image);

        var radius = (float)ringRadius;
        var ringColor = Color(0x1C2A3A);
        for (float angle = 0; angle < MathF.Tau; angle += 216 / radius)
            builder.Arc(center, radius, angle, Math.Min(72 / radius, MathF.Tau - angle), 18, ringColor);
        builder.EndBatch();
        foreach (var characterClass in data.Classes.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            CentralPortrait(characterClass.Name, null, null, 0);
            for (var i = 0; i < characterClass.Ascendancies.Count; i++)
            {
                var choice = characterClass.Ascendancies[i];
                if (!string.IsNullOrWhiteSpace(choice.Name))
                    CentralPortrait(characterClass.Name, choice.Name, choice.Id, i + 1);
            }
        }
        builder._initialAllocation[^1] = SelectPortrait(builder._portraits, className, ascendancy);
        builder.EndBatch();
        foreach (var group in groups)
        foreach (var item in group.Items)
        {
            var radians = item.AngleDegrees * Math.PI / 180;
            var position = center + Point(radius * Math.Sin(radians), -radius * Math.Cos(radians));
            var size = Math.Max(12, radius * 0.19f);
            var key = SelectPortrait(builder._portraits, group.Name, item.Name);
            builder._allocation = key == 0 ? 0 : builder._allocationSlots[PortraitSlot];
            builder._requiredState = key | 0x80000000;
            builder.Portrait(atlas, group.Name, item.FrameIndex, position, size, 0.55f, true);
            builder._requiredState = key;
            if (key != 0) builder.Portrait(atlas, group.Name, item.FrameIndex, position, size, 1, true);
            builder._allocation = builder._requiredState = 0;
            if (item.Nodes.Count > 0 && size > 40)
                builder.Ascendancy(atlas, item.Nodes, adjacency, position, size);
            builder.EndBatch();
        }

        foreach (var edge in edges)
        {
            builder.Connector(data.Nodes[edge.From], data.Nodes[edge.To], edge, 18, Color(0x302C21));
            if (++builder._connectors % 64 == 0) builder.EndBatch();
        }
        builder.EndBatch();
        foreach (var (width, color) in new[] { (30f, Color(0x8C713D)), (9f, Color(0xF7E8BB)) })
        {
            for (var i = 0; i < edges.Count; i++)
            {
                var edge = edges[i];
                var a = data.Nodes[edge.From];
                var b = data.Nodes[edge.To];
                builder._allocation = builder._allocationSlots.GetValueOrDefault(a.NumericId);
                builder._otherAllocation = builder._allocationSlots.GetValueOrDefault(b.NumericId);
                builder._requiredState = 2;
                if (builder._allocation != 0 && builder._otherAllocation != 0)
                    builder.Connector(a, b, edge, width, color);
                if (i % 64 == 63) builder.EndBatch();
            }
            builder._allocation = builder._otherAllocation = builder._requiredState = 0;
            builder.EndBatch();
        }
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            builder.NodeStates(atlas, node, Point(node.X, node.Y), 1, false);
            if (i % 48 == 47) builder.EndBatch();
        }
        builder.EndBatch();
        return builder.Finish();

        void CentralPortrait(string name, string? specialization, string? id, int index)
        {
            var key = (uint)builder._portraits.Count + 1;
            builder._portraits.Add(new(name, specialization, id, key));
            builder._allocation = builder._allocationSlots[PortraitSlot];
            builder._requiredState = key;
            builder.Portrait(atlas, name, index, center, (float)(treeRadius * 0.26), 0.9f, false);
            builder._allocation = builder._requiredState = 0;
        }
    }

    internal static uint SelectPortrait(IEnumerable<TreePortraitChoice> choices, string? className, string? ascendancy)
    {
        uint fallback = 0;
        foreach (var choice in choices)
        {
            if (!string.Equals(choice.ClassName, className, StringComparison.OrdinalIgnoreCase)) continue;
            if (choice.Ascendancy is null) fallback = choice.Key;
            else if (string.Equals(choice.Ascendancy, ascendancy, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(choice.AscendancyId, ascendancy, StringComparison.OrdinalIgnoreCase))
                return choice.Key;
        }
        return fallback;
    }

    private void Ascendancy(TreeAssetAtlas atlas, List<HubTreeNode> nodes, IReadOnlyDictionary<int, List<int>> adjacency,
        Vector2 center, float size)
    {
        var minX = nodes.Min(n => n.X);
        var maxX = nodes.Max(n => n.X);
        var minY = nodes.Min(n => n.Y);
        var maxY = nodes.Max(n => n.Y);
        var scale = size * 0.62f / (float)Math.Max(1, Math.Max(maxX - minX, maxY - minY));
        var origin = Point((minX + maxX) / 2, (minY + maxY) / 2);
        var positions = nodes.ToDictionary(n => n.NumericId, n => center + (Point(n.X, n.Y) - origin) * scale);
        foreach (var node in nodes)
        {
            if (!adjacency.TryGetValue(node.NumericId, out var adjacent)) continue;
            foreach (var other in adjacent)
                if (other > node.NumericId && positions.TryGetValue(other, out var b))
                    Line(positions[node.NumericId], b, 3, Color(0x4A3D2A));
        }
        foreach (var node in nodes)
            NodeStates(atlas, node, positions[node.NumericId], scale, true);
    }

    private void NodeStates(TreeAssetAtlas atlas, HubTreeNode node, Vector2 center, float scale, bool ascendancy)
    {
        _allocation = _allocationSlots.GetValueOrDefault(node.NumericId);
        Node(atlas, node, center, scale, false, false, ascendancy);
        if (_allocation != 0)
        {
            _requiredState = 1;
            Node(atlas, node, center, scale, false, !ascendancy, ascendancy);
            _requiredState = 2;
            Node(atlas, node, center, scale, true, false, ascendancy);
        }
        _allocation = _requiredState = 0;
    }

    private void Node(TreeAssetAtlas atlas, HubTreeNode node, Vector2 center, float scale, bool allocated, bool available, bool asc)
    {
        var frameKey = HubTreeCanvas.FrameKey(node, allocated, available);
        var hasIcon = atlas.TryGetSkill(node, out var skills, out var icon);
        var hasFrame = atlas.TryGetFrame(frameKey, out var frames, out var frame);
        var iconSize = hasIcon ? (float)(icon.W / skills.AtlasScale * 1.35) :
            asc ? (node.IsKeystone ? 136 : node.IsNotable ? 98 : 68) * 1.35f :
            node.IsKeystone ? 180 : node.IsNotable ? 140 : 110;
        var frameSize = hasFrame ? (float)(frame.W / frames.AtlasScale * 1.35) : iconSize * (asc ? 1.22f : 1.2f);
        iconSize *= scale;
        frameSize *= scale;
        var iconOpacity = allocated ? 1f : asc ? 0.40f : available ? 0.62f : 0.45f;
        var frameOpacity = allocated ? 1f : asc ? 0.50f : available ? 0.78f : 0.55f;
        var slot = _allocation;
        var state = _requiredState;
        if (_allocationSlots.TryGetValue(AttributeSlot(node.NumericId), out var attributeSlot) &&
            node.AttributeOptions is { } options)
        {
            _allocation = attributeSlot;
            for (var i = 0; i <= options.Length; i++)
            {
                _requiredState = state + (uint)i * 3;
                if (i > 0 && atlas.TryGetSkill(node, out var page, out var variant, options[i - 1].Icon))
                    Sprite(page.Image, variant, center, iconSize, iconOpacity, 0.48f);
                else DrawDefault();
            }
            _allocation = slot;
            _requiredState = state;
        }
        else DrawDefault();
        if (hasFrame)
            Sprite(frames.Image, frame, center, frameSize, frameOpacity, 0);
        else if (!asc)
            Arc(center, frameSize * 0.5f, 0, MathF.Tau, 28, Color(allocated ? 0xE8C77C : 0x3E5670));

        void DrawDefault()
        {
            if (hasIcon) Sprite(skills.Image, icon, center, iconSize, iconOpacity, asc ? 0.46f : 0.48f);
            else if (!asc) Box(center, iconSize, Color(0x26384A) * iconOpacity, 0.48f);
        }
    }

    private void Portrait(TreeAssetAtlas atlas, string className, int index, Vector2 center, float size, float opacity, bool border)
    {
        if (atlas.TryGetClassFrame(className, index, out var image, out var sprite))
            Sprite(image.Image, sprite, center, size, opacity, 0.48f);
        else
            Box(center, size, Color(0x17131A), 0.47f);
        if (border)
            Arc(center, size * 0.49f, 0, MathF.Tau, Math.Max(1, size * 0.018f),
                Color(opacity > 0.8f ? 0xFFD98C : 0x6E5937));
    }

    private void Connector(HubTreeNode a, HubTreeNode b, HubTreeEdge edge, float width, Vector4 color)
    {
        if (!TreeEdgeGeometry.TryBuildArc(a, b, edge, out var c, out var radius, out _))
        {
            Line(Point(a.X, a.Y), Point(b.X, b.Y), width, color);
            return;
        }
        var start = Math.Atan2(a.Y - c.Y, a.X - c.X);
        var end = Math.Atan2(b.Y - c.Y, b.X - c.X);
        Arc(Point(c.X, c.Y), (float)radius, (float)start, (float)Math.IEEERemainder(end - start, Math.Tau), width, color);
    }

    private void Arc(Vector2 center, float radius, float start, float arc, float width, Vector4 color)
    {
        // Chord error <= 0.7 world units (less than 0.25 px at 0.35 zoom).
        var step = 2 * MathF.Acos(Math.Clamp(1 - 0.7f / radius, -1, 1));
        var segments = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(arc) / step));
        for (var i = 0; i < segments; i++)
        {
            var a = Direction(start + arc * i / segments);
            var b = Direction(start + arc * (i + 1) / segments);
            Quad(center + a * (radius - width / 2), center + b * (radius - width / 2),
                center + b * (radius + width / 2), center + a * (radius + width / 2), default, default, color, 0);
        }
    }

    private void Line(Vector2 a, Vector2 b, float width, Vector4 color)
    {
        if (a == b) return;
        var delta = b - a;
        var normal = Vector2.Normalize(new(-delta.Y, delta.X)) * width / 2;
        Quad(a + normal, b + normal, b - normal, a - normal, default, default, color, 0);
    }

    private void Sprite(BitmapSource bitmap, TreeSprite frame, Vector2 center, float size, float opacity, float clip)
    {
        var (x, y) = Place(bitmap);
        Box(center, size, new Vector4(opacity), clip, new(x + frame.X + 0.5f, y + frame.Y + 0.5f),
            new(x + frame.X + frame.W - 0.5f, y + frame.Y + frame.H - 0.5f));
        _sprites++;
    }

    private void Box(Vector2 center, float size, Vector4 color, float clip, Vector2 uv0 = default, Vector2 uv1 = default)
    {
        var half = size / 2;
        Quad(center + new Vector2(-half, -half), center + new Vector2(half, -half),
            center + new Vector2(half, half), center + new Vector2(-half, half), uv0, uv1, color, clip);
    }

    private void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 uv0, Vector2 uv1, Vector4 color, float clip)
    {
        // Store texel coordinates until the final atlas height is known.
        if (uv0 == Vector2.Zero) uv0 = uv1 = new(0.5f);
        var r = clip == 0 ? 0 : 0.5f / clip;
        var index = (uint)_vertices.Count;
        Add(a, uv0, new(-r, -r));
        Add(b, new(uv1.X, uv0.Y), new(r, -r));
        Add(c, uv1, new(r, r));
        Add(d, new(uv0.X, uv1.Y), new(-r, r));
        _indices.Add(index);
        _indices.Add(index + 1);
        _indices.Add(index + 2);
        _indices.Add(index);
        _indices.Add(index + 2);
        _indices.Add(index + 3);

        void Add(Vector2 point, Vector2 uv, Vector2 local)
        {
            _vertices.Add(new(point, uv, local, color, _allocation, _otherAllocation, _requiredState));
            _min = Vector2.Min(_min, point);
            _max = Vector2.Max(_max, point);
        }
    }

    private void EndBatch()
    {
        var count = _indices.Count - _start;
        if (count == 0) return;
        _batches.Add(new(_start, count, new(_min, _max)));
        _start = _indices.Count;
        _min = new(float.PositiveInfinity);
        _max = new(float.NegativeInfinity);
    }

    private (int X, int Y) Place(BitmapSource image)
    {
        if (_textures.TryGetValue(image, out var position)) return position;
        if (image.PixelWidth > AtlasWidth) throw new InvalidOperationException("Tree texture is wider than the GPU atlas.");
        if (_atlasX + image.PixelWidth > AtlasWidth)
        {
            _atlasX = 0;
            _atlasY += _shelfHeight;
            _shelfHeight = 0;
        }
        position = (_atlasX, _atlasY);
        _textures.Add(image, position);
        _atlasX += image.PixelWidth;
        _shelfHeight = Math.Max(_shelfHeight, image.PixelHeight);
        return position;
    }

    private TreeRenderScene Finish()
    {
        var atlasHeight = _atlasY + _shelfHeight;
        if (atlasHeight > 16384) throw new InvalidOperationException("Tree textures exceed the Direct3D atlas size limit.");
        var texture = new byte[AtlasWidth * atlasHeight * 4];
        texture.AsSpan(0, 4).Fill(255);
        foreach (var (bitmap, (x, y)) in _textures)
        {
            var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
            var stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            for (var row = 0; row < bitmap.PixelHeight; row++)
                Buffer.BlockCopy(pixels, row * stride, texture, ((y + row) * AtlasWidth + x) * 4, stride);
        }
        var inverseSize = new Vector2(1f / AtlasWidth, 1f / atlasHeight);
        var vertices = _vertices.ToArray();
        for (var i = 0; i < vertices.Length; i++)
            vertices[i] = vertices[i] with { UV = vertices[i].UV * inverseSize };
        return new(vertices, _indices.ToArray(), _batches.ToArray(), texture, AtlasWidth, atlasHeight, _sprites, _connectors,
            _allocationNodes, _initialAllocation, _portraits.ToArray());
    }

    private static Vector2 Point(double x, double y) => new((float)x, (float)y);
    private static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
    private static Vector4 Color(int rgb) => new((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
}
