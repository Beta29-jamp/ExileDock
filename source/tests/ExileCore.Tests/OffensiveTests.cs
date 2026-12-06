using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using ExileCore.App.Hub;

internal static class OffensiveTests
{
    internal static int Run(string fixture, string report, string runtime)
    {
        Directory.CreateDirectory(report);
        var isolatedStore = Path.Combine(report, "hub-builds.json");
        File.Copy(fixture, isolatedStore, overwrite: true);
        var log = Path.Combine(report, "results.txt");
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
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                Window? window = null;
                HubBuildView? view = null;
                try
                {
                    VerifySetRoundTrip();
                    Record("Skill-set and item-set IDs, reordering main group, gem metadata, and combat XML round-trip passed.");
                    var store = new HubBuildStore(isolatedStore);
                    var clipboard = "";
                    view = new HubBuildView(store, new PobRuntime(runtime), () => clipboard);
                    window = new Window { Title = "ExileDock offensive calculation verification", Width = 1230, Height = 990,
                        Background = Brushes.Black, Content = view };
                    window.Show();
                    var last = 0L;
                    var largestGap = TimeSpan.Zero;
                    var tick = Stopwatch.StartNew();
                    var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                    pulse.Tick += (_, _) => { if (tick.Elapsed > largestGap) largestGap = tick.Elapsed; tick.Restart(); };
                    pulse.Start();
                    async Task<HubBuildView.CalculationTrace> Next(string name)
                    {
                        await Until(() => view.LastTrace is { } trace && trace.Revision > last, name);
                        var result = view.LastTrace!;
                        last = result.Revision;
                        Require(result.Error is null && result.Parsed?.Stats is not null, name + " " + result.Error);
                        Require(result.Raw is not null && result.Displayed?.ContainsKey("CombinedDPS") == true, name + " A/B/C trace");
                        var values = result.Parsed!.Stats!.ToDictionary(s => s.Name, s => s.Value);
                        Require(result.Displayed!["CombinedDPS"] == values["CombinedDPS"], name + " parsed vs displayed");
                        File.WriteAllText(Path.Combine(report, name + ".xml"), result.Xml);
                        File.WriteAllText(Path.Combine(report, name + "-lua.json"), result.Raw);
                        File.WriteAllText(Path.Combine(report, name + "-ui.json"), JsonSerializer.Serialize(result.Displayed));
                        Record($"{name}: {result.Parsed.SkillName}; CombinedDPS={values.GetValueOrDefault("CombinedDPS")}; " +
                            $"FullDPS={values.GetValueOrDefault("FullDPS")}; weapon={result.Parsed.WeaponSet}; {result.Milliseconds:F0} ms; hash={result.XmlHash}");
                        return result;
                    }
                    T Named<T>(string name) where T : DependencyObject =>
                        Descendants(view).OfType<T>().First(e => AutomationProperties.GetName(e) == name);
                    void SelectOffer(string label, string content)
                    {
                        var combo = Named<ComboBox>(label);
                        var index = combo.Items.Cast<object>().ToList().FindIndex(o =>
                            ((string?)o.GetType().GetProperty("Name")?.GetValue(o))?.Contains(content, StringComparison.OrdinalIgnoreCase) == true);
                        Require(index >= 0, $"Cannot locate {content} in {label}.");
                        combo.SelectedIndex = index;
                    }
                    var storm = await Next("P-user-elemental-storm");
                    Require(storm.Parsed!.SkillName!.Contains("Elemental Storm") && Damage(storm) == 0, "User baseline is Elemental Storm with zero combined DPS.");
                    SelectOffer("Группа", "Power Siphon");
                    var baseline = await Next("A-user-power-siphon");
                    Require(baseline.Parsed!.SkillName!.Contains("Power Siphon") && Damage(baseline) > 0, "Power Siphon selected through the real WPF selector.");
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Capture(view, Path.Combine(report, "offensive-overview.png"));
                    var selector = Named<ComboBox>("Группа");
                    selector.IsDropDownOpen = true;
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    if (selector.Template.FindName("PART_Popup", selector) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement popup })
                        Capture(popup, Path.Combine(report, "offensive-selector.png"));
                    selector.IsDropDownOpen = false;

                    var current = store.Builds.First(b => b.PobSourceXml is not null);
                    var tree = (HubTreeView)view.FindName("TreeView");
                    var passives = (RadioButton)view.FindName("PassivesTab");
                    passives.IsChecked = true;
                    await Until(() => tree.GpuHost is { AcceptedFrames: > 0 }, "native GPU tree");
                    var gpu = tree.GpuHost!;
                    var data = await HubTreeService.LoadAsync() ?? throw new Exception("Tree data missing.");
                    var canvas = (HubTreeCanvas)tree.FindName("CanvasView");
                    var offensive = data.Nodes.Values.Where(n => !tree.Allocated.Contains(n.NumericId) && n.AttributeOptions is null &&
                        n.Stats.Any(s => s.Contains("increased Spell Damage", StringComparison.OrdinalIgnoreCase) ||
                            s.Contains("increased Cast Speed", StringComparison.OrdinalIgnoreCase) ||
                            s.Contains("increased Critical Hit Chance", StringComparison.OrdinalIgnoreCase) ||
                            s.Contains("increased Critical Damage Bonus", StringComparison.OrdinalIgnoreCase)) &&
                        !n.IsAscendancyStart && string.IsNullOrEmpty(n.AscendancyId))
                        .Select(n => (Node: n, Path: canvas.FindPath(n))).Where(n => n.Path.Length > 1)
                        .OrderBy(n => n.Path.Length).ToList();
                    Require(offensive.Count > 0, "No reachable offensive node in user build.");
                    var (target, route) = offensive[0];
                    var previousNodes = tree.Allocated.ToHashSet();
                    Record($"Selected real node {target.NumericId} {target.Name}: {string.Join("; ", target.Stats)}");
                    var startFrame = gpu.AcceptedFrames;
                    var beforeCamera = gpu.Diagnostics().Counters;
                    var cam = gpu.Camera;
                    var screenCenter = new Vector2((float)canvas.ActualWidth / 2, (float)canvas.ActualHeight / 2);
                    var zoomed = cam.AtZoom(cam.Zoom * 2, screenCenter);
                    var position = zoomed.WorldToScreen(new Vector2((float)target.X, (float)target.Y));
                    gpu.SetCamera(zoomed with { Offset = zoomed.Offset + screenCenter - position });
                    await Until(() => gpu.AcceptedFrames > startFrame, "camera present");
                    await Task.Delay(350);
                    Require(view.LastTrace?.Revision == last && gpu.Diagnostics().Counters.SceneLoads == beforeCamera.SceneLoads &&
                        gpu.Diagnostics().Counters.Uploads == beforeCamera.Uploads, "Pan/zoom did not request calculations, rebuild the scene or reload textures.");
                    var point = Pack((int)Math.Round(screenCenter.X), (int)Math.Round(screenCenter.Y));
                    SendMessageW(gpu.Handle, 0x0201, 1, point);
                    SendMessageW(gpu.Handle, 0x0202, 0, point);
                    var passive = await Next("B-user-passive-allocate");
                    Require(tree.Allocated.Contains(target.NumericId) && Damage(passive) > Damage(baseline), "Native click allocates a DPS passive.");
                    foreach (var id in route.Reverse().Where(id => !previousNodes.Contains(id) && tree.Allocated.Contains(id)))
                    {
                        var node = data.Nodes[id.ToString(CultureInfo.InvariantCulture)];
                        var undoPoint = gpu.Camera.WorldToScreen(new Vector2((float)node.X, (float)node.Y));
                        var packed = Pack((int)Math.Round(undoPoint.X), (int)Math.Round(undoPoint.Y));
                        SendMessageW(gpu.Handle, 0x0201, 1, packed);
                        SendMessageW(gpu.Handle, 0x0202, 0, packed);
                    }
                    var remove = await Next("C-user-passive-remove");
                    Require(previousNodes.SetEquals(tree.Allocated) && Damage(remove) == Damage(baseline), "Removing the route restores the original DPS.");
                    Require(gpu.Diagnostics().Counters.SceneLoads == beforeCamera.SceneLoads, "Passive calculation did not rebuild the GPU scene.");

                    ((RadioButton)view.FindName("GearTab")).IsChecked = true;
                    var gearView = (EquipmentView)view.FindName("GearPanel");
                    var board = (Canvas)gearView.FindName("Board");
                    void Paste(string slot, string text)
                    {
                        clipboard = text;
                        var button = board.Children.OfType<Button>().First(b => (b.DataContext as HubGearItem)?.Slot == slot);
                        ((MenuItem)button.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }
                    var weaponSlot = baseline.Parsed.WeaponSet == 2 ? "Оружие II" : "Оружие";
                    var weapon = current.Gear.Single(g => g.Slot == weaponSlot).RawText;
                    Paste(weaponSlot, weapon + "\n100% increased Spell Damage\nAdds 200 to 250 Lightning Damage to Spells");
                    var stronger = await Next("D-user-weapon-replace");
                    Require(Damage(stronger) > Damage(baseline), "Replacing the weapon in the active slot increased DPS.");
                    Paste(weaponSlot, weapon);
                    var original = await Next("E-user-weapon-restore");
                    Require(Damage(original) == Damage(baseline), "Restoring the original weapon restored DPS.");
                    const string ringSlot = "Кольцо 1";
                    var ring = current.Gear.Single(g => g.Slot == ringSlot).RawText;
                    Paste(ringSlot, ring + "\nAdds 100 to 200 Lightning Damage to Spells");
                    var strongerRing = await Next("F-user-ring");
                    Require(Damage(strongerRing) > Damage(baseline), "Adding an applicable ring mod increased DPS.");
                    Paste(ringSlot, ring);
                    var restoredRing = await Next("G-user-ring-restore");
                    Require(Damage(restoredRing) == Damage(baseline), "Restoring the ring restored DPS.");

                    ((RadioButton)view.FindName("OverviewTab")).IsChecked = true;
                    var selection = (StackPanel)view.FindName("OffenceSelection");
                    var gemDetails = Descendants(selection).OfType<Expander>().First(e => (string)e.Header == "Уровни, качество и состояние камней");
                    gemDetails.IsExpanded = true;
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    var level = Descendants(gemDetails).OfType<TextBox>().First();
                    var previousLevel = level.Text;
                    level.Text = previousLevel == "20" ? "18" : "20";
                    level.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, level, null)
                        { RoutedEvent = System.Windows.Input.Keyboard.LostKeyboardFocusEvent });
                    var levelEdit = await Next("H-user-gem-level");
                    Require(Damage(levelEdit) != Damage(baseline), "Changing the gem level changed DPS.");
                    ((RadioButton)view.FindName("SkillsTab")).IsChecked = true;
                    await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    var skillInputs = (ItemsControl)view.FindName("SkillList");
                    var group = current.Skills[baseline.Parsed.MainGroup - 1];
                    var container = (FrameworkElement)skillInputs.ItemContainerGenerator.ContainerFromItem(group);
                    var gems = Descendants(container).OfType<TextBox>().Last();
                    var oldGems = gems.Text;
                    gems.Text += ", Considered Casting";
                    gems.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                    gems.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                    var addedSupport = await Next("I-user-support");
                    Require(Damage(addedSupport) != Damage(levelEdit), "An applicable support changed DPS.");
                    gems.Text = oldGems;
                    gems.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                    gems.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                    var removedSupport = await Next("J-user-support-remove");
                    Require(Damage(removedSupport) == Damage(levelEdit), "Removing the support restored the earlier DPS.");
                    Record($"Support delta: {Damage(addedSupport) - Damage(levelEdit):G10}.");

