using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
using ExileCore.Core;
using ExileCore.Core.Localization;
using ExileCore.Core.SmartPrice;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Path = System.IO.Path;

/// <summary>
/// Layout audit of the real main window (UI 2.0 layout correction): walks every section at several window sizes, saves a
/// screenshot of each and checks what the 13 reported screenshots showed — empty icon boxes in pickers, overlapping
/// texts, clipped captions, uneven buttons, misaligned paired inputs, stretched selectors and overlapping prices. The
/// window runs on the screen at the requested size in device-independent pixels; the Windows scale factor itself is not
/// changed (the same layout at 125% / 150% / 200% is the window of 1536×864 / 1280×720 / 960×540 pixels at 100%).
/// </summary>
internal static class UiPolishTests
{
    private delegate void CheckFn(bool ok, string what, string? detail = null);

    internal sealed record Section(string Target, string Name);

    internal static readonly Section[] Sections =
    [
        new("build:overview", "overview"), new("build:gear", "equipment"), new("build:skills", "skills"),
        new("build:passives", "passives"), new("build:configuration", "configuration"), new("build:calcs", "calcs"),
        new("build:smart-trade", "smart-trade"), new("page:price", "price-check"), new("page:market", "market"),
        new("page:whispers", "messages"), new("tool:farm", "farm"), new("build:gear-optimizer", "gear-optimizer"),
        new("build:optimizer", "passive-optimizer"), new("tool:craft", "craft"), new("build:advisor", "advisor"),
        new("build:library", "my-builds"), new("build:import", "import-export"), new("tool:catalog", "catalog"),
        new("page:settings", "settings"), new("page:learning", "learning"), new("page:glossary", "glossary"),
        new("page:diagnostics", "diagnostics"), new("page:updates", "updates")
    ];

    private static readonly (int W, int H)[] DefaultSizes = [(1320, 820), (1000, 660), (1280, 720), (1536, 864), (1920, 1080), (2560, 1440), (3840, 2160)];

