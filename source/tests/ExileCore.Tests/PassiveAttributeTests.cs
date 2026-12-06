using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExileCore.App.Hub;

internal static class PassiveAttributeTests
{
    private const int Node = 1140;
    private const int Next = 15507;
    private const string Baseline = """
        <PathOfBuilding2>
          <Build targetVersion="0_1" level="40" className="Ranger"/>
          <Tree activeSpec="1"><Spec treeVersion="0_5" classInternalId="2" classId="0" ascendClassId="0" nodes="13828"/></Tree>
          <Config><Input name="enemyLevel" number="40"/></Config>
        </PathOfBuilding2>
        """;

    internal static async Task<int> Run(string runtimePath, string directory)
    {
        Directory.CreateDirectory(directory);
        var log = Path.Combine(directory, "attribute-calculations.txt");
        File.WriteAllText(log, "");
        void Record(string line) { Console.WriteLine(line); File.AppendAllText(log, line + Environment.NewLine); }
        var timer = Stopwatch.StartNew();
        var runtime = new PobRuntime(runtimePath);
        var tree = HubTreeService.ParseJson(File.ReadAllText(HubTreeService.BundledPath));
        var build = Import(Baseline);
        var stats = new Dictionary<string, Dictionary<string, string>>();
        var rows = new[] { "Str", "Dex", "Int", "Life", "Mana", "EnergyShield", "CombinedDPS", "Evasion" };
        Require(PassiveAttributes.For("0_5", Node) is { Length: 3 } &&
            PassiveAttributes.For("0_5", 13828) is null, "only PoB2 option-bearing IDs are switchable");
        foreach (var (keys, choice) in new[] { ("2S", AttributeChoice.Strength), ("3D", AttributeChoice.Dexterity), ("1I", AttributeChoice.Intelligence) })
            foreach (var key in keys)
                Require(HubTreeView.TranslateAttributeHotkey(candidate => candidate == key) == choice, $"PoB2 hotkey {key}");

        await Compare("A baseline", Baseline, build);
        build.PassiveNodes.Add(Node);
        foreach (var (scenario, choice) in new[]
        {
            ("B Strength", AttributeChoice.Strength), ("C Dexterity", AttributeChoice.Dexterity),
            ("D Intelligence", AttributeChoice.Intelligence)
        })
        {
            build.CurrentPassiveSpec.Attributes[Node] = choice;
            await Compare(scenario, WithChoices(Baseline, "13828,1140", (Node, choice)), build);
        }
        Require(Delta("B Strength", "A baseline", "Str") == 5 &&
            Delta("C Dexterity", "B Strength", "Str") == -5 &&
            Delta("C Dexterity", "B Strength", "Dex") == 5 &&
            Delta("D Intelligence", "C Dexterity", "Dex") == -5 &&
            Delta("D Intelligence", "C Dexterity", "Int") == 5, "attribute deltas match PoB2");
        build.PassiveNodes.Remove(Node);
        build.CurrentPassiveSpec.Attributes.Remove(Node);
        await Compare("E remove", Baseline, build);
        Require(Delta("E remove", "D Intelligence", "Int") == -5, "deallocated attribute has no effect");

        var route = WithChoices(Baseline, "13828,1140,15507", (Node, AttributeChoice.Dexterity), (Next, AttributeChoice.Dexterity));
        build.PassiveNodes.AddRange([Node, Next]);
        build.CurrentPassiveSpec.Attributes[Node] = AttributeChoice.Dexterity;
        build.CurrentPassiveSpec.Attributes[Next] = AttributeChoice.Dexterity;
        build.CurrentPassiveSpec.LastSelectedAttribute = AttributeChoice.Dexterity;
        await Compare("F path state", route, build);
        var multi = XElement.Parse(WithChoices(Baseline, "13828,1140", (Node, AttributeChoice.Strength)));
        var first = multi.Element("Tree")!.Element("Spec")!;
        first.Element("Overrides")!.Add(new XElement("OtherOverride", new XAttribute("name", "preserve")));
        var second = new XElement(XElement.Parse(WithChoices(Baseline, "13828,1140", (Node, AttributeChoice.Intelligence)))
            .Element("Tree")!.Element("Spec")!);
        second.SetAttributeValue("title", "Alternate");
        multi.Element("Tree")!.Add(second);
        var both = Import(multi.ToString(SaveOptions.DisableFormatting));
        Require(both.PassiveSpecs.Count == 2 && both.PassiveSpecs[0].Attributes[Node] == AttributeChoice.Strength &&
            both.PassiveSpecs[1].Attributes[Node] == AttributeChoice.Intelligence, "G both XML specs retain separate overrides");
        both.CurrentPassiveSpec.Attributes[Node] = AttributeChoice.Dexterity;
        both.SelectPassiveSpec(1);
        Require(both.CurrentPassiveSpec.Attributes[Node] == AttributeChoice.Intelligence, "J switch restores alternate spec");
        both.SelectPassiveSpec(0);
        var jsonPath = Path.Combine(directory, "control-build.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(both));
        Require(Reopen(jsonPath) == 0, "I save/load keeps choices and spec index");
        var exported = XElement.Parse(HubPob.Export(both, tree));
        var exportedSpecs = exported.Element("Tree")!.Elements("Spec").ToArray();
        Require((string?)exportedSpecs[0].Element("Overrides")!.Element("AttributeOverride")!.Attribute("dexNodes") == "1140" &&
                (string?)exportedSpecs[1].Element("Overrides")!.Element("AttributeOverride")!.Attribute("intNodes") == "1140" &&
                exportedSpecs[0].Element("Overrides")!.Element("OtherOverride") is not null, "H fresh XML keeps other overrides");
        await Compare("H edited round trip", WithChoices(Baseline, "13828,1140", (Node, AttributeChoice.Dexterity)),
            Import(exported.ToString(SaveOptions.DisableFormatting)));

        var weapon = XElement.Parse(WithChoices(Baseline, "13828,1140", (Node, AttributeChoice.Strength)));
        weapon.Element("Tree")!.Element("Spec")!.Add(new XElement("WeaponSet2", new XAttribute("nodes", "1140")));
        weapon.Add(new XElement("Items", new XAttribute("activeItemSet", "1"),
            new XElement("ItemSet", new XAttribute("id", "1"))));
        var weaponBuild = Import(weapon.ToString(SaveOptions.DisableFormatting));
        foreach (var mode in new[] { 1, 2 })
        {
            var value = mode == 2 ? "true" : "false";
            weapon.Element("Items")!.SetAttributeValue("useSecondWeaponSet", value);
            weapon.Element("Items")!.Element("ItemSet")!.SetAttributeValue("useSecondWeaponSet", value);
            weaponBuild.ActiveGearSet = mode;
            await Compare($"K set {mode}", weapon.ToString(SaveOptions.DisableFormatting), weaponBuild);
        }
        Require(Delta("K set 2", "K set 1", "Str") == 5, "K the weapon flag controls calculation");

        var stacking = XElement.Parse(WithChoices(Baseline, "13828,1140", (Node, AttributeChoice.Strength)));
        stacking.Add(new XElement("Items", new XAttribute("activeItemSet", "1"),
            new XElement("Item", new XAttribute("id", "1"), "Rarity: RARE\nAudit Ring\nGold Ring\nImplicits: 0\n100% increased Strength"),
            new XElement("ItemSet", new XAttribute("id", "1"),
                new XElement("Slot", new XAttribute("name", "Ring 1"), new XAttribute("itemId", "1")))));
        var stackBuild = Import(stacking.ToString(SaveOptions.DisableFormatting));
        await Compare("L strength modifier", stacking.ToString(SaveOptions.DisableFormatting), stackBuild);
        Require(Delta("L strength modifier", "B Strength", "Str") > 0 &&
            Delta("L strength modifier", "B Strength", "Life") > 0, "L PoB2 applies modifiers and derived Life");
        Record($"Total elapsed: {timer.Elapsed.TotalSeconds:F2} s.");
        CaptureOverview(stats["D Intelligence"], Path.Combine(directory, "attribute-overview.png"));
        return 0;

        async Task Compare(string scenario, string direct, HubBuild model)
        {
            var run = Stopwatch.StartNew();
            var expected = await runtime.CalculateAsync(direct, CancellationToken.None);
            var actual = await runtime.CalculateAsync(HubPob.Export(model, tree), CancellationToken.None);
            Require(expected.OrderBy(s => s.Name).Select(s => (s.Name, s.Value))
                .SequenceEqual(actual.OrderBy(s => s.Name).Select(s => (s.Name, s.Value))), scenario + " XML parity");
            stats[scenario] = actual.ToDictionary(s => s.Name, s => s.Value);
            Record(scenario + ": " + string.Join(", ", rows.Select(key => $"{key}={stats[scenario].GetValueOrDefault(key)}")) +
                $"; direct + model {run.Elapsed.TotalMilliseconds:F0} ms");
            File.WriteAllText(Path.Combine(directory, scenario[0] + "-" + scenario.Replace(' ', '-') + ".xml"), HubPob.Export(model, tree));
        }

        double Delta(string a, string b, string key) => double.Parse(stats[a][key], CultureInfo.InvariantCulture) -
            double.Parse(stats[b][key], CultureInfo.InvariantCulture);
        void Require(bool value, string check)
        {
            if (!value) throw new InvalidOperationException(check);
            Record("PASS " + check);
        }
    }

    internal static int Reopen(string path)
    {
        var saved = JsonSerializer.Deserialize<HubBuild>(File.ReadAllText(path))!;
        HubBuildStore.Normalize(saved);
        return saved.ActivePassiveSpec == 0 && saved.CurrentPassiveSpec.Attributes.GetValueOrDefault(Node) == AttributeChoice.Dexterity &&
            saved.PassiveSpecs[1].Attributes.GetValueOrDefault(Node) == AttributeChoice.Intelligence ? 0 : 1;
    }

    private static void CaptureOverview(Dictionary<string, string> stats, string path)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                var view = new HubBuildView();
                view.ShowCalculationStats(stats.Select(pair => new HubStat { Name = pair.Key, Value = pair.Value }).ToList());
                var surface = new System.Windows.Controls.Border { Background = new SolidColorBrush(Color.FromRgb(12, 16, 21)), Child = view };
                surface.Measure(new Size(1080, 690));
                surface.Arrange(new Rect(0, 0, 1080, 690));
                surface.UpdateLayout();
                var bitmap = new RenderTargetBitmap(1080, 690, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(path);
                encoder.Save(file);
                app.Shutdown();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("Overview screenshot", error);
    }

    private static HubBuild Import(string xml) => HubPob.Import(xml).Build ?? throw new InvalidOperationException("PoB XML import failed.");

    private static string WithChoices(string xml, string nodes, params (int Id, AttributeChoice Choice)[] choices)
    {
        var root = XElement.Parse(xml);
        var spec = root.Element("Tree")!.Element("Spec")!;
        spec.SetAttributeValue("nodes", nodes);
        spec.Add(new XElement("Overrides", new XElement("AttributeOverride",
            new XAttribute("strNodes", string.Join(",", choices.Where(c => c.Choice == AttributeChoice.Strength).Select(c => c.Id))),
            new XAttribute("dexNodes", string.Join(",", choices.Where(c => c.Choice == AttributeChoice.Dexterity).Select(c => c.Id))),
            new XAttribute("intNodes", string.Join(",", choices.Where(c => c.Choice == AttributeChoice.Intelligence).Select(c => c.Id))))));
        return root.ToString(SaveOptions.DisableFormatting);
    }
}
