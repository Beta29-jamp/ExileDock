using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;
using ExileCore.Core;

internal static class SmartTradeTests
{
    private const string Ring = "Rarity: RARE\nStorm Band\nGold Ring\nImplicits: 0\nAdds 10 to 20 Lightning Damage to Spells";
    private const string Second = "Rarity: RARE\nGrim Spiral\nAmethyst Ring\nImplicits: 0\nAdds 20 to 30 Lightning Damage to Spells\n+30 to maximum Life";
    private const string Focus = "Rarity: NORMAL\nSacred Focus\nImplicits: 0";

    internal static int Run(string runtime, string library, string output)
    {
        Directory.CreateDirectory(output);
        using var disabled = new TradeClient(Path.Combine(output, "catalog"), live: false);
        Check(disabled.GetLeaguesAsync().GetAwaiter().GetResult().Count == 0, "Missing local catalog did not trigger live data");
        try
        {
            disabled.SearchAsync("Standard", new()).GetAwaiter().GetResult();
            throw new InvalidOperationException("Legacy live provider did not fail closed.");
        }
        catch (TradeApiException ex) { Check(ex.Message == TradeClient.LiveUnavailable, "Explicit provider availability"); }
        var provider = new ClipboardSmartTradeProvider();
        var listing = provider.Import(Ring + "\nNote: ~price 2 divine", null, null);
        Check(listing.Raw == Ring && listing.BaseType == "Gold Ring" && listing.Price == new SmartTradePrice(2, "divine"), "PoE item with trade note normalized");
        Check(BrowserSmartTradeProvider.ValidateLink("https://www.pathofexile.com/trade2/search/poe2/Standard/abc") is not null,
            "Official PoE2 link");
        foreach (var url in new[] { "https://www.pathofexile.com.evil.example/trade2/search/poe2/Standard",
            "https://www.pathofexile.com:9443/trade2/search/poe2/Standard", "file:///trade2/search/poe2/Standard",
            "https://www.pathofexile.com/trade/search/Standard" })
            Check(BrowserSmartTradeProvider.ValidateLink(url) is null, "Invalid trade link rejected");
        // The search link carries the filters in the site's q parameter, using option ids from api/trade2/data/filters.
        var linkRequest = new SmartTradeRequest("Runes of Aldur", "Weapon 2", TradeSearchMode.Manual, "CombinedDPS", "Sacred Focus", 10m, false,
            Rarity: "RARE", ItemLevel: 80);
        var link = BrowserSmartTradeProvider.Search(linkRequest);
        var sent = System.Text.Json.Nodes.JsonNode.Parse(Uri.UnescapeDataString(link.Query[3..]))!;
        Check(link.AbsoluteUri.StartsWith("https://www.pathofexile.com/trade2/search/poe2/Runes%20of%20Aldur?q=", StringComparison.Ordinal),
            "Search link opens the league page with a q parameter");
        Check((string?)sent["query"]!["type"] == "Sacred Focus" && (string?)sent["query"]!["status"]!["option"] == "online", "Base type and online status sent");
        var typeFilters = sent["query"]!["filters"]!["type_filters"]!["filters"]!;
        Check((string?)typeFilters["rarity"]!["option"] == "rare" && (int?)typeFilters["ilvl"]!["min"] == 80 && typeFilters["category"] is null,
            "Rarity and item level sent; off hand has no category");
        var sentPrice = sent["query"]!["filters"]!["trade_filters"]!["filters"]!["price"]!;
        Check((string?)sentPrice["option"] == "divine" && (decimal?)sentPrice["max"] == 10m, "Maximum price in Divine sent");
        Check(BrowserSmartTradeProvider.Category("Ring 1") == "accessory.ring" && BrowserSmartTradeProvider.Category("Body Armour") == "armour.chest" &&
            BrowserSmartTradeProvider.Category("Charm 2") == "flask.charm" && BrowserSmartTradeProvider.Category("Weapon 1") == "weapon",
            "Slot categories use the site's option ids");
        var market = new TradeClient(live: false).SearchUrl("Standard", PriceChecker.MarketQuery("Sapphire Ring", "rare", 5));
        Check(market.Contains("?q=", StringComparison.Ordinal) && Uri.UnescapeDataString(market).Contains("\"type\":\"Sapphire Ring\"", StringComparison.Ordinal),
            "Market link carries the base type");
        var now = DateTimeOffset.UtcNow;
        var rate = new SmartTradeRate("Standard", "exalted", .01m, now.AddMinutes(-10), "test manual");
        var price = new SmartTradePrice(120, "ex");
        Check(SmartTradeCurrency.Normalize(price, "Standard", [rate], now).Divine == 1.2m, "Manual rate");
        Check(SmartTradeCurrency.Normalize(price, "Other", [rate], now).Divine is null, "League isolation");
        Check(SmartTradeCurrency.Normalize(price, "Standard", [rate with { Observed = now.AddDays(-2) }], now).Divine is null, "Expired rate");
        Check(SmartTradeCurrency.Normalize(new(0, "divine"), "Standard", [], now).Divine is null, "Zero price");

        var exit = 1;
        var thread = new Thread(() =>
        {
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
                    var store = new HubBuildStore(Path.Combine(output, "isolated.json"));
                    foreach (var name in new[] { "B-spell", "K-bow" })
                    {
                        var model = HubPob.Import(File.ReadAllText(Path.Combine(library, name + ".xml"))).Build!;
                        model.Name = name;
                        store.Builds.Add(model);
                    }
                    store.Save();
                    view = new HubBuildView(store, new PobRuntime(runtime));
                    window = new Window { Title = "Smart Trade verification", Width = 1330, Height = 1170, Content = view,
                        Background = Brushes.Black };
                    window.Show();
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Fireball");
                    ((RadioButton)view.FindName("SmartTradeTab")).IsChecked = true;
                    var panel = (SmartTradeView)view.FindName("SmartTradePanel");
                    ((TextBox)panel.FindName("Budget")).Text = "5";
                    panel.AddCandidate(Ring, new(1, "divine"));
                    panel.AddCandidate(Second, new(2, "divine"));
                    var timer = Stopwatch.StartNew();
                    await panel.EvaluateAsync();
                    var duration = timer.Elapsed.TotalMilliseconds;
                    Check(panel.Evaluated.Count == 2 && panel.Evaluated.All(r => r.Eligible && r.Delta("CombinedDPS") > 0), "Native result rows: " + ((TextBlock)panel.FindName("Status")).Text + " | " + string.Join(", ", panel.Evaluated.Select(r => r.Status)));
                    Check(store.Builds[0].Gear.All(gear => gear.IsEmpty), "Preview isolates actual store");
                    var first = panel.Evaluated.Single(r => r.Name == "Storm Band");
                    var second = panel.Evaluated.Single(r => r.Name == "Grim Spiral");
                    Check(first.PerDivine("CombinedDPS") > second.PerDivine("CombinedDPS"), "DPS per Divine is real gain divided by price");
                    var budget = SmartTradeAnalysis.Constrain(new("Standard", "Ring 1", TradeSearchMode.Upgrade,
                        "CombinedDPS", null, .1m, true, 80), first.Listing, first.Comparison, []);
                    Check(!budget.Eligible && budget.Reasons.Count >= 2, "Budget and resistance rejection");
                    var copy = HubBuildStore.NewBuild();
                    first.Comparison.Candidate.ApplyTo(copy);
                    var appliedXml = HubPob.Export(copy);
                    string? applied = null;
                    var current = await new PobRuntime(runtime).CalculateDetailedAsync(appliedXml, CancellationToken.None, raw => applied = raw);
                    var dps = double.Parse(current.Stats!.Single(x => x.Name == "CombinedDPS").Value, System.Globalization.CultureInfo.InvariantCulture);
                    Check(Math.Abs(dps - first.After("CombinedDPS")!.Value) < 1e-6, "Preview matches applied native build");
                    var source = first.Comparison.Baseline;
                    File.WriteAllText(Path.Combine(output, "baseline.xml"), source.Xml);
                    File.WriteAllText(Path.Combine(output, "ring-one.xml"), first.Comparison.Candidate.Xml);
                    File.WriteAllText(Path.Combine(output, "ring-two.xml"), second.Comparison.Candidate.Xml);
                    File.WriteAllText(Path.Combine(output, "applied.xml"), appliedXml);
                    File.WriteAllText(Path.Combine(output, "actual-applied.json"), applied!);
                    var nativeRows = new Dictionary<string, Dictionary<string, System.Text.Json.JsonElement>>
                    {
                        ["baseline"] = first.Comparison.A.Outputs,
                        ["ring-one"] = first.Comparison.B.Outputs,
                        ["ring-two"] = second.Comparison.B.Outputs,
                    };
                    File.WriteAllText(Path.Combine(output, "trade-native.json"), System.Text.Json.JsonSerializer.Serialize(nativeRows));
                    var request = new SmartTradeRequest("Standard", "Ring 1", TradeSearchMode.Smart, "CombinedDPS", null, 5, false);
                    var analyst = new SmartTradeAnalysis(new BuildComparisonService(new PobRuntime(runtime)));
                    var native = await analyst.SuggestAsync(source, request, CancellationToken.None);
                    Check(native.Any(), "Native spell-mod sensitivity registered");
                    ((TextBox)panel.FindName("Filters")).Text = BrowserSmartTradeProvider.Describe(request, native);
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    var screenshot = new RenderTargetBitmap((int)panel.ActualWidth, (int)panel.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    screenshot.Render(panel);
                    var file = new PngBitmapEncoder();
                    file.Frames.Add(BitmapFrame.Create(screenshot));
                    using (var stream = File.Create(Path.Combine(output, "Smart-Trade.png"))) file.Save(stream);

                    panel.AddCandidate(Focus);
                    await panel.EvaluateAsync();
                    Check(panel.Evaluated.Count == 2 && ((TextBlock)panel.FindName("Status")).Text.Contains("Ошибок PoB2: 1"), "Native incompatible item rejected");
                    panel.AddCandidate(Ring + "\n+8 to maximum Mana");
                    var editing = panel.EvaluateAsync();
                    await Task.Delay(35);
                    Check(!editing.IsCompleted, "Native calculation active before cancellation");
                    var switching = Stopwatch.StartNew();
                    panel.Stop();
                    await editing;
                    Check(panel.Evaluated.Count == 2, "Cancellation kept already-confirmed rows");
                    var cancelMs = switching.ElapsedMilliseconds;
                    var picker = (ExileCore.App.Controls.ItemPicker)view.FindName("BuildPicker");
                    picker.SelectByName("K-bow", notify: true);
                    await Until(() => view.LastTrace?.Parsed?.SkillName == "Lightning Arrow");
                    Check(panel.Evaluated.Count == 0, "Changing active build clears stale trade results");
                    var report = $"Smart Trade WPF and native parity passed. Two rings: {duration:F0} ms. " +
                        $"Fireball {first.Before("CombinedDPS"):F6} → {dps:F6}; second candidate {second.After("CombinedDPS"):F6}. " +
                        $"Native sensitivity hints {native.Count}; cancellation {cancelMs} ms.";
                    File.WriteAllText(Path.Combine(output, "Smart-Trade-Tests.txt"), report);
                    Console.WriteLine(report);
                    exit = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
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
        return thread.Join(TimeSpan.FromMinutes(3)) ? exit : 1;
    }

    private static async Task Until(Func<bool> predicate)
    {
        var start = Stopwatch.StartNew();
        while (!predicate())
        {
            if (start.ElapsedMilliseconds > 20_000) throw new TimeoutException();
            await Task.Delay(30);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
