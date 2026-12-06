using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;

// Child process of the crash retry test: it plays the role of luajit.exe.
if (Environment.GetEnvironmentVariable(FakeLuaJit.PlanVariable) is { Length: > 0 } fakePlan)
    return FakeLuaJit.Run(fakePlan, args);

if (args is ["--runtime-updates", var updateArchive, var updateRuntime, var updateOutput, .. var updateExtras])
    return await RuntimeUpdateTests.Run(updateArchive, updateRuntime, updateOutput, updateExtras.FirstOrDefault());

if (args is ["--ui-benchmark", var uiRuntime, var uiStore, var uiOutput, var uiLabel])
    return UiBenchmark.Run(uiRuntime, uiStore, uiOutput, uiLabel);

if (args is ["--price-live", var liveLeague, var liveItems])
{
    // Live price check against the official trade API: one item text per file, separated by a line "====".
    using var liveTrade = new TradeClient();
    using var liveNinja = new NinjaClient();
    using var liveChecker = new PriceChecker(liveTrade, liveNinja);
    var liveFailures = 0;
    foreach (var text in File.ReadAllText(liveItems).Split("\n====\n", StringSplitOptions.RemoveEmptyEntries))
    {
        var parsed = ItemParser.Parse(text.Trim());
        if (parsed is null) { Console.WriteLine("FAIL not parsed"); liveFailures++; continue; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await liveChecker.CheckAsync(parsed, liveLeague);
        Console.WriteLine($"{(result.Error is null && result.Listings.Count > 0 ? "PASS" : "FAIL")} {parsed.DisplayName}: total {result.Total}, " +
            $"listings {result.Listings.Count}, median {result.MedianDivine?.ToString("0.##") ?? "—"} div, {clock.ElapsedMilliseconds} ms, " +
            $"notice «{result.Notice}», error «{result.Error}», url {result.TradeUrl}");
        if (result.Error is not null || result.Listings.Count == 0) liveFailures++;
    }
    return liveFailures == 0 ? 0 : 1;
}

if (args is ["--smart-price", var priceRepository, var priceOutput])
    return await PriceCheckerTests.Run(priceRepository, priceOutput);

if (args is ["--price-before", var beforeRepository, var beforeOutput])
{
    // The 2.14 price check (kept for currency) on the same items, with the stats catalogue missing as on the reported machine.
    Directory.CreateDirectory(beforeOutput);
    var lines = new StringBuilder();
    using var oldTrade = new TradeClient(Path.Combine(beforeOutput, "empty-cache"), live: false);
    using var oldNinja = new NinjaClient(Path.Combine(beforeOutput, "empty-cache"));
    using var oldChecker = new PriceChecker(oldTrade, oldNinja);
    var schema = PriceCheckerTests.LoadSchema(beforeRepository);
    foreach (var (name, text) in new[] { ("weak ring", PriceCheckerTests.WeakRing), ("strong ring", PriceCheckerTests.StrongRing), ("strong ring RU", PriceCheckerTests.StrongRingRu) })
    {
        var old = ItemParser.Parse(text);
        var oldResult = await oldChecker.CheckAsync(old, "Standard");
        var oldQuery = oldResult.TradeUrl is { } u && u.Contains("?q=") ? Uri.UnescapeDataString(u[(u.IndexOf("?q=") + 3)..]) : "(нет запроса)";
        var item = ExileCore.Core.SmartPrice.PriceItemParser.Parse(text);
        var state = new ExileCore.Core.SmartPrice.PriceQueryState { Rows = ExileCore.Core.SmartPrice.PriceRowBuilder.Build(item, schema, null, out _) };
        ExileCore.Core.SmartPrice.PriceRowBuilder.ApplyProfile(state, item, ExileCore.Core.SmartPrice.PriceProfile.Quick);
        var now = ExileCore.Core.SmartPrice.TradeQueryBuilder.Build(item, state, schema);
        lines.AppendLine($"## {name}");
        lines.AppendLine($"2.14 разбор: rarity «{old.RarityText}», base «{old.BaseType}», mods {old.Mods.Count}, HasItem {old.HasItem}");
        lines.AppendLine("2.14 запрос: " + oldQuery);
        lines.AppendLine($"2.15 разбор: rarity {item.Rarity}, base «{item.BaseType}», mods {item.Mods.Count}");
        lines.AppendLine($"2.15 запрос ({now.Hash}): " + now.Json);
        lines.AppendLine();
    }
    File.WriteAllText(Path.Combine(beforeOutput, "before-after.md"), lines.ToString());
    Console.Write(lines.ToString());
    return 0;
}

if (args is ["--price-trace", var traceRepository, var traceOutput, var traceLeague, var traceItem])
    return await ExileCore.Tests.PriceTrace.Run(traceRepository, traceOutput, traceLeague, traceItem);

if (args is ["--trade-probe", var probeOutput, var probeLeague, .. var probeFiles])
    return await ExileCore.Tests.TradeProbe.Run(probeOutput, probeLeague, probeFiles);

if (args is ["--trade-items", var itemsOutput, var itemsLeague, var itemsPack, .. var itemFiles])
    return await ExileCore.Tests.TradeProbe.Items(itemsOutput, itemsLeague, itemsPack, itemFiles);

if (args is ["--evaluate", var evaluateRepository, var evaluateOutput])
    return await EvaluateTests.Run(evaluateRepository, evaluateOutput);

if (args is ["--evaluate-ui", var evaluateUiRepository, var evaluateUiOutput, var evaluateUiMode])
    return EvaluateUiTests.Run(evaluateUiRepository, evaluateUiOutput, evaluateUiMode);

if (args is ["--localization", var engineRepository, var engineOutput, .. var enginePack])
    return LocalizationTests.Run(engineRepository, enginePack.FirstOrDefault(), engineOutput);

if (args is ["--localization-update", var packRepository, var packGame, var packTools, var packOutput])
    return LocalizationTests.Update(packRepository, packGame, packTools, packOutput);

if (args is ["--localization-ui", var localizationRepository, var languagePack, var localizationOutput, .. var walkBuilds])
    return LocalizationUiTests.Run(localizationRepository, languagePack, localizationOutput, walkBuilds.FirstOrDefault());

if (args is ["--ui-text", var utDir, .. var utRest])
    return UiTextTests.Run(utDir, utRest.Length > 0 && utRest[0] != "-" ? utRest[0] : null, utRest.Length > 1 ? utRest[1] : null);

if (args is ["--bilingual-parity", var bpRepo, var bpOut, .. var bpPack])
    return await BilingualParityTests.RunAsync(bpRepo, bpOut, bpPack.FirstOrDefault() ?? "-");

if (args is ["--bilingual-ui", var biRepo, var biPack, var biOut, var biBuilds])
    return BilingualUiTests.Run(biRepo, biPack, biOut, biBuilds);

if (args is ["--ui-polish", var polishRepository, var polishPack, var polishOutput, var polishBuilds, .. var polishSizes])
    return UiPolishTests.Run(polishRepository, polishPack, polishOutput, polishBuilds, polishSizes.FirstOrDefault() ?? "-");

if (args is ["--stage17", var s17Repository, var s17Output])
    return ExileCore.Tests.Stage17Tests.Run(s17Repository, s17Output);

if (args is ["--navigation", var navigationRuntime, var navigationOutput])
    return NavigationTests.Run(navigationRuntime, navigationOutput);

if (args is ["--refine", var refineRepository, var refineOutput])
    return await ExileCore.Tests.RefineTests.Run(refineRepository, refineOutput);

if (args is ["--query-golden", var goldenRepository, var goldenFile])
    return ExileCore.Tests.QueryGolden.Write(goldenRepository, goldenFile);

if (args is ["--price-coverage",var coverageRepository, var coverageOutput])
    return PriceCheckerTests.Coverage(coverageRepository, coverageOutput);

if (args is ["--price-ui",var priceUiRepository, var priceUiOutput, var priceUiMode])
    return PriceUiTests.Run(priceUiRepository, priceUiOutput, priceUiMode);

if (args is ["--help-content", var helpRepository, var helpOutput])
    return HelpSystemTests.Content(helpRepository, helpOutput);

if (args is ["--help-screens", var shotRuntime, var shotStore, var shotOutput])
    return HelpSystemTests.Screens(shotRuntime, shotStore, shotOutput);

if (args is ["--help-ui", var helpRuntime, var helpStore, var helpUiOutput])
    return HelpSystemTests.Ui(helpRuntime, helpStore, helpUiOutput);

if (args is ["--pob-retry-test", var retryOutput])
    return await PobRetryTests.Run(retryOutput);

if (args is ["--advisor", var advisorOutput])
    return await AdvisorTests.Run(advisorOutput);

if (args is ["--advisor-runtime", var adviceRuntime, var adviceLibrary, var adviceOutput, var advicePart])
    return advicePart switch
    {
        "core" => await AdvisorRuntimeTests.Core(adviceRuntime, adviceLibrary, adviceOutput),
        "ui" => AdvisorRuntimeTests.Ui(adviceRuntime, adviceLibrary, adviceOutput),
        "imported" => await AdvisorRuntimeTests.Imported(adviceRuntime, adviceLibrary, adviceOutput),
        _ when advicePart.StartsWith("bench:") => await AdvisorRuntimeTests.Bench(adviceRuntime, adviceLibrary, adviceOutput, advicePart[6..]),
        _ => throw new ArgumentException("Expected core, ui, imported or bench:Quick,Balanced.")
    };

if (args is ["--advisor-parity", var adviceWork, var adviceExpected, var adviceReport])
    return AdvisorRuntimeTests.Parity(adviceWork, adviceExpected, adviceReport);

if (args is ["--smart-craft", var craftRuntime, var craftLibrary, var craftOutput])
    return await SmartCraftTests.Run(craftRuntime, craftLibrary, craftOutput);

if (args is ["--gear-optimizer", var gearOutput])
    return await GearOptimizerTests.Run(gearOutput);

if (args is ["--gear-optimizer-runtime", var gearRuntime, var gearLibrary, var gearReport, var gearPart])
    return gearPart switch
    {
        "core" => await GearOptimizerRuntimeTests.Core(gearRuntime, gearLibrary, gearReport),
        "quality" => await GearOptimizerRuntimeTests.Quality(gearRuntime, gearLibrary, gearReport),
        "ui" => GearOptimizerRuntimeTests.Ui(gearRuntime, gearLibrary, gearReport),
        _ => throw new ArgumentException("Expected core, quality or ui.")
    };

if (args is ["--gear-optimizer-parity", var gearWork, var gearExpected, var gearParityReport])
    return GearOptimizerRuntimeTests.Parity(gearWork, gearExpected, gearParityReport);

if (args is ["--smart-trade-bench", var benchRuntime, var benchFixture, var benchOutput])
    return await SmartTradeBenchmark.Run(benchRuntime, benchFixture, benchOutput);

if (args is ["--smart-trade", var tradeRuntime, var tradeLibrary, var tradeOutput])
    return SmartTradeTests.Run(tradeRuntime, tradeLibrary, tradeOutput);

if (args is [var action, var validationRuntime, var validationLibrary, var validationOutput] &&
    action is "--validation-state" or "--validation-stability" or "--validation-ui")
    return action == "--validation-ui"
        ? ValidationStateTests.Ui(validationRuntime, validationLibrary, validationOutput)
        : await ValidationStateTests.State(validationRuntime, validationLibrary, validationOutput, action == "--validation-stability");

if (args is ["--parity-compare", var parityWork, var parityGolden, var parityCatalog, var parityFixture])
    return ParityComparisonTests.Run(parityWork, parityGolden, parityCatalog, parityFixture);

if (args is ["--parity-subject", var parityRuntime, var parityBatch])
    return await ParitySubjectTests.Run(parityRuntime, parityBatch);

if (args is ["--gpu-prototype", var reportDirectory])
    return GpuPrototypeTests.Run(reportDirectory);

if (args is ["--ui-soak", var soakRuntime, var soakOutput, var soakBuilds, var soakCycles])
    return UiSoakTests.Run(soakRuntime, soakOutput, soakBuilds, int.Parse(soakCycles));

if (args is ["--optimizer-stress", var stressRuntime, var stressFixtures, var stressOutput, var stressRuns])
    return await OptimizerStressTests.Run(stressRuntime, stressFixtures, stressOutput, int.Parse(stressRuns));

if (args is ["--optimizer", var optimizerRuntime, var optimizerFixtures, var optimizerReport, var optimizerMode])
    return await OptimizerTests.Run(optimizerRuntime, optimizerFixtures, optimizerReport, optimizerMode);

if (args is ["--calcs", var calcsRuntime, var calcsInput, var calcsOutput, var calcsMode])
    return await CalcsTests.Run(calcsRuntime, calcsInput, calcsOutput, calcsMode == "ui");

if (args is ["--offensive-ui-test", var offensiveFixture, var offensiveReport, var offensiveRuntime])
    return OffensiveTests.Run(offensiveFixture, offensiveReport, offensiveRuntime);

if (args is ["--passive-attributes", var attributeRuntime, var attributeReport])
    return await PassiveAttributeTests.Run(attributeRuntime, attributeReport);

if (args is ["--passive-attributes-reopen", var savedAttributeBuild])
    return PassiveAttributeTests.Reopen(savedAttributeBuild);

if (args is ["--equipment-ui-test", var savedBuild, var evidenceDirectory, var equipmentRuntime])
    return EquipmentTests.Run(savedBuild, evidenceDirectory, equipmentRuntime);

if (args is ["--artwork-audit", var artworkBuild, var artworkOutput, var artworkCache])
    return ArtworkAuditTests.Run(artworkBuild, artworkOutput, artworkCache);

if (args is ["--pob-runtime-test", var runtimeDirectory])
{
    var runtime = new PobRuntime(runtimeDirectory);
    if (!runtime.IsAvailable) throw new InvalidOperationException("Portable PoB2 runtime was not found.");
    var fixture = HubTreeService.ParseJson(File.ReadAllText(HubTreeService.BundledPath));
    var build = HubBuildStore.NewBuild();
    build.ClassName = "Ranger";
    build.Level = 80;
    build.PassiveNodes.Add(50459);
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var original = await runtime.CalculateAsync(HubPob.Export(build, fixture), CancellationToken.None);
    build.PassiveNodes.Add(13828); // +16 Evasion, adjacent to the Ranger start.
    var edited = await runtime.CalculateAsync(HubPob.Export(build, fixture), CancellationToken.None);
    build.PassiveNodes.Remove(13828);
    var restored = await runtime.CalculateAsync(HubPob.Export(build, fixture), CancellationToken.None);
    var first = original.Single(s => s.Name == "Evasion").Value;
    var second = edited.Single(s => s.Name == "Evasion").Value;
    var third = restored.Single(s => s.Name == "Evasion").Value;
    Console.WriteLine($"PoB2 LuaJIT process: Evasion {first} -> {second} -> {third}; {timer.Elapsed.TotalMilliseconds:F1} ms for 3 calculations.");
    return first != second && first == third ? 0 : 1;
}

var failures = new List<string>();
void Check(bool condition, string message)
{
    if (!condition) failures.Add(message);
    Console.WriteLine((condition ? "PASS " : "FAIL ") + message);
}

var weaponImport = HubPob.Import("""
<PathOfBuilding2><Build className="Ranger"/><Tree activeSpec="2">
  <Spec nodes="50"/><Spec nodes="100,200,300" treeVersion="0_5">
    <WeaponSet1 nodes="200"/><WeaponSet2 nodes="300"/><Overrides/>
  </Spec></Tree><Config><Input name="enemyLevel" number="82"/></Config></PathOfBuilding2>
""");
Check(weaponImport.Build is { } modes && modes.PassiveNodes.SequenceEqual(new[] { 100, 200, 300 })
    && modes.PassiveWeaponSets.GetValueOrDefault(200) == 1 && modes.PassiveWeaponSets.GetValueOrDefault(300) == 2,
    "PoB2 import keeps the active spec and both weapon sets");
if (weaponImport.Build is { } weaponBuild)
{
    weaponBuild.PassiveNodes.Remove(200);
    var exported = System.Xml.Linq.XElement.Parse(HubPob.Export(weaponBuild));
    var spec = exported.Element("Tree")!.Elements("Spec").Last();
    Check(spec.Element("WeaponSet1") is null && spec.Element("WeaponSet2")?.Attribute("nodes")?.Value == "300"
        && spec.Element("Overrides") is not null && exported.Element("Config") is not null,
        "PoB2 export preserves original sections after weapon-set edits");
}

string FindSample(string file)
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null)
    {
        var candidate = Path.Combine(dir.FullName, "samples", file);
        if (File.Exists(candidate)) return candidate;
        var nested = Path.Combine(dir.FullName, "ExileDock", "samples", file);
        if (File.Exists(nested)) return nested;
        dir = dir.Parent;
    }
    throw new FileNotFoundException(file);
}

