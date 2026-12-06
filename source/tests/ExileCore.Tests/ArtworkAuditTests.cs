using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;
using ExileCore.App.Services;

internal static class ArtworkAuditTests
{
    internal static int Run(string fixture, string output, string cache)
    {
        Directory.CreateDirectory(output);
        var code = 1;
        var thread = new Thread(() =>
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            dispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                Window? window = null;
                try
                {
                    var current = JsonSerializer.Deserialize<HubBuild[]>(File.ReadAllText(fixture))!
                        .First(b => !string.IsNullOrWhiteSpace(b.PobSourceXml));
                    HubBuildStore.Normalize(current);
                    var service = new InventoryArtworkService(cache);
                    window = new Window { Width = 1060, Height = 850, Background = Brushes.Black,
                        Title = "ExileDock · artwork audit" };
                    window.Show();
                    var results = new List<object>();
                    var old = new EquipmentView(artworkService: null);
                    var updated = new EquipmentView(service);

                    await Audit("saved", current, 1, screenshots: true);
                    await Audit("saved", current, 2, screenshots: false);
                    if (HubPob.Import(current.PobSourceXml!).Build is { } original &&
                        current.Gear.Single(g => g.Slot == "Нагрудник").IsEmpty &&
                        original.Gear.Single(g => g.Slot == "Нагрудник") is { IsEmpty: false } chest)
                    {
                        Console.WriteLine($"Original XML chest: {chest.Name}");
                        await Audit("original-import", original, 1, screenshots: true);
                    }
                    var adonia = InventoryArtworkService.FindAsset("Adonia's Ego", "Siphoning Wand", "UNIQUE");
                    if (adonia is null || !adonia.Path.Contains("/Uniques/", StringComparison.Ordinal))
                        throw new InvalidOperationException("Unique artwork did not get priority.");
                    var memory = await service.GetAsync(adonia, CancellationToken.None);
                    var disk = await new InventoryArtworkService(cache).GetAsync(adonia, CancellationToken.None);
                    if (memory?.CacheMode != "память" || disk?.CacheMode != "диск" ||
                        memory.OriginalWidth != disk.OriginalWidth || memory.OriginalHeight != disk.OriginalHeight)
                        throw new InvalidOperationException("Disk and memory cache did not return the same original image.");
                    Console.WriteLine("PASS original bytes reused from both memory and disk");
                    service.Refresh();
                    var refreshed = await service.GetAsync(adonia, CancellationToken.None);
                    if (refreshed?.CacheMode != "CDN" || refreshed.OriginalWidth != disk.OriginalWidth)
                        throw new InvalidOperationException("Artwork refresh did not invalidate the inventory cache.");
                    Console.WriteLine("PASS targeted artwork refresh replaced the cached original");
                    using var unavailable = new HttpClient(new UnavailableArtwork());
                    var offline = new InventoryArtworkService(cache, unavailable);
                    offline.Refresh();
                    var stale = await offline.GetAsync(adonia, CancellationToken.None);
                    if (stale?.CacheMode != "диск" || stale.OriginalWidth != refreshed.OriginalWidth)
                        throw new InvalidOperationException("A failed refresh replaced cached full-resolution artwork.");
                    Console.WriteLine("PASS unavailable CDN retains the original cached image during refresh");
                    File.WriteAllText(Path.Combine(output, "measurements.json"),
                        JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                    code = 0;

                    async Task Audit(string dataset, HubBuild input, int set, bool screenshots)
                    {
                        input.ActiveGearSet = set;
                        old.SetBuild(input);
                        window.Content = old;
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        var before = old.MeasureArtwork().ToArray();
                        if (screenshots) Capture(old, $"{dataset}-before.png");
                        updated.SetBuild(input);
                        window.Content = updated;
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        await updated.WaitForArtworkAsync().WaitAsync(TimeSpan.FromMinutes(2));
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        var after = updated.MeasureArtwork().ToArray();
                        if (screenshots) Capture(updated, $"{dataset}-after.png");
                        var pass = true;
                        foreach (var view in after)
                        {
                            var previous = before.Single(v => v.Slot == view.Slot);
                            results.Add(new { Dataset = dataset, WeaponSet = set, Before = previous, After = view });
                            Console.WriteLine($"{dataset}/{set} {view.Slot}: {view.Name} · " +
                                              $"{previous.VisibleWidth}x{previous.VisibleHeight} -> " +
                                              $"{view.VisibleWidth}x{view.VisibleHeight} · " +
                                              $"{view.DisplayWidth:F0}x{view.DisplayHeight:F0} px · {view.CacheMode}");
                            pass &= view.CachePath is { Length: > 0 } && view.DecodedWidth == view.OriginalWidth &&
                                    view.DecodedHeight == view.OriginalHeight &&
                                    (view.VisibleWidth > 34 || view.VisibleHeight > 34);
                        }
                        File.WriteAllText(Path.Combine(output, "measurements.json"),
                            JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                        if (!pass) throw new InvalidOperationException("At least one visible item still uses the old atlas.");
                    }
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { window?.Close(); frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return code;

        void Capture(FrameworkElement element, string name)
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(output, name));
            png.Save(file);
        }
    }

    private sealed class UnavailableArtwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
