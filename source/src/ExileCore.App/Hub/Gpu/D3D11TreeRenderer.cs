using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace ExileCore.App.Hub.Gpu;

// This backend uses Windows' D3D11 ABI directly. Each instance is owned by one thread.
internal sealed unsafe class D3D11TreeRenderer : IPassiveTreeRenderer
{
    private const uint Bgra8 = 87;
    private static readonly Guid Texture2DId = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private nint _device, _context, _chain, _target, _vertexShader, _pixelShader, _sampler, _blend, _rasterizer;
    private nint _hoverVertexShader, _hoverPixelShader;
    private nint _routeVertexShader, _routePixelShader, _routeBuffer, _routeView;
    private int _routeCapacity;
    private Vector4[]? _uploadedRoute;
    private nint _searchVertexShader, _searchPixelShader, _searchBuffer, _searchView;
    private int _searchCapacity;
    private Vector4[]? _uploadedSearch;
    private nint _cameraBuffer, _vertexBuffer, _vertexView, _indexBuffer, _texture, _textureView;
    private nint _allocationBuffer, _allocationView;
    private uint[] _uploadedAllocation = [];
    private nint _backBuffer, _multisampledColor;
    private uint _samples = 1;
    private TreeBatch[] _batches = [];
    private int _width, _height;
    internal string? AdapterName { get; private set; }
    internal int BufferUpdates { get; private set; }
    internal int TextureUploads { get; private set; }

