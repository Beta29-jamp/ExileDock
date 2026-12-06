using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ExileCore.Core;

namespace ExileCore.App.Hub.Gpu;

internal sealed class GpuTreeHost : HwndHost
{
    internal const int BenchmarkMouseMessage = 1 << 16;
    private readonly object _gate = new();
    private readonly TreeRenderScene _scene;
    private readonly bool _benchmark;
    private TreeCamera _camera;
    private TreeHover? _hover;
    private Vector4[] _route = [];
    private Vector4[] _search = [];
    private int _presentedRouteSegments;
    private int _presentedSearchRings;
    private uint[]? _pendingAllocation;
    private HwndSource? _source;
    private int _width, _height;
    private bool _visible, _dirty, _stopping;
    private long _acceptedFrames;
    private volatile bool _diagnosticsEnabled;
    private readonly Queue<double> _displayIntervals = new();
    private (uint Count, long Qpc)? _lastDisplay;
    private long _lastPresent;
    private DiagnosticCounters _diagnostics;
    private Vector2? _drag;
    private Vector2 _dragOrigin;
    private bool _trackingMouse;
    private bool _panning;
    private float _minimumZoom = 0.0001f, _maximumZoom = 0.5f;
    private readonly TaskCompletionSource<bool> _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<BenchmarkResult> _benchmarkResult = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal sealed record BenchmarkResult(int AcceptedFrames, double Seconds, double MedianMs, double P95Ms,
        double P99Ms, double CpuP95Ms, int MaximumDrawCalls, int MinimumIndices, int MaximumIndices,
        int DisplayIntervals, double DisplayMedianMs, double DisplayP95Ms, double DisplayP99Ms);
    public Task FirstFrame => _firstFrame.Task;
    public Task<BenchmarkResult> Benchmark => _benchmarkResult.Task;
    public long AcceptedFrames => Interlocked.Read(ref _acceptedFrames);
    internal int PresentedRouteSegments => Volatile.Read(ref _presentedRouteSegments);
    internal int PresentedSearchRings => Volatile.Read(ref _presentedSearchRings);
    public (double DeviceMs, double UploadMs) Initialization { get; private set; }
    public (byte[] Pixels, int Width, int Height)? Screenshot { get; private set; }
    public (byte[] Pixels, int Width, int Height)? Closeup { get; private set; }
    public event Action<Exception>? RenderingFailed;
    public event Action<Vector2?>? PointerMoved;
    public event Action<Vector2, bool>? NodeClicked;
    public event Action? DiagnosticsRequested;
    internal TreeCamera Camera { get { lock (_gate) return _camera; } }
    internal bool DiagnosticsEnabled { get => _diagnosticsEnabled; set => _diagnosticsEnabled = value; }

    internal readonly record struct DiagnosticCounters(string? Adapter, int DrawCalls, int Updates, int Uploads, int SceneLoads);
    internal (DiagnosticCounters Counters, double[] Intervals) Diagnostics()
    {
        lock (_gate)
            return (_diagnostics, _lastPresent != 0 && Stopwatch.GetElapsedTime(_lastPresent).TotalSeconds < 1
                ? _displayIntervals.ToArray() : []);
    }

