using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Controls;
using ExileCore.App.Help;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core.Localization;
using ExileCore.Core.SmartPrice;
using Path = System.IO.Path;

/// <summary>
/// The real windows with a language pack built from the installed client: the market list, class pickers, passive tree
/// tooltips and search, and the Evaluate overlay show official Russian game texts while values, ids and queries keep the
/// original data. Needs a pack folder; screenshots are written to the output folder. With a saved builds file the test
/// also walks through every section, captures it and lists the texts that still contain English words.
/// </summary>
internal static class LocalizationUiTests
{
    // Latin letters left in a text that should be Russian (ids, "DPS" and the like are checked case by case).
    private static readonly Regex English = new("[A-Za-z]{3,}", RegexOptions.Compiled);

    internal static int Run(string repo, string pack, string output, string? builds = null)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        if (builds is not null) File.Copy(builds, Path.Combine(home, "hub-builds.json"));
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        Environment.SetEnvironmentVariable("EXILECORE_LANGUAGE_PACK", Path.GetFullPath(pack));
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", Path.Combine(repo, "vendor", "pob2"));
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var screens = Path.Combine(output, "screens");
        Directory.CreateDirectory(screens);
        var log = new StringBuilder();
        var passed = 0;
        var failed = 0;
        void Check(bool ok, string what, string? detail = null)
        {
            if (ok) passed++; else failed++;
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
                services.Settings.League = "Forbidden Rites";
                LearningService.Instance.Enabled = false;
                var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };
                var overlay = new EvaluateOverlay(services);
                try
                {
                    var game = GameLocalization.Text;
                    Check(game.Active, "Языковой пакет подключён", GameLocalization.Status);

                    window.Show();
                    await HelpSystemTests.Delay(600);

                    // Market and currency: names from the client, values and icons from the same English ids.
                    await services.RefreshCurrencyAsync(true);
                    window.OpenTarget("page:market");
                    typeof(MainWindow).GetMethod("UpdateCurrencyUi", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, null);
                    await HelpSystemTests.Delay(900);
                    var market = Texts(window.MarketPage);
                    var rows = window.CurrencyList.Items.Cast<ExileCore.Core.CurrencyRateRow>().ToList();
                    var untranslated = rows.Where(r => game.Find(GameKind.Currency, r.Name) is null).Select(r => r.Name).ToList();
                    Check(rows.Count > 0 && untranslated.Count == 0 && market.Any(t => t.Contains("сфера", StringComparison.OrdinalIgnoreCase)) &&
                          rows.All(r => !market.Contains(r.Name)) && game.Find(GameKind.Currency, "Divine Orb") == "Божественная сфера",
                        $"«Рынок и валюта»: названия всех {rows.Count} валют по-русски", string.Join(", ", untranslated.Take(8)));
                    Check(market.Any(t => t.EndsWith("бож. сф.", StringComparison.Ordinal)) || market.Any(t => t.EndsWith("сф. хаоса", StringComparison.Ordinal)),
                        "Курсы — в русских сокращениях", string.Join(", ", market.Where(t => t.Contains("сф")).Take(3)));
                    Capture(window, screens, "market");

                    // Classes and ascendancies: shown in Russian, stored in English.
                    window.OpenTarget("build:overview");
                    var builds = window.HubPageView.Builds;
                    await HelpSystemTests.Until(() => builds.IsLoaded, 20);
                    await HelpSystemTests.Delay(1500);
                    var picker = (ItemPicker)builds.FindName("ClassPicker");
                    var classes = picker.ItemsSource!.ToList();
                    Check(classes.Any(c => c.Name == "Охотница" && c.Value == "Ranger") && classes.Any(c => c.Name == "Копейщица" && c.Value == "Huntress"),
                        "Классы названы как в игре, значения не изменены", string.Join(", ", classes.Select(c => c.Name)));

                    // Passive tree: the tooltip of a keystone, in the client's words.
                    window.OpenTarget("build:passives");
                    await HelpSystemTests.Delay(2500);
                    var tree = (HubTreeView)builds.FindName("TreeView");
                    var data = (await HubTreeService.LoadAsync())!;
                    var keystone = data.Nodes.Values.First(n => n.Name == "Chaos Inoculation" && n.IsKeystone);
                    var hover = typeof(HubTreeView).GetMethod("OnNodeHovered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                    hover.Invoke(tree, [keystone, 3]);
                    await HelpSystemTests.Delay(500);
                    var popup = (Popup)tree.FindName("NodePopup");
                    var title = ((TextBlock)tree.FindName("NodeTitle")).Text;
                    var stats = ((TextBlock)tree.FindName("NodeStats")).Text;
                    Check(popup.IsOpen && title == "Иммунитет к хаосу" && !English.IsMatch(stats), "Подсказка ключевого пассива по-русски", title + " · " + stats.Replace("\n", " / "));
                    Capture((FrameworkElement)popup.Child, screens, "tree-keystone-tooltip");
                    string Graph() => string.Join(";", data.Nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal)
                        .Select(n => $"{n.Id}|{n.NumericId}|{n.Name}|{string.Join("/", n.Stats)}"));
                    var graph = Graph();
                    var attribute = data.Nodes.Values.First(n => n.AttributeOptions is not null);
                    var option = game.PassiveNode(attribute.NumericId, attribute.AttributeOptions![0].Name, attribute.AttributeOptions[0].Stats);
                    Check(option.Lines.Count > 0 && option.Lines.All(l => !English.IsMatch(l)), "Узел характеристики: выбранный вариант по-русски", string.Join(" / ", option.Lines));
                    var choices = attribute.AttributeOptions!.Select(o => string.Join(" / ", game.PassiveNode(attribute.NumericId, o.Name, o.Stats).Lines)).ToList();
                    Check(choices.Count == 3 && choices.Distinct().Count() == 3 && choices.All(c => c.Length > 0 && !English.IsMatch(c)),
                        "Узел характеристики: сила, ловкость и интеллект описаны по-русски", string.Join(" | ", choices));
                    popup.IsOpen = false;
                    Check(HubTreeView.NodeMatches(keystone, "иммунитет к хаосу") && HubTreeView.NodeMatches(keystone, "Chaos Inoculation") &&
                          HubTreeView.NodeMatches(keystone, "ИММУНИТЕТ"), "Поиск по дереву на русском и английском находит один узел");
                    var searchClock = System.Diagnostics.Stopwatch.StartNew();
                    var found = data.Nodes.Values.Count(n => HubTreeView.NodeMatches(n, "энергетического щита"));
                    var firstSearch = searchClock.Elapsed.TotalMilliseconds;
                    // The node texts are prepared in the background after the tree loads, so typing does not stall.
                    Check(firstSearch < 150, "Первый поиск по всему дереву не задерживает окно", $"{firstSearch:F0} мс, узлов {data.Nodes.Count}");
                    var original = data.Nodes.Values.Count(n => HubTreeView.NodeMatches(n, "energy shield"));
                    Check(found > 50 && original > 50, "Поиск по описаниям на обоих языках", $"рус. {found}, англ. {original}");
                    Check(Graph() == graph, "Данные дерева (id, номера узлов, названия, свойства) после перевода не изменены", $"узлов {data.Nodes.Count}");
                    var box = (TextBox)tree.FindName("SearchBox");
                    box.Text = "иммунитет";
                    typeof(HubTreeView).GetMethod("Search", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(tree, null);
                    await HelpSystemTests.Delay(400);
                    CaptureNative(window, screens, "tree-search");

                    // The Evaluate overlay: the item copied from the English client, shown in Russian; the query is unchanged.
                    var fake = new EvaluateTests.FakeProvider(() => EvaluateTests.Found(EvaluateUiTests.Listings(repo)));
                    services.SmartPrice = new SmartPriceService(fake, (_, _) => Task.FromResult(EvaluateTests.Rates()));
                    var session = services.Session;
                    var text = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
                    Check(await session.LoadAsync(text), "Предмет принят");
                    overlay.ShowOverlay();
                    await HelpSystemTests.Delay(500);
                    var queryRussian = session.CurrentQuery!.Json;
                    var shown = Texts(overlay);
                    Check(shown.Any(t => t.Contains("увеличение урона от огня")) && shown.Any(t => t.Contains("к максимуму маны")),
                        "Окно оценки: свойства по-русски с теми же числами", string.Join(" | ", shown.Where(t => t.Contains("урона") || t.Contains("маны"))));
                    var englishLeft = shown.Where(t => Regex.IsMatch(t, "increased|Resistance|maximum|Rarity of Items|Gold Ring", RegexOptions.IgnoreCase)).ToList();
                    Check(englishLeft.Count == 0, "В свойствах и названиях окна нет английских строк", string.Join(" | ", englishLeft));
                    Check(overlay.ItemName.Text != "Storm Circle" && overlay.ItemBase.Text.Contains("кольцо", StringComparison.OrdinalIgnoreCase),
                        "Название редкого предмета и базы — из слов клиента", overlay.ItemName.Text + " · " + overlay.ItemBase.Text);
                    Capture(overlay, screens, "overlay-item");
                    overlay.SearchButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    await HelpSystemTests.Until(() => !session.IsSearching && session.Result is not null && !session.IsStale, 30);
                    await HelpSystemTests.Delay(500);
                    overlay.Scroll.ScrollToBottom();
                    var results = Texts(overlay);
                    Check(results.Any(t => t.Contains("бож. сф.")), "Цены в окне — в русских единицах", string.Join(" | ", results.Where(t => t.Contains("сф")).Take(4)));
                    Check(session.Result!.Query.Json == queryRussian && !Regex.IsMatch(queryRussian, "[А-Яа-я]") &&
                          queryRussian.Contains("explicit.stat_3962278098"), "Торговый запрос без русских строк, с теми же id", session.Result.Query.Hash);
                    Capture(overlay, screens, "overlay-results");

                    // The price page shares the session and the same texts.
                    window.OpenTarget("page:price");
                    await HelpSystemTests.Delay(800);
                    var page = Texts(window.PricePage);
                    Check(page.Any(t => t.Contains("увеличение урона от огня")), "Страница «Прайс-чек» показывает те же названия");
                    Capture(window, screens, "price-page");

                    if (builds is not null) await Walk(window, Path.Combine(home, "hub-builds.json"), output, screens, log);

                    log.AppendLine($"INFO не найдено в пакете за сеанс: {game.Missing.Count}" +
                        (game.Missing.IsEmpty ? "" : " :: " + string.Join(" | ", game.Missing.Keys.Order().Take(20)).Replace("\n", " / ")));
                    File.WriteAllLines(Path.Combine(output, "missing-in-ui.txt"), game.Missing.Keys.Order());
                    code = failed == 0 ? 0 : 1;
                }
                catch (Exception ex)
                {
                    log.AppendLine("FAIL exception " + ex);
                    failed++;
                    code = 1;
                }
                finally
                {
                    try { await window.HubPageView.Builds.ShutdownAsync(); } catch (Exception ex) { log.AppendLine("shutdown: " + ex.Message); }
                    overlay.CloseForExit();
                    window.Hide();
                    services.Dispose();
                    log.AppendLine($"TOTAL {passed} passed, {failed} failed");
                    File.WriteAllText(Path.Combine(output, "localization-ui.txt"), log.ToString());
                    Console.Write(log.ToString());
                    app.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromMinutes(8)) ? code : 1;
    }

