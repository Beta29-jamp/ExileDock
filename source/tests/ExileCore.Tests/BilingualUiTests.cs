using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using System.Windows.Media;
using System.Windows.Threading;
using ExileCore.App;
using ExileCore.App.Help;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Localization;
using Path = System.IO.Path;

/// <summary>
/// The bilingual interface on the real window: every section is opened in Russian, the language is switched to English at run
/// time, and every shown text is collected. The checks: nothing Russian is left (except user content and the name of the
/// language), switching back restores exactly the Russian texts, the choice is saved, and sixty switches keep memory flat.
/// </summary>
internal static class BilingualUiTests
{
    // "Русский" names its language in its own words; the group label of the sample build is a user text.
    private static readonly string[] Exempt = ["Русский", "Стихийная буря"];
    // Status texts that follow the state of the calculation, not the language.
    private static readonly HashSet<string> Volatile =
    [
        "Характеристики пересчитаны PoB2.", "Сохранённые характеристики PoB2.", "PoB2 пересчитывает характеристики…",
        "Обновляем DPS…", "Актуальный DPS недоступен."
    ];

    private static string Describe(Window window, string text)
    {
        foreach (var node in All(window))
        {
            if (node is not TextBlock block || block.Text.Trim() != text) continue;
            var chain = new List<string>();
            DependencyObject? current = block;
            for (var i = 0; i < 6 && current is not null; i++)
            {
                chain.Add(current.GetType().Name + (current is FrameworkElement { Name: { Length: > 0 } name } ? "#" + name : ""));
                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }
            var bound = System.Windows.Data.BindingOperations.GetBindingExpression(block, TextBlock.TextProperty) is not null;
            var source = ExileCore.App.Services.UiLocalizer.SourceOf(block, TextBlock.TextProperty);
            return $"{string.Join(" ← ", chain)}; bound={bound}; loaded={block.IsLoaded}; inlines={block.Inlines.Count}; source={(source == text ? "same" : "differs")}";
        }
        return "(not found as a text block)";
    }