var bow = ItemParser.Parse(File.ReadAllText(FindSample("rare_bow.txt")));
Check(bow.Rarity == ItemRarity.Rare, "rare bow rarity");
Check(bow.Name == "Wrath Bane", "rare bow name");
Check(bow.BaseType == "Dualstring Bow", "rare bow base type");
Check(bow.ItemLevel == 36, "rare bow item level");
Check(bow.Quality == 20, "rare bow quality");
Check(bow.Mods.Count >= 5, "rare bow mods parsed");
Check(bow.Mods.Any(m => m.Text == "78% increased Physical Damage"), "rare bow explicit mod");

var unique = ItemParser.Parse(File.ReadAllText(FindSample("unique_ring.txt")));
Check(unique.Rarity == ItemRarity.Unique, "unique rarity");
Check(unique.Name == "Andvarius", "unique name");
Check(unique.BaseType == "Gold Ring", "unique base");

var currency = ItemParser.Parse(File.ReadAllText(FindSample("currency.txt")));
Check(currency.IsCurrency, "currency detected");
Check(currency.BaseType == "Divine Orb", "currency name");
Check(!ItemParser.Parse("https://example.org/clipboard").HasItem, "unrelated clipboard text is not an item");
var emptyProperties = ItemParser.Parse("Rarity: Normal\nTest Bow\n--------\nSockets:   \nItem Level: 12\nNote:\nCorrupted");
Check(emptyProperties.Sockets is null && emptyProperties.Note is null && emptyProperties.ItemLevel == 12,
    "blank clipboard properties do not swallow the next line");
