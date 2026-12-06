using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;
using ExileCore.App.Hub.Gpu;

internal static class GpuPrototypeTests
{
    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var log = Path.Combine(output, "prototype-benchmark.txt");
        File.WriteAllText(log, "");
        void Record(string line)
        {
            Console.WriteLine(line);
            File.AppendAllText(log, line + Environment.NewLine);
        }

        var code = 1;
        var thread = new Thread(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                Window? window = null;
                HubTreeView? gpu = null;
                try
                {
                    var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.InitializeComponent();
                    var fixture = HubTreeService.ParseJson(File.ReadAllText(HubTreeService.BundledPath));
                    var build = HubBuildStore.NewBuild();
                    build.ClassName = "Witch";
                    build.Ascendancy = "Blood Mage";
                    build.PassiveNodes.AddRange(fixture.Edges.Take(50).SelectMany(e => new[] { e.From, e.To })
                        .Distinct().Select(id => fixture.Nodes[id].NumericId).Where(id => id > 0));

                    var wpf = new HubTreeView { ForceWpf = true };
                    wpf.SetBuild(build);
                    window = new Window { Width = 1180, Height = 800, Content = wpf, Title = "ExileDock tree prototype" };
                    window.Show();
                    // The same benchmark can be run with a language pack, to see what the Russian texts cost the tree.
                    if (Environment.GetEnvironmentVariable("EXILECORE_LANGUAGE_PACK") is { Length: > 0 })
                    {
                        ExileCore.App.Services.GameLocalization.Initialize(ExileCore.App.Services.GameLocalization.Russian);
                        Record("Language pack: " + ExileCore.App.Services.GameLocalization.Status);
                    }
                    Record($"Fixture: {fixture.Nodes.Count} node records, {fixture.Edges.Count} edge records, {build.PassiveNodes.Count} allocated.");
                    await Task.Delay(250);
                    var clock = Stopwatch.StartNew();
                    await wpf.EnsureLoadedAsync();
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    Record($"WPF load through dispatcher idle: {clock.Elapsed.TotalMilliseconds:F1} ms.");
                    if (!wpf.IsReady) throw new InvalidOperationException("WPF baseline did not load.");
                    var wpfCanvas = (HubTreeCanvas)wpf.FindName("CanvasView");
                    var anchor = new Vector2((float)wpfCanvas.ActualWidth / 2, (float)wpfCanvas.ActualHeight / 2);
                    var originalCamera = wpfCanvas.GpuCamera;
                    var world = originalCamera.ScreenToWorld(anchor);
                    var zoomed = originalCamera.AtZoom(originalCamera.Zoom * 8, anchor);
                    if (Vector2.Distance(originalCamera.WorldToScreen(world), anchor) > 0.01f ||
                        Vector2.Distance(zoomed.WorldToScreen(world), anchor) > 0.01f)
                        throw new InvalidOperationException("Camera projection or zoom-to-cursor regression.");
                    CaptureWpf(wpfCanvas, Path.Combine(output, "wpf-fit.png"));
                    wpfCanvas.SetCameraTransform(zoomed);
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    CaptureWpf(wpfCanvas, Path.Combine(output, "wpf-closeup.png"));
                    wpfCanvas.SetCameraTransform(originalCamera);
                    var intervals = new List<double>();
                    for (var i = 0; i < 150; i++)
                    {
                        var phase = i / 149f * MathF.Tau;
                        var camera = originalCamera.AtZoom(originalCamera.Zoom * (1 + 7 * MathF.Pow(MathF.Sin(phase / 2), 2)), anchor);
                        var start = Stopwatch.GetTimestamp();
                        wpfCanvas.SetCameraTransform(camera with { Offset = camera.Offset + new Vector2(MathF.Sin(phase) * anchor.X * 0.4f, 0) });
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                        intervals.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    }
                    intervals.Sort();
                    Record($"WPF camera-to-dispatcher-idle (150 requests, not frame times): median={intervals[74]:F2} ms; p95={intervals[142]:F2} ms; p99={intervals[148]:F2} ms.");

                    gpu = new HubTreeView { BenchmarkGpu = true };
                    gpu.SetBuild(build);
                    window.Content = gpu;
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    clock.Restart();
                    await gpu.EnsureLoadedAsync();
                    var host = gpu.GpuHost ?? throw new InvalidOperationException("The prototype returned to WPF. See the ExileDock log.");
                    var gpuCanvas = (HubTreeCanvas)gpu.FindName("CanvasView");
                    var stableWpfCalls = gpuCanvas.WpfRenderCalls;
                    Record($"D3D11 load through first accepted Present (tree JSON already cached): {clock.Elapsed.TotalMilliseconds:F1} ms.");
                    Record($"D3D11 stages: CPU scene={gpu.GpuScenePreparationMs:F1} ms; device/swap chain/shaders={host.Initialization.DeviceMs:F1} ms; upload={host.Initialization.UploadMs:F1} ms.");
                    var stats = await host.Benchmark.WaitAsync(TimeSpan.FromSeconds(25));
                    if (stats.AcceptedFrames < 100 || stats.MaximumIndices == 0)
                        throw new InvalidOperationException("D3D11 benchmark did not present the full workload.");
                    Record($"D3D11 Present accepted: {stats.AcceptedFrames} in {stats.Seconds:F3} s, {stats.AcceptedFrames / stats.Seconds:F2}/s.");
                    Record($"D3D11 submission + Present duration: median={stats.MedianMs:F2} ms; p95={stats.P95Ms:F2} ms; p99={stats.P99Ms:F2} ms.");
                    Record($"D3D11 CPU submit p95={stats.CpuP95Ms:F2} ms; max draw calls={stats.MaximumDrawCalls}; indices/frame={stats.MinimumIndices}–{stats.MaximumIndices}.");
                    if (stats.DisplayIntervals > 0)
                        Record($"DXGI consecutive presentation intervals ({stats.DisplayIntervals} samples): median={stats.DisplayMedianMs:F2} ms; p95={stats.DisplayP95Ms:F2} ms; p99={stats.DisplayP99Ms:F2} ms.");
                    else
                        Record("DXGI consecutive presentation intervals: N/A.");
                    CaptureGpu(host.Screenshot, Path.Combine(output, "gpu-fit.png"));
                    CaptureGpu(host.Closeup, Path.Combine(output, "gpu-closeup.png"));
                    await VerifyNativeInput(window, gpu, host, fixture);
                    var stateTimer = Stopwatch.StartNew();
                    var beforeState = host.AcceptedFrames;
                    build.ClassName = "Ranger";
                    build.Ascendancy = "Deadeye";
                    gpu.SetBuild(build);
                    await WaitForFrame(host, beforeState);
                    if (host.Diagnostics().Counters is not { Uploads: 1, SceneLoads: 1 } || gpuCanvas.WpfRenderCalls != stableWpfCalls)
                        throw new InvalidOperationException("A class update reloaded textures, rebuilt the scene or rendered WPF.");
                    Record($"Class and ascendancy change: {stateTimer.Elapsed.TotalMilliseconds:F1} ms through first accepted frame, one scene and one texture upload.");
                    var search = (System.Windows.Controls.TextBox)gpu.FindName("SearchBox");
                    var searchClock = Stopwatch.StartNew();
                    search.Text = "Life";
                    gpu.Search();
                    // The first frame figure below waits in timer ticks, so the work of the search itself is shown too.
                    var searchWork = searchClock.Elapsed.TotalMilliseconds;
                    var again = Stopwatch.StartNew();
                    gpu.Search();
                    Record($"GPU search work: first call {searchWork:F1} ms, repeated {again.Elapsed.TotalMilliseconds:F1} ms.");
                    while (host.PresentedSearchRings == 0 && searchClock.Elapsed < TimeSpan.FromSeconds(3))
                        await Task.Delay(10);
                    if (host.PresentedSearchRings == 0) throw new InvalidOperationException("GPU search did not draw any matches.");
                    Record($"GPU search: first accepted frame after {searchClock.Elapsed.TotalMilliseconds:F1} ms, {host.PresentedSearchRings} rings in one batch.");
                    var clearSearch = host.AcceptedFrames;
                    search.Text = "";
                    gpu.Search();
                    await WaitForFrame(host, clearSearch);
                    if (host.PresentedSearchRings != 0) throw new InvalidOperationException("Clearing search left rings on the GPU surface.");
                    if (((System.Windows.Controls.TextBlock)gpu.FindName("StateText")).Text != "Direct3D 11")
                        throw new InvalidOperationException("Search replaced the active backend indicator.");
                    var diagnostic = (System.Windows.Controls.Primitives.Popup)gpu.FindName("DiagnosticsPopup");
                    SendMessageW(host.Handle, 0x0100, 0x79, 0);
                    if (!diagnostic.IsOpen) throw new InvalidOperationException("F10 did not open GPU diagnostics.");
                    var adapter = host.Diagnostics().Counters.Adapter;
                    var diagnosticText = ((System.Windows.Controls.TextBlock)gpu.FindName("DiagnosticsText")).Text;
                    if (string.IsNullOrWhiteSpace(adapter) || !diagnosticText.Contains(adapter, StringComparison.Ordinal))
                        throw new InvalidOperationException("F10 did not report the actual hardware adapter.");
                    Record($"Hardware adapter: {adapter}.");
                    SendMessageW(host.Handle, 0x0100, 0x79, 0);
                    if (diagnostic.IsOpen) throw new InvalidOperationException("F10 did not close GPU diagnostics.");
                    Record("Native HWND input: client hit test, child/parent wheel, anchored zoom, drag, hover, mouse leave, allocate and deallocate passed.");
                    Record("A separate click-through popup showed node details and the GPU drew a shortest-route overlay. Both cleared on mouse leave without resizing the viewport.");
                    var beforeResize = host.AcceptedFrames;
                    window.Width += 32;
                    await WaitForFrame(host, beforeResize);
                    gpu.Visibility = Visibility.Collapsed;
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    var beforeRestore = host.AcceptedFrames;
                    gpu.Visibility = Visibility.Visible;
                    await WaitForFrame(host, beforeRestore);
                    Record("Resize and hide/show: DXGI accepted a new frame on the same host.");
                    await VerifyAttributes(gpu, host, fixture, output, Record);
                    var reset = host.AcceptedFrames;
                    var resetTimer = Stopwatch.StartNew();
                    gpu.ResetAllocation();
                    await WaitForFrame(host, reset);
                    if (gpu.Allocated.Count != 0 || build.PassiveWeaponSets.Count != 0)
                        throw new InvalidOperationException("Reset left one or more allocations.");
                    if (host.Diagnostics().Counters is not { Uploads: 1, SceneLoads: 1 } || gpuCanvas.WpfRenderCalls != stableWpfCalls)
                        throw new InvalidOperationException("Interactive operations caused a static GPU or WPF redraw.");
                    Record($"Weapon modes, reset, F10, no WPF redraw: passed. Reset presented after {resetTimer.Elapsed.TotalMilliseconds:F1} ms.");
                    Record("Cross-application screen FPS, GPU timestamp queries, and PoB2 presentation trace: N/A.");
                    code = 0;
                }
                catch (Exception ex) { Record(ex.ToString()); }
                finally
                {
                    if (gpu is not null) await gpu.StopGpuPrototypeAsync();
                    window?.Close();
                    Application.Current?.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (thread.Join(TimeSpan.FromSeconds(65))) return code;
        Record("The prototype test did not complete within 65 seconds.");
        return 1;
    }

    private static async Task VerifyNativeInput(Window window, HubTreeView view, GpuTreeHost host, HubTreeData data)
    {
        const uint hitTest = 0x0084, move = 0x0200, down = 0x0201, up = 0x0202, wheel = 0x020A, leave = 0x02A3;
        var child = host.Handle;
        var parent = new WindowInteropHelper(window).Handle;
        var point = new Vector2(600, 300);
        var screen = new NativePoint((int)point.X, (int)point.Y);
        if (!ClientToScreen(child, ref screen)) throw new InvalidOperationException("Could not locate the GPU surface.");
        var wheelPoint = Pack(screen.X, screen.Y);
        if (SendMessageW(child, hitTest, 0, wheelPoint) != 1)
            throw new InvalidOperationException("The GPU surface is transparent to Win32 mouse hit testing.");
        var initial = host.Camera;
        var world = initial.ScreenToWorld(point);
        var beforeWheel = host.AcceptedFrames;
        SendMessageW(child, wheel, WheelDelta(120), wheelPoint);
        var zoomed = host.Camera;
        if (zoomed.Zoom <= initial.Zoom || Vector2.Distance(zoomed.WorldToScreen(world), point) > 0.05f)
            throw new InvalidOperationException("Native wheel input did not zoom around the cursor.");
        await WaitForFrame(host, beforeWheel);
        SendMessageW(parent, wheel, WheelDelta(-120), wheelPoint);
        if (host.Camera.Zoom >= zoomed.Zoom || Math.Abs(host.Camera.Zoom - initial.Zoom) > 0.00001f)
            throw new InvalidOperationException("Wheel input delivered to the WPF window did not zoom out.");
        SendMessageW(child, wheel, WheelDelta(-120), wheelPoint);
        if (host.Camera.Zoom >= initial.Zoom)
            throw new InvalidOperationException("The GPU camera could not zoom out from the initial fit.");

        var startDrag = host.Camera;
        SendMessageW(child, down, 1, Pack(600, 300));
        SendMessageW(child, move, GpuTreeHost.BenchmarkMouseMessage | 1, Pack(635, 320));
        SendMessageW(child, up, 0, Pack(635, 320));
        if (Vector2.Distance(host.Camera.Offset, startDrag.Offset + new Vector2(35, 20)) > 0.05f)
            throw new InvalidOperationException("Native drag did not move the GPU camera.");

        var canvas = (HubTreeCanvas)view.FindName("CanvasView");
        host.SetCamera(canvas.GpuCamera);
        var popup = (System.Windows.Controls.Primitives.Popup)view.FindName("NodePopup");
        var title = (System.Windows.Controls.TextBlock)view.FindName("NodeTitle");
        var info = (System.Windows.Controls.TextBlock)view.FindName("NodeStats");
        var route = (System.Windows.Controls.Border)view.FindName("NodeRoute");
        SendMessageW(child, leave, GpuTreeHost.BenchmarkMouseMessage, 0);
        window.UpdateLayout();
        var viewport = SurfaceBounds(child);
        var hoverCamera = host.Camera;
        var beforeHover = host.AcceptedFrames;
        nint hoverPoint = 0;
        foreach (var node in data.Nodes.Values.Where(n => n.NumericId > 0 && !n.IsMastery &&
                     !n.IsAscendancyStart && n.ClassStartIndex.Count == 0 && n.ClassesStart.Count == 0 &&
                     n.AttributeOptions is null && string.IsNullOrEmpty(n.AscendancyId) && !string.IsNullOrWhiteSpace(n.Name)))
        {
            var position = host.Camera.WorldToScreen(new((float)node.X, (float)node.Y));
            hoverPoint = Pack((int)Math.Round(position.X), (int)Math.Round(position.Y));
            SendMessageW(child, move, GpuTreeHost.BenchmarkMouseMessage, hoverPoint);
            if (popup.IsOpen && route.Visibility == Visibility.Visible &&
                canvas.HoveredNode is { AttributeOptions: null } hovered && hovered.NumericId == node.NumericId &&
                canvas.PathLength == 2) break;
        }
        if (!popup.IsOpen || title.Text.Length == 0 || route.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Native hover did not display a passive with a shortest route.");
        await WaitForFrame(host, beforeHover);
        var timeout = Stopwatch.StartNew();
        while (host.PresentedRouteSegments == 0 && timeout.Elapsed < TimeSpan.FromSeconds(3))
            await Task.Delay(25);
        if (host.PresentedRouteSegments == 0)
            throw new InvalidOperationException($"The shortest path did not reach the D3D11 renderer. " +
                $"Popup={popup.IsOpen}, route={canvas.PathLength} nodes, {canvas.GpuRoute.Length} segments.");
        if (popup.IsHitTestVisible || (PresentationSource.FromVisual(title) as HwndSource)?.Handle is not { } popupHandle ||
            popupHandle == child || popupHandle == parent)
            throw new InvalidOperationException("The passive details are not in a separate click-through popup.");
        CheckViewport("hover");
        var beforeLeave = host.AcceptedFrames;
        SendMessageW(child, leave, GpuTreeHost.BenchmarkMouseMessage, 0);
        if (popup.IsOpen) throw new InvalidOperationException("Mouse leave did not close the passive popup.");
        await WaitForFrame(host, beforeLeave);
        // A frame already being rendered can complete after WM_MOUSELEAVE.
        // Wait for the cleared path to be presented, as with the initial hover above.
        timeout.Restart();
        while (host.PresentedRouteSegments != 0 && timeout.Elapsed < TimeSpan.FromSeconds(3))
            await Task.Delay(25);
        if (host.PresentedRouteSegments != 0) throw new InvalidOperationException("Mouse leave did not clear the GPU path.");
        CheckViewport("mouse leave");

        var original = view.Allocated.ToHashSet();
        var beforeAllocation = host.AcceptedFrames;
        SendMessageW(child, down, 1, hoverPoint);
        SendMessageW(child, up, 0, hoverPoint);
        if (Math.Abs(view.Allocated.Count - original.Count) != 1)
            throw new InvalidOperationException("A native click did not toggle the targeted node.");
        await WaitForFrame(host, beforeAllocation);
        SendMessageW(child, down, 1, hoverPoint);
        SendMessageW(child, up, 0, hoverPoint);
        if (!original.SetEquals(view.Allocated))
            throw new InvalidOperationException("A second native click did not restore the original allocation.");

        var modes = (System.Windows.Controls.ComboBox)view.FindName("WeaponMode");
        modes.SelectedIndex = 1;
        SendMessageW(child, down, 1, hoverPoint);
        SendMessageW(child, up, 0, hoverPoint);
        var weaponNode = view.Allocated.Single(id => !original.Contains(id));
        if (!canvas.Allocated.Contains(weaponNode)) throw new InvalidOperationException("Weapon set I allocation was not visible.");
        modes.SelectedIndex = 2;
        if (canvas.Allocated.Contains(weaponNode)) throw new InvalidOperationException("Weapon set I leaked into set II.");
        modes.SelectedIndex = 1;
        if (!canvas.Allocated.Contains(weaponNode)) throw new InvalidOperationException("Returning to set I lost the allocation.");
        SendMessageW(child, down, 1, hoverPoint);
        SendMessageW(child, up, 0, hoverPoint);
        modes.SelectedIndex = 0;
        if (!original.SetEquals(view.Allocated)) throw new InvalidOperationException("Weapon set removal changed shared nodes.");

        // Exercise text wrapping and scrolling independently of the native cursor position.
        var previousText = info.Text;
        info.Text = string.Join("\n", Enumerable.Repeat(new string('W', 240), 7));
        CheckViewport("long passive details");
        info.Text = previousText;
        CheckViewport("restoring passive details");

        void CheckViewport(string transition)
        {
            window.UpdateLayout();
            var current = SurfaceBounds(child);
            if (current != viewport || host.Camera != hoverCamera)
                throw new InvalidOperationException($"GPU viewport changed during {transition}: {viewport} -> {current}.");
        }
    }

    private static (int X, int Y, int Width, int Height) SurfaceBounds(nint window)
    {
        if (!GetWindowRect(window, out var rect))
            throw new InvalidOperationException("Could not read GPU viewport bounds.");
        return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    private static nint Pack(int x, int y) => unchecked((int)((ushort)x | (uint)(ushort)y << 16));
    private static nint WheelDelta(int delta) => unchecked(delta << 16);
    [StructLayout(LayoutKind.Sequential)]
    private record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    private record struct NativeRect(int Left, int Top, int Right, int Bottom);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    private static async Task WaitForFrame(GpuTreeHost host, long previous)
    {
        var clock = Stopwatch.StartNew();
        while (host.AcceptedFrames <= previous && clock.Elapsed < TimeSpan.FromSeconds(3))
            await Task.Delay(30);
        if (host.AcceptedFrames <= previous)
            throw new InvalidOperationException("The GPU host did not present after a window transition.");
    }

    private static async Task VerifyAttributes(HubTreeView gpu, GpuTreeHost host, HubTreeData tree, string output, Action<string> record)
    {
        var build = HubBuildStore.NewBuild();
        build.ClassName = "Ranger";
        gpu.SetBuild(build);
        var node = tree.Nodes["1140"];
        var target = tree.Nodes["15507"];
        var canvas = (HubTreeCanvas)gpu.FindName("CanvasView");
        var firstFrame = host.AcceptedFrames;
        var camera = canvas.GpuCamera;
        host.SetCamera(camera);
        await WaitForFrame(host, firstFrame);
        var popup = (System.Windows.Controls.Primitives.Popup)gpu.FindName("AttributePopup");
        var card = (FrameworkElement)gpu.FindName("AttributeCard");
        var panel = (System.Windows.Controls.StackPanel)gpu.FindName("AttributeOptionsPanel");
        var timer = Stopwatch.StartNew();
        var center = host.Camera.WorldToScreen(new Vector2((float)node.X, (float)node.Y));
        var point = Pack((int)Math.Round(center.X), (int)Math.Round(center.Y));
        SendMessageW(host.Handle, 0x0201, 1, point);
        SendMessageW(host.Handle, 0x0202, 0, point);
        if (!popup.IsOpen) throw new InvalidOperationException("Native click did not open attribute picker.");
        var choices = panel.Children.OfType<System.Windows.Controls.Button>().ToArray();
        if (choices.Length != 4) throw new InvalidOperationException("Attribute picker did not offer three options and cancel.");
        await card.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        CaptureWpf(card, Path.Combine(output, "attribute-popup.png"));
        record($"Attribute picker rendered after {timer.Elapsed.TotalMilliseconds:F1} ms.");
        choices[3].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        if (build.PassiveNodes.Count != 0 || build.CurrentPassiveSpec.Attributes.Count != 0)
            throw new InvalidOperationException("Cancel changed the build.");
        var uploads = host.Diagnostics().Counters;
        var frame = host.AcceptedFrames;
        var changes = 0;
        void CountChange() => changes++;
        gpu.AllocationChanged += CountChange;
        gpu.CommitPassive(target, AttributeChoice.Intelligence);
        await WaitForFrame(host, frame);
        if (!build.PassiveNodes.Contains(13828) || build.CurrentPassiveSpec.Attributes.GetValueOrDefault(1140) != AttributeChoice.Intelligence ||
            build.CurrentPassiveSpec.Attributes.GetValueOrDefault(15507) != AttributeChoice.Intelligence || changes != 1)
            throw new InvalidOperationException("The routed commit did not apply both attributes in one update.");
        SendMessageW(host.Handle, 0x0205, 0, point);
        if (build.CurrentPassiveSpec.Attributes.GetValueOrDefault(1140) != AttributeChoice.Strength)
            throw new InvalidOperationException("Native right click did not cycle an allocated attribute.");
        frame = host.AcceptedFrames;
        gpu.CommitPassive(node, AttributeChoice.Dexterity);
        if (build.PassiveNodes.Count != 3 ||
            build.CurrentPassiveSpec.Attributes.GetValueOrDefault(1140) != AttributeChoice.Dexterity)
            throw new InvalidOperationException("Switching an allocated node spent another point.");
        await WaitForFrame(host, frame);
        await card.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var now = host.Diagnostics().Counters;
        if (now.SceneLoads != uploads.SceneLoads || now.Uploads != uploads.Uploads || now.Updates <= uploads.Updates)
            throw new InvalidOperationException("Attribute change did not use the existing GPU state buffer.");
        gpu.RemovePassive(node);
        if (!build.PassiveNodes.SequenceEqual(new[] { 13828 }) || build.CurrentPassiveSpec.Attributes.Count != 0)
            throw new InvalidOperationException("Removing the connecting attribute did not deallocate its dependent.");
        gpu.AllocationChanged -= CountChange;
        gpu.ResetAllocation();
        record("Attribute popup, cancel, path allocation, native right click, state buffer update, and dependent removal: passed.");
    }

    private static void CaptureWpf(FrameworkElement canvas, string file)
    {
        var dpi = VisualTreeHelper.GetDpi(canvas);
        var width = (int)Math.Round(canvas.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Round(canvas.ActualHeight * dpi.DpiScaleY);
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        Save(bitmap, file);
    }

    private static void CaptureGpu((byte[] Pixels, int Width, int Height)? image, string file)
    {
        if (image is not { } data) throw new InvalidOperationException("D3D11 capture is missing.");
        var colored = 0;
        for (var i = 0; i < data.Pixels.Length; i += 4)
            if (data.Pixels[i] != 19 || data.Pixels[i + 1] != 12 || data.Pixels[i + 2] != 7) colored++;
        if (colored < 1000 || colored >= data.Width * data.Height)
            throw new InvalidOperationException("D3D11 capture does not contain the expected tree and background.");
        Save(BitmapSource.Create(data.Width, data.Height, 96, 96, PixelFormats.Pbgra32, null, data.Pixels, data.Width * 4), file);
    }

    private static void Save(BitmapSource bitmap, string file)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(file);
        encoder.Save(output);
    }
}