    // Every section with a real build: a screenshot each, and the visible texts that still hold English words.
    private static async Task Walk(MainWindow window, string storeFile, string output, string screens, StringBuilder log)
    {
        var report = new StringBuilder();
        void Latin(string name, IEnumerable<string> texts)
        {
            var left = texts.Where(t => English.IsMatch(t)).Select(t => t.ReplaceLineEndings(" / ")).Distinct().ToList();
            report.AppendLine($"## {name} ({left.Count})");
            foreach (var line in left) report.AppendLine(line);
        }
        async Task<bool> Shoot(string target, string name, int wait = 3500, Func<Task>? prepare = null)
        {
            try
            {
                window.OpenTarget(target);
                await HelpSystemTests.Delay(wait);
                if (prepare is not null) await prepare();
                Capture(window, screens, name);
                Latin(name, Texts(window));
                return true;
            }
            catch (Exception ex)
            {
                log.AppendLine($"FAIL раздел {name}: {ex.Message}");
                return false;
            }
        }
        async Task Show(FrameworkElement? element)
        {
            element?.BringIntoView();
            await HelpSystemTests.Delay(600);
        }
        var view = window.HubPageView.Builds;
        await Shoot("build:overview", "overview", 6000);
        var ascendancies = (ItemPicker)view.FindName("AscPicker");
        typeof(ItemPicker).GetMethod("Open", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(ascendancies, null);
        await HelpSystemTests.Delay(900);
        if (ascendancies.FindName("Pop") is Popup { IsOpen: true, Child: FrameworkElement list } open)
        {
            Capture(list, screens, "ascendancies");
            Latin("ascendancies", Texts(list));
            open.IsOpen = false;
        }
        await Shoot("build:gear", "equipment");
        var store = new HubBuildStore(storeFile);
        store.Load();
        var gear = store.Builds.SelectMany(b => b.Gear).Where(g => !g.IsEmpty)
            .OrderByDescending(g => g.Rarity.Equals("RARE", StringComparison.OrdinalIgnoreCase)).ThenByDescending(g => g.RawText.Length).FirstOrDefault();
        if (gear is not null)
        {
            var tooltip = EquipmentView.CreateTooltip("Предмет", gear, false, null);
            tooltip.PlacementTarget = window;
            tooltip.IsOpen = true;
            await HelpSystemTests.Delay(700);
            Capture(tooltip, screens, "item-tooltip");
            Latin("item-tooltip", Texts(tooltip));
            tooltip.IsOpen = false;
        }
        await Shoot("build:skills", "skills");
        await Shoot("build:passives", "passives", 3500, async () =>
        {
            var tree = (HubTreeView)view.FindName("TreeView");
            var data = (await HubTreeService.LoadAsync())!;
            var node = data.Nodes.Values.FirstOrDefault(n => n.Name == "Sunder My Flesh") ??
                       data.Nodes.Values.First(n => n.IsNotable && n.Stats.Count > 1);
            typeof(HubTreeView).GetMethod("OnNodeHovered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(tree, [node, 2]);
            await HelpSystemTests.Delay(500);
            var popup = (Popup)tree.FindName("NodePopup");
            if (popup.IsOpen) Capture((FrameworkElement)popup.Child, screens, "passive-tooltip");
            popup.IsOpen = false;
            await HelpSystemTests.Delay(700);
            CaptureNative(window, screens, "passive-tree");
        });
        await Shoot("build:configuration", "configuration", 4500);
        await Shoot("build:calcs", "calcs", 7000);
        await Shoot("build:smart-trade", "smart-trade");
        await Shoot("build:gear-optimizer", "gear-optimizer");
        await Shoot("build:optimizer", "passive-optimizer");
        await Shoot("build:advisor", "advisor");
        await Shoot("tool:craft", "craft-simulator", 4500);
        await Shoot("tool:craft", "craft-planner", 800, () => Show(Descendant<FrameworkElement>(window, e => e.Name == "ComparisonText")));
        await Shoot("tool:farm", "farm", 1500, async () =>
        {
            // Public currency rates, the same source the market page reads.
            Descendant<Button>(window, b => b.Content as string == "Загрузить цены")?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await HelpSystemTests.Delay(12000);
        });
        await Shoot("page:settings", "settings-language", 1500, () => Show((FrameworkElement?)window.FindName("GameLanguageStatus")));
        await Shoot("page:updates", "updates-localization", 2500, () => Show(Descendant<LocalizationPanel>(window, _ => true)));
        File.WriteAllText(Path.Combine(output, "english-left.md"), report.ToString());
    }

    private static T? Descendant<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        if (root is T found && match(found)) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Descendant(VisualTreeHelper.GetChild(root, i), match) is { } inner) return inner;
        return null;
    }

    /// <summary>The texts of every visible text block under an element.</summary>
    private static List<string> Texts(DependencyObject root)
    {
        var result = new List<string>();
        void Walk(DependencyObject node)
        {
            if (node is UIElement { IsVisible: false }) return;
            if (node is TextBlock block)
            {
                var value = new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text.Trim();
                if (value.Length > 0) result.Add(value);
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);

    // Renders only this window through the compositor, so the Direct3D tree is in the picture.
    private static void CaptureNative(Window window, string folder, string name)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out var bounds)) return;
        using var bitmap = new System.Drawing.Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            PrintWindow(handle, hdc, 2);
            graphics.ReleaseHdc(hdc);
        }
        bitmap.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void Capture(FrameworkElement element, string folder, string name)
    {
        var target = element is Window window ? (FrameworkElement)window.Content : element;
        target.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(target);
        var width = (int)Math.Ceiling(target.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Ceiling(target.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return;
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(target);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(file);
    }
}