    public D3D11TreeRenderer(nint window, int width, int height)
    {
        _width = Math.Max(width, 1);
        _height = Math.Max(height, 1);
        try
        {
            var desc = new SwapChainDescription
            {
                Width = (uint)_width, Height = (uint)_height, Format = Bgra8, SampleCount = 1,
                Usage = 0x20, BufferCount = 2, Window = window, Windowed = 1, SwapEffect = 4
            };
            Check(D3D11CreateDeviceAndSwapChain(0, 1, 0, 0x20, 0, 0, 7, &desc,
                out _chain, out _device, out _, out _context), "create hardware device and swap chain");
            AdapterName = ReadAdapter();
            uint quality;
            if (((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, int>)Slot(_device, 30))
                    (_device, Bgra8, 4, &quality) >= 0 && quality > 0)
                _samples = 4;
            CreatePipeline();
            CreateTarget();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void LoadScene(TreeRenderScene scene)
    {
        Release(ref _vertexView);
        Release(ref _vertexBuffer);
        Release(ref _indexBuffer);
        Release(ref _allocationView);
        Release(ref _allocationBuffer);
        Release(ref _textureView);
        Release(ref _texture);
        fixed (TreeVertex* data = scene.Vertices)
            _vertexBuffer = Buffer((uint)(scene.Vertices.Length * sizeof(TreeVertex)), 8, data, 64, (uint)sizeof(TreeVertex));
        _vertexView = ShaderView(_vertexBuffer, scene.Vertices.Length);
        fixed (uint* data = scene.Indices)
            _indexBuffer = Buffer((uint)(scene.Indices.Length * sizeof(uint)), 2, data);
        _uploadedAllocation = (uint[])scene.InitialAllocation.Clone();
        fixed (uint* data = _uploadedAllocation)
            _allocationBuffer = Buffer((uint)(_uploadedAllocation.Length * sizeof(uint)), 8, data, 64, sizeof(uint), immutable: false);
        _allocationView = ShaderView(_allocationBuffer, _uploadedAllocation.Length);
        var desc = new TextureDescription((uint)scene.TextureWidth, (uint)scene.TextureHeight, 1, 1, Bgra8, 1, 0, 1, 8, 0, 0);
        fixed (byte* pixels = scene.Texture)
        {
            var initial = new Subresource(pixels, (uint)(scene.TextureWidth * 4));
            nint texture;
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, Subresource*, nint*, int>)Slot(_device, 5))
                (_device, &desc, &initial, &texture), "upload texture atlas");
            _texture = texture;
        }
        _textureView = ShaderView(_texture);
        TextureUploads++;
        _batches = scene.Batches;
    }

    internal void UpdateAllocation(uint[] states)
    {
        if (states.Length != _uploadedAllocation.Length) throw new ArgumentException("Tree allocation size changed.", nameof(states));
        fixed (uint* data = states)
        {
            var index = 0;
            while (index < states.Length)
            {
                if (states[index] == _uploadedAllocation[index])
                {
                    index++;
                    continue;
                }

                var start = index;
                do
                {
                    _uploadedAllocation[index] = states[index];
                    index++;
                } while (index < states.Length && states[index] != _uploadedAllocation[index]);

                var box = new BufferRange((uint)(start * sizeof(uint)), 0, 0, (uint)(index * sizeof(uint)), 1, 1);
                ((delegate* unmanaged[Stdcall]<nint, nint, uint, BufferRange*, uint*, uint, uint, void>)Slot(_context, 48))
                    (_context, _allocationBuffer, 0, &box, data + start, 0, 0);
                BufferUpdates++;
            }
        }
    }

    public void Resize(int width, int height)
    {
        if (width <= 0 || height <= 0 || (width == _width && height == _height)) return;
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)Slot(_context, 33))(_context, 0, null, 0);
        Release(ref _target);
        Release(ref _multisampledColor);
        Release(ref _backBuffer);
        Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, uint, uint, int>)Slot(_chain, 13))
            (_chain, 0, (uint)width, (uint)height, 0, 0), "resize swap chain");
        (_width, _height) = (width, height);
        CreateTarget();
    }

    public TreeRenderStatistics Render(TreeCamera camera) => Render(camera, false);

    internal byte[]? CapturedPixels { get; private set; }
    internal (uint PresentCount, long Qpc)? PresentationSample()
    {
        FrameStatistics stats;
        var result = ((delegate* unmanaged[Stdcall]<nint, FrameStatistics*, int>)Slot(_chain, 16))(_chain, &stats);
        return result == 0 && stats.Qpc > 0 ? (stats.PresentCount, stats.Qpc) : null;
    }

    internal TreeRenderStatistics Render(TreeCamera camera, bool capture)
        => Render(camera, null, [], [], capture);

    internal TreeRenderStatistics Render(TreeCamera camera, TreeHover? hover, Vector4[] route, Vector4[] search, bool capture)
    {
        var start = Stopwatch.GetTimestamp();
        var target = _target;
        var viewport = new Viewport(0, 0, _width, _height, 0, 1);
        var background = new Vector4(7 / 255f, 12 / 255f, 19 / 255f, 1);
        ((delegate* unmanaged[Stdcall]<nint, uint, Viewport*, void>)Slot(_context, 44))(_context, 1, &viewport);
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)Slot(_context, 33))(_context, 1, &target, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, Vector4*, void>)Slot(_context, 50))(_context, target, &background);

        var cameraConstants = new FrameConstants(
            new(2 * camera.Zoom / _width, -2 * camera.Zoom / _height,
                2 * camera.Offset.X / _width - 1, 1 - 2 * camera.Offset.Y / _height),
            hover is { } h ? new(h.Position, h.Radius, Math.Max(h.Stroke, 1.25f / camera.Zoom)) : default,
            new(Math.Max(48, 2.0f / camera.Zoom), 0, 0, 0));
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, FrameConstants*, uint, uint, void>)Slot(_context, 48))
            (_context, _cameraBuffer, 0, 0, &cameraConstants, 0, 0);
        BufferUpdates++;
        var cameraBuffer = _cameraBuffer;
        nint* vertexViews = stackalloc nint[2] { _vertexView, _allocationView };
        var textureView = _textureView;
        var sampler = _sampler;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 7))(_context, 0, 1, &cameraBuffer);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 25))(_context, 0, 2, vertexViews);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 8))(_context, 0, 1, &textureView);
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 10))(_context, 0, 1, &sampler);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 11))(_context, _vertexShader, 0, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 9))(_context, _pixelShader, 0, 0);
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, void>)Slot(_context, 19))(_context, _indexBuffer, 42, 0);
        ((delegate* unmanaged[Stdcall]<nint, uint, void>)Slot(_context, 24))(_context, 4);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 35))(_context, _blend, 0, uint.MaxValue);
        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Slot(_context, 43))(_context, _rasterizer);

        var visible = new WorldBounds(camera.ScreenToWorld(Vector2.Zero), camera.ScreenToWorld(new Vector2(_width, _height)));
        var drawCalls = 0;
        var indices = 0;
        var first = 0;
        var count = 0;
        foreach (var batch in _batches)
        {
            if (!visible.Intersects(batch.Bounds)) continue;
            if (count != 0 && first + count != batch.FirstIndex)
            {
                Draw(first, count);
                count = 0;
            }
            if (count == 0) first = batch.FirstIndex;
            count += batch.IndexCount;
        }
        if (count != 0) Draw(first, count);

        if (route.Length > 0)
        {
            UploadOverlay(route, ref _uploadedRoute, ref _routeCapacity, ref _routeBuffer, ref _routeView);
            var routeView = _routeView;
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 25))(_context, 2, 1, &routeView);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 11))(_context, _routeVertexShader, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 9))(_context, _routePixelShader, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)Slot(_context, 13))(_context, (uint)(route.Length * 6), 0);
            drawCalls++;
        }

        if (search.Length > 0)
        {
            UploadOverlay(search, ref _uploadedSearch, ref _searchCapacity, ref _searchBuffer, ref _searchView);
            var searchView = _searchView;
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 25))(_context, 3, 1, &searchView);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 11))(_context, _searchVertexShader, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 9))(_context, _searchPixelShader, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)Slot(_context, 13))(_context, (uint)(search.Length * 3), 0);
            drawCalls++;
        }

        if (hover is not null)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 16))(_context, 0, 1, &cameraBuffer);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 11))(_context, _hoverVertexShader, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 9))(_context, _hoverPixelShader, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, void>)Slot(_context, 13))(_context, 3, 0);
            drawCalls++;
        }

        var cpuTime = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (_multisampledColor != 0)
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, uint, uint, void>)Slot(_context, 57))
                (_context, _backBuffer, 0, _multisampledColor, 0, Bgra8);
        if (capture) CapturedPixels = CaptureBackBuffer();
        var present = ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(_chain, 8))(_chain, 1, 0);
        Check(present, "present swap chain");
        return new(drawCalls, indices, present == 0, cpuTime);

        void Draw(int index, int length)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, int, void>)Slot(_context, 12))(_context, (uint)length, (uint)index, 0);
            drawCalls++;
            indices += length;
        }
    }

    private void UploadOverlay(Vector4[] values, ref Vector4[]? uploaded, ref int capacity, ref nint buffer, ref nint view)
    {
        if (ReferenceEquals(uploaded, values)) return;
        if (values.Length > capacity)
        {
            Release(ref view);
            Release(ref buffer);
            capacity = Math.Max(values.Length, Math.Max(128, capacity * 2));
            buffer = Buffer((uint)(capacity * sizeof(Vector4)), 8, null, 64, (uint)sizeof(Vector4));
            view = ShaderView(buffer, capacity);
        }
        var box = new BufferRange(0, 0, 0, (uint)(values.Length * sizeof(Vector4)), 1, 1);
        fixed (Vector4* data = values)
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, BufferRange*, Vector4*, uint, uint, void>)Slot(_context, 48))
                (_context, buffer, 0, &box, data, 0, 0);
        uploaded = values;
        BufferUpdates++;
    }

    private string? ReadAdapter()
    {
        var dxgiDeviceId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        nint device = 0, adapter = 0;
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(_device, 0))(_device, &dxgiDeviceId, &device) < 0)
                return null;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(device, 7))(device, &adapter) < 0) return null;
            // DXGI_ADAPTER_DESC starts with 128 UTF-16 characters. Remaining x64 fields are not used.
            byte* description = stackalloc byte[304];
            return ((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(adapter, 8))(adapter, description) < 0
                ? null : Marshal.PtrToStringUni((nint)description, 128)?.TrimEnd('\0', ' ');
        }
        finally
        {
            Release(ref adapter);
            Release(ref device);
        }
    }

    private byte[] CaptureBackBuffer()
    {
        nint staging = 0;
        try
        {
            var desc = new TextureDescription((uint)_width, (uint)_height, 1, 1, Bgra8, 1, 0, 3, 0, 0x20000, 0);
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, Subresource*, nint*, int>)Slot(_device, 5))
                (_device, &desc, null, &staging), "create screenshot staging texture");
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(_context, 47))(_context, staging, _backBuffer);
            Subresource mapped;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Subresource*, int>)Slot(_context, 14))
                (_context, staging, 0, 1, 0, &mapped), "map screenshot");
            try
            {
                var stride = _width * 4;
                var pixels = new byte[stride * _height];
                for (var row = 0; row < _height; row++)
                    Marshal.Copy((nint)((byte*)mapped.Data + row * mapped.Pitch), pixels, row * stride, stride);
                return pixels;
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(_context, 15))(_context, staging, 0); }
        }
        finally
        {
            Release(ref staging);
        }
    }

    private void CreateTarget()
    {
        var id = Texture2DId;
        nint backBuffer;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)Slot(_chain, 9))
            (_chain, 0, &id, &backBuffer), "get swap chain buffer");
        _backBuffer = backBuffer;
        if (_samples > 1)
        {
            var desc = new TextureDescription((uint)_width, (uint)_height, 1, 1, Bgra8, _samples, 0, 0, 0x20, 0, 0);
            nint texture;
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, Subresource*, nint*, int>)Slot(_device, 5))
                (_device, &desc, null, &texture), "create multisampled color target");
            _multisampledColor = texture;
        }
        nint target;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_device, 9))
            (_device, _multisampledColor != 0 ? _multisampledColor : backBuffer, 0, &target), "create render target");
        _target = target;
    }

    private void CreatePipeline()
    {
        _vertexShader = Shader(12, "VSMain", "vs_5_0");
        _pixelShader = Shader(15, "PSMain", "ps_5_0");
        _hoverVertexShader = Shader(12, "VSHover", "vs_5_0");
        _hoverPixelShader = Shader(15, "PSHover", "ps_5_0");
        _routeVertexShader = Shader(12, "VSRoute", "vs_5_0");
        _routePixelShader = Shader(15, "PSRoute", "ps_5_0");
        _searchVertexShader = Shader(12, "VSSearch", "vs_5_0");
        _searchPixelShader = Shader(15, "PSSearch", "ps_5_0");
        _cameraBuffer = Buffer((uint)sizeof(FrameConstants), 4, null);
        nint state;
        var sampler = new SamplerDescription(0x15, 3, 3, 3, 0, 1, 1, default, 0, float.MaxValue);
        Check(((delegate* unmanaged[Stdcall]<nint, SamplerDescription*, nint*, int>)Slot(_device, 23))
            (_device, &sampler, &state), "create linear sampler");
        _sampler = state;
        var blend = new BlendDescription { Target = new(1, 2, 6, 1, 2, 6, 1, 15) };
        Check(((delegate* unmanaged[Stdcall]<nint, BlendDescription*, nint*, int>)Slot(_device, 20))
            (_device, &blend, &state), "create premultiplied blending state");
        _blend = state;
        var rasterizer = new RasterizerDescription(3, 1, 0, 0, 0, 0, 1, 0, _samples > 1 ? 1 : 0, 0);
        Check(((delegate* unmanaged[Stdcall]<nint, RasterizerDescription*, nint*, int>)Slot(_device, 22))
            (_device, &rasterizer, &state), "create rasterizer state");
        _rasterizer = state;
    }

    private nint Shader(int slot, string entry, string profile)
    {
        var text = Encoding.UTF8.GetBytes(Hlsl);
        nint code = 0, errors = 0;
        try
        {
            fixed (byte* bytes = text)
            {
                var result = D3DCompile(bytes, (nuint)text.Length, 0, 0, 0, entry, profile, 1u << 15, 0, out code, out errors);
                if (result < 0 && errors != 0)
                    throw new InvalidOperationException(Marshal.PtrToStringAnsi((nint)BlobData(errors)));
                Check(result, "compile " + entry);
            }
            var size = ((delegate* unmanaged[Stdcall]<nint, nuint>)Slot(code, 4))(code);
            nint shader;
            Check(((delegate* unmanaged[Stdcall]<nint, void*, nuint, nint, nint*, int>)Slot(_device, slot))
                (_device, BlobData(code), size, 0, &shader), "create " + entry);
            return shader;
        }
        finally
        {
            Release(ref errors);
            Release(ref code);
        }
    }

    private nint Buffer(uint bytes, uint bind, void* data, uint misc = 0, uint stride = 0, bool immutable = true)
    {
        var desc = new BufferDescription(bytes, data is null || !immutable ? 0u : 1u, bind, 0, misc, stride);
        var initial = new Subresource(data, 0);
        nint buffer;
        Check(((delegate* unmanaged[Stdcall]<nint, BufferDescription*, Subresource*, nint*, int>)Slot(_device, 3))
            (_device, &desc, data is null ? null : &initial, &buffer), "create GPU buffer");
        return buffer;
    }

    private nint ShaderView(nint resource, int elements = 0)
    {
        var desc = new ViewDescription(0, 1, 0, (uint)elements, 0, 0);
        nint view;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, ViewDescription*, nint*, int>)Slot(_device, 7))
            (_device, resource, elements == 0 ? null : &desc, &view), "create shader resource view");
        return view;
    }

    public void Dispose()
    {
        if (_context != 0) ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_context, 110))(_context);
        Release(ref _target);
        Release(ref _multisampledColor);
        Release(ref _backBuffer);
        Release(ref _textureView);
        Release(ref _texture);
        Release(ref _vertexView);
        Release(ref _vertexBuffer);
        Release(ref _indexBuffer);
        Release(ref _allocationView);
        Release(ref _allocationBuffer);
        Release(ref _cameraBuffer);
        Release(ref _vertexShader);
        Release(ref _pixelShader);
        Release(ref _hoverVertexShader);
        Release(ref _hoverPixelShader);
        Release(ref _routeVertexShader);
        Release(ref _routePixelShader);
        Release(ref _routeView);
        Release(ref _routeBuffer);
        Release(ref _searchVertexShader);
        Release(ref _searchPixelShader);
        Release(ref _searchView);
        Release(ref _searchBuffer);
        Release(ref _sampler);
        Release(ref _blend);
        Release(ref _rasterizer);
        Release(ref _chain);
        Release(ref _context);
        Release(ref _device);
    }

    private static void* Slot(nint instance, int index) => (*(void***)instance)[index];
    private static void* BlobData(nint blob) => ((delegate* unmanaged[Stdcall]<nint, void*>)Slot(blob, 3))(blob);
    private static void Release(ref nint value)
    {
        if (value != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(value, 2))(value);
        value = 0;
    }

    private static void Check(int result, string operation)
    {
        if (result < 0) throw new COMException($"D3D11 {operation} failed (0x{result:X8}).", result);
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDeviceAndSwapChain(nint adapter, uint type, nint software, uint flags,
        nint levels, uint levelCount, uint sdk, SwapChainDescription* description,
        out nint chain, out nint device, out uint featureLevel, out nint context);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte* bytes, nuint length, nint filename, nint defines, nint includes,
        string entry, string profile, uint flags, uint flags2, out nint code, out nint errors);

    [StructLayout(LayoutKind.Sequential)]
    private struct SwapChainDescription
    {
        public uint Width, Height, RefreshNumerator, RefreshDenominator, Format, Scanline, Scaling;
        public uint SampleCount, SampleQuality, Usage, BufferCount;
        public nint Window;
        public int Windowed, SwapEffect;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BufferDescription(uint Bytes, uint Usage, uint Bind, uint Cpu, uint Misc, uint Stride);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct TextureDescription(uint Width, uint Height, uint Mips, uint ArraySize,
        uint Format, uint Samples, uint Quality, uint Usage, uint Bind, uint Cpu, uint Misc);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ViewDescription(uint Format, uint Type, uint First, uint Count, uint Unused1, uint Unused2);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Viewport(float X, float Y, float Width, float Height, float MinDepth, float MaxDepth);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FrameConstants(Vector4 Camera, Vector4 Hover, Vector4 Route);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BufferRange(uint Left, uint Top, uint Front, uint Right, uint Bottom, uint Back);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FrameStatistics(uint PresentCount, uint PresentRefreshCount, uint SyncRefreshCount,
        long Qpc, long GpuTime);
    [StructLayout(LayoutKind.Sequential)]
    private struct Subresource(void* data, uint pitch)
    {
        public void* Data = data;
        public uint Pitch = pitch, SlicePitch = 0;
    }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SamplerDescription(uint Filter, uint U, uint V, uint W, float Bias,
        uint Anisotropy, uint Comparison, Vector4 Border, float MinLod, float MaxLod);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RasterizerDescription(uint Fill, uint Cull, int FrontCCW, int DepthBias,
        float DepthBiasClamp, float SlopeBias, int DepthClip, int Scissor, int Multisample, int Antialias);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct BlendTarget(int Enabled, uint Src, uint Dest, uint Op, uint SrcAlpha, uint DestAlpha,
        uint AlphaOp, uint WriteMask);
    [StructLayout(LayoutKind.Sequential)]
    private struct BlendDescription
    {
        public int AlphaToCoverage, IndependentBlend;
        public BlendTarget Target;
        public fixed uint OtherTargets[56];
    }

    private const string Hlsl = """
        struct Vertex { float2 position; float2 uv; float2 local; float4 color; uint slot; uint other; uint state; };
        struct Pixel { float4 position : SV_Position; float2 uv : TEXCOORD0; float2 local : TEXCOORD1; float4 color : COLOR0; };
        cbuffer Camera : register(b0) { float4 transform; float4 hover; float4 routeStyle; };
        StructuredBuffer<Vertex> vertices : register(t0);
        StructuredBuffer<uint> allocations : register(t1);
        StructuredBuffer<float4> routeSegments : register(t2);
        StructuredBuffer<float4> searchRings : register(t3);
        Texture2D atlas : register(t0);
        SamplerState linearClamp : register(s0);

        Pixel VSMain(uint id : SV_VertexID)
        {
            Vertex v = vertices[id];
            Pixel p;
            p.position = float4(v.position * transform.xy + transform.zw, 0, 1);
            bool inverse = (v.state & 0x80000000) != 0;
            if ((v.slot != 0 && ((allocations[v.slot] == (v.state & 0x7fffffff)) == inverse)) ||
                (v.other != 0 && allocations[v.other] != v.state))
                p.position = float4(2, 2, 0, 1);
            p.uv = v.uv;
            p.local = v.local;
            p.color = v.color;
            return p;
        }

        float4 PSMain(Pixel p) : SV_Target
        {
            float d = length(p.local);
            float mask = saturate((1 - d) / max(fwidth(d), 0.0001) + 0.5);
            return atlas.Sample(linearClamp, p.uv) * p.color * mask;
        }

        struct HoverPixel { float4 position : SV_Position; float2 distance : TEXCOORD0; };

        HoverPixel VSHover(uint id : SV_VertexID)
        {
            float2 corner = id == 0 ? float2(-1, -1) : id == 1 ? float2(3, -1) : float2(-1, 3);
            HoverPixel output;
            output.distance = corner * (hover.z + hover.w * 1.5);
            output.position = float4((hover.xy + output.distance) * transform.xy + transform.zw, 0, 1);
            return output;
        }

        float4 PSHover(HoverPixel p) : SV_Target
        {
            float radial = length(p.distance);
            float coverage = saturate((hover.w * 0.5 - abs(radial - hover.z)) / max(fwidth(radial), 0.0001) + 0.5);
            return float4(242.0 / 255, 230.0 / 255, 211.0 / 255, 1) * coverage;
        }

        struct RoutePixel { float4 position : SV_Position; float side : TEXCOORD0; };

        RoutePixel VSRoute(uint id : SV_VertexID)
        {
            float4 segment = routeSegments[id / 6];
            float2 direction = normalize(segment.zw - segment.xy);
            float2 normal = float2(-direction.y, direction.x);
            uint corner = id % 6;
            bool end = corner == 1 || corner == 2 || corner == 4;
            float side = (corner == 0 || corner == 1 || corner == 3) ? -1 : 1;
            float width = routeStyle.x;
            float2 worldPosition = (end ? segment.zw : segment.xy) + (end ? 1 : -1) * direction * width * 0.35
                + normal * side * width * 0.75;
            RoutePixel output;
            output.position = float4(worldPosition * transform.xy + transform.zw, 0, 1);
            output.side = side;
            return output;
        }

        float4 PSRoute(RoutePixel p) : SV_Target
        {
            float alpha = saturate((0.67 - abs(p.side)) / max(fwidth(p.side), 0.0001) + 0.5);
            return float4(1, 0.78, 0.30, 1) * alpha;
        }

        HoverPixel VSSearch(uint id : SV_VertexID)
        {
            float4 ring = searchRings[id / 3];
            uint cornerId = id % 3;
            float2 corner = cornerId == 0 ? float2(-1, -1) : cornerId == 1 ? float2(3, -1) : float2(-1, 3);
            HoverPixel output;
            output.distance = corner;
            output.position = float4((ring.xy + corner * (ring.z + ring.w)) * transform.xy + transform.zw, 0, 1);
            return output;
        }

        float4 PSSearch(HoverPixel p) : SV_Target
        {
            float radial = length(p.distance);
            float pixel = max(fwidth(radial), 0.0001);
            float alpha = saturate((max(0.07, pixel * 0.75) - abs(radial - 0.80)) / pixel + 0.5);
            return float4(83.0 / 255, 225.0 / 255, 1, 1) * alpha;
        }
        """;
}