                    ((RadioButton)view.FindName("OverviewTab")).IsChecked = true;
                    SelectOffer("Группа", "Elemental Storm");
                    var mainChanged = await Next("L-user-main-skill");
                    Require(Damage(mainChanged) == Damage(storm), "Selecting Elemental Storm restores the documented zero.");
                    SelectOffer("Группа", "Power Siphon");
                    await Next("L-user-main-skill-return");
                    SelectOffer("Комплект оружия", baseline.Parsed.WeaponSet == 2 ? "Комплект I" : "Комплект II");
                    var alternate = await Next("M-user-weapon-set");
                    Require(alternate.Parsed!.WeaponSet != baseline.Parsed.WeaponSet, "Different weapon set reached LuaJIT.");
                    SelectOffer("Комплект оружия", baseline.Parsed.WeaponSet == 2 ? "Комплект II" : "Комплект I");
                    await Next("M-user-weapon-set-return");
                    var config = Descendants(selection).OfType<Expander>().First(e => (string)e.Header == "Условия боя PoB2");
                    config.IsExpanded = true;
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    // The caption is shown in Russian; the element id keeps the PoB2 key and the original caption.
                    var enemy = Descendants(config).OfType<ComboBox>().First(e => e.Uid.Contains("Boss", StringComparison.Ordinal));
                    enemy.SelectedIndex = enemy.SelectedIndex == 1 ? 3 : 1;
                    await Next("N-user-enemy");
                    var full = Descendants(selection).OfType<CheckBox>().First(e => (string)e.Content == "Учитывать в Full DPS");
                    full.IsChecked = true;
                    full.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var fullDps = await Next("O-user-full-dps");
                    Require(fullDps.Parsed!.Stats!.Any(s => s.Name == "FullDPS" && double.Parse(s.Value, CultureInfo.InvariantCulture) > 0),
                        "Original Full DPS includes the selected group.");
                    SelectOffer("Группа", "Cast on Elemental Ailment");
                    await Next("P-user-meta");
                    SelectOffer("Активный вариант", "Comet");
                    var comet = await Next("P-user-comet");
                    Require(comet.Parsed!.SkillName!.Contains("Comet"), "A linked meta skill variant reached PoB2.");
                    SelectOffer("Группа", "Power Siphon");
                    await Next("Q-user-save");
                    void Click(string caption) => Descendants(view).OfType<Button>()
                        .First(b => b.Content as string == caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Click("Сохранить");
                    var reopened = new HubBuildStore(isolatedStore);
                    reopened.Load();
                    var persisted = reopened.Builds.First(b => b.Id == current.Id);
                    Require(PobOffence.Current(persisted).MainGroupId == PobOffence.Current(current).MainGroupId &&
                        persisted.CombatConfigXml == current.CombatConfigXml && persisted.ActiveGearSet == current.ActiveGearSet &&
                        persisted.Skills[fullDps.Parsed.MainGroup - 1].SourceXml!.Contains("includeInFullDPS=\"true\""),
                        "Persistent store reopened with main skill, full DPS flag, and combat settings.");
                    Record($"Q save/reopen passed. Longest dispatcher timer interval {largestGap.TotalMilliseconds:F0} ms, including window and tree initialization.");

                    Click("+ Новый");
                    ((RadioButton)view.FindName("ImportTab")).IsChecked = true;
                    ((TextBox)view.FindName("PobBox")).Text = """
                        <PathOfBuilding2>
                          <Build targetVersion="0_1" level="40" className="Ranger" name="Attribute control"/>
                          <Tree activeSpec="1"><Spec treeVersion="0_5" classInternalId="2" classId="0" nodes="13828,1140">
                            <Overrides><AttributeOverride strNodes="1140" dexNodes="" intNodes=""/></Overrides>
                          </Spec></Tree>
                          <Config><Input name="enemyLevel" number="40"/></Config>
                        </PathOfBuilding2>
                        """;
                    Click("Импортировать");
                    var fromStrength = await Next("K-attribute-strength");
                    passives.IsChecked = true;
                    await Until(() => tree.GpuHost is { AcceptedFrames: > 0 }, "attribute GPU tree");
                    var dexNode = data.Nodes["1140"];
                    var middle = new Vector2((float)canvas.ActualWidth / 2, (float)canvas.ActualHeight / 2);
                    gpu = tree.GpuHost!;
                    var attributeCamera = gpu.Camera;
                    var oldPosition = attributeCamera.WorldToScreen(new Vector2((float)dexNode.X, (float)dexNode.Y));
                    gpu.SetCamera(attributeCamera with { Offset = attributeCamera.Offset + middle - oldPosition });
                    var attrPoint = Pack((int)Math.Round(middle.X), (int)Math.Round(middle.Y));
                    SendMessageW(gpu.Handle, 0x0201, 1, attrPoint);
                    SendMessageW(gpu.Handle, 0x0202, 0, attrPoint);
                    var choices = ((StackPanel)tree.FindName("AttributeOptionsPanel")).Children.OfType<Button>().ToList();
                    Require(choices.Count >= 3, "Attribute node opened its existing native popup.");
                    choices[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var fromDex = await Next("K-attribute-dexterity");
                    Require(Damage(fromDex) > Damage(fromStrength), "Attribute selection affected the original hit calculation.");
                    pulse.Stop();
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
        return thread.Join(TimeSpan.FromMinutes(4)) ? code : 1;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static async Task Until(Func<bool> done, string action)
    {
        var timeout = Stopwatch.StartNew();
        while (!done())
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(25)) throw new TimeoutException(action);
            await Task.Delay(30);
        }
    }

