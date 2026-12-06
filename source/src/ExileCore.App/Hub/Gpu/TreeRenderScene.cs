using System.Numerics;
using System.Runtime.InteropServices;

namespace ExileCore.App.Hub.Gpu;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TreeVertex(Vector2 Position, Vector2 UV, Vector2 Local, Vector4 Color,
    uint Allocation, uint OtherAllocation, uint RequiredState);

internal readonly record struct TreeCamera(float Zoom, Vector2 Offset)
{
    public Vector2 WorldToScreen(Vector2 point) => point * Zoom + Offset;
    public Vector2 ScreenToWorld(Vector2 point) => (point - Offset) / Zoom;
    public TreeCamera AtZoom(float zoom, Vector2 anchor) => new(zoom, anchor - ScreenToWorld(anchor) * zoom);
}

internal readonly record struct TreeHover(Vector2 Position, float Radius, float Stroke);

internal readonly record struct WorldBounds(Vector2 Min, Vector2 Max)
{
    public bool Intersects(WorldBounds b) =>
        Min.X <= b.Max.X && Max.X >= b.Min.X && Min.Y <= b.Max.Y && Max.Y >= b.Min.Y;
}

internal readonly record struct TreeBatch(int FirstIndex, int IndexCount, WorldBounds Bounds);

internal sealed record TreeRenderScene(TreeVertex[] Vertices, uint[] Indices, TreeBatch[] Batches,
    byte[] Texture, int TextureWidth, int TextureHeight, int Sprites, int Connectors,
    int[] AllocationNodes, uint[] InitialAllocation, TreePortraitChoice[] Portraits);

internal readonly record struct TreePortraitChoice(string ClassName, string? Ascendancy, string? AscendancyId, uint Key);

internal interface IPassiveTreeRenderer : IDisposable
{
    void Resize(int width, int height);
    void LoadScene(TreeRenderScene scene);
    TreeRenderStatistics Render(TreeCamera camera);
}

internal readonly record struct TreeRenderStatistics(int DrawCalls, int Indices, bool PresentAccepted, double CpuMilliseconds);
