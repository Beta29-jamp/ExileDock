using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Controls;
using ExileCore.App.Help;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using Path = System.IO.Path;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using ToolTip = System.Windows.Controls.ToolTip;

/// <summary>
/// The Evaluate overlay in a real window while the main window stays closed (spec tests S–Y). Screenshots are rendered
/// from the overlay's own visuals, so nothing else on the desktop is captured. "offline" uses one saved real listing and
/// test data; "live" searches the trade site's public search. The game is never started or controlled.
/// </summary>
internal static class EvaluateUiTests
{
    private const string Fire = "explicit.stat_3962278098";
    private const string Mana = "explicit.stat_1050105434";
    private const string Physical = "explicit.stat_3032590688";

    internal static int Run(string repo, string output, string mode)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var screens = Path.Combine(output, "screens");
        Directory.CreateDirectory(screens);
        var log = new StringBuilder();
        var failed = 0;
        void Check(string id, bool ok, string what, string? detail = null)
        {
            if (!ok) failed++;
            log.AppendLine($"{(ok ? "PASS" : "FAIL")} {id} — {what}{(detail is null ? "" : " :: " + detail)}");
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
                services.Settings.League = "Forbidden Rites";
                LearningService.Instance.Enabled = false;
                // Constructed like a start in the tray: it is never shown.
                var main = new MainWindow(services);
                var overlay = new EvaluateOverlay(services);
                var session = services.Session;
                try
                {
                    if (mode == "live") await Live(repo, screens, services, session, overlay, Check, log);
                    else if (mode == "live-ru") await LiveRussian(repo, screens, session, overlay, Check, log);
                    else await Offline(repo, screens, services, session, overlay, Check, log);
                    Check("S", !main.IsVisible, "Главное окно ни разу не открывалось");
                    code = failed == 0 ? 0 : 1;
                }
                catch (Exception ex)
                {
                    log.AppendLine("FAIL exception " + ex);
                    code = 1;
                }
                finally
                {
                    overlay.CloseForExit();
                    main.Close();
                    log.AppendLine($"TOTAL {log.ToString().Split('\n').Count(l => l.StartsWith("PASS"))} passed, {failed} failed");
                    File.WriteAllText(Path.Combine(output, $"evaluate-ui-{mode}.txt"), log.ToString());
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

    private delegate void Checker(string id, bool ok, string what, string? detail = null);

    private static async Task Live(string repo, string screens, AppServices services, PriceSession session, EvaluateOverlay overlay,
        Checker check, StringBuilder log)
    {
        var clock = Stopwatch.StartNew();
        check("S", await session.LoadAsync(EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt"), autoSearch: false), "Предмет загружен");
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(400);
        log.AppendLine($"load + show: {clock.ElapsedMilliseconds} ms");
        // The three rows of the user's screenshots, chosen by clicking them.
        foreach (var row in session.State!.Rows.Where(r => r.Selectable).ToList())
        {
            var wanted = row.Kind == FilterKind.Stat && row.TradeId is Fire or Mana or Physical;
            if (row.Enabled != wanted) await ClickRow(overlay, row.Key);
        }
        check("T", session.State.Active.Select(r => r.TradeId).Order().SequenceEqual(new[] { Fire, Mana, Physical }.Order()), "Выбраны три свойства щелчком по строке");

        async Task<SmartPriceResult?> Search(string name)
        {
            var timer = Stopwatch.StartNew();
            Click(overlay.SearchButton);
            await HelpSystemTests.Until(() => !session.IsSearching && session.Result is not null && !session.IsStale, 90);
            await HelpSystemTests.Delay(300);
            var r = session.Result!;
            log.AppendLine($"{name}: {timer.ElapsedMilliseconds} ms, status {r.Status}, found {r.Estimate.Found}, loaded {r.Listings.Count}, " +
                           $"used {r.Estimate.Used}, market {r.Estimate.Market:0.###} div, reliability {r.Estimate.ReliabilityLabel}");
            log.AppendLine("  query " + r.Query.Json);
            foreach (var listing in r.Listings.Take(12))
                log.AppendLine($"    {listing.PriceText}, ilvl {listing.ItemLevel}, quality {listing.Quality}, indexed {listing.Indexed:yyyy-MM-dd}, similarity {listing.Similarity}%");
            return r;
        }

        var quick = await Search("quick (values of the item)");
        check("J", quick!.Status == PriceRunStatus.Ok && quick.Estimate.Found >= 1, "Живой поиск: мгновенная покупка находит аналоги", $"{quick.Status} {quick.Estimate.Found}");
        check("G", quick.Listings.All(l => PriceEstimator.ValueOf(l, Fire) >= 36 && PriceEstimator.ValueOf(l, Mana) >= 169 && PriceEstimator.ValueOf(l, Physical) >= 23),
            "Каждый загруженный лот удовлетворяет всем трём порогам");
        Capture(overlay, screens, "evaluate-live-1-results");
        overlay.Scroll.ScrollToTop();
        await HelpSystemTests.Delay(150);
        Capture(overlay, screens, "evaluate-live-0-modifiers");

        Click(overlay.BroadProfile);
        await HelpSystemTests.Delay(300);
        var broad = await Search("broad -10%");
        check("I", broad!.Estimate.Found >= quick.Estimate.Found, "Широкий поиск находит не меньше быстрого", $"{quick.Estimate.Found} → {broad.Estimate.Found}");
        Capture(overlay, screens, "evaluate-live-2-broad");
        await TooltipShot(overlay, screens, "evaluate-live-3-listing-preview");

        // 2.17: the header filters on the live search, checked against what the offered items really have.
        async Task Type(string box, string value)
        {
            var field = Named<TextBox>(overlay, box);
            Keyboard.Focus(field);
            // As typing over the content does: the box is edited even when the new text equals the old one.
            field.Text = "";
            field.Text = value;
            Keyboard.Focus(overlay.SearchButton);
            await HelpSystemTests.Delay(60);
        }
        overlay.Activate();
        await Type("Уровень предмета: минимум", "80");
        await Type("Уровень предмета: максимум", "85");
        await Type("Требуемый уровень: максимум", "60");
        await Type("Качество: минимум", "20");
        var filtered = await Search("broad + ilvl 80-85, required level <= 60, quality >= 20");
        log.AppendLine("    required levels: " + string.Join(", ", filtered!.Listings.Select(l => l.RequiredLevel?.ToString() ?? "?")));
        check("B", filtered.Query.Json.Contains("\"ilvl\":{\"min\":80,\"max\":85}") && filtered.Query.Json.Contains("\"lvl\":{\"max\":60}") &&
                   filtered.Query.Json.Contains("\"quality\":{\"min\":20}") &&
                   filtered.Status is PriceRunStatus.Ok or PriceRunStatus.NoListings && filtered.Listings.Count > 0 &&
                   filtered.Listings.All(l => l.ItemLevel is >= 80 and <= 85 && l.Quality >= 20 && l.RequiredLevel is null or <= 60),
            "Живой поиск: площадка приняла уровни и качество, все лоты им удовлетворяют", $"{filtered.Status} {filtered.Estimate.Found}");
        Capture(overlay, screens, "refine-live-1-filtered");
        Capture(overlay.ItemCard, screens, "refine-live-0-header");
        Capture(overlay.EstimateCard, screens, "refine-live-2-estimate");
        ContextHelp.Open(overlay.EstimateHelp, pinned: true);
        await HelpSystemTests.Delay(250);
        Capture(ContextHelp.Card!, screens, "refine-live-3-tooltip");
        ContextHelp.Close();
        await Type("Требуемый уровень: максимум", "55");
        var lower = await Search("the same with required level <= 55");
        log.AppendLine("    required levels: " + string.Join(", ", lower!.Listings.Select(l => l.RequiredLevel?.ToString() ?? "?")));
        check("D", lower.Status is PriceRunStatus.Ok or PriceRunStatus.NoListings && lower.Estimate.Found <= filtered.Estimate.Found &&
                   lower.Listings.All(l => l.RequiredLevel is null or <= 55), "Живой поиск: требуемый уровень действительно ограничивает", $"{filtered.Estimate.Found} → {lower.Estimate.Found}");
        Click(overlay.RestoreButton);
        await HelpSystemTests.Delay(150);
        foreach (var row in session.State!.Rows.Where(r => r.Selectable).ToList())
        {
            var wanted = row.Kind == FilterKind.Stat && row.TradeId is Fire or Mana or Physical;
            if (row.Enabled != wanted) await ClickRow(overlay, row.Key);
        }
        Click(overlay.BroadProfile);
        overlay.RarityCombo.SelectedIndex = 0;
        await HelpSystemTests.Delay(150);
        var anyRarity = await Search("broad, any rarity");
        check("A", anyRarity!.Status == PriceRunStatus.Ok && anyRarity.Estimate.Found >= broad.Estimate.Found && !anyRarity.Query.Json.Contains("\"rarity\""),
            "Живой поиск: «Любая» редкость находит не меньше", $"{broad.Estimate.Found} → {anyRarity.Estimate.Found}");
        overlay.RarityCombo.SelectedIndex = 3;
        await HelpSystemTests.Delay(80);

        overlay.ListingCombo.SelectedIndex = 2; // in person only: the search 2.15 sent
        await HelpSystemTests.Delay(200);
        var online = await Search("broad, in person (online) — the listing type of 2.15");
        log.AppendLine($"  in person: {online!.Estimate.Found}, instant buyout: {broad.Estimate.Found}");
        Capture(overlay, screens, "evaluate-live-4-in-person");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(screens)!, "live-trace.txt"), session.Diagnostics());
    }

    /// <summary>
    /// A real item text from the Russian client in the overlay, with the language pack named by EXILECORE_LANGUAGE_PACK
    /// (the application's own loading): the profiles, then each way the overlay offers to widen an empty search.
    /// </summary>
    private static async Task LiveRussian(string repo, string screens, PriceSession session, EvaluateOverlay overlay, Checker check, StringBuilder log)
    {
        var text = EvaluateTests.Fixture(repo, "Screens/ring-ru.real.txt");
        log.AppendLine($"language {GameLocalization.Language}; {GameLocalization.Status}");
        check("S", GameLocalization.ItemNames is not null, "Языковой пакет подключён приложением");
        check("S", await session.LoadAsync(text, autoSearch: false), "Русский предмет загружен");
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(400);
        log.AppendLine("rows: " + string.Join(" | ", session.State!.Rows.Select(r => $"{r.ItemText} = {r.TradeId} [{(r.Enabled ? "on" : "off")}]")));

        async Task<SmartPriceResult> Search(string name)
        {
            Click(overlay.SearchButton);
            await HelpSystemTests.Until(() => !session.IsSearching && session.Result is not null && !session.IsStale, 120);
            await HelpSystemTests.Delay(300);
            var r = session.Result!;
            log.AppendLine($"{name}: status {r.Status}, found {r.Estimate.Found}, loaded {r.Listings.Count}, market {r.Estimate.Market:0.###} div; " +
                           $"headline «{overlay.PriceMain.Text}»");
            log.AppendLine("  query " + r.Query.Json);
            foreach (var listing in r.Listings.Take(6))
                log.AppendLine($"    {listing.PriceText}, ilvl {listing.ItemLevel}, similarity {listing.Similarity}%");
            return r;
        }

        var quick = await Search("quick");
        Capture(overlay, screens, "ru-ring-1-quick");
        log.AppendLine("offered: " + string.Join(" | ", quick.Suggestions.Select(s => s.Label)));
        check("R", quick.Status is PriceRunStatus.Ok or PriceRunStatus.NoListings && !quick.Query.Json.Contains('А'),
            "Быстрый поиск по русскому предмету дошёл до площадки с английским запросом", $"{quick.Status} {quick.Estimate.Found}");
        foreach (var suggestion in quick.Suggestions.Take(4))
        {
            await session.LoadAsync(text, autoSearch: false);
            Click(overlay.QuickProfile);
            await HelpSystemTests.Delay(150);
            await Search("quick");
            var offered = session.Result!.Suggestions.FirstOrDefault(s => s.Label == suggestion.Label);
            if (offered is null) continue;
            await session.ApplyAsync(offered);
            await HelpSystemTests.Until(() => !session.IsSearching && session.Result is not null && !session.IsStale, 120);
            await HelpSystemTests.Delay(300);
            var r = session.Result!;
            log.AppendLine($"«{suggestion.Label}»: status {r.Status}, found {r.Estimate.Found}, loaded {r.Listings.Count}, market {r.Estimate.Market:0.###} div");
            if (r.Listings.Count > 0) Capture(overlay, screens, "ru-ring-2-" + suggestion.Label.Length);
        }
        await session.LoadAsync(text, autoSearch: false);
        Click(overlay.ExactProfile);
        await HelpSystemTests.Delay(150);
        await Search("exact");
    }

    private static async Task Offline(string repo, string screens, AppServices services, PriceSession session, EvaluateOverlay overlay,
        Checker check, StringBuilder log)
    {
        var entries = Listings(repo);
        var fake = new EvaluateTests.FakeProvider(() => EvaluateTests.Found(Listings(repo)));
        var real = services.SmartPrice;
        services.SmartPrice = new SmartPriceService(fake, (_, _) => Task.FromResult(EvaluateTests.Rates()));

        var advanced = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
        // Warm the catalogues once so the timings below measure the overlay, not the first catalogue load.
        var clock = Stopwatch.StartNew();
        await services.PriceSchema.GetAsync(CancellationToken.None);
        await services.GetTierResolverAsync();
        log.AppendLine($"catalogue and tier data (once): {clock.ElapsedMilliseconds} ms");

        clock.Restart();
        check("S", await session.LoadAsync(advanced), "Предмет из буфера принят сессией без главного окна");
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(50);
        var firstShow = clock.Elapsed.TotalMilliseconds;
        log.AppendLine($"first check and first overlay open: {firstShow:0} ms");
        await HelpSystemTests.Delay(300);
        check("S", overlay.IsVisible && overlay.ItemName.Text == "Storm Circle" && overlay.QualityText.Text.Contains("огня: +20%"),
            "Оверлей показывает предмет и качество огня", overlay.QualityText.Text);
        check("S", fake.Calls == 1 && session.Result?.Status == PriceRunStatus.Ok, "Первый поиск выполнен автоматически (настройка включена)");
        var rows = Descendants<TextBlock>(overlay).Select(t => t.Text).ToList();
        check("E", rows.Contains("36% increased Fire Damage") && rows.Contains("+13% to all Elemental Resistances") &&
                   rows.Any(t => t.Contains("78")) && rows.Any(t => t.Contains("52")), "Строки показаны с итоговыми значениями и суммами");
        check("7", overlay.AffixText.Text.Contains("6 модификаторов") && overlay.ModifiableText.Text == "Можно модифицировать", "Аффиксы и состояние предмета", overlay.AffixText.Text);
        Capture(overlay, screens, "evaluate-offline-1-opened");

        // T — rows, check boxes.
        foreach (var row in session.State!.Rows.Where(r => r.Selectable).ToList())
        {
            var wanted = row.Kind == FilterKind.Stat && row.TradeId is Fire or Mana or Physical;
            if (row.Enabled != wanted) await ClickRow(overlay, row.Key);
        }
        var fireKey = session.State.Rows.First(r => r.TradeId == Fire).Key;
        check("T", session.State.Active.Count() == 3 && Equals(overlay.SearchButton.Content, "Найти похожие предметы (3)"), "Щелчок по строке выбирает свойство; счётчик на кнопке",
            $"{overlay.SearchButton.Content}");
        check("T", overlay.AlertText.IsVisible && overlay.AlertText.Text.StartsWith("Фильтры изменены") && !overlay.CopyPriceButton.IsEnabled, "После изменения старый результат помечен устаревшим, цена не копируется");
        var box = Element<CheckBox>(overlay, fireKey);
        box.IsChecked = false;
        await HelpSystemTests.Delay(100);
        var off = !session.State.Rows.First(r => r.Key == fireKey).Enabled;
        box.IsChecked = true;
        await HelpSystemTests.Delay(100);
        check("T", off && session.State.Rows.First(r => r.Key == fireKey).Enabled, "Флажок строки работает в обе стороны");
        Capture(overlay, screens, "evaluate-offline-2-selection");

        // T / U — Min and Max, Enter, invalid input.
        overlay.Activate();
        var min = Element<TextBox>(overlay, fireKey, "Минимум");
        Mouse(min);
        await HelpSystemTests.Delay(60);
        check("T", session.State.Rows.First(r => r.Key == fireKey).Enabled, "Щелчок по полю числа не снимает выбор строки");
        Keyboard.Focus(min);
        await HelpSystemTests.Delay(80);
        check("U", min.IsKeyboardFocused && overlay.IsActive, "Клавиатура принадлежит полю в оверлее",
            $"focused {min.IsKeyboardFocused}, active {overlay.IsActive}");
        var calls = fake.Calls;
        min.Text = "3";
        min.Text = "35";
        check("T", fake.Calls == calls, "Набор цифр не отправляет запросы");
        var max = Element<TextBox>(overlay, fireKey, "Максимум");
        Keyboard.Focus(max);
        max.Text = "40";
        Press(max, Key.Enter);
        await HelpSystemTests.Until(() => !session.IsSearching && !session.IsStale, 20);
        check("T", fake.Calls == calls + 1 && fake.LastQuery!.Contains("\"value\":{\"min\":35,\"max\":40}"), "Enter запускает поиск с введёнными Min и Max", fake.LastQuery);
        Capture(overlay, screens, "evaluate-offline-3-min-max");
        Keyboard.Focus(min);
        min.Text = "abc";
        Press(min, Key.Enter);
        await HelpSystemTests.Delay(150);
        check("T", fake.Calls == calls + 1 && overlay.RowModels.Any(r => r.IsInvalid) && session.State.Rows.First(r => r.Key == fireKey).Min == 35,
            "Неверное число показано как ошибка и не отправляется");
        min.Text = "50";
        Press(min, Key.Enter);
        await HelpSystemTests.Delay(150);
        check("T", fake.Calls == calls + 1 && overlay.RowModels.Any(r => r.Invalid == "Минимум больше максимума."), "Min больше Max не отправляется");
        min.Text = "-5";
        Keyboard.Focus(max);
        max.Text = "";
        Keyboard.ClearFocus();
        await HelpSystemTests.Delay(150);
        var edited = session.State.Rows.First(r => r.Key == fireKey);
        check("T", edited is { Min: -5, Max: null } && !session.CurrentQuery!.Json.Contains("\"max\""), "Отрицательное значение и пустая граница (без max в запросе)", $"{edited.Min} {edited.Max}");
        Click(overlay.RestoreButton);
        await HelpSystemTests.Delay(150);
        check("T", session.State.Rows.First(r => r.Key == fireKey) is { IsManual: false, Min: 36 }, "«Восстановить автовыбор» возвращает значения предмета");
        foreach (var row in session.State.Rows.Where(r => r.Selectable).ToList())
        {
            var wanted = row.Kind == FilterKind.Stat && row.TradeId is Fire or Mana or Physical;
            if (row.Enabled != wanted) await ClickRow(overlay, row.Key);
        }

        // Q — profiles.
        Click(overlay.BroadProfile);
        await HelpSystemTests.Delay(200);
        check("Q", session.State.Active.Count() == 3 && session.State.Rows.First(r => r.TradeId == Fire).Min == 32 && Element<TextBox>(overlay, fireKey, "Минимум").Text == "32",
            "«Широкий» сохраняет выбор и показывает новые границы");
        Click(overlay.QuickProfile);
        await HelpSystemTests.Delay(200);

        // T — combos and extra conditions.
        overlay.ListingCombo.SelectedIndex = 1;
        overlay.ListedCombo.SelectedIndex = 3;
        overlay.CurrencyCombo.SelectedIndex = 2;
        await HelpSystemTests.Delay(100);
        var q = session.CurrentQuery!.Json;
        check("T", q.Contains("\"option\":\"available\"") && q.Contains("\"indexed\":{\"option\":\"1week\"}") && q.Contains("\"price\":{\"option\":\"exalted\"}"),
            "Списки меняют тип торговли, срок и валюту запроса", q);
        overlay.ListingCombo.SelectedIndex = 0;
        overlay.ListedCombo.SelectedIndex = 0;
        overlay.CurrencyCombo.SelectedIndex = 0;
        var qualityMin = Named<TextBox>(overlay, "Качество: минимум");
        Keyboard.Focus(qualityMin);
        qualityMin.Text = "10";
        Press(qualityMin, Key.Enter);
        await HelpSystemTests.Until(() => !session.IsSearching && !session.IsStale, 20);
        check("E", fake.LastQuery!.Contains("\"quality\":{\"min\":10}") && session.State.Quality.Enabled, "Число в поле качества включает фильтр и попадает в запрос");
        Named<CheckBox>(overlay, "Учитывать: качество").IsChecked = false;
        await HelpSystemTests.Delay(80);
        await session.SearchAsync();
        check("F", !fake.LastQuery!.Contains("\"quality\""), "Выключенный галочкой фильтр качества не отправляется");

        // Search from the button, listings, sorting, preview, exclusion.
        calls = fake.Calls;
        Click(overlay.RefreshButton);
        await HelpSystemTests.Until(() => !session.IsSearching && fake.Calls == calls + 1, 20);
        await HelpSystemTests.Delay(250);
        var listed = overlay.ListingsList.Items.Cast<object>().ToList();
        check("S", listed.Count == 5 && overlay.PriceMain.Text.StartsWith("≈ ") && overlay.CopyPriceButton.IsEnabled,
            "Объявления и оценка показаны в оверлее", $"{listed.Count} лотов, {overlay.PriceMain.Text}");
        Capture(overlay, screens, "evaluate-offline-4-results");
        string First() => ((dynamic)overlay.ListingsList.Items[0]!).Listing.Id;
        var cheapest = First();
        Click(overlay.SortLevel);
        await HelpSystemTests.Delay(100);
        var byLevel = ((IEnumerable<object>)overlay.ListingsList.Items.Cast<object>()).Select(i => (int?)((dynamic)i).Listing.ItemLevel).ToList();
        Click(overlay.SortPrice);
        await HelpSystemTests.Delay(100);
        check("T", byLevel.SequenceEqual(byLevel.OrderByDescending(x => x)) && First() == cheapest, "Сортировка по уровню и обратно по цене", string.Join(",", byLevel));
        await TooltipShot(overlay, screens, "evaluate-offline-5-listing-preview");
        var include = Descendants<CheckBox>(overlay.ListingsList).First();
        var removed = ((dynamic)include.DataContext).Listing as MarketListing;
        calls = fake.Calls;
        include.IsChecked = false;
        Click(include);
        await HelpSystemTests.Delay(150);
        check("T", removed is { ExcludedByUser: true, Excluded: true } && fake.Calls == calls, "Галочка исключает лот из оценки без нового запроса");

        // Help card inside the overlay.
        var help = Descendants<HelpIcon>(overlay).First(h => h.Topic == "Overlay.Min");
        ContextHelp.Open(help, pinned: true);
        await HelpSystemTests.Delay(200);
        check("H", ContextHelp.IsOpen && ContextHelp.OpenTopic == "Overlay.Min", "Подсказка «?» открывается в оверлее");
        Press(overlay, Key.Escape);
        await HelpSystemTests.Delay(150);
        check("V", !ContextHelp.IsOpen && overlay.IsVisible, "Первый Esc закрывает подсказку, не окно");
        LearningService.Instance.Enabled = true;
        services.Settings.OverlayLessonDone = false;
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(150);
        var lesson = overlay.Lesson.IsVisible;
        overlay.Scroll.ScrollToTop();
        await HelpSystemTests.Delay(150);
        Capture(overlay, screens, "evaluate-offline-6-lesson");
        Click(overlay.LessonButton);
        await HelpSystemTests.Delay(100);
        check("H", lesson && !overlay.Lesson.IsVisible && services.Settings.OverlayLessonDone, "Урок виден в режиме обучения и больше не показывается после «Понятно»");
        LearningService.Instance.Enabled = false;

        // W / P — the next item replaces the session in the same window.
        var windows = Application.Current.Windows.Count;
        fake.Delay = 400;
        var first = session.LoadAsync(advanced);
        await Task.Delay(40);
        fake.Delay = 20;
        var second = session.LoadAsync(PriceCheckerTests.StrongRing);
        await Task.WhenAll(first, second);
        await HelpSystemTests.Delay(600);
        check("P", session.Result?.Item.BaseType == "Sapphire Ring" && !session.IsStale, "Ответ прежнего предмета не перезаписал новый", session.Result?.Item.BaseType);
        check("W", overlay.IsVisible && overlay.ItemBase.Text == "Sapphire Ring" && Application.Current.Windows.Count == windows,
            "Новый предмет открывается в том же окне");
        fake.Delay = 0;

        // Shared state: a change from the price page's side shows up in the overlay.
        var health = session.State!.Rows.First(r => r.TradeId == "explicit.stat_3299347043" && r.Kind == FilterKind.Stat);
        session.SetBounds(health, 50, null, origin: "page");
        await HelpSystemTests.Delay(150);
        check("H", Element<TextBox>(overlay, health.Key, "Минимум").Text == "50", "Изменение из другого окна видно в оверлее (одна сессия)");

        // Currency item.
        var currencyOk = await session.LoadAsync("Item Class: Stackable Currency\nRarity: Currency\nExalted Orb\n--------\nStack Size: 3/20", autoSearch: false);
        await HelpSystemTests.Delay(300);
        check("S", currencyOk && overlay.ItemBody.Visibility == Visibility.Collapsed, "Валюта показывается курсом без таблицы свойств");

        // V — Escape.
        await session.LoadAsync(advanced);
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(200);
        Press(overlay, Key.Escape);
        await HelpSystemTests.Delay(100);
        check("V", !overlay.IsVisible, "Esc закрывает оверлей");
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(150);
        check("W", overlay.IsVisible && overlay.ItemName.Text == "Storm Circle", "Повторное открытие показывает ту же сессию");
        Click(overlay.CloseButton);
        await HelpSystemTests.Delay(80);
        check("V", !overlay.IsVisible, "Кнопка ✕ закрывает оверлей");

        // Foreground following (the game is simulated by the two flags the main window passes).
        services.Settings.OverlayPinned = false;
        services.Settings.OverlayTakesFocus = false;
        overlay.ShowOverlay(fromGame: true);
        await HelpSystemTests.Delay(80);
        overlay.ForegroundChanged(gameInFront: false, ownInFront: true);
        var staysForOwn = overlay.IsVisible;
        overlay.ForegroundChanged(false, false);
        var hidden = !overlay.IsVisible && overlay.HiddenBySwitch;
        overlay.ForegroundChanged(true, false);
        var back = overlay.IsVisible;
        services.Settings.OverlayPinned = true;
        overlay.ForegroundChanged(false, false);
        var pinned = overlay.IsVisible;
        services.Settings.OverlayPinned = false;
        overlay.GameClosed();
        check("U", staysForOwn && hidden && back && pinned && !overlay.IsVisible,
            "Скрывается при чужом окне, возвращается с игрой, закреплённый остаётся, при выходе игры скрывается");

        // Placement.
        var area = new System.Drawing.Rectangle(0, 0, 1920, 1040);
        check("DPI", EvaluateOverlay.DefaultPosition(area, 1500, 460, 16) == (16, 16) && EvaluateOverlay.DefaultPosition(area, 300, 460, 16) == (1920 - 460 - 16, 16),
            "Окно встаёт с противоположной от курсора стороны");
        check("DPI", EvaluateOverlay.Reachable(area, new(100, 20)) && !EvaluateOverlay.Reachable(area, new(5000, 20)) && !EvaluateOverlay.Reachable(area, new(100, -300)),
            "Сохранённая позиция вне экрана отвергается");
        services.Settings.EvaluateLeft = 90000;
        services.Settings.EvaluateTop = 90000;
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(200);
        var screenRect = System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea).ToList();
        var corner = overlay.PointToScreen(new System.Windows.Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(overlay);
        var window = new System.Drawing.Rectangle((int)corner.X, (int)corner.Y, (int)(overlay.ActualWidth * dpi.DpiScaleX), (int)(overlay.ActualHeight * dpi.DpiScaleY));
        check("DPI", screenRect.Any(s => s.Contains(window)), "Окно целиком в рабочей области, даже если монитор с сохранённой позицией отключён",
            $"{window} scale {dpi.DpiScaleX} screens {string.Join(";", screenRect)}");
        overlay.Width = 400;
        await HelpSystemTests.Delay(200);
        overlay.Scroll.ScrollToTop();
        Capture(overlay, screens, "evaluate-offline-7-narrow-400");
        overlay.Width = 460;
        overlay.HideOverlay();

        await Refinement(repo, screens, services, session, overlay, check, log);

        // Y — provider unavailable and manual prices.
        services.SmartPrice = new SmartPriceService(new OfficialTradeProvider(new TradeClient(Path.Combine(screens, "..", "offline-cache"), live: false)),
            (_, _) => Task.FromResult(EvaluateTests.Rates()));
        await session.LoadAsync(advanced);
        overlay.ShowOverlay();
        await HelpSystemTests.Delay(300);
        check("Y", session.Result?.Status == PriceRunStatus.ProviderUnavailable && overlay.StateText.Text == "API НЕДОСТУПЕН" &&
                   overlay.PriceMain.Text == "Не удалось выполнить поиск" && overlay.AlertText.IsVisible &&
                   overlay.ManualExpander.IsVisible && overlay.TradeButton.IsEnabled, "Нет провайдера: причина, без выдуманной цены, Trade и ручной ввод",
            $"{overlay.StateText.Text} / {overlay.PriceMain.Text}");
        overlay.ManualExpander.IsExpanded = true;
        overlay.ManualBox.Text = "12 divine\n15 divine\n20 divine";
        Click(overlay.ManualButton);
        await HelpSystemTests.Until(() => session.Result?.Status == PriceRunStatus.Manual, 30);
        await HelpSystemTests.Delay(250);
        check("Y", overlay.PriceMain.Text.Contains("15"), "Ручная оценка прямо в оверлее", overlay.PriceMain.Text);
        overlay.EstimateCard.BringIntoView();
        await HelpSystemTests.Delay(150);
        Capture(overlay, screens, "evaluate-offline-8-unavailable-manual");
        overlay.HideOverlay();

        // X — 100 sessions with the local provider: no growth in windows, handlers or steady memory.
        services.SmartPrice = new SmartPriceService(new EvaluateTests.FakeProvider(() => EvaluateTests.Found(Listings(repo))),
            (_, _) => Task.FromResult(EvaluateTests.Rates()));
        var items = new[] { advanced, PriceCheckerTests.StrongRing, PriceCheckerTests.Mace, EvaluateTests.Fixture(repo, "storm-circle-plain.reconstructed.txt") };
        async Task<(double Load, double Show, double Results)> Cycle(int i)
        {
            var timer = Stopwatch.StartNew();
            await session.LoadAsync(items[i % items.Length], autoSearch: false);
            var load = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            overlay.ShowOverlay();
            await HelpSystemTests.Idle();
            var show = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            await session.SearchAsync(bypassCache: true);
            await HelpSystemTests.Idle();
            var results = timer.Elapsed.TotalMilliseconds;
            overlay.HideOverlay();
            await HelpSystemTests.Idle();
            return (load, show, results);
        }
        for (var i = 0; i < 12; i++) await Cycle(i);
        (long Memory, int Handles, int Windows, int Handlers, long Managed) Measure()
        {
            for (var i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using var process = Process.GetCurrentProcess();
            var field = typeof(PriceSession).GetField("Changed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var handlers = (field.GetValue(session) as Delegate)?.GetInvocationList().Length ?? 0;
            return (process.PrivateMemorySize64, process.HandleCount, Application.Current.Windows.Count, handlers, GC.GetTotalMemory(true));
        }
        var before = Measure();
        var times = new List<(double Load, double Show, double Results)>();
        var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++) times.Add(await Cycle(i));
        var elapsed = wall.Elapsed;
        var cpu = Process.GetCurrentProcess().TotalProcessorTime - cpuBefore;
        var middle = Measure();
        for (var i = 0; i < 100; i++) await Cycle(i);
        var after = Measure();
        double Median(IEnumerable<double> values) { var v = values.OrderBy(x => x).ToList(); return v[v.Count / 2]; }
        double P95(IEnumerable<double> values) { var v = values.OrderBy(x => x).ToList(); return v[(int)(v.Count * 0.95) - 1]; }
        log.AppendLine($"PERF 100 sessions: load median {Median(times.Select(t => t.Load)):0.0} ms (p95 {P95(times.Select(t => t.Load)):0.0}), " +
                       $"overlay open median {Median(times.Select(t => t.Show)):0.0} ms (p95 {P95(times.Select(t => t.Show)):0.0}), " +
                       $"search+render median {Median(times.Select(t => t.Results)):0.0} ms (p95 {P95(times.Select(t => t.Results)):0.0})");
        log.AppendLine($"PERF CPU during 100 sessions: {cpu.TotalSeconds:0.0} s of {elapsed.TotalSeconds:0.0} s wall");
        log.AppendLine($"PERF private memory: after warm-up {before.Memory / 1048576.0:0.0} MB, after 100 {middle.Memory / 1048576.0:0.0} MB, after 200 {after.Memory / 1048576.0:0.0} MB; " +
                       $"managed {before.Managed / 1048576.0:0.0} → {middle.Managed / 1048576.0:0.0} → {after.Managed / 1048576.0:0.0} MB");
        log.AppendLine($"PERF handles {before.Handles} → {middle.Handles} → {after.Handles}; windows {before.Windows} → {after.Windows}; session handlers {before.Handlers} → {after.Handlers}");

        var parse = Stopwatch.StartNew();
        var schema = session.Schema!;
        for (var i = 0; i < 500; i++) PriceItemParser.Parse(items[i % items.Length]);
        var parseMs = parse.Elapsed.TotalMilliseconds / 500;
        parse.Restart();
        for (var i = 0; i < 500; i++)
        {
            var item = PriceItemParser.Parse(items[i % items.Length]);
            var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, null, out _) };
            PriceRowBuilder.ApplyProfile(state, item, PriceProfile.Quick);
            TradeQueryBuilder.Build(item, state, schema);
        }
        log.AppendLine($"PERF parse {parseMs:0.000} ms/item; parse + rows + query {parse.Elapsed.TotalMilliseconds / 500:0.000} ms/item");
        check("X", after.Windows == before.Windows && after.Handlers == before.Handlers && after.Managed - middle.Managed < 8 * 1048576 &&
                   after.Handles - middle.Handles < 100,
            "200 открытий: окна и подписки не растут, память и дескрипторы выходят на плато");
        services.SmartPrice = real;
        _ = entries;
    }

    /// <summary>Spec tests of 2.17: the editable header, the compact estimate, its «?», the menus and the layout.</summary>
    private static async Task Refinement(string repo, string screens, AppServices services, PriceSession session, EvaluateOverlay overlay, Checker check,
        StringBuilder log)
    {
        var fake = new EvaluateTests.FakeProvider(() => EvaluateTests.Found(Listings(repo)));
        services.SmartPrice = new SmartPriceService(fake, (_, _) => Task.FromResult(EvaluateTests.Rates()));
        var advanced = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
        await session.LoadAsync(advanced);
        overlay.ShowOverlay();
        overlay.Height = 920;
        overlay.Width = 460;
        await HelpSystemTests.Delay(350);
        var item = session.Item!;
        var itemKey = item.SemanticKey();
        var state = session.State!;
        TextBox Box(string name) => Named<TextBox>(overlay, name);
        CheckBox Toggle(string name) => Named<CheckBox>(overlay, name);

        check("H1", overlay.RarityOriginal.Text.Length > 0 && overlay.RarityCheck.IsChecked == true && Box("Уровень предмета: минимум").Text == "80" &&
                    Box("Требуемый уровень: максимум").Text == "60" && Box("Качество: минимум").Text == "20" &&
                    Toggle("Учитывать: уровень предмета").IsChecked == false && Toggle("Учитывать: требуемый уровень").IsChecked == false,
            "Шапка: значения предмета в полях, уровни и качество выключены, редкость включена");
        var visibleText = Descendants<TextBlock>(overlay.ItemCard).Where(x => x.IsVisible).Select(x => x.Text).ToList();
        check("H1", visibleText.Contains("Уровень предмета") && visibleText.Contains("80") && visibleText.Contains("60") && visibleText.Contains("+20%"),
            "Фактические значения предмета подписаны рядом с названиями");
        overlay.Scroll.ScrollToTop();
        await HelpSystemTests.Delay(120);
        Capture(overlay.ItemCard, screens, "refine-1-item-header");

        // A — rarity from the combo and its check box.
        overlay.RarityCombo.SelectedIndex = 2;
        await HelpSystemTests.Delay(60);
        var magic = session.CurrentQuery!.Json;
        overlay.RarityCombo.SelectedIndex = 0;
        await HelpSystemTests.Delay(60);
        var any = session.CurrentQuery!.Json;
        var unchecked_ = overlay.RarityCheck.IsChecked == false;
        overlay.RarityCheck.IsChecked = true;
        Click(overlay.RarityCheck);
        await HelpSystemTests.Delay(60);
        check("A", magic.Contains("\"rarity\":{\"option\":\"magic\"}") && !any.Contains("\"rarity\"") && unchecked_ &&
                   session.CurrentQuery!.Json.Contains("\"rarity\":{\"option\":\"rare\"}"),
            "Редкая → Магическая → Любая и обратно; галочка возвращает редкость предмета", session.CurrentQuery!.Json);

        // Passing through a box changes nothing; retyping the item's own value switches the filter on.
        var pass = Box("Требуемый уровень: максимум");
        overlay.Activate();
        Keyboard.Focus(pass);
        Keyboard.Focus(overlay.SearchButton);
        await HelpSystemTests.Delay(80);
        var untouched = !state.RequiredLevel.Enabled && !state.RequiredLevel.IsManual;
        Keyboard.Focus(pass);
        pass.Text = "6";
        pass.Text = "60";
        Keyboard.Focus(overlay.SearchButton);
        await HelpSystemTests.Delay(80);
        check("F", untouched && state.RequiredLevel is { Enabled: true, Max: 60 }, "Проход по полю не включает фильтр; ввод значения — включает",
            $"untouched {untouched}, enabled {state.RequiredLevel.Enabled}, max {state.RequiredLevel.Max}, manual {state.RequiredLevel.IsManual}, box {pass.Text}, active {overlay.IsActive}, visible {pass.IsVisible}");
        Toggle("Учитывать: требуемый уровень").IsChecked = false;
        await HelpSystemTests.Delay(60);

        // B–D — typed bounds.
        var calls = fake.Calls;
        var min = Box("Уровень предмета: минимум");
        var max = Box("Уровень предмета: максимум");
        Keyboard.Focus(min);
        min.Text = "80";
        Keyboard.Focus(max);
        max.Text = "85";
        var required = Box("Требуемый уровень: максимум");
        Keyboard.Focus(required);
        required.Text = "55";
        Keyboard.Focus(Box("Требуемый уровень: минимум"));
        await HelpSystemTests.Delay(80);
        check("B", state.ItemLevel is { Enabled: true, Min: 80, Max: 85 } && state.RequiredLevel is { Enabled: true, Max: 55 } && fake.Calls == calls &&
                   overlay.AlertText.Text.StartsWith("Фильтры изменены"),
            "Числа включают фильтры, запрос не отправляется, прежний результат помечен", $"{state.ItemLevel.Describe()} / {state.RequiredLevel.Describe()}");
        Capture(overlay.ItemCard, screens, "refine-2-header-min-max");
        Press(required, Key.Enter);
        await HelpSystemTests.Until(() => !session.IsSearching && !session.IsStale, 20);
        check("D", fake.LastQuery!.Contains("\"ilvl\":{\"min\":80,\"max\":85}") && fake.LastQuery.Contains("\"req_filters\":{\"filters\":{\"lvl\":{\"max\":55}}}"),
            "Enter отправляет оба уровня", fake.LastQuery);

        // H — invalid input blocks the search and is not corrected.
        calls = fake.Calls;
        Keyboard.Focus(min);
        min.Text = "90";
        Keyboard.Focus(max);
        await HelpSystemTests.Delay(100);
        var blocked = !overlay.SearchButton.IsEnabled && overlay.HeaderModels.Any(r => r.Invalid?.Contains("минимум больше максимума") == true);
        var typed = min.Text;
        session.SetRarity(false, "rare", "page");
        await HelpSystemTests.Delay(80);
        var stillTyped = min.Text;
        Press(min, Key.Enter);
        await HelpSystemTests.Delay(150);
        check("H", blocked && typed == "90" && stillTyped == "90" && fake.Calls == calls && state.ItemLevel.Min == 80,
            "Min больше Max: предупреждение, поиск заблокирован, введённое не заменено", overlay.SearchButton.Content?.ToString());
        Capture(overlay, screens, "refine-3-invalid-range");
        Keyboard.Focus(min);
        min.Text = "abc";
        Keyboard.Focus(max);
        await HelpSystemTests.Delay(60);
        var text = overlay.HeaderModels.First(r => r.Kind == ItemFilterKind.ItemLevel).Invalid;
        min.Text = "";
        Keyboard.Focus(min);
        Keyboard.Focus(max);
        await HelpSystemTests.Delay(80);
        check("G", text?.Contains("целое число") == true && overlay.SearchButton.IsEnabled && state.ItemLevel is { Min: null, Max: 85 } &&
                   session.CurrentQuery!.Json.Contains("\"ilvl\":{\"max\":85}"), "Не число — ошибка; очищенное поле не отправляется нулём");

        // I, J — the item and its modifiers stay as they were.
        var quality = Box("Качество: минимум");
        Keyboard.Focus(quality);
        quality.Text = "40";
        Keyboard.Focus(max);
        await HelpSystemTests.Delay(80);
        var shown = Descendants<TextBlock>(overlay).Select(x => x.Text).ToList();
        check("J", item.SemanticKey() == itemKey && item.Quality == 20 && shown.Contains("36% increased Fire Damage") && shown.Any(x => x.Contains("+78%")) &&
                   shown.Any(x => x.Contains("+52%")) && shown.Contains("24% к редкости предметов (сумма)") && shown.Contains("+20%"),
            "Поиск качества 40% не меняет предмет: 36%, 52, 78, 24 и качество +20% на месте");

        // Profiles keep typed conditions and say so; restore brings the item's values back.
        Click(overlay.ExactProfile);
        await HelpSystemTests.Delay(80);
        check("P", state.Quality.Min == 40 && overlay.FooterHint.Text.Contains("сохранены"), "Смена режима сохраняет введённые условия и сообщает об этом", overlay.FooterHint.Text);
        Click(overlay.RestoreButton);
        await HelpSystemTests.Delay(120);
        Click(overlay.QuickProfile);
        await HelpSystemTests.Delay(80);
        check("P", state.Quality is { Enabled: false, Min: 20 } && Box("Качество: минимум").Text == "20" && Box("Уровень предмета: минимум").Text == "80" &&
                   overlay.RarityCheck.IsChecked == true, "«Восстановить значения предмета» возвращает поля и режим");
        foreach (var row in session.State!.Rows.Where(r => r.Selectable).ToList())
        {
            var wanted = row.Kind == FilterKind.Stat && row.TradeId is Fire or Mana or Physical;
            if (row.Enabled != wanted) await ClickRow(overlay, row.Key);
        }

        // K — the price page reads the same session.
        Toggle("Учитывать: уровень предмета").IsChecked = true;
        await HelpSystemTests.Delay(80);
        var main = new SmartPriceViewProbe(session);
        check("K", main.Query == session.CurrentQuery!.Json && ItemFilters.PolicyOf(session.State, item) == IlvlPolicy.Min,
            "Страница прайс-чека видит тот же запрос и тот же фильтр уровня");
        Toggle("Учитывать: уровень предмета").IsChecked = false;
        await session.SearchAsync(true);
        await HelpSystemTests.Delay(300);

        // M — the compact estimate.
        var card = overlay.EstimateCard;
        var texts = Descendants<TextBlock>(card).Where(x => x.IsVisible).Select(x => new System.Windows.Documents.TextRange(x.ContentStart, x.ContentEnd).Text.Trim())
            .Where(x => x.Length > 0).ToList();
        log.AppendLine($"estimate panel height {card.ActualHeight:0} DIP: {string.Join(" | ", texts)}");
        check("M", card.ActualHeight is >= 55 and <= 86 && texts.Contains("Рыночная оценка") && overlay.PriceMain.Text == "≈ 22" &&
                   texts.Any(x => x.Contains("Диапазон:") && x.Contains("Надёжность:")) && !overlay.AlertText.IsVisible &&
                   Descendants<Button>(card).All(x => !x.IsVisible),
            "Три строки: заголовок, цена, диапазон и надёжность; без кнопок и пояснений", $"{card.ActualHeight:0} DIP");
        check("M", overlay.CurrencyIcon.IsVisible && overlay.CurrencyIcon.Source is not null && overlay.CurrencyIcon.ToolTip is string tip && tip.StartsWith("Divine Orb") &&
                   ReferenceEquals(ItemIconAtlas.Instance.Get("Divine Orb"), overlay.CurrencyIcon.Source),
            "Значок Divine Orb из общего кэша изображений с полным названием в подсказке");
        Capture(card, screens, "refine-4-estimate-panel");
        check("M", ItemIconAtlas.Instance.Get("Exalted Orb") is not null && ItemIconAtlas.Instance.Get("Chaos Orb") is not null, "Есть значки Exalted и Chaos Orb");
        services.Settings.PriceDisplayCurrency = "exalted";
        overlay.DisplayCombo.SelectedIndex = 2;
        await HelpSystemTests.Delay(120);
        check("M", overlay.PriceMain.Text == "≈ 8.8K" || overlay.PriceMain.Text.StartsWith("≈ ") && overlay.CurrencyIcon.ToolTip is string ex && ex.StartsWith("Exalted"),
            "Другая валюта отображения меняет значок", $"{overlay.PriceMain.Text} {overlay.CurrencyIcon.ToolTip}");
        overlay.DisplayCombo.SelectedIndex = 0;
        await HelpSystemTests.Delay(80);

        // N — everything else is behind the «?».
        calls = fake.Calls;
        ContextHelp.Open(overlay.EstimateHelp, pinned: true);
        await HelpSystemTests.Delay(250);
        var help = string.Join("\n", Descendants<TextBlock>(ContextHelp.Card!).Select(x => x.Text));
        var needed = new[]
        {
            "не гарантия продажи", "Найдено предметов: 5", "Загружено: 5", "Учтено предметов: 4", "Минимальная цена:", "Максимальная цена:", "Медиана:",
            "взвешенная медиана", "квартили", "Надёжность:", "Не учтены (1)", "подозрительно высокая цена", "Курс (poe.ninja)", "Источник:", "Получено:",
            "не на завершённых продажах"
        };
        check("N", ContextHelp.IsOpen && needed.All(help.Contains) && fake.Calls == calls, "Подсказка содержит весь расчёт и не запускает поиск",
            string.Join(", ", needed.Where(n => !help.Contains(n))));
        Capture(ContextHelp.Card!, screens, "refine-5-estimate-tooltip");
        ContextHelp.Close();

        // Conditions section, results header, whole overlay.
        check("C", overlay.MoreConditions.Header?.ToString() == "Дополнительные условия (2)" && overlay.MoreConditions.ToolTip is string all &&
                   all.Contains("Осквернение") && all.Contains("Редкость") && !overlay.MoreConditions.IsExpanded,
            "Свёрнутые «Дополнительные условия (N)», все условия — в подсказке", $"{overlay.MoreConditions.Header}");
        check("C", overlay.ListingsCount.Text == "5/5" && overlay.ListingsSource.Text.StartsWith("Результаты") && overlay.RefreshButton.IsVisible,
            "Заголовок результатов: 5/5, источник и ↻", $"{overlay.ListingsCount.Text} {overlay.ListingsSource.Text}");
        overlay.Scroll.ScrollToTop();
        await HelpSystemTests.Delay(120);
        Capture(overlay, screens, "refine-6-overlay-920");

        // P (layout) — the search button, the estimate and the results stay in reach at every size.
        foreach (var (width, height) in new[] { (400d, 480d), (400d, 600d), (460d, 700d), (460d, 920d), (720d, 560d) })
        {
            overlay.Width = width;
            overlay.Height = height;
            await HelpSystemTests.Delay(220);
            Rect In(FrameworkElement e) => e.TransformToAncestor(overlay.Body).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            var parts = new[] { (FrameworkElement)overlay.SearchButton, overlay.EstimateCard, overlay.ResultsHeader, overlay.ListingsList };
            var inside = parts.All(p => p.IsVisible && In(p).Top >= -0.5 && In(p).Bottom <= overlay.Body.ActualHeight + 0.5);
            var ordered = In(overlay.Scroll).Bottom <= In(overlay.SearchButton).Top + 0.5;
            check("SIZE", inside && ordered && overlay.SearchButton.ActualHeight >= 29 && overlay.Scroll.ActualHeight >= 105 && overlay.ListingsList.ActualHeight >= 55,
                $"{width}×{height}: кнопка поиска, оценка и список целиком выше нижней панели",
                $"фильтры {overlay.Scroll.ActualHeight:0}, список {overlay.ListingsList.ActualHeight:0}, низ списка {In(overlay.ListingsList).Bottom:0} из {overlay.Body.ActualHeight:0}");
            if (height == 480) Capture(overlay, screens, "refine-7-overlay-small");
        }
        overlay.Width = 460;
        overlay.Height = 920;

        // O — moved suggestions: no results, the compact link and the «Ещё» menu.
        var nothing = new EvaluateTests.FakeProvider(() => new MarketSearchResult());
        services.SmartPrice = new SmartPriceService(nothing, (_, _) => Task.FromResult(EvaluateTests.Rates()));
        await session.SearchAsync(true);
        await HelpSystemTests.Delay(300);
        check("M", overlay.PriceMain.Text == "Нет аналогов" && overlay.ExpandButton.IsVisible && !overlay.CurrencyIcon.IsVisible && !overlay.CopyPriceButton.IsEnabled &&
                   overlay.ListingsCount.Text == "0/0" && card.ActualHeight <= 100, "Нет аналогов: одна ссылка «Расширить поиск»", $"{card.ActualHeight:0} DIP");
        Capture(card, screens, "refine-8-no-results");
        var menu = overlay.BuildMoreMenu();
        var entries = menu.Items.OfType<MenuItem>().Select(m => m.Header.ToString()!.Trim()).ToList();
        check("O", entries.Contains("Мгновенная и лично") && entries.Any(x => x.StartsWith("Без «")) && entries.Contains("Любые 2 из 3") &&
                   !entries.Any(x => x.StartsWith("Широкий")) && entries.Contains("Копировать фильтры") && entries.Contains("Копировать диагностику") &&
                   entries.Contains("Подробнее об оценке"), "Варианты расширения — в меню «Ещё», без дубля «Широкого»", string.Join(" | ", entries));
        async Task Choose(string header)
        {
            var entry = overlay.BuildMoreMenu().Items.OfType<MenuItem>().First(m => m.Header.ToString()!.Trim() == header);
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await HelpSystemTests.Until(() => !session.IsSearching && !session.IsStale, 20);
            await HelpSystemTests.Delay(120);
        }
        await Choose("Мгновенная и лично");
        var both = nothing.LastQuery!.Contains("\"option\":\"available\"");
        await Choose("Любые 2 из 3");
        var count = nothing.LastQuery!.Contains("\"type\":\"count\"");
        var drop = overlay.RefinementLabels.First(x => x.StartsWith("Без «"));
        var before = session.State!.Active.Count();
        await Choose(drop);
        check("O", both && count && session.State.Active.Count() == before - 1, "Каждое перенесённое действие меняет запрос и повторяет поиск", drop);

        // Errors and the previous item.
        var failing = new EvaluateTests.FakeProvider(() => throw new TradeApiException("Лимит запросов trade API исчерпан.", 429, null, TimeSpan.FromSeconds(30)));
        services.SmartPrice = new SmartPriceService(failing, (_, _) => Task.FromResult(EvaluateTests.Rates()));
        await session.SearchAsync(true);
        await HelpSystemTests.Delay(200);
        check("ERR", overlay.PriceMain.Text == "Не удалось выполнить поиск" && overlay.AlertText.IsVisible && overlay.AlertText.Text.Contains("Лимит") &&
                     overlay.ListingsCount.Text == "—" && overlay.StateText.Text == "ЛИМИТ ЗАПРОСОВ" && !overlay.ExpandButton.IsVisible,
            "Ошибка площадки видна в самой панели и не предлагает расширять поиск", overlay.AlertText.Text);
        Capture(card, screens, "refine-9-error");
        services.SmartPrice = new SmartPriceService(fake, (_, _) => Task.FromResult(EvaluateTests.Rates()));
        await session.SearchAsync(true);
        await HelpSystemTests.Delay(200);
        overlay.ShowMessage("Это не предмет", "Скопируй предмет в игре.", importFailed: true);
        await HelpSystemTests.Delay(150);
        check("ERR", overlay.StateText.Text == "ПРЕДЫДУЩИЙ ПРЕДМЕТ" && overlay.AlertText.Text.Contains("предыдущего предмета") && !overlay.CopyPriceButton.IsEnabled,
            "После неудачного копирования старая оценка помечена как предыдущая", overlay.StateText.Text);
        Capture(overlay, screens, "refine-10-previous-item");
        await session.LoadAsync(PriceCheckerTests.StrongRing);
        await HelpSystemTests.Delay(250);
        check("ERR", overlay.StateText.Text != "ПРЕДЫДУЩИЙ ПРЕДМЕТ" && Box("Уровень предмета: минимум").Text == "79" && !overlay.MessagePanel.IsVisible,
            "Новый предмет снимает пометку и приносит свои значения");
        overlay.HideOverlay();
    }

    /// <summary>What the price page builds from the shared session.</summary>
    private sealed class SmartPriceViewProbe(PriceSession session)
    {
        public string Query => TradeQueryBuilder.Build(session.Item!, session.State!, session.Schema).Json;
    }

    private static T Named<T>(EvaluateOverlay overlay, string name) where T : FrameworkElement =>
        Descendants<T>(overlay).First(e => System.Windows.Automation.AutomationProperties.GetName(e) == name);

    /// <summary>The saved real listing plus four variants of it with other prices and levels (test data, not market data).</summary>
    internal static TradeFetchEntry[] Listings(string repo) => new[] { (15.0, 80, 0), (18.0, 82, 1), (22.0, 79, 2), (24.0, 81, 3), (40.0, 78, 4) }
        .Select(v =>
        {
            var entry = EvaluateTests.RealListing(repo);
            if (v.Item3 == 0) return entry;
            entry.Id = "test-data-" + v.Item3;
            entry.Item!.Ilvl = v.Item2;
            entry.Listing!.Price = new TradePrice { Type = "~b/o", Amount = v.Item1, Currency = "divine" };
            entry.Listing.Account = new TradeAccount { Name = "test seller " + v.Item3 };
            entry.Listing.Indexed = DateTimeOffset.UtcNow.AddDays(-v.Item3);
            return entry;
        }).ToArray();

    // ---------- driving the controls ----------

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    private static T Element<T>(EvaluateOverlay overlay, string key, string? name = null) where T : FrameworkElement =>
        Descendants<T>(overlay).First(e => e.DataContext is OverlayRow row && row.Key == key &&
                                          (name is null || System.Windows.Automation.AutomationProperties.GetName(e) == name));

    private static async Task ClickRow(EvaluateOverlay overlay, string key)
    {
        var row = Descendants<Border>(overlay).FirstOrDefault(b => b.Name == "Row" && b.DataContext is OverlayRow r && r.Key == key && b.IsVisible);
        if (row is null)
        {
            // A folded row: open the hidden list first, as the user would.
            Click(overlay.HiddenButton);
            await HelpSystemTests.Delay(120);
            row = Descendants<Border>(overlay).First(b => b.Name == "Row" && b.DataContext is OverlayRow r && r.Key == key);
        }
        Mouse(row);
        await HelpSystemTests.Delay(30);
    }

    private static void Mouse(UIElement element)
    {
        foreach (var routed in new[] { UIElement.MouseLeftButtonDownEvent, UIElement.MouseLeftButtonUpEvent })
            element.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = routed });
    }

    private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
    {
        if (button is RadioButton radio) radio.IsChecked = true;
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private static void Press(UIElement element, Key key)
    {
        var source = PresentationSource.FromVisual((Visual)element)!;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(preview);
        if (!preview.Handled) element.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    private static async Task TooltipShot(EvaluateOverlay overlay, string screens, string name)
    {
        overlay.ListingsBlock.BringIntoView();
        await HelpSystemTests.Delay(150);
        var row = Descendants<Grid>(overlay.ListingsList).FirstOrDefault(g => g.ToolTip is ToolTip);
        if (row?.ToolTip is not ToolTip tip) return;
        tip.DataContext = row.DataContext;
        tip.PlacementTarget = row;
        tip.IsOpen = true;
        await HelpSystemTests.Delay(250);
        Capture(tip, screens, name);
        tip.IsOpen = false;
    }

    private static void Capture(FrameworkElement element, string folder, string name)
    {
        element.UpdateLayout();
        var target = element is Window window ? (FrameworkElement)window.Content : element;
        var dpi = VisualTreeHelper.GetDpi(target);
        var width = (int)Math.Ceiling(target.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(target.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return;
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle((System.Windows.Media.Brush)Application.Current.FindResource("ApplicationBackground"), null, new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            context.DrawRectangle(new VisualBrush(target) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null,
                new Rect(0, 0, target.ActualWidth, target.ActualHeight));
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