    private static double Damage(HubBuildView.CalculationTrace trace)
        => double.Parse(trace.Displayed!["CombinedDPS"], CultureInfo.InvariantCulture);

    private static void VerifySetRoundTrip()
    {
        var build = HubPob.Import("""
            <PathOfBuilding2>
              <Build className="Sorceress" mainSocketGroup="2" level="35"/>
              <Skills activeSkillSet="3">
                <SkillSet id="3" title="Link set">
                  <Skill enabled="true"><Gem nameSpec="Spark" level="6" quality="10"/></Skill>
                  <Skill enabled="true" mainActiveSkill="1" includeInFullDPS="true" groupCount="2">
                    <Gem nameSpec="Comet" level="8" quality="17" variantId="saved" skillStageCount="2"/>
                    <Gem nameSpec="Considered Casting" enabled="false" level="1" quality="0"/>
                  </Skill>
                </SkillSet>
                <SkillSet id="4"><Skill enabled="true"><Gem nameSpec="Fireball" level="7" quality="0"/></Skill></SkillSet>
              </Skills>
              <Items activeItemSet="7">
                <Item id="1">Rarity: NORMAL
            Gold Ring</Item><Item id="2">Rarity: NORMAL
            Ruby Ring</Item>
                <ItemSet id="7"><Slot name="Ring 1" itemId="1"/></ItemSet>
                <ItemSet id="8" useSecondWeaponSet="true"><Slot name="Ring 1" itemId="2"/></ItemSet>
              </Items>
              <Config activeConfigSet="1"><ConfigSet id="1"><Input name="enemyLevel" number="66"/></ConfigSet></Config>
            </PathOfBuilding2>
            """).Build ?? throw new InvalidOperationException("Skill and item set fixture import failed.");
        var main = PobOffence.Current(build).MainGroupId;
        build.Skills.Reverse();
        var moved = XElement.Parse(HubPob.Export(build));
        Require((string?)moved.Element("Build")?.Attribute("mainSocketGroup") == "1", "Main group did not follow reordered stable ID.");
        PobOffence.Switch(build, 4);
        Require(build.Skills.Single().Gems == "Fireball", "Wrong alternate skill set.");
        PobOffence.Switch(build, 3);
        Require(PobOffence.Current(build).MainGroupId == main && build.Skills[0].Gems.StartsWith("Comet"), "Skill set lost its selection.");
        HubPob.SwitchItemSet(build, "8");
        Require(build.ActiveItemSet == "8" && build.ActiveGearSet == 2 &&
            build.Gear.Single(g => g.Slot == "Кольцо 1").BaseType == "Ruby Ring", "Alternate item and weapon sets did not load.");
        HubPob.SwitchItemSet(build, "7");
        var roundTrip = XElement.Parse(HubPob.Export(build));
        Require(build.ActiveGearSet == 1 && build.Gear.Single(g => g.Slot == "Кольцо 1").BaseType == "Gold Ring", "Original item set did not reload.");
        Require(XNode.DeepEquals(roundTrip.Element("Config"), moved.Element("Config")), "Configuration changed on switching item sets.");
        var gems = roundTrip.Element("Skills")?.Element("SkillSet")?.Element("Skill")?.Elements("Gem").ToList();
        Require((string?)gems?[0].Attribute("quality") == "17" && (string?)gems?[0].Attribute("skillStageCount") == "2" &&
            (string?)gems?[1].Attribute("enabled") == "false", "Gem quality, stage or enabled flag was lost.");
    }
    private static nint Pack(int x, int y) => unchecked((int)((ushort)x | (uint)(ushort)y << 16));
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    private static void Capture(FrameworkElement surface, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth),
            (int)Math.Ceiling(surface.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