    internal static int Run(string repo, string pack, string output, string builds)
    {
        var home = Path.Combine(output, "profile");
        if (Directory.Exists(home)) Directory.Delete(home, true);
        Directory.CreateDirectory(home);
        File.Copy(builds, Path.Combine(home, "hub-builds.json"));
        File.WriteAllText(Path.Combine(home, "settings.json"), "{ \"ApplicationLanguage\": \"ru-RU\", \"League\": \"Forbidden Rites\" }");
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", home);
        if (pack.Length > 0 && pack != "-") Environment.SetEnvironmentVariable("EXILECORE_LANGUAGE_PACK", Path.GetFullPath(pack));
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", Path.Combine(repo, "vendor", "pob2"));
        Environment.SetEnvironmentVariable("EXILECORE_NO_ONBOARDING", "1");
        var screens = Path.Combine(output, "screens");
        Directory.CreateDirectory(screens);
        var log = new StringBuilder();
        var report = new StringBuilder();
        int passed = 0, failed = 0;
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
                LearningService.Instance.Enabled = false;
                var window = new MainWindow(services) { Width = 1320, Height = 820, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                var overlay = new EvaluateOverlay(services);
                try
                {
                    Check(UiLanguage.Current == UiLanguage.Russian, "старт в русском интерфейсе по сохранённому выбору");
                    window.Show();
                    await HelpSystemTests.Delay(800);
                    window.OpenTarget("build:overview");
                    await HelpSystemTests.Until(() => window.HubPageView.Builds.IsLoaded, 20);
                    await HelpSystemTests.Delay(4000);

                    {
                        // hooks: a text set after the switch is shown in English at once, and comes back on the way back
                        AppLanguage.Switch(services, "en-US");
                        var block = new TextBlock { Text = "Обзор" };
                        var button = new Button { Content = "Сохранить" };
                        var run = new System.Windows.Documents.Run("Расчёты");
                        var host = new TextBlock();
                        host.Inlines.Add(run);
                        var panel = new StackPanel();
                        panel.Children.Add(block);
                        panel.Children.Add(button);
                        panel.Children.Add(host);
                        log.AppendLine($"INFO before probe: attached {UiLocalizer.AttachCount}, observed {UiLocalizer.ObservedCount}");
                        var probe = new Window { Content = panel, Left = -12000, Top = -12000, Width = 300, Height = 200, ShowInTaskbar = false, ShowActivated = false };
                        probe.Show();
                        await HelpSystemTests.Delay(300);
                        log.AppendLine($"INFO hooks: attached {UiLocalizer.AttachCount}, observed {UiLocalizer.ObservedCount}, block loaded {block.IsLoaded}; observed {UiLocalizer.IsObserved(block)}; error {UiLocalizer.LastError}");
                        Check(block.Text == "Overview", "текст в окне, заданный после переключения, английский (TextBlock)", block.Text);
                        Check(button.Content as string == "Save", "содержимое кнопки английское (Button)", button.Content as string);
                        Check(run.Text == "Calcs", "Run английский", run.Text);
                        block.Text = "Настройки";
                        Check(block.Text == "Settings", "новый текст, заданный из кода, сразу английский", block.Text);
                        AppLanguage.Switch(services, "ru-RU");
                        Check(block.Text == "Настройки" && (button.Content as string) == "Сохранить" && run.Text == "Расчёты",
                            "возврат на русский восстанавливает исходные тексты", block.Text + " / " + button.Content + " / " + run.Text);
                        probe.Close();
                        AppLanguage.Switch(services, "ru-RU");
                    }
                    if (Environment.GetEnvironmentVariable("EXILECORE_PROBE_ONLY") == "1") { code = failed == 0 ? 0 : 1; return; }

                    // 1. Russian texts of every section
                    var russian = new Dictionary<string, List<string>>();
                    var first = true;
                    foreach (var section in UiPolishTests.Sections)
                    {
                        window.OpenTarget(section.Target);
                        await HelpSystemTests.Delay(first ? 3500 : 900);
                        first = false;
                        ExpandAll(window);
                        await HelpSystemTests.Delay(250);
                        russian[section.Name] = Dump(window);
                        Capture(window, screens, "ru-" + section.Name);
                    }

                    // 2. the same sections after the switch to English
                    AppLanguage.Switch(services, "en-US");
                    await HelpSystemTests.Delay(600);
                    report.AppendLine($"# Bilingual interface walk\n\nSwitch RU→EN: {AppLanguage.LastSwitchMilliseconds:0} ms, refreshed views: {AppLanguage.LastRefreshedViews}, changed texts in open windows: {UiLocalizer.LastChangeCount}\n");
                    Check(UiLanguage.IsEnglish && GameLocalization.Language == GameLocalization.English, "после переключения язык интерфейса и игры — English");
                    var settingsJson = File.ReadAllText(Path.Combine(home, "settings.json"));
                    Check(settingsJson.Contains("en-US"), "выбор English сохранён в settings.json");
                    var total = 0;
                    var left = 0;
                    report.AppendLine("| Section | Texts | Still Russian |\n|---|---:|---:|");
                    var details = new StringBuilder();
                    first = true;
                    foreach (var section in UiPolishTests.Sections)
                    {
                        window.OpenTarget(section.Target);
                        await HelpSystemTests.Delay(first ? 1500 : 700);
                        first = false;
                        ExpandAll(window);
                        await HelpSystemTests.Delay(250);
                        var texts = Dump(window);
                        var cyrillic = texts.Where(t => UiText.ContainsCyrillic(t) && !Exempt.Any(e => t.Replace(e, "").Trim(' ', '·').Length == 0 || t.Contains("Imported build") && t.Contains(e))).Distinct().ToList();
                        total += texts.Count;
                        left += cyrillic.Count;
                        report.AppendLine($"| {section.Name} | {texts.Count} | {cyrillic.Count} |");
                        if (cyrillic.Count > 0)
                        {
                            details.AppendLine($"\n## {section.Name}");
                            foreach (var text in cyrillic) details.AppendLine("- " + text.Replace("\n", "⏎"));
                        }
                        Capture(window, screens, "en-" + section.Name);
                    }
                    report.AppendLine($"\nTotal texts {total}, still Russian {left}.\n");
                    report.Append(details);
                    Check(left == 0, "в английском интерфейсе не осталось русских текстов", $"{left}");

                    // 2b. tooltips for the screenshots: an equipped item and a passive node (English)
                    try
                    {
                        window.OpenTarget("build:gear");
                        await HelpSystemTests.Delay(900);
                        var gearView = All(window).OfType<EquipmentView>().FirstOrDefault();
                        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                        var gearBuild = gearView?.GetType().GetField("_build", flags)?.GetValue(gearView) as ExileCore.App.Hub.HubBuild;
                        var item = gearBuild?.Gear.FirstOrDefault(g => !g.IsEmpty && g.Rarity.Equals("Unique", StringComparison.OrdinalIgnoreCase)) ?? gearBuild?.Gear.FirstOrDefault(g => !g.IsEmpty);
                        if (item is not null)
                        {
                            var tip = EquipmentView.CreateTooltip("Item", item, true, null);
                            var content = (FrameworkElement)tip.Content;
                            tip.Content = null;
                            var holder = new Window { Content = new Border { Background = tip.Background, BorderBrush = tip.BorderBrush, BorderThickness = tip.BorderThickness, Padding = tip.Padding, MaxWidth = 420, Child = content },
                                Left = -12000, Top = -12000, SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
                            holder.Show();
                            await HelpSystemTests.Delay(500);
                            CaptureElement((FrameworkElement)holder.Content, screens, "en-equipment-tooltip");
                            var tipTexts = All(holder).OfType<TextBlock>().Select(t => t.Text.Trim()).Where(t => t.Length > 0).ToList();
                            Check(tipTexts.Count > 3 && tipTexts.All(t => !UiText.ContainsCyrillic(t)), "подсказка предмета в экипировке: английские названия и свойства", string.Join(" | ", tipTexts.Where(t => UiText.ContainsCyrillic(t)).Take(5).DefaultIfEmpty(string.Join(" | ", tipTexts.Take(4)))));
                            holder.Close();
                        }
                        window.OpenTarget("build:passives");
                        await HelpSystemTests.Delay(2500);
                        var treeView = All(window).OfType<HubTreeView>().FirstOrDefault();
                        var data = await HubTreeService.LoadAsync();
                        if (treeView is not null && data is not null && data.Nodes.Values.FirstOrDefault(n => n.Name == "Chaos Inoculation") is { } node)
                        {
                            typeof(HubTreeView).GetMethod("OnNodeHovered", flags)!.Invoke(treeView, [node, 3]);
                            await HelpSystemTests.Delay(500);
                            if (typeof(HubTreeView).GetField("NodePopup", flags)?.GetValue(treeView) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement popupContent } popup)
                            {
                                var nodeTexts = All(popupContent).OfType<TextBlock>().Select(t => t.Text.Trim()).Where(t => t.Length > 0).ToList();
                                Check(nodeTexts.Contains("Chaos Inoculation") && nodeTexts.All(t => !UiText.ContainsCyrillic(t)), "подсказка узла дерева: Chaos Inoculation на английском", string.Join(" | ", nodeTexts.Take(4)));
                                CaptureElement(popupContent, screens, "en-passive-tooltip");
                                popup.IsOpen = false;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log.AppendLine("INFO tooltip screenshots: " + ex.GetType().Name + " " + ex.Message);
                    }

                    // 3. back to Russian: the very same texts as before
                    AppLanguage.Switch(services, "ru-RU");
                    await HelpSystemTests.Delay(600);
                    Check(UiLanguage.Current == UiLanguage.Russian && GameLocalization.Language == GameLocalization.Russian, "возврат на русский");
                    var restoredDiffs = 0;
                    foreach (var section in UiPolishTests.Sections)
                    {
                        window.OpenTarget(section.Target);
                        await HelpSystemTests.Delay(500);
                        ExpandAll(window);
                        await HelpSystemTests.Delay(200);
                        var again = Dump(window);
                        var before = russian[section.Name];
                        var missing = before.Except(again).Where(t => !Volatile.Contains(t)).ToList();
                        var extra = again.Except(before).Where(t => !Volatile.Contains(t)).ToList();
                        if (missing.Count + extra.Count > 0)
                        {
                            restoredDiffs += missing.Count + extra.Count;
                            log.AppendLine($"INFO {section.Name}: после возврата отличаются {missing.Count} + {extra.Count} текстов; например «{Cut(missing.FirstOrDefault())}» → «{Cut(extra.FirstOrDefault())}»");
                        }
                    }
                    Check(restoredDiffs == 0, "русские тексты восстановлены без отличий", $"{restoredDiffs}");

                    // 3a. the English help content is complete and valid
                    {
                        var english = HelpContent.For(HelpContent.EnglishCulture);
                        var problems = english.Validate();
                        Check(problems.Count == 0, "английская справка проходит проверку содержимого", string.Join(" | ", problems.Take(5)));
                        var ruHelp = HelpContent.For(HelpContent.Culture);
                        var structure = new List<string>();
                        foreach (var (id, topic) in ruHelp.Topics)
                        {
                            if (!english.Topics.TryGetValue(id, out var other)) { structure.Add("topic " + id); continue; }
                            if (other.Section != topic.Section || other.Anchor != topic.Anchor || other.Tutorial != topic.Tutorial || other.When != topic.When ||
                                !other.Related.SequenceEqual(topic.Related)) structure.Add("topic fields " + id);
                        }
                        foreach (var (id, tutorial) in ruHelp.Tutorials)
                        {
                            if (!english.Tutorials.TryGetValue(id, out var other) || other.Steps.Count != tutorial.Steps.Count || other.Target != tutorial.Target ||
                                other.Kind != tutorial.Kind || other.Next != tutorial.Next || other.Requires != tutorial.Requires) { structure.Add("tutorial " + id); continue; }
                            for (var i = 0; i < tutorial.Steps.Count; i++)
                            {
                                var a = tutorial.Steps[i];
                                var b = other.Steps[i];
                                if (a.Type != b.Type || a.Anchor != b.Anchor || a.Target != b.Target || a.When != b.When || a.Icon != b.Icon) structure.Add($"step {id}#{i + 1}");
                            }
                        }
                        Check(structure.Count == 0, "справка: у обоих языков те же подсказки, сценарии, шаги, якоря и условия", $"{ruHelp.Topics.Count} подсказок, {ruHelp.Tutorials.Count} сценариев; различий {structure.Count}: " + string.Join(", ", structure.Take(5)));
                        Check(english.Glossary.Count == HelpContent.For(HelpContent.Culture).Glossary.Count && english.Glossary.All(t => t.En.Length > 0),
                            "английский словарь терминов полный", $"{english.Glossary.Count} терминов");
                    }

                    // 3b. the Evaluate overlay in both languages: same item, same filters, no new search
                    {
                        var fixture = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
                        await services.Session.LoadAsync(fixture, autoSearch: false);
                        var rowsBefore = services.Session.State!.Rows.Count(r => r.Enabled);
                        overlay.ShowOverlay();
                        await HelpSystemTests.Delay(700);
                        var ruOverlay = Dump(overlay);
                        AppLanguage.Switch(services, "en-US");
                        await HelpSystemTests.Delay(700);
                        var enOverlay = Dump(overlay);
                        var overlayLeft = enOverlay.Where(t => UiText.ContainsCyrillic(t) && !Exempt.Contains(t)).Distinct().ToList();
                        Check(enOverlay.Count > 20 && overlayLeft.Count == 0, "оверлей оценки полностью на английском", string.Join(" | ", overlayLeft.Take(6)) + $" ({enOverlay.Count} текстов)");
                        Check(enOverlay.Any(t => t.Contains("EVALUATE")) && enOverlay.Any(t => t == "Quick Price"), "оверлей: EVALUATE и Quick Price", string.Join(" | ", enOverlay.Take(8)));
                        Check(services.Session.State!.Rows.Count(r => r.Enabled) == rowsBefore && !services.Session.IsSearching,
                            "смена языка не меняет выбранные фильтры и не запускает поиск");
                        Capture(overlay, screens, "en-overlay");
                        AppLanguage.Switch(services, "ru-RU");
                        await HelpSystemTests.Delay(700);
                        Capture(overlay, screens, "ru-overlay");
                        var ruAgain = Dump(overlay);
                        var lost = ruOverlay.Except(ruAgain).Take(3).ToList();
                        var gained = ruAgain.Except(ruOverlay).Take(3).ToList();
                        Check(lost.Count == 0 && gained.Count == 0, "оверлей: русский вид восстановлен без отличий",
                            "было: " + string.Join(" | ", lost.Select(Cut)) + " → стало: " + string.Join(" | ", gained.Select(Cut)));
                        overlay.HideOverlay();
                    }

                    // 3c. learning mode: the open step stays, the card follows the language, progress is not reset
                    {
                        LearningService.Instance.Enabled = true;
                        window.OpenTarget("build:overview");
                        await HelpSystemTests.Delay(600);
                        window.Tutorials!.Start("overview.tour");
                        await HelpSystemTests.Delay(1000);
                        var id = window.Tutorials.Active?.Id;
                        var step = window.Tutorials.StepIndex;
                        var stateBefore = LearningService.Instance.Completion(HelpContent.Instance);
                        AppLanguage.Switch(services, "en-US");
                        await HelpSystemTests.Delay(1000);
                        var cardTexts = window.Tutorials.Card is { } card ? All(card).OfType<TextBlock>().Select(t => t.Text.Trim()).Where(t => t.Length > 0).ToList() : [];
                        Check(window.Tutorials.Active?.Id == id && window.Tutorials.StepIndex == step, "обучение: тот же сценарий и тот же шаг после смены языка", $"{id} шаг {step}");
                        Check(cardTexts.Count > 2 && cardTexts.All(t => !UiText.ContainsCyrillic(t)), "обучение: карточка шага на английском", string.Join(" | ", cardTexts.Take(6)));
                        Check(LearningService.Instance.Completion(HelpContent.Instance) == stateBefore, "обучение: прогресс не сброшен");
                        Check(HelpContent.Instance.Language == HelpContent.EnglishCulture && HelpContent.Instance.Tutorials.Count == HelpContent.For(HelpContent.Culture).Tutorials.Count &&
                              HelpContent.Instance.Topics.Keys.OrderBy(k => k).SequenceEqual(HelpContent.For(HelpContent.Culture).Topics.Keys.OrderBy(k => k)),
                            "справка: те же идентификаторы подсказок и сценариев на обоих языках");
                        if (window.Tutorials.Card is { } shown) CaptureElement(shown, screens, "en-learning-card");
                        window.Tutorials.Pause();
                        LearningService.Instance.Enabled = false;
                        AppLanguage.Switch(services, "ru-RU");
                        await HelpSystemTests.Delay(500);
                    }

                    // 4. sixty switches: memory and time
                    window.OpenTarget("build:overview");
                    await HelpSystemTests.Delay(800);
                    for (var i = 0; i < 4; i++) AppLanguage.Switch(services, i % 2 == 0 ? "en-US" : "ru-RU");
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    var memoryBefore = GC.GetTotalMemory(true);
                    var worst = 0.0;
                    for (var i = 0; i < 60; i++)
                    {
                        AppLanguage.Switch(services, i % 2 == 0 ? "en-US" : "ru-RU");
                        worst = Math.Max(worst, AppLanguage.LastSwitchMilliseconds);
                        await HelpSystemTests.Delay(30);
                    }
                    AppLanguage.Switch(services, "ru-RU");
                    await HelpSystemTests.Delay(300);
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    var memoryAfter = GC.GetTotalMemory(true);
                    log.AppendLine($"INFO 60 переключений: память {memoryBefore / 1048576.0:0.0} → {memoryAfter / 1048576.0:0.0} МБ, самое долгое {worst:0} мс");
                    Check(memoryAfter - memoryBefore < 8 * 1048576, "60 переключений не оставляют заметной памяти", $"{(memoryAfter - memoryBefore) / 1048576.0:0.0} МБ");
                    Check(worst < 1500, "переключение укладывается в 1,5 с", $"{worst:0} мс");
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
                    var missingKeys = UiText.Shared.Missing.OrderByDescending(p => p.Value).Select(p => p.Key).ToList();
                    File.WriteAllText(Path.Combine(output, "bilingual-ui.txt"), log.ToString());
                    File.WriteAllText(Path.Combine(output, "bilingual-ui.md"), report.ToString());
                    File.WriteAllText(Path.Combine(output, "missing-keys.json"), JsonSerializer.Serialize(missingKeys,
                        new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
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

    private static string Cut(string? text) => text is null ? "" : text.Length <= 60 ? text : text[..60];

    /// <summary>Every text shown in the window: text blocks, tool tips, fixed items of lists, the title.</summary>
    internal static List<string> Dump(Window window)
    {
        var texts = new List<string>();
        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) texts.Add(text.Trim());
        }
        Add(window.Title);
        foreach (var node in All(window))
        {
            if (node is UIElement { IsVisible: false }) continue;
            switch (node)
            {
                case TextBlock block: Add(block.Text); break;
                case TextBox { IsReadOnly: true } box: Add(box.Text); break;
                case ComboBox combo:
                    foreach (var item in combo.Items) Add(UiText.Shared.Display(item as string ?? (item as ComboBoxItem)?.Content as string));
                    break;
            }
            if (node is FrameworkElement { ToolTip: string tip }) Add(UiText.Shared.Display(tip));
        }
        return texts;
    }

    private static IEnumerable<DependencyObject> All(DependencyObject root)
    {
        yield return root;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            foreach (var node in All(VisualTreeHelper.GetChild(root, i))) yield return node;
    }

    private static void ExpandAll(DependencyObject root)
    {
        foreach (var expander in All(root).OfType<Expander>().Where(e => e.IsVisible && !e.IsExpanded)) expander.IsExpanded = true;
    }

    private static void Capture(Window window, string folder, string name) => CaptureElement((FrameworkElement)window.Content, folder, name);

    private static void CaptureElement(FrameworkElement target, string folder, string name)
    {
        try
        {
            target.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(target);
            var width = (int)Math.Ceiling(target.ActualWidth * dpi.DpiScaleX);
            var height = (int)Math.Ceiling(target.ActualHeight * dpi.DpiScaleY);
            if (width <= 0 || height <= 0) return;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(target);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            encoder.Save(file);
        }
        catch (Exception)
        {
            // a screenshot is a convenience, not a check
        }
    }
}