    public GpuTreeHost(TreeRenderScene scene, TreeCamera camera, bool benchmark = false)
    {
        _scene = scene;
        _camera = camera;
        _benchmark = benchmark;
        IsVisibleChanged += (_, _) => RefreshSurface();
        Loaded += (_, _) => AttachWheelHook();
        Unloaded += (_, _) => DetachWheelHook();
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        const uint style = 0x40000000 | 0x10000000 | 0x04000000 | 0x0100; // child, visible, clip siblings, SS_NOTIFY
        var window = CreateWindowExW(0, "STATIC", "", style, 0, 0, 1, 1, hwndParent.Handle, 0, 0, 0);
        if (window == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        lock (_gate)
        {
            _visible = IsVisible;
            _dirty = true;
        }
        var thread = new Thread(() => RenderLoop(window)) { IsBackground = true, Name = "Passive tree D3D11" };
        thread.Start();
        return new(this, window);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _ = StopAsync();
        DetachWheelHook();
        DestroyWindow(hwnd.Handle);
    }

    internal Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            Monitor.Pulse(_gate);
        }
        return _stopped.Task;
    }

    public void SetCamera(TreeCamera cameraInDips)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        lock (_gate)
        {
            _camera = new(cameraInDips.Zoom * (float)dpi.DpiScaleX,
                cameraInDips.Offset * new Vector2((float)dpi.DpiScaleX, (float)dpi.DpiScaleY));
            _minimumZoom = Math.Max(0.0001f, cameraInDips.Zoom / 4) * (float)dpi.DpiScaleX;
            _maximumZoom = 0.35f * (float)dpi.DpiScaleX;
            Wake();
        }
    }

    public void ZoomBy(float factor)
    {
        lock (_gate)
        {
            _camera = _camera.AtZoom(Math.Clamp(_camera.Zoom * factor, _minimumZoom, _maximumZoom),
                new Vector2(_width / 2f, _height / 2f));
            Wake();
        }
    }

    internal Vector2 WorldToDips(Vector2 position)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        return Camera.WorldToScreen(position) / new Vector2((float)dpi.DpiScaleX, (float)dpi.DpiScaleY);
    }

    internal void ShowHover(TreeHover? hover, Vector4[] route)
    {
        lock (_gate)
        {
            if (_hover == hover && ReferenceEquals(_route, route)) return;
            _hover = hover;
            _route = route;
            Wake();
        }
    }

    internal void SetSearch(Vector4[] rings)
    {
        lock (_gate)
        {
            _search = rings;
            Wake();
        }
    }

    internal void SetAllocation(IReadOnlyCollection<int> allocated, HashSet<int> available, string? className,
        string? ascendancy, IReadOnlyDictionary<int, AttributeChoice>? attributes)
    {
        var allocatedIds = allocated as HashSet<int> ?? allocated.ToHashSet();
        var state = new uint[_scene.AllocationNodes.Length];
        for (var i = 1; i < state.Length; i++)
        {
            var id = _scene.AllocationNodes[i];
            var node = id < -1 ? id - int.MinValue : id;
            var allocation = allocatedIds.Contains(node) ? 2u : available.Contains(node) ? 1u : 0u;
            state[i] = id < -1 ? allocation + 3 * (uint)(attributes?.GetValueOrDefault(node) ?? 0) : allocation;
        }
        state[^1] = TreeSceneBuilder.SelectPortrait(_scene.Portraits, className, ascendancy);
        lock (_gate)
        {
            _pendingAllocation = state;
            Wake();
        }
    }

    private void AttachWheelHook()
    {
        var source = PresentationSource.FromVisual(this) as HwndSource;
        if (_source == source) return;
        DetachWheelHook();
        _source = source;
        _source?.AddHook(ParentWheel);
    }

    private void DetachWheelHook()
    {
        _source?.RemoveHook(ParentWheel);
        _source = null;
    }

    private nint ParentWheel(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (IsVisible && message is 0x0100 or 0x0104 && wParam == 0x79)
        {
            DiagnosticsRequested?.Invoke();
            handled = true;
            return 0;
        }
        if (message != 0x020A || !IsVisible || Handle == 0 || !TryWheelPoint(Handle, lParam, out var point))
            return 0;
        ApplyWheel(point, wParam);
        handled = true;
        return 0;
    }

    private static bool TryWheelPoint(nint window, nint lParam, out Vector2 point)
    {
        var cursor = ClientPoint(lParam);
        var native = new NativePoint((int)cursor.X, (int)cursor.Y);
        if (ScreenToClient(window, ref native) && GetClientRect(window, out var bounds) &&
            native.X >= 0 && native.Y >= 0 && native.X < bounds.Right && native.Y < bounds.Bottom)
        {
            point = new(native.X, native.Y);
            return true;
        }
        point = default;
        return false;
    }

    private void ApplyWheel(Vector2 point, nint wParam)
    {
        var wheel = (short)((long)wParam >> 16);
        lock (_gate)
        {
            var zoom = Math.Clamp(_camera.Zoom * MathF.Pow(1.2f, wheel / 120f), _minimumZoom, _maximumZoom);
            _camera = _camera.AtZoom(zoom, point);
            Wake();
        }
        PointerMoved?.Invoke(Camera.ScreenToWorld(point));
    }

    private void RefreshSurface()
    {
        lock (_gate)
        {
            _visible = IsVisible;
            Wake();
        }
    }

    private void Wake()
    {
        _dirty = true;
        Monitor.Pulse(_gate);
    }

    protected override nint WndProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x0100 or 0x0104 when wParam == 0x79: // F10
                DiagnosticsRequested?.Invoke();
                handled = true;
                return 0;
            case 0x0084: // WM_NCHITTEST
                handled = true;
                return 1; // HTCLIENT
            case 0x0020: // WM_SETCURSOR
                SetCursor(LoadCursorW(0, 32649)); // IDC_HAND
                handled = true;
                return 1;
            case 0x0005: // WM_SIZE
                if (GetClientRect(hwnd, out var client))
                {
                    lock (_gate)
                    {
                        _width = client.Right;
                        _height = client.Bottom;
                        Wake();
                    }
                }
                break;
            case 0x0014: // WM_ERASEBKGND
                handled = true;
                return 1;
            case 0x0201: // WM_LBUTTONDOWN
                _drag = ClientPoint(lParam);
                _dragOrigin = _drag.Value;
                _panning = false;
                SetFocus(hwnd);
                SetCapture(hwnd);
                handled = true;
                return 0;
            case 0x0202: // WM_LBUTTONUP
                var clicked = _drag is not null && !_panning;
                _drag = null;
                _panning = false;
                ReleaseCapture();
                var world = Camera.ScreenToWorld(ClientPoint(lParam));
                if (clicked) NodeClicked?.Invoke(world, false);
                PointerMoved?.Invoke(world);
                handled = true;
                return 0;
            case 0x0205: // WM_RBUTTONUP
                NodeClicked?.Invoke(Camera.ScreenToWorld(ClientPoint(lParam)), true);
                handled = true;
                return 0;
            case 0x0215: // WM_CAPTURECHANGED
                _drag = null;
                _panning = false;
                break;
            case 0x0200: // WM_MOUSEMOVE
                if (_benchmark && (wParam & BenchmarkMouseMessage) == 0) break;
                var current = ClientPoint(lParam);
                if (!_trackingMouse && !_benchmark)
                {
                    var tracking = new MouseTracking((uint)Marshal.SizeOf<MouseTracking>(), 2, hwnd, 0);
                    _trackingMouse = TrackMouseEvent(ref tracking);
                }
                if (_drag is { } previous && ((long)wParam & 1) != 0 &&
                    (_panning || Vector2.DistanceSquared(current, _dragOrigin) >= 16))
                {
                    if (!_panning) PointerMoved?.Invoke(null);
                    _panning = true;
                    lock (_gate)
                    {
                        _camera = _camera with { Offset = _camera.Offset + current - previous };
                        Wake();
                    }
                    _drag = current;
                }
                else if (!_panning)
                    PointerMoved?.Invoke(Camera.ScreenToWorld(current));
                handled = true;
                return 0;
            case 0x02A3: // WM_MOUSELEAVE
                if (_benchmark && (wParam & BenchmarkMouseMessage) == 0) break;
                _trackingMouse = false;
                PointerMoved?.Invoke(null);
                break;
            case 0x020A when TryWheelPoint(hwnd, lParam, out var point): // WM_MOUSEWHEEL
                ApplyWheel(point, wParam);
                handled = true;
                return 0;
        }
        return base.WndProc(hwnd, message, wParam, lParam, ref handled);
    }

    private void RenderLoop(nint window)
    {
        D3D11TreeRenderer? renderer = null;
        try
        {
            while (true)
            {
                int width, height;
                TreeCamera camera;
                TreeHover? hover;
                Vector4[] route;
                Vector4[] search;
                uint[]? allocation;
                lock (_gate)
                {
                    while (!_stopping && (!_dirty || !_visible || _width <= 0 || _height <= 0)) Monitor.Wait(_gate);
                    if (_stopping) break;
                    (width, height, camera) = (_width, _height, _camera);
                    hover = _hover;
                    route = _route;
                    search = _search;
                    allocation = _pendingAllocation;
                    _pendingAllocation = null;
                    _dirty = false;
                }
                if (renderer is null)
                {
                    var clock = Stopwatch.StartNew();
                    renderer = new(window, width, height);
                    var initialized = clock.Elapsed.TotalMilliseconds;
                    renderer.LoadScene(_scene);
                    Initialization = (initialized, clock.Elapsed.TotalMilliseconds - initialized);
                    AppPaths.Log($"D3D11 tree: device={Initialization.DeviceMs:F1}ms, upload={Initialization.UploadMs:F1}ms, " +
                        $"sprites={_scene.Sprites}, connectors={_scene.Connectors}, vertices={_scene.Vertices.Length}, indices={_scene.Indices.Length}");
                }
                renderer.Resize(width, height);
                if (allocation is not null) renderer.UpdateAllocation(allocation);
                var stats = renderer.Render(camera, hover, route, search, _benchmark && Screenshot is null);
                if (!stats.PresentAccepted) continue;
                var display = _diagnosticsEnabled ? renderer.PresentationSample() : null;
                lock (_gate)
                {
                    _diagnostics = new(renderer.AdapterName, stats.DrawCalls, renderer.BufferUpdates, renderer.TextureUploads, 1);
                    _lastPresent = Stopwatch.GetTimestamp();
                    if (display is { } current && _lastDisplay is { } previous && current.PresentCount == previous.Count + 1
                        && current.Qpc > previous.Qpc)
                    {
                        var ms = Stopwatch.GetElapsedTime(previous.Qpc, current.Qpc).TotalMilliseconds;
                        if (ms < 250)
                        {
                            if (_displayIntervals.Count == 120) _displayIntervals.Dequeue();
                            _displayIntervals.Enqueue(ms);
                        }
                        else _displayIntervals.Clear();
                    }
                    _lastDisplay = display;
                }
                Volatile.Write(ref _presentedRouteSegments, route.Length);
                Volatile.Write(ref _presentedSearchRings, search.Length);
                Interlocked.Increment(ref _acceptedFrames);
                if (_benchmark && Screenshot is null && renderer.CapturedPixels is { } pixels)
                    Screenshot = (pixels, width, height);
                if (_firstFrame.TrySetResult(true) && _benchmark)
                    _benchmarkResult.TrySetResult(Measure(renderer, camera, width, height));
            }
            _firstFrame.TrySetCanceled();
            _benchmarkResult.TrySetCanceled();
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_stopping) return;
            }
            _firstFrame.TrySetException(ex);
            _benchmarkResult.TrySetException(ex);
            AppPaths.Log("D3D11 tree: " + ex);
            Dispatcher.BeginInvoke(() => RenderingFailed?.Invoke(ex));
        }
        finally
        {
            renderer?.Dispose();
            _stopped.TrySetResult(true);
        }
    }

    private BenchmarkResult Measure(D3D11TreeRenderer renderer, TreeCamera initial, int width, int height)
    {
        const int samples = 150;
        var time = new List<double>(samples);
        var cpu = new List<double>(samples);
        var display = new List<double>(samples);
        (uint PresentCount, long Qpc)? lastPresentation = null;
        var calls = 0;
        var min = int.MaxValue;
        var max = 0;
        var clock = Stopwatch.StartNew();
        var center = new Vector2(width / 2f, height / 2f);
        for (var i = 0; i < samples; i++)
        {
            lock (_gate)
                if (!_visible || _stopping) break;
            var phase = i / (samples - 1f) * MathF.Tau;
            var camera = initial.AtZoom(initial.Zoom * (1 + 7 * MathF.Pow(MathF.Sin(phase / 2), 2)), center);
            camera = camera with { Offset = camera.Offset + new Vector2(MathF.Sin(phase) * width * 0.2f, 0) };
            var start = Stopwatch.GetTimestamp();
            var stats = renderer.Render(camera);
            if (!stats.PresentAccepted) continue;
            Interlocked.Increment(ref _acceptedFrames);
            time.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            cpu.Add(stats.CpuMilliseconds);
            var presented = renderer.PresentationSample();
            if (presented is { } current && lastPresentation is { } previous &&
                current.PresentCount == previous.PresentCount + 1 && current.Qpc > previous.Qpc)
                display.Add(Stopwatch.GetElapsedTime(previous.Qpc, current.Qpc).TotalMilliseconds);
            lastPresentation = presented;
            calls = Math.Max(stats.DrawCalls, calls);
            min = Math.Min(stats.Indices, min);
            max = Math.Max(stats.Indices, max);
        }
        time.Sort();
        cpu.Sort();
        display.Sort();
        static double Quantile(List<double> values, double q) =>
            values.Count > 0 ? values[Math.Min(values.Count - 1, (int)Math.Ceiling(q * values.Count) - 1)] : double.NaN;
        var elapsed = clock.Elapsed.TotalSeconds;
        renderer.Render(initial.AtZoom(initial.Zoom * 8, center), true);
        if (renderer.CapturedPixels is { } pixels) Closeup = (pixels, width, height);
        renderer.Render(initial);
        return new(time.Count, elapsed, Quantile(time, 0.5), Quantile(time, 0.95),
            Quantile(time, 0.99), Quantile(cpu, 0.95), calls, time.Count == 0 ? 0 : min, max,
            display.Count, Quantile(display, 0.5), Quantile(display, 0.95), Quantile(display, 0.99));
    }

    private static Vector2 ClientPoint(nint value) => new((short)(long)value, (short)((long)value >> 16));

    [StructLayout(LayoutKind.Sequential)]
    private record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    private record struct NativeRect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)]
    private record struct MouseTracking(uint Size, uint Flags, nint Window, uint HoverTime);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetClientRect(nint window, out NativeRect rect);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ScreenToClient(nint window, ref NativePoint point);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCapture(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetFocus(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool TrackMouseEvent(ref MouseTracking tracking);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCursor(nint cursor);
}