    internal static int Run(string repo, string pack, string output, string builds, string sizesArg)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        File.Copy(builds, Path.Combine(home, "hub-builds.json"));
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        if (pack.Length > 0 && pack != "-") Environment.SetEnvironmentVariable("EXILECORE_LANGUAGE_PACK", Path.GetFullPath(pack));
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", Path.Combine(repo, "vendor", "pob2"));
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var sizes = sizesArg.Length == 0 || sizesArg == "-"
            ? DefaultSizes
            : sizesArg.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('x')).Select(p => (int.Parse(p[0]), int.Parse(p[1]))).ToArray();
        var screens = Path.Combine(output, "screens");
        Directory.CreateDirectory(screens);
        var log = new StringBuilder();
        var audit = new StringBuilder();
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
                var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                var overlay = new EvaluateOverlay(services);
                try
                {
                    window.Show();
                    await HelpSystemTests.Delay(800);
                    window.OpenTarget("build:overview");
                    await HelpSystemTests.Until(() => window.HubPageView.Builds.IsLoaded, 20);
                    await HelpSystemTests.Delay(4000);
                    await PrepareSamples(window, services, repo, log);

                    var first = true;
                    foreach (var (w, h) in sizes)
                    {
                        // as the program does on a screen smaller than its minimum size
                        window.FitTo(new System.Windows.Size(w, h));
                        window.Width = w;
                        window.Height = h;
                        await HelpSystemTests.Delay(700);
                        var folder = Path.Combine(screens, $"{w}x{h}");
                        Directory.CreateDirectory(folder);
                        audit.AppendLine($"# {w}×{h}");
                        foreach (var section in Sections)
                        {
                            try
                            {
                                window.OpenTarget(section.Target);
                                await HelpSystemTests.Delay(first ? 3500 : 900);
                                ExpandAll(window);
                                await HelpSystemTests.Delay(250);
                                var findings = Audit(window, section.Name, w, h);
                                audit.AppendLine($"## {section.Name} ({findings.Count})");
                                foreach (var finding in findings) audit.AppendLine("- " + finding);
                                Check(!findings.Any(f => f.StartsWith("EMPTY-ICON", StringComparison.Ordinal)), $"{w}×{h} {section.Name}: в селекторах нет пустых значков",
                                    string.Join(" | ", findings.Where(f => f.StartsWith("EMPTY-ICON", StringComparison.Ordinal))));
                                Capture(window, folder, section.Name);
                            }
                            catch (Exception ex)
                            {
                                Check(false, $"{w}×{h} {section.Name}: раздел открывается", ex.Message);
                            }
                        }
                        first = false;
                        await SpecificChecks(window, services, repo, w, h, folder, Check, log);
                    }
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
                    File.WriteAllText(Path.Combine(output, "ui-polish.txt"), log.ToString());
                    File.WriteAllText(Path.Combine(output, "ui-audit.md"), audit.ToString());
                    Console.Write(log.ToString());
                    app.Shutdown();
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromMinutes(25)) ? code : 1;
    }

    // ---------- samples ----------

    private static async Task PrepareSamples(MainWindow window, AppServices services, string repo, StringBuilder log)
    {
        await Task.CompletedTask;
        try { await services.RefreshCurrencyAsync(true); } catch (Exception ex) { log.AppendLine("INFO курсы валют: " + ex.Message); }
        try
        {
            typeof(MainWindow).GetMethod("UpdateCurrencyUi", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(window, null);
        }
        catch (Exception ex) { log.AppendLine("INFO таблица курсов: " + ex.Message); }
    }

    /// <summary>Prices in the estimate panel of the price page: values of different length through the fake provider.</summary>
    private static async Task PriceCase(MainWindow window, AppServices services, string repo, double price, string folder, string name,
        CheckFn check)
    {
        var listings = new[] { 0.92, 0.97, 1.0, 1.04, 1.08, 1.12, 1.2 }.Select((k, i) =>
        {
            var entry = EvaluateTests.RealListing(repo);
            entry.Id = $"polish-{price}-{i}";
            entry.Item!.Ilvl = 78 + i % 5;
            entry.Listing!.Price = new TradePrice { Type = "~b/o", Amount = Math.Round(price * k, 2), Currency = "divine" };
            entry.Listing.Account = new TradeAccount { Name = "polish seller " + i };
            entry.Listing.Indexed = DateTimeOffset.UtcNow.AddHours(-3 * (i + 1));
            return entry;
        }).ToArray();
        var fake = new EvaluateTests.FakeProvider(() => EvaluateTests.Found(listings));
        services.SmartPrice = new SmartPriceService(fake, (_, _) => Task.FromResult(EvaluateTests.Rates()));
        var session = services.Session;
        var text = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
        await session.LoadAsync(text);
        window.OpenTarget("page:price");
        await HelpSystemTests.Delay(400);
        var page = Descendants<SmartPriceView>(window.PricePage).First();
        page.SearchButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await HelpSystemTests.Until(() => !session.IsSearching && session.Result is not null && !session.IsStale, 30);
        await HelpSystemTests.Delay(500);
        var tiles = new[] { "QuickText", "MarketText", "NoRushText" }.Select(n => ByName<TextBlock>(page, n)).Where(t => t is not null).Cast<TextBlock>().ToList();
        var rects = tiles.Select(t => Bounds(page, t)).ToList();
        var overlap = false;
        for (var i = 0; i < rects.Count; i++)
            for (var j = i + 1; j < rects.Count; j++)
                if (rects[i].IntersectsWith(rects[j]) && Intersection(rects[i], rects[j]) > 2) overlap = true;
        var panel = ByName<FrameworkElement>(page, "EstimateTiles");
        var panelBounds = panel is null ? Rect.Empty : Bounds(page, panel);
        var inside = rects.All(r => r.Left >= panelBounds.Left - 1 && r.Right <= panelBounds.Right + 1);
        var scale = tiles.Select(t => ShrinkFactor(t)).DefaultIfEmpty(1).Min();
        check(tiles.Count == 3 && !overlap && inside, $"Цена {price.ToString(CultureInfo.InvariantCulture)}: ячейки оценки не налезают друг на друга и в панели",
            string.Join(" | ", tiles.Select(t => $"«{t.Text}» {Math.Round(t.ActualWidth)}px")) + $" · панель {Math.Round(panelBounds.Width)}px · масштаб ≥ {scale:0.00}");
        check(scale >= 0.6, $"Цена {price.ToString(CultureInfo.InvariantCulture)}: цифры не уменьшены до нечитаемых", $"{scale:0.00}");
        Capture(page, folder, name);
    }

    private static double ShrinkFactor(TextBlock block)
    {
        for (DependencyObject? p = block; p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is Viewbox box && box.Child is FrameworkElement child && child.ActualWidth > 0)
            {
                var scale = box.ActualWidth > 0 ? Math.Min(1, box.ActualWidth / child.ActualWidth) : 1;
                var inner = VisualTreeHelper.GetChild(box, 0);
                return inner is ContainerVisual { Transform: ScaleTransform s } ? s.ScaleX : scale;
            }
        return 1;
    }

    // ---------- specific checks ----------

    private static async Task SpecificChecks(MainWindow window, AppServices services, string repo, int w, int h, string folder,
        CheckFn check, StringBuilder log)
    {
        // Market search header: selectors not stretched over the window.
        window.OpenTarget("page:market");
        await HelpSystemTests.Delay(500);
        var type = ByName<FrameworkElement>(window, "MarketTypePicker");
        var league = ByName<FrameworkElement>(window, "MarketLeaguePicker");
        if (type is not null && league is not null)
        {
            check(type.ActualWidth <= 430 && league.ActualWidth <= 270, $"{w}×{h} Рынок: селекторы базы и лиги не растянуты",
                $"база {Math.Round(type.ActualWidth)}, лига {Math.Round(league.ActualWidth)}");
            var typeBox = Bounds(window, type);
            var leagueBox = Bounds(window, league);
            var overlap = typeBox.IntersectsWith(leagueBox) && Intersection(typeBox, leagueBox) > 2;
            check(!overlap, $"{w}×{h} Рынок: поля строки поиска не перекрываются");
        }

        // Smart trade comparison buttons.
        window.OpenTarget("build:smart-trade");
        await HelpSystemTests.Delay(500);
        var names = new[] { "Экипировать в планировщике…", "Разница расчётов", "Открыть лот ↗", "Копировать", "Оценить", "В библиотеку" };
        var apply = Descendants<Button>(window).FirstOrDefault(b => b.Name == "Apply" && b.IsVisible);
        var panelOfButtons = apply is null ? null : VisualTreeHelper.GetParent(apply);
        var buttons = names.Select(n => panelOfButtons is null ? null : Descendants<Button>(panelOfButtons).FirstOrDefault(b => UiLocalizer.SourceOf(b, ContentControl.ContentProperty) == n)).ToList();
        if (buttons.All(b => b is not null))
        {
            var b = buttons.Cast<Button>().ToList();
            var heights = b.Skip(1).Select(x => Math.Round(x.ActualHeight)).Distinct().ToList();
            var rects = b.Select(x => Bounds(window, x)).ToList();
            var cross = false;
            for (var i = 0; i < rects.Count; i++)
                for (var j = i + 1; j < rects.Count; j++)
                    if (Intersection(rects[i], rects[j]) > 1) cross = true;
            check(heights.Count == 1 && !cross, $"{w}×{h} Умный поиск: кнопки правой панели одной высоты и не перекрываются",
                $"высоты {string.Join("/", heights)}, " + string.Join(" ", b.Select(x => $"{x.Content}:{Math.Round(x.ActualWidth)}")));
            var pairs = new[] { (1, 2), (3, 4) };
            check(pairs.All(p => Math.Abs(b[p.Item1].ActualWidth - b[p.Item2].ActualWidth) < 1.5 && Math.Abs(rects[p.Item1].Top - rects[p.Item2].Top) < 1.5),
                $"{w}×{h} Умный поиск: парные кнопки одной ширины на одном уровне");
        }
        if (buttons.All(x => x is not null) && Application.Current.TryFindResource("TextDisabled") is SolidColorBrush disabled)
        {
            var inactive = buttons.Cast<Button>().Where(x => !x.IsEnabled).ToList();
            var wrong = inactive.Where(x => Descendants<TextBlock>(x).FirstOrDefault()?.Foreground is not SolidColorBrush f || f.Color != disabled.Color).Select(x => $"{x.Content}={(Descendants<TextBlock>(x).FirstOrDefault()?.Foreground as SolidColorBrush)?.Color} кнопка={(x.Foreground as SolidColorBrush)?.Color} ожид={disabled.Color}").ToList();
            check(inactive.Count == 6 && wrong.Count == 0, $"{w}×{h} Умный поиск: без выбранного предложения все шесть действий неактивны и серые",
                $"неактивных {inactive.Count}, цвет не серый: {string.Join(", ", wrong)}");
        }
        if (buttons.Any(x => x is null)) check(false, $"{w}×{h} Умный поиск: кнопки панели найдены", string.Join(", ", names.Where((n, i) => buttons[i] is null)));

        // Advisor: paired inputs on one level.
        window.OpenTarget("build:advisor");
        await HelpSystemTests.Delay(500);
        ExpandAll(window);
        await HelpSystemTests.Delay(300);
        var pairsA = new[] { ("GoalDps", "GoalEhp"), ("GoalLife", "GoalShield"), ("GoalResist", "GoalChaos"), ("GoalMaxHit", "GoalHit"),
            ("FreePoints", "FreeAscendancy"), ("MaxRespec", "Sockets"), ("Budget", "Reserve") };
        var bad = new List<string>();
        foreach (var (left, right) in pairsA)
        {
            var l = Descendants<TextBox>(window).FirstOrDefault(e => e.Name == left && e.IsVisible);
            var r = Descendants<TextBox>(window).FirstOrDefault(e => e.Name == right && e.IsVisible);
            if (l is null || r is null || !l.IsVisible || !r.IsVisible) { bad.Add($"{left}/{right}: не найдено"); continue; }
            var lb = Bounds(window, l);
            var rb = Bounds(window, r);
            if (Math.Abs(lb.Top - rb.Top) > 1 || Math.Abs(lb.Height - rb.Height) > 1) bad.Add($"{left}/{right}: {lb.Top:0}≠{rb.Top:0}");
        }
        check(bad.Count == 0, $"{w}×{h} Советник: парные поля ввода на одном уровне", string.Join("; ", bad));

        // Price panel, values of different length.
        if (w == 1320 || w == 1000 || w == 1920)
        {
            foreach (var value in new[] { 0.01, 1, 150, 162.3, 1500, 6715, 100000 })
                await PriceCase(window, services, repo, value, folder, "price-" + value.ToString(CultureInfo.InvariantCulture), check);
        }
    }

    // ---------- audit ----------

    private static void ExpandAll(DependencyObject root)
    {
        foreach (var expander in Descendants<Expander>(root).Where(e => e.IsVisible && !e.IsExpanded)) expander.IsExpanded = true;
    }

    private static List<string> Audit(FrameworkElement window, string section, int w, int h)
    {
        var findings = new List<string>();
        var content = (FrameworkElement)((Window)window).Content;
        content.UpdateLayout();
        // 1. pickers with an empty icon box or a dot
        foreach (var picker in Descendants<ItemPicker>(content).Where(p => p.IsVisible))
        {
            var dot = picker.FindName("SelectedDot") as UIElement;
            var box = picker.FindName("SelectedIconBox") as UIElement;
            var icon = picker.FindName("SelectedIcon") as Image;
            if (dot is { IsVisible: true } || (box is { IsVisible: true } && icon?.Source is null))
                findings.Add($"EMPTY-ICON {picker.Name} («{(picker.FindName("SelectedText") as TextBlock)?.Text}»)");
        }
        // 2. overlapping and clipped texts
        var blocks = Descendants<TextBlock>(content).Where(t => t.IsVisible && t.ActualWidth > 0 && t.ActualHeight > 0 && TextOf(t).Length > 0 && !InsideHidden(t)).ToList();
        var rects = blocks.Select(t => VisiblePart(content, t, TextRect(content, t))).ToList();
        // What lies outside the viewport of a scroll area or a clipping parent is not on the screen and cannot overlap.
        blocks = blocks.Where((t, i) => !rects[i].IsEmpty).ToList();
        rects = rects.Where(r => !r.IsEmpty).ToList();
        for (var i = 0; i < blocks.Count; i++)
        {
            for (var j = i + 1; j < blocks.Count; j++)
            {
                if (IsRelated(blocks[i], blocks[j])) continue;
                var area = Intersection(rects[i], rects[j]);
                if (area > 8 && Math.Min(rects[i].Width, rects[j].Width) > 3)
                    findings.Add($"OVERLAP «{Short(TextOf(blocks[i]))}» × «{Short(TextOf(blocks[j]))}» ({area:0} px²)");
            }
            var block = blocks[i];
            if (block.TextWrapping == TextWrapping.NoWrap && block.TextTrimming != TextTrimming.None && NaturalWidth(block) > block.ActualWidth + 1.5)
                findings.Add($"TRIMMED «{Short(TextOf(block))}» ({NaturalWidth(block):0} > {block.ActualWidth:0})");
            else if (block.TextWrapping == TextWrapping.NoWrap && block.TextTrimming == TextTrimming.None && NaturalWidth(block) > block.ActualWidth + 1.5 && ClipsAncestor(block))
                findings.Add($"CLIPPED «{Short(TextOf(block))}» ({NaturalWidth(block):0} > {block.ActualWidth:0})");
        }
        // 3. buttons whose caption does not fit
        foreach (var button in Descendants<ButtonBase>(content).Where(b => b.IsVisible && b.ActualWidth > 0))
        {
            if (button is not Button { Content: string caption }) continue;
            var needed = TextWidth(caption, button) + button.Padding.Left + button.Padding.Right;
            if (needed > button.ActualWidth + 1.5) findings.Add($"BUTTON-TEXT «{Short(caption)}» ({needed:0} > {button.ActualWidth:0})");
        }
        return findings.Distinct().ToList();
    }

    private static Rect VisiblePart(FrameworkElement root, FrameworkElement element, Rect rect)
    {
        for (DependencyObject? p = VisualTreeHelper.GetParent(element); p is not null && !rect.IsEmpty; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollViewer or FrameworkElement { ClipToBounds: true } && p is FrameworkElement parent && parent != root)
                rect.Intersect(Bounds(root, parent));
        return rect;
    }

    private static bool InsideHidden(DependencyObject node)
    {
        for (var p = node; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is UIElement { Opacity: 0 }) return true;
            if (p is FrameworkElement { Width: <= 0 }) return true;
        }
        return false;
    }

    private static bool IsRelated(TextBlock a, TextBlock b)
    {
        for (DependencyObject? p = a; p is not null; p = VisualTreeHelper.GetParent(p)) if (ReferenceEquals(p, b)) return true;
        for (DependencyObject? p = b; p is not null; p = VisualTreeHelper.GetParent(p)) if (ReferenceEquals(p, a)) return true;
        // Texts in different layers of the same stacked grid cell (an overlay such as a bar caption) are meant to overlap.
        return false;
    }

    private static bool ClipsAncestor(FrameworkElement element)
    {
        DependencyObject? p = VisualTreeHelper.GetParent(element);
        while (p is not null)
        {
            if (p is FrameworkElement { ClipToBounds: true }) return true;
            if (p is ScrollViewer) return false;
            p = VisualTreeHelper.GetParent(p);
        }
        return false;
    }

    private static string TextOf(TextBlock block) =>
        new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text.Replace("\r", "").Replace("\n", " ").Trim();

    private static string Short(string text) => text.Length <= 48 ? text : text[..45] + "…";

    private static double NaturalWidth(TextBlock block) => TextWidth(TextOf(block), block);

    private static double TextWidth(string text, Control control)
    {
        var dpi = VisualTreeHelper.GetDpi(control).PixelsPerDip;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(control.FontFamily, control.FontStyle, control.FontWeight, control.FontStretch), control.FontSize, Brushes.Black, dpi);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    private static double TextWidth(string text, TextBlock block)
    {
        var dpi = VisualTreeHelper.GetDpi(block).PixelsPerDip;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, Brushes.Black, dpi);
        return formatted.WidthIncludingTrailingWhitespace;
    }

    /// <summary>The rectangle the text really occupies (not the stretched cell around it).</summary>
    private static Rect TextRect(FrameworkElement root, TextBlock block)
    {
        var cell = Bounds(root, block);
        var width = Math.Min(cell.Width, block.TextWrapping == TextWrapping.NoWrap ? NaturalWidth(block) : block.DesiredSize.Width);
        var left = block.TextAlignment switch
        {
            TextAlignment.Right => cell.Right - width,
            TextAlignment.Center => cell.Left + (cell.Width - width) / 2,
            _ => cell.Left
        };
        return new Rect(left, cell.Top, width, cell.Height);
    }

    private static Rect Bounds(FrameworkElement root, FrameworkElement element)
    {
        try { return element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight)); }
        catch { return Rect.Empty; }
    }

    private static double Intersection(Rect a, Rect b)
    {
        if (a.IsEmpty || b.IsEmpty) return 0;
        var r = Rect.Intersect(a, b);
        return r.IsEmpty ? 0 : r.Width * r.Height;
    }

    private static T? ByName<T>(DependencyObject root, string name) where T : FrameworkElement =>
        Descendants<T>(root).FirstOrDefault(e => e.Name == name);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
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
