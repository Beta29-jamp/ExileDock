using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;

internal static class CalcsTests
{
    internal static async Task<int> Run(string runtimePath, string input, string output, bool ui)
    {
        Directory.CreateDirectory(output);
        var log = Path.Combine(output, ui ? "calcs-ui-test.txt" : "calcs-runtime-test.txt");
        File.WriteAllText(log, "");
        void Record(string line)
        {
            Console.WriteLine(line);
            File.AppendAllText(log, line + Environment.NewLine);
        }

        var runtime = new PobRuntime(runtimePath);
        if (!ui)
        {
            foreach (var file in Directory.GetFiles(input, "*.xml").Order())
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var build = HubPob.Import(await File.ReadAllTextAsync(file)).Build ??
                    throw new InvalidOperationException($"Cannot import {name}.");
                var xml = HubPob.Export(build);
                var item = await runtime.CalculateCalcsAsync(xml, CancellationToken.None);
                var result = item.Result;
                var player = result.Actors[0];
                Require(player.Sections.Count == 30 && player.Details.Count > 0, name + " sections and details");
                await File.WriteAllTextAsync(Path.Combine(output, name + ".xml"), xml);
                await File.WriteAllTextAsync(Path.Combine(output, name + ".json"), item.RawJson);
                Record($"{name} | {player.Skill} | {string.Join(",", result.Actors.Select(a => a.Actor))} | " +
                    $"{player.Sections.Sum(s => s.Applicable)} cells | {player.Details.Count} breakdowns | {item.ElapsedMs:F0} ms | {item.RawJson.Length} chars.");
            }
            return 0;
        }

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
                HubBuildView? view = null;
                try
                {
                    var path = Path.Combine(output, "isolated-ui-builds.json");
                    var store = new HubBuildStore(path);
                    store.Load();
                    store.Builds.Clear();
                    foreach (var name in new[] { "H-full-dps", "F-minion" })
                    {
                        var build = HubPob.Import(File.ReadAllText(Path.Combine(input, name + ".xml"))).Build!;
                        build.Name = name;
                        store.Builds.Add(build);
                    }
                    var parityCases = Directory.GetFiles(input, "*.xml").Order().ToList();
                    foreach (var file in parityCases)
                    {
                        var build = HubPob.Import(File.ReadAllText(file)).Build!;
                        build.Name = "Parity " + Path.GetFileNameWithoutExtension(file);
                        store.Builds.Add(build);
                    }
                    store.Save();

                    view = new HubBuildView(store, runtime);
                    window = new Window { Width = 1330, Height = 965, Background = Brushes.Black, Content = view,
                        Title = "ExileDock Calcs verification" };
                    window.Show();
                    var tab = (RadioButton)view.FindName("CalcsTab");
                    var panel = (CalcsView)view.FindName("CalcsPanel");
                    var timer = Stopwatch.StartNew();
                    tab.IsChecked = true;
                    await Wait(() => panel.Snapshot is not null, "open Calcs");
                    var initial = panel.Snapshot!;
                    Record($"Calcs open {timer.Elapsed.TotalMilliseconds:F0} ms including Overview startup; LuaJIT {initial.ElapsedMs:F0} ms, " +
                        $"projection {initial.Result.ProjectionMs:F0} ms, JSON {initial.SerializationMs:F0} ms, payload {initial.PayloadBytes} bytes, " +
                        $"CPU {initial.CpuMs?.ToString("F0") ?? "N/A"} ms, RAM {initial.PeakWorkingSetBytes?.ToString() ?? "N/A"} bytes.");
                    Require(initial.Result.FullDpsSkills.Count > 1, "Full DPS fixture has multiple output entries.");
                    var main = view.LastTrace!.Parsed!.SkillName;

                    var box = (TextBox)panel.FindName("SearchBox");
                    var list = (ListBox)panel.FindName("StatsList");
                    var categories = (ComboBox)panel.FindName("Categories");
                    object? Prop(object? value, string property) => value?.GetType().GetProperty(property)?.GetValue(value);
                    void Select(string category, string query, Func<object, bool> match)
                    {
                        var categoryItem = categories.Items.Cast<object>().First(o => (string?)Prop(o, "Value") == category);
                        categories.SelectedItem = categoryItem;
                        box.Text = query;
                        var row = list.Items.Cast<object>().First(match);
                        list.SelectedItem = row;
                        list.ScrollIntoView(row);
                    }
                    async Task Screen(string name)
                    {
                        await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                        var image = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        image.Render(panel);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(image));
                        using var stream = File.Create(Path.Combine(output, name + ".png"));
                        encoder.Save(stream);
                    }
                    var details = (StackPanel)panel.FindName("DetailPanel");
                    timer.Restart();
                    Select("section:Crit", "CritChance", row => Prop(row, "Cell") is CalcsCell { HasBreakdown: true } cell
                        && cell.Raw.ContainsKey("CritChance"));
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Record($"First breakdown selection and render {timer.Elapsed.TotalMilliseconds:F0} ms.");
                    await Screen("calcs-offensive");
                    Select("section:DamageTaken", "TotalEHP", row => Prop(row, "Cell") is CalcsCell { HasBreakdown: true });
                    await Screen("calcs-defensive");
                    Select("section:Attributes", "Str", row => Prop(row, "Cell") is CalcsCell cell && cell.Raw.ContainsKey("Str"));
                    await Screen("calcs-attributes");
                    Require(details.Children.OfType<DataGrid>().Any(), "Attribute breakdown has real modifier rows.");
                    var sourceTable = details.Children.OfType<DataGrid>().First(t =>
                        t.Items.Cast<object>().Any(r => Prop(r, "Source") is CalcsDetailRow { NodeId: not null }));
                    sourceTable.SelectedItem = sourceTable.Items.Cast<object>().First(r =>
                        Prop(r, "Source") is CalcsDetailRow { NodeId: not null });
                    var sourceButton = details.Children.OfType<Button>().First(b => (string)b.Content == "К источнику");
                    Require(sourceButton.IsEnabled, "A resolvable passive source has a navigation action.");
                    await Screen("calcs-sources");
                    var initialNodes = store.Builds[0].PassiveNodes.ToList();
                    sourceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var tree = (HubTreeView)view.FindName("TreeView");
                    await Wait(() => tree.GpuHost is { AcceptedFrames: > 0 }, "source opened GPU tree");
                    Require(store.Builds[0].PassiveNodes.SequenceEqual(initialNodes), "Navigating to the source mutated the build.");
                    tab.IsChecked = true;
                    await Wait(() => panel.Snapshot?.RequestId == initial.RequestId, "source navigation cache");
                    Select("overview", "FullDPS", row => (string?)Prop(row, "Id") == "full-dps");
                    await Screen("calcs-full-dps");
                    timer.Restart();
                    Select("section:Crit", "CritChance", row => Prop(row, "Cell") is CalcsCell { HasBreakdown: true } cell
                        && cell.Raw.ContainsKey("CritChance"));
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Record($"Reopening a cached breakdown {timer.Elapsed.TotalMilliseconds:F0} ms; same request {initial.RequestId == panel.Snapshot!.RequestId}.");
                    var example = initial.Result.Actors[0].Details.First(d => d.Key.StartsWith("Attributes/") && d.Value.Any(v => v.Rows.Count > 0));
                    File.WriteAllText(Path.Combine(output, "example-breakdown.json"), JsonSerializer.Serialize(example, new JsonSerializerOptions { WriteIndented = true }));
                    var jsonReport = Path.Combine(output, "exported-snapshot.json");
                    panel.WriteReport(jsonReport, text: false);
                    panel.WriteReport(Path.Combine(output, "exported-calcs.txt"), text: true);
                    using (var written = JsonDocument.Parse(File.ReadAllText(jsonReport)))
                        Require(written.RootElement.GetProperty("Snapshot").GetProperty("XmlHash").GetString() == initial.XmlHash &&
                            written.RootElement.GetProperty("SelectedActor").GetString() == "Player", "Export shows a different snapshot.");