var sameMod = ItemParser.Parse("Rarity: Rare\nRare Ring\nGold Ring\n--------\n+20 to maximum Life (implicit)\n+20 to maximum Life (explicit)");
Check(sameMod.Mods.Count == 2, "identical implicit and explicit modifier text is preserved");

var watcherDirectory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"exilecore-tests-{Guid.NewGuid():N}"));
try
{
    var logPath = Path.Combine(watcherDirectory.FullName, "Client.txt");
    File.WriteAllText(logPath, "@From Old: previous message\n");
    using var whispers = new System.Collections.Concurrent.BlockingCollection<TradeWhisper>();
    using var watcher = new LogWatcher();
    watcher.Whisper += whispers.Add;
    watcher.Start(logPath);

    var prefix = Encoding.UTF8.GetBytes("@From Buyer: ");
    var message = Encoding.UTF8.GetBytes("привет\n");
    using (var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
    {
        stream.Write(prefix);
        stream.Write(message.AsSpan(0, 1));
        stream.Flush();
        Check(!whispers.TryTake(out _, TimeSpan.FromMilliseconds(1200)),
            "watcher skips previous history and waits for a complete line");
        stream.Write(message.AsSpan(1));
    }
    Check(whispers.TryTake(out var first, TimeSpan.FromSeconds(5)) && first.Name == "Buyer" && first.Message == "привет",
        "watcher decodes UTF-8 split across polls");

    File.Delete(logPath);
    await Task.Delay(1200);
    File.WriteAllText(logPath, "@From NewBuyer: message after log rotation\n");
    Check(whispers.TryTake(out var second, TimeSpan.FromSeconds(5)) && second.Name == "NewBuyer",
        "watcher resumes when Client.txt is recreated");

    var jsonPath = Path.Combine(watcherDirectory.FullName, "settings.json");
    AppPaths.WriteJsonFile(jsonPath, "{\"version\":1}");
    AppPaths.WriteJsonFile(jsonPath, "{\"version\":2}");
    Check(File.ReadAllText(jsonPath) == "{\"version\":2}" &&
          !Directory.EnumerateFiles(watcherDirectory.FullName, "*.tmp").Any(),
        "atomic JSON save replaces the file and removes its temporary file");
}
finally
{
    watcherDirectory.Delete(recursive: true);
}

var nativeBuild = HubBuildStore.NewBuild();
Check(nativeBuild.Gear.Count == GearSlots.All.Length, "native build has all gear slots");

var pobXml = """
<PathOfBuilding2>
  <Build name="Native Test" className="Ranger" ascendClassName="Deadeye" level="42">
    <PlayerStat stat="Life" value="1234"/>
  </Build>
  <Items activeItemSet="1">
    <Item id="1">Rarity: RARE
Doom String
Dualstring Bow
Item Level: 65
--------
+20 to Dexterity</Item>
    <ItemSet id="1"><Slot name="Weapon" itemId="1"/></ItemSet>
  </Items>
  <Skills activeSkillSet="1">
    <SkillSet id="1">
      <Skill label="Main"><Gem nameSpec="Lightning Arrow" level="18"/></Skill>
    </SkillSet>
  </Skills>
  <Tree activeSpec="1"><Spec id="1" nodes="101,202,303"/></Tree>
</PathOfBuilding2>
""";
using (var compressed = new MemoryStream())
{
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
        zlib.Write(Encoding.UTF8.GetBytes(pobXml));
    var code = Convert.ToBase64String(compressed.ToArray()).TrimEnd('=')
        .Replace('+', '-').Replace('/', '_');
    var imported = HubPob.Import(code);
    if (!imported.Ok) Console.WriteLine("POB ERROR: " + imported.Error);
    Check(imported.Ok, "PoB2 native import");
    Check(imported.Build?.Name == "Native Test", "PoB2 build name");
    Check(imported.Build?.Gear.Any(g => g.Slot == "Оружие" && g.Name == "Doom String") == true,
        "PoB2 gear slot imported");
    Check(imported.Build?.PassiveNodes.Count == 3, "PoB2 passive nodes imported");
    Check(imported.Build?.Skills.Any(s => s.Gems.Contains("Lightning Arrow")) == true,
        "PoB2 skills imported");
}

var rolled = new CraftMod { Name = "Adds (2-3) to (4-5) [Cold] damage" }.RollText();
Check(!rolled.Contains('[') && !rolled.Contains("(2-3)"), "craft modifier ranges rolled");

string? FindTreeFile()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null)
    {
        var direct = Path.Combine(dir.FullName, "hub", "site", "poe2-skilltree.json");
        if (File.Exists(direct)) return direct;
        var nested = Path.Combine(dir.FullName, "ExileDock", "hub", "site", "poe2-skilltree.json");
        if (File.Exists(nested)) return nested;
        dir = dir.Parent;
    }
    return null;
}

