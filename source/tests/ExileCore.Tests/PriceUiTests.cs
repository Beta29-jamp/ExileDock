using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Help;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;

/// <summary>
/// The Price Checker in the real main window: items go through the same path as Ctrl+D, the table and the estimate are
/// checked, and screenshots are saved. "live" uses the trade site's public search; "offline" uses saved listings
/// (marked as test data in the screenshots' file names).
/// </summary>
internal static class PriceUiTests
{
    internal static int Run(string repo, string output, string mode)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var log = new StringBuilder();
        var failed = 0;
        void Check(bool ok, string what, string? detail = null)
        {
            if (!ok) failed++;
            log.AppendLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail is null ? "" : " :: " + detail)}");
        }
        var code = 1;
        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                var services = new AppServices();
                if (mode == "offline")
                    services.SmartPrice = new SmartPriceService(new FixtureProvider(Path.Combine(repo, "tests", "Fixtures", "Trade", "fetch-sample.json")),
                        (_, _) => Task.FromResult(new CurrencySnapshot
                        {
                            League = "Standard",
                            DivineById = new(StringComparer.OrdinalIgnoreCase) { ["divine"] = 1, ["exalted"] = 1 / 400.0, ["chaos"] = 1 / 8.0 }
                        }));
                if (mode == "live") services.Settings.League = "Standard";
                var window = new MainWindow(services) { Width = 1400, Height = 860, WindowStartupLocation = WindowStartupLocation.Manual, Left = 30, Top = 30 };
                try
                {
                    window.Show();
                    LearningService.Instance.Enabled = false;
                    await HelpSystemTests.Idle();
                    if (window.Tutorials is { IsShowing: true } tours) tours.Pause();
                    window.OpenTarget("page:price");
                    await HelpSystemTests.Delay(300);
                    var view = window.SmartPrice;
                    async Task<SmartPriceResult?> Check1(string name, string text)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var ok = await window.OpenPriceCheckAsync(text);
                        await HelpSystemTests.Until(() => view.Result is not null || !ok, 90);
                        await HelpSystemTests.Delay(400);
                        if (window.Tutorials is { IsShowing: true } t) t.Pause();
                        HelpSystemTests.Shot(window, home, $"price-{mode}-{name}");
                        var r = view.Result;
                        log.AppendLine($"{name}: {clock.ElapsedMilliseconds} ms, status {r?.Status}, found {r?.Estimate.Found}, used {r?.Estimate.Used}, " +
                                       $"market {r?.Estimate.Market:0.###} div, reliability {r?.Estimate.ReliabilityLabel}, message «{r?.Message}»");
                        log.AppendLine("  query " + r?.Query.Json);
                        return r;
                    }

                    var strong = await Check1("rare-ring", PriceCheckerTests.StrongRing);
                    Check(strong is not null && strong.Query.Json.Contains("explicit.stat_3299347043") &&
                          strong.Query.Json.Contains("pseudo.pseudo_total_elemental_resistance"), "Окно: моды кольца попали в запрос");
                    Check(view.State?.Rows.Count > 4 && view.State.Active.Count() is > 0 and <= 4, "Окно: таблица свойств и автовыбор");
                    var ru = await Check1("rare-ring-ru", PriceCheckerTests.StrongRingRu);
                    Check(ru is not null && strong is not null && ru.Query.Json == strong.Query.Json, "Окно: русский текст даёт тот же запрос");

                    var before = view.Result?.Query.Json;
                    view.ExactProfile.IsChecked = true;
                    await HelpSystemTests.Until(() => view.Result?.Query.Json != before, 60);
                    await HelpSystemTests.Delay(300);
                    HelpSystemTests.Shot(window, home, $"price-{mode}-exact-profile");
                    Check(view.Result?.State.Profile == PriceProfile.Exact && view.Result.Query.Json != before, "Окно: профиль «Точный» меняет запрос");
                    log.AppendLine("  exact query " + view.Result?.Query.Json);
                    view.QuickProfile.IsChecked = true;
                    await HelpSystemTests.Delay(1200);

                    var mace = await Check1("weapon", """
                        Item Class: One Hand Maces
                        Rarity: Rare
                        Skull Smasher
                        Flanged Mace
                        --------
                        Physical Damage: 40-80 (augmented)
                        Critical Hit Chance: 5.00%
                        Attacks per Second: 1.45 (augmented)
                        --------
                        Item Level: 81
                        --------
                        90% increased Physical Damage
                        Adds 8 to 14 Physical Damage
                        10% increased Attack Speed
                        """);
                    Check(mace?.Query.Json.Contains("\"pdps\"") == true, "Окно: оружие ищется по pDPS");
                    var unique = await Check1("unique", """
                        Item Class: Wands
                        Rarity: Unique
                        Adonia's Ego
                        Siphoning Wand
                        --------
                        Item Level: 82
                        --------
                        +139(100-150) to maximum Mana
                        +3 to Level of all Spell Skills
                        30(15-30)% increased Cast Speed
                        --------
                        Corrupted
                        """);
                    Check((string?)unique?.Query.Body["query"]?["name"] == "Adonia's Ego", "Окно: уникальный предмет ищется по имени и роллам");
                    view.DiagnosticsExpander.IsExpanded = true;
                    await HelpSystemTests.Delay(300);
                    HelpSystemTests.Shot(window, home, $"price-{mode}-diagnostics");
                    Check(view.DiagnosticsBox.Text.Contains("Запрос (") && view.DiagnosticsBox.Text.Contains("Показано в таблице"), "Окно: диагностика заполнена");
                    code = failed == 0 ? 0 : 1;
                }
                catch (Exception ex)
                {
                    log.AppendLine("FAIL exception " + ex);
                    code = 1;
                }
                finally
                {
                    window.Close();
                    File.WriteAllText(Path.Combine(output, $"price-ui-{mode}.txt"), log.ToString());
                    Console.Write(log.ToString());
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return code;
    }

    /// <summary>Saved listings with spread prices and distinct sellers (test data, not market data).</summary>
    private sealed class FixtureProvider(string fetchFile) : IMarketDataProvider
    {
        public string Name => "Тестовые данные (не рынок)";
        public bool IsLive => true;
        public string SearchUrl(string league, JsonObject query) => new TradeClient(live: false).SearchUrl(league, query);

        public Task<MarketSearchResult> SearchAsync(string league, JsonObject query, int fetchLimit, CancellationToken ct)
        {
            var text = File.ReadAllText(fetchFile);
            var prices = new[] { 0.6, 0.8, 0.9, 1, 1, 1.1, 1.2, 1.4, 1.5, 2, 2.2, 9 };
            var entries = prices.Select((p, i) =>
            {
                var entry = JsonSerializer.Deserialize<TradeFetchRoot>(text)!.Result[0];
                entry.Id = "fixture-" + i;
                entry.Listing!.Price = new TradePrice { Type = "~price", Amount = p, Currency = "divine" };
                entry.Listing.Account = new TradeAccount { Name = "Seller#" + i };
                entry.Listing.Indexed = DateTimeOffset.UtcNow.AddHours(-i * 7);
                return entry;
            }).ToList();
            return Task.FromResult(new MarketSearchResult { Total = 37, Entries = entries });
        }
    }
}