                    ComboBox Control(string name) => Children(panel).OfType<ComboBox>()
                        .First(c => AutomationProperties.GetName(c) == name);
                    void Choose(string field, object value)
                    {
                        var combo = Control(field);
                        combo.SelectedItem = combo.Items.Cast<object>().First(o => Equals(Prop(o, "Value"), value));
                    }
                    Choose("Группа умения", 1);
                    await Wait(() => panel.Snapshot?.Result.Group == 1, "independent Calcs group");
                    Require(view.LastTrace!.Parsed!.SkillName == main, "Calcs selection modified Overview main skill.");
                    Choose("Режим", "UNBUFFED");
                    await Wait(() => panel.Snapshot?.Result.Mode == "UNBUFFED", "unbuffed");
                    var request = panel.Snapshot!.RequestId;
                    ((RadioButton)view.FindName("OverviewTab")).IsChecked = true;
                    tab.IsChecked = true;
                    await Wait(() => panel.Snapshot?.RequestId == request, "cache on reopen");
                    Choose("Оружие · просмотр", 2);
                    await Wait(() => panel.Snapshot?.Result.WeaponSet == 2, "weapon preview");
                    Require(store.Builds[0].ActiveGearSet == 1, "Weapon preview modified saved weapon set.");
                    var sync = Children(panel).OfType<Button>().First(b => (string?)b.Content == "Как в обзоре");
                    sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(() => panel.Snapshot?.Result.Group == 2, "explicit overview sync");
                    Record("Search, filters, original formulas, defensive and attribute rows, Full DPS table, independent skill/mode/weapon and cached reopening passed.");
                    var beforeConfig = panel.Snapshot!;
                    ((RadioButton)view.FindName("ConfigurationTab")).IsChecked = true;
                    var configEditor = (StackPanel)view.FindName("ConfigEditor");
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    // The caption is shown in Russian; the row id keeps the PoB2 key and the original caption.
                    var boss = Children(configEditor).OfType<FrameworkElement>()
                        .Where(e => e.Uid.Contains("Boss", StringComparison.Ordinal))
                        .SelectMany(e => Children(e).OfType<ComboBox>()).First();
                    var value = (string?)Prop(boss.SelectedItem, "Value") == "Pinnacle" ? "None" : "Pinnacle";
                    boss.SelectedItem = boss.Items.Cast<object>().First(o => (string?)Prop(o, "Value") == value);
                    tab.IsChecked = true;
                    await Wait(() => panel.Snapshot is { } snapshot && snapshot.BuildRevision > beforeConfig.BuildRevision,
                        "Configuration invalidation");
                    Require(panel.Snapshot!.ConfigurationHash != beforeConfig.ConfigurationHash &&
                        panel.Snapshot.Result.Config["enemyIsBoss"].GetString() == value, "Configuration was stale.");
                    Record("Navigation to a passive source and revision invalidation after a real Configuration edit passed.");