var treeFile = FindTreeFile();
if (treeFile is not null)
{
    var tree = HubTreeService.ParseJson(File.ReadAllText(treeFile));
    Check(tree.Nodes.Count == 5153, "tree data has all 5153 nodes");
    Check(tree.Edges.Count == 6076, "tree data has all 6076 edges");
    Check(tree.Edges.Count(e => e.Orbit is not null) == 1878, "orbit metadata preserved");
    Check(tree.Nodes.Values.Any(n => n.Name == "Stance Breaker"), "peripheral passive preserved");
    var byAsc = tree.Nodes.Values
        .Where(n => !string.IsNullOrWhiteSpace(n.AscendancyId))
        .GroupBy(n => n.AscendancyId!, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
    var visibleAsc = tree.Classes
        .SelectMany(c => c.Ascendancies.Select(a => (Class: c, Asc: a)))
        .Count(x => !string.IsNullOrWhiteSpace(x.Asc.Name) &&
                    !string.IsNullOrWhiteSpace(x.Asc.Image) &&
                    byAsc.ContainsKey(x.Asc.Id));
    Check(visibleAsc == 22, "exactly 22 visible ascendancies");
    Check(tree.Classes.SelectMany(c => c.Ascendancies)
        .Any(a => a.Id == "Witch2" && a.Name == "Blood Mage"), "Witch2 is Blood Mage");
    Check(tree.Classes.SelectMany(c => c.Ascendancies)
        .Any(a => a.Id == "Witch3" && a.Name == "Lich"), "Witch3 is Lich");

    var orbitEdge = tree.Edges.FirstOrDefault(e =>
        e.Orbit is not null && e.OrbitX is not null && e.OrbitY is not null &&
        tree.Nodes.ContainsKey(e.From) && tree.Nodes.ContainsKey(e.To));
    Check(orbitEdge is not null, "sample orbit edge found");
    if (orbitEdge is not null)
    {
        var a = tree.Nodes[orbitEdge.From];
        var b = tree.Nodes[orbitEdge.To];
        Check(TreeEdgeGeometry.TryBuildArc(a, b, orbitEdge, out var center, out var radius, out _),
            "orbit arc resolved");
        Check(double.IsFinite(center.X) && double.IsFinite(center.Y) && radius > 0,
            "orbit arc has finite center and positive radius");

        var geometryBenchmark = System.Diagnostics.Stopwatch.StartNew();
        var builtEdges = 0;
        foreach (var edge in tree.Edges)
        {
            if (!tree.Nodes.TryGetValue(edge.From, out var start) || !tree.Nodes.TryGetValue(edge.To, out var end)) continue;
            var geometry = new System.Windows.Media.StreamGeometry();
            using (var context = geometry.Open()) TreeEdgeGeometry.Append(context, start, end, edge);
            builtEdges++;
        }
        geometryBenchmark.Stop();
        Console.WriteLine($"BENCH edge geometry: {builtEdges} connectors in {geometryBenchmark.ElapsedMilliseconds} ms");
        Check(geometryBenchmark.ElapsedMilliseconds < 10000, "edge geometry cache builds in reasonable time");

        System.Windows.Media.Geometry Build(HubTreeNode start, HubTreeNode end, HubTreeEdge edge)
        {
            var geometry = new System.Windows.Media.StreamGeometry();
            using (var context = geometry.Open()) TreeEdgeGeometry.Append(context, start, end, edge);
            geometry.Freeze();
            return geometry;
        }

        var forward = Build(a, b, orbitEdge);
        var reverse = Build(b, a, orbitEdge);
        Check(forward.Bounds.Width > 0 && forward.Bounds.Height > 0, "orbit geometry has bounds");
        Check(Math.Abs(forward.Bounds.Width - reverse.Bounds.Width) < 1 &&
              Math.Abs(forward.Bounds.Height - reverse.Bounds.Height) < 1,
            "swapping connector endpoints keeps the same shape");

        TreeEdgeGeometry.Mode = ConnectorGeometryMode.NativeArc;
        var nativeArc = Build(a, b, orbitEdge);
        TreeEdgeGeometry.Mode = ConnectorGeometryMode.PolylineLegacy;
        var legacyArc = Build(a, b, orbitEdge);
        var nativePoints = nativeArc.GetFlattenedPathGeometry().Figures.Sum(f => f.Segments.Count);
        var legacyPoints = legacyArc.GetFlattenedPathGeometry().Figures.Sum(f => f.Segments.Count);
        Console.WriteLine($"BENCH connector sample: nativeArc={nativePoints} flattened segments, polylineLegacy={legacyPoints} flattened segments");
        Check(nativeArc.Bounds.Width > 0 && legacyArc.Bounds.Width > 0, "both connector modes produce geometry");
        Check(Math.Abs(nativeArc.Bounds.Width - legacyArc.Bounds.Width) < 2 &&
              Math.Abs(nativeArc.Bounds.Height - legacyArc.Bounds.Height) < 2,
            "native arc keeps the same shape as legacy polyline");
        TreeEdgeGeometry.Mode = ConnectorGeometryMode.NativeArc;

        var straightEdge = tree.Edges.FirstOrDefault(e =>
            e.Orbit is null && tree.Nodes.ContainsKey(e.From) && tree.Nodes.ContainsKey(e.To));
        if (straightEdge is not null)
        {
            var line = Build(tree.Nodes[straightEdge.From], tree.Nodes[straightEdge.To], straightEdge);
            Check(line.Bounds.Width >= 0 && line.Bounds.Height >= 0, "straight connector stays finite");
        }
    }
}
else
{
    Check(false, "bundled tree data found");
}

Exception? canvasFailure = null;
var zoomStayedAtFit = false;
var canvasThread = new Thread(() =>
{
    try
    {
        var canvas = new HubTreeCanvas();
        var data = new HubTreeData();
        data.Nodes["1"] = new HubTreeNode { Id = "1", X = -10000 };
        data.Nodes["2"] = new HubTreeNode { Id = "2", X = 10000 };
        canvas.SetData(data);
        canvas.Measure(new System.Windows.Size(90, 90));
        canvas.Arrange(new System.Windows.Rect(0, 0, 90, 90));
        canvas.FitView();
        var fit = canvas.Zoom;
        canvas.ZoomBy(0.8);
        zoomStayedAtFit = fit < 0.003 && canvas.Zoom == fit;
        canvas.SetData(new HubTreeData());
    }
    catch (Exception ex)
    {
        canvasFailure = ex;
    }
});
canvasThread.SetApartmentState(ApartmentState.STA);
canvasThread.Start();
canvasThread.Join();
Check(canvasFailure is null, $"WPF canvas accepts an empty tree ({canvasFailure?.Message ?? "no error"})");
Check(zoomStayedAtFit, "zooming out from fit view does not increase magnification");

Exception? treeViewFailure = null;
var largestDispatcherGap = TimeSpan.Zero;
var treeViewThread = new Thread(() =>
{
    var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
    var frame = new System.Windows.Threading.DispatcherFrame();
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var lastTick = clock.Elapsed;
    var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(50)
    };
    timer.Tick += (_, _) =>
    {
        var now = clock.Elapsed;
        if (now - lastTick > largestDispatcherGap) largestDispatcherGap = now - lastTick;
        lastTick = now;
    };
    dispatcher.InvokeAsync(async () =>
    {
        try
        {
            var application = new ExileCore.App.App { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            application.InitializeComponent();
            application.DispatcherUnhandledException += (_, e) =>
            {
                treeViewFailure = e.Exception;
                e.Handled = true;
                frame.Continue = false;
            };
            var view = new HubTreeView { ForceWpf = true };
            var window = new System.Windows.Window { Content = view, Width = 1600, Height = 900, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                var build = HubBuildStore.NewBuild();
                build.ClassName = "Witch";
                build.Ascendancy = "Blood Mage";
                build.PassiveNodes.AddRange(HubTreeService.ParseJson(File.ReadAllText(HubTreeService.BundledPath))
                    .Nodes.Values.Where(n => n.NumericId > 0).Take(100).Select(n => n.NumericId));
                view.SetBuild(build);
                window.Show();
                await Task.Delay(150);
                await view.EnsureLoadedAsync();
                await Task.Delay(300);
                var canvas = (HubTreeCanvas)view.FindName("CanvasView");
                if (!view.IsReady || canvas.Data?.Nodes.Count != 5153 || canvas.Allocated.Count != 100 ||
                    !window.IsVisible || canvas.ActualWidth <= 0 ||
                    System.Windows.Media.VisualTreeHelper.GetDrawing(canvas) is not { Children.Count: >= 2 })
                    throw new InvalidOperationException("Full passive tree did not load into the planner window.");
                canvas.ZoomBy(1.25);
                build.PassiveNodes.RemoveAt(0);
                view.SetBuild(build);
                await Task.Delay(300);
                if (canvas.Allocated.Count != 99)
                    throw new InvalidOperationException("Passive allocation did not refresh.");
            }
            finally
            {
                window.Close();
            }
        }
        catch (Exception ex)
        {
            treeViewFailure = ex;
        }
        finally
        {
            frame.Continue = false;
        }
    });
    timer.Start();
    System.Windows.Threading.Dispatcher.PushFrame(frame);
    timer.Stop();
}) { IsBackground = true };
treeViewThread.SetApartmentState(ApartmentState.STA);
treeViewThread.Start();
var fullTreeFinished = treeViewThread.Join(TimeSpan.FromSeconds(30));
Check(fullTreeFinished && treeViewFailure is null, $"planner opens the full tree in a WPF window ({treeViewFailure?.Message ?? "no error"})");
Check(fullTreeFinished && largestDispatcherGap < TimeSpan.FromSeconds(3),
    $"planner remains responsive while opening and editing the full tree (max dispatcher gap {largestDispatcherGap.TotalMilliseconds:F0} ms)");

await EconomyTests.Run(Check);

var argsList = args.ToList();
if (!argsList.Contains("--live"))
{
    Console.WriteLine(failures.Count == 0 ? "ALL OFFLINE TESTS PASSED" : $"{failures.Count} FAILURES");
    return failures.Count == 0 ? 0 : 1;
}

Console.WriteLine("\n=== LIVE API ===");
using var trade = new TradeClient();
using var ninja = new NinjaClient();
using var checker = new PriceChecker(trade, ninja);

var leagues = await trade.GetLeaguesAsync();
Console.WriteLine("Leagues: " + string.Join(", ", leagues.Select(l => l.Text)));
var league = leagues.FirstOrDefault(l => l.Text == "Runes of Aldur")?.Text
             ?? leagues.FirstOrDefault(l => !l.Text.StartsWith("HC") && l.Text != "Hardcore")?.Text
             ?? "Standard";
Console.WriteLine("League: " + league);
Check(leagues.Count > 0, "leagues loaded");

var stats = await checker.EnsureStatsAsync();
Console.WriteLine($"Stats entries: {stats.Count}");
var matched = stats.MatchAll(bow.Mods);
foreach (var m in matched)
    Console.WriteLine($"  MATCH {m.Stat.Id}  {m.Stat.Text}  <=  {m.Mod.Text}  min={m.MinValue}");
Check(matched.Count >= 3, "stat matching found mods");

var snapshot = await checker.GetCurrencyAsync(league);
Console.WriteLine($"1 divine = {snapshot.ChaosPerDivine:0.##} chaos = {snapshot.ExaltedPerDivine:0.##} exalted; fallback={snapshot.IsFallback}");
Check(snapshot.DivineById.ContainsKey("divine"), "ninja divine rate");
var topRows = NinjaClient.TopRows(snapshot, 10);
Console.WriteLine($"Currency rows: {topRows.Count} => " + string.Join(", ", topRows.Select(r => r.Name + "=" + r.DivineLabel)));
Check(topRows.Count > 0, "currency rows populated");

var price = await checker.CheckAsync(bow, league, true);
Console.WriteLine($"Bow: total={price.Total} median={price.MedianLabel} range={price.RangeLabel} source={price.SourceLabel} error={price.Error}");
Console.WriteLine($"URL: {price.TradeUrl}");
foreach (var l in price.Listings.Take(5))
    Console.WriteLine($"  {l.PriceText,-20} {l.DivineLabel,-14} {l.Account}");
Check(price.Error is not null || price.Listings.Count > 0, "bow price check returned data or explicit error");

var currencyPrice = await checker.CheckAsync(currency, league, true);
Console.WriteLine($"Currency: {currencyPrice.MedianLabel} ({currencyPrice.MedianChaos:0.####} chaos), error={currencyPrice.Error}");
Check(currencyPrice.MedianDivine is > 0, "currency price resolved");

var uniquePrice = await checker.CheckAsync(unique, league, true);
Console.WriteLine($"Unique: total={uniquePrice.Total} median={uniquePrice.MedianLabel} error={uniquePrice.Error}");
Check(uniquePrice.Error is not null || uniquePrice.Listings.Count > 0, "unique price check completed");

var market = await checker.SearchCustomAsync(league, "Dualstring Bow", "rare", null);
Console.WriteLine($"Market: total={market.Total} median={market.MedianLabel} error={market.Error}");
Check(market.Total >= 0, "custom market search completed");

Console.WriteLine(failures.Count == 0 ? "ALL TESTS PASSED" : $"{failures.Count} FAILURES");
return failures.Count == 0 ? 0 : 1;
