using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using ExileCore.App.Hub;

internal static class EquipmentTests
{
    internal static int Run(string fixture, string directory, string runtimePath)
    {
        Directory.CreateDirectory(directory);
        var log = Path.Combine(directory, "equipment-test.txt");
        File.WriteAllText(log, "");
        void Record(string line)
        {
            Console.WriteLine(line);
            File.AppendAllText(log, line + Environment.NewLine);
        }
        var result = 1;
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
                    var saved = JsonSerializer.Deserialize<HubBuild[]>(File.ReadAllText(fixture))!
                        .First(b => !string.IsNullOrWhiteSpace(b.PobSourceXml));
                    var original = HubPob.Import(saved.PobSourceXml!).Build ?? throw new Exception("Fixture XML failed to import");
                    HubBuildStore.Normalize(saved);
                    var occupied = saved.Gear.Where(g => !g.IsEmpty).ToDictionary(g => g.Slot);
                    Require(occupied.Count >= 15, "The user's migrated inventory has at least 15 items");
                    foreach (var slot in new[] { "Оружие", "Щит / фокус", "Оружие II", "Флакон жизни", "Флакон маны",
                                 "Чарм 1", "Чарм 2", "Чарм 3", "Кольцо 1", "Кольцо 2" })
                        Require(occupied.ContainsKey(slot), $"Migrated source slot: {slot}");
                    foreach (var item in original.Gear.Where(g => !g.IsEmpty))
                        Require(occupied.TryGetValue(item.Slot, out var migrated) && migrated.RawText.Trim() == item.RawText.Trim(),
                            $"Source text survives migration: {item.Slot}");
                    var oldXml = XDocument.Parse(saved.PobSourceXml!);
                    var newXml = XDocument.Parse(HubPob.Export(saved));
                    foreach (var slot in oldXml.Descendants("ItemSet").First().Elements("Slot")
                                 .Where(s => int.TryParse(s.Attribute("itemId")?.Value, out var id) && id > 0))
                        Require(newXml.Descendants("ItemSet").First().Elements("Slot").Any(s =>
                                (string?)s.Attribute("name") == (string?)slot.Attribute("name") &&
                                (string?)s.Attribute("itemId") == (string?)slot.Attribute("itemId")),
                            $"Unedited XML item IDs survive: {(string?)slot.Attribute("name")}");

                    var runtime = new PobRuntime(runtimePath);
                    var tree = HubTreeService.ParseJson(File.ReadAllText(HubTreeService.BundledPath));
                    async Task<List<HubStat>> Stats() => await runtime.CalculateAsync(HubPob.Export(saved, tree), CancellationToken.None);
                    // A saved build can have edits to the passive tree since its source XML was imported.
                    // Hold that combat context fixed and swap only the original equipment into the reference.
                    var equipmentBaseline = PobXml.Parse(HubPob.Export(saved, tree));
                    var originalItems = PobXml.Parse(saved.PobSourceXml!).Element("Items")!;
                    equipmentBaseline.Element("Items")!.ReplaceWith(originalItems);
                    var originalStats = await runtime.CalculateAsync(PobXml.Write(equipmentBaseline), CancellationToken.None);
                    var currentStats = await Stats();
                    var equipmentDiff = originalStats.Join(currentStats, x => x.Name, x => x.Name,
                        (a, b) => (a.Name, Before: a.Value, After: b.Value))
                        .Where(x => x.Before != x.After).Select(x => $"{x.Name}={x.Before}->{x.After}").ToArray();
                    if (equipmentDiff.Length > 0) Record("Calculation differences: " + string.Join(", ", equipmentDiff));
                    Require(originalStats.Select(s => s.Value).SequenceEqual(currentStats.Select(s => s.Value)),
                        "Migration keeps the original calculated stats");
                    saved.ActiveGearSet = 1;
                    var setOne = await Stats();
                    saved.ActiveGearSet = 2;
                    var setTwo = await Stats();
                    Require(!setOne.Select(s => s.Value).SequenceEqual(setTwo.Select(s => s.Value)),
                        "PoB2 returns different stats for the two actual weapon sets");
                    var actualSet = HubPob.Import(HubPob.Export(saved)).Build!;
                    Require(actualSet.ActiveGearSet == 2 && actualSet.Gear.Any(g => g.Slot == "Оружие II" && !g.IsEmpty),
                        "XML restores the chosen set and alternate weapon");
                    var replacement = actualSet.Gear.Single(g => g.Slot == "Пояс");
                    replacement.RawText += "\nQuality: 1";
                    Require(HubPob.Import(HubPob.Export(actualSet)).Build!.Gear
                            .Single(g => g.Slot == replacement.Slot).RawText == replacement.RawText,
                        "A replacement keeps the new item text in the intended slot");

                    saved.ActiveGearSet = 1;
                    var focus = saved.Gear.Single(g => g.Slot == "Щит / фокус");
                    saved.Gear.Remove(focus);
                    saved.Gear.Add(new HubGearItem { Slot = "Щит / фокус" });
                    var removed = await Stats();
                    Require(!setOne.Select(s => s.Value).SequenceEqual(removed.Select(s => s.Value)),
                        "Removing the equipped focus changes calculated character stats");
                    Require(HubPob.Import(HubPob.Export(saved)).Build!.Gear.Single(g => g.Slot == focus.Slot).IsEmpty,
                        "Removing the focus clears the XML slot");
                    saved.Gear.RemoveAll(g => g.Slot == focus.Slot);
                    saved.Gear.Add(focus);
                    saved.Stats = await Stats();
                    Require(setOne.Select(s => s.Value).SequenceEqual(saved.Stats.Select(s => s.Value)),
                        "Putting the focus back restores the original calculation");
                    Record("PoB2: " + string.Join(", ", saved.Stats.Where(s => s.Name is "Life" or "CombinedDPS" or "CharmLimit")
                        .Select(s => $"{s.Name}={s.Value}")));
                    Require(saved.Stats.Any(s => s.Name == "CharmLimit" && int.TryParse(s.Value, out _)),
                        "PoB2 calculates the available charm slots");

                    var view = new EquipmentView();
                    var empty = HubBuildStore.NewBuild();
                    view.SetBuild(empty);
                    window = new Window { Title = "ExileDock Equipment validation", Width = 1060, Height = 850,
                        Background = new SolidColorBrush(Color.FromRgb(17, 19, 20)), Content = view };
                    window.Show();
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    Capture(view, "inventory-empty.png");
                    view.SetBuild(saved);
                    window.UpdateLayout();
                    var board = (Canvas)view.FindName("Board");
                    var controls = board.Children.OfType<Button>().ToArray();
                    Require(controls.Length == 19, "15 equipment hit areas and four synchronized set controls");
                    string? paste = null;
                    string? clear = null;
                    view.PasteRequested += slot => paste = slot;
                    view.ClearRequested += slot => clear = slot;
                    ((MenuItem)controls[0].ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    ((MenuItem)controls[0].ContextMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Require(paste == "Оружие" && clear == "Оружие", "Context commands resolve the active hand");
                    var activeImage = ((Grid)controls[0].Content).Children.OfType<Image>().Single();
                    Require(activeImage.Source is BitmapSource, "Actual imported main-hand art resolves offline");
                    var unitIcon = activeImage.Source;
                    Capture(view, "inventory-imported.png");
                    var focusedButton = controls[1];
                    var popup = EquipmentView.CreateTooltip("Вторая рука", focus, true, null);
                    popup.PlacementTarget = focusedButton;
                    popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
                    popup.IsOpen = true;
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    Require(PresentationSource.FromVisual(popup) is HwndSource, "Item tooltip opens in its own window");
                    Capture(popup, "inventory-tooltip.png");
                    popup.IsOpen = false;
                    saved.ActiveGearSet = 2;
                    view.SetBuild(saved);
                    Require(ReferenceEquals(controls[0].DataContext, saved.Gear.Single(g => g.Slot == "Оружие II")) &&
                            ReferenceEquals(controls[0], board.Children.OfType<Button>().First()),
                        "Set II updates the actual weapon in the same control");
                    Require(((Grid)controls[1].Content).Children.OfType<Image>().Single().Source is null,
                        "An empty alternate off hand stays empty");
                    ((MenuItem)controls[0].ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Require(paste == "Оружие II", "Context commands use the alternate hand after switching");
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    Capture(view, "inventory-set-ii.png");
                    saved.ActiveGearSet = 1;
                    view.SetBuild(saved);
                    Require(ReferenceEquals(activeImage.Source, unitIcon), "Switching back reuses the cached artwork");
                    var layouts = EquipmentLayout.Slots.Select(s => s.Bounds).ToArray();
                    Require(layouts.SelectMany((rect, i) => layouts.Skip(i + 1).Select(other =>
                        Rect.Intersect(rect, other))).All(r => r.IsEmpty || r.Width == 0 || r.Height == 0), "Slots do not overlap");
                    var viewport = new EquipmentView();
                    var cases = 0;
                    foreach (var (width, height) in new[] { (1280, 720), (1920, 1080), (2560, 1440), (3840, 2160) })
                    foreach (var scale in new[] { 1.0, 1.25, 1.5, 2.0 })
                    {
                        var bounds = new Size(Math.Max(280, width / scale - 220), Math.Max(160, height / scale - 210));
                        viewport.Measure(bounds);
                        viewport.Arrange(new Rect(bounds));
                        viewport.UpdateLayout();
                        var canvas = (Canvas)viewport.FindName("Board");
                        var transform = canvas.TransformToAncestor(viewport);
                        var actual = transform.TransformBounds(new Rect(0, 0, canvas.Width, canvas.Height));
                        if (actual.Width > bounds.Width || actual.Height > bounds.Height ||
                            Math.Abs(actual.Width / actual.Height - EquipmentLayout.Width / EquipmentLayout.Height) > 0.01)
                            throw new InvalidOperationException($"Invalid layout at {width}x{height}, simulated DPI scale {scale}");
                        cases++;
                    }
                    Record($"PASS {cases} simulated resolution / DPI combinations, uniform board transform");
                    result = 0;
                }
                catch (Exception ex) { Record(ex.ToString()); }
                finally { window?.Close(); frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;

        void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            Record("PASS " + message);
        }

        void Capture(FrameworkElement element, string name)
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name));
            png.Save(file);
        }
    }
}