                    var picker = (ExileCore.App.Controls.ItemPicker)view.FindName("BuildPicker");
                    picker.SelectByName("F-minion", notify: true);
                    await Wait(() => panel.Snapshot?.Result.Actors.Count == 2, "minion actor");
                    Choose("Объект", "Minion");
                    var summary = (TextBlock)panel.FindName("Summary");
                    var minion = panel.Snapshot!.Result.Actors.Find(a => a.Actor == "Minion")!;
                    Require(summary.Text.Contains(minion.Skill!), "Minion actor not displayed.");
                    await Screen("calcs-minion");
                    Record("Switching builds and the minion actor passed.");
                    var parityView = Directory.CreateDirectory(Path.Combine(output, "wpf-parity")).FullName;
                    foreach (var file in parityCases)
                    {
                        var name = Path.GetFileNameWithoutExtension(file);
                        var previous = panel.Snapshot!.BuildRevision;
                        picker.SelectByName("Parity " + name, notify: true);
                        await Wait(() => panel.Snapshot is { } snapshot && snapshot.BuildRevision > previous, "WPF " + name);
                        panel.WriteReport(Path.Combine(parityView, name + ".json"), text: false);
                        Record($"WPF control fixture {name} · {panel.Snapshot!.Result.Actors[0].Skill}.");
                    }
                    code = 0;
                }
                catch (Exception ex) { Record(ex.ToString()); }
                finally
                {
                    if (view is not null) await view.ShutdownAsync();
                    window?.Close();
                    app.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromMinutes(3)) ? code : 1;
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var node in Children(VisualTreeHelper.GetChild(root, i))) yield return node;
    }

    private static async Task Wait(Func<bool> predicate, string condition)
    {
        var limit = Stopwatch.StartNew();
        while (!predicate())
        {
            if (limit.ElapsedMilliseconds > 25000) throw new TimeoutException(condition);
            await Task.Delay(25);
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
