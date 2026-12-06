using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Localization;
using ExileCore.Core.SmartPrice;
using Path = System.IO.Path;

/// <summary>
/// Parity of the two interface languages: the same input gives the same results whatever language (and number culture) the
/// interface is in — calculation, trade queries, price estimates, crafting simulation, item import, number input.
/// </summary>
internal static class BilingualParityTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static async Task<int> RunAsync(string repo, string output, string pack)
    {
        Directory.CreateDirectory(output);
        if (pack.Length > 0 && pack != "-") Environment.SetEnvironmentVariable("EXILECORE_LANGUAGE_PACK", Path.GetFullPath(pack));
        Environment.SetEnvironmentVariable("EXILECORE_DATA_HOME", Path.Combine(output, "profile"));
        Environment.SetEnvironmentVariable("EXILECORE_POB2_HOME", Path.Combine(repo, "vendor", "pob2"));
        var report = new StringBuilder();
        var failed = 0;
        void Check(string id, bool ok, string what, string? detail = null)
        {
            if (!ok) failed++;
            report.AppendLine($"{(ok ? "PASS" : "FAIL")} {id} {what}{(detail is null ? "" : " :: " + detail)}");
        }

        string[] languages = [UiLanguage.Russian, UiLanguage.English];

        // D — calculation parity (a real PoB2 run per language and build)
        var runtime = new PobRuntime(Path.Combine(repo, "vendor", "pob2"));
        if (!runtime.IsAvailable)
            report.AppendLine("BLOCKED D PoB2 runtime is not available");
        else
            foreach (var build in new[] { "B-spell.xml", "I-defences.xml", "H-full-dps.xml" })
            {
                var xml = File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Builds", build));
                var results = new List<string>();
                foreach (var language in languages)
                {
                    UiLanguage.Set(language);
                    GameLocalization.SetLanguage(language == UiLanguage.English ? GameLocalization.English : GameLocalization.Russian);
                    var calculation = await runtime.CalculateDetailedAsync(xml, default);
                    results.Add(JsonSerializer.Serialize(calculation.Stats!.Select(s => new[] { s.Name, s.Value }), Json));
                }
                Check("D", results[0] == results[1] && results[0].Length > 100, $"расчёт {build}: одинаковые результаты на русском и английском",
                    $"{results[0].Length} / {results[1].Length} bytes");
            }

        // E — trade query parity
        var queries = new List<SortedDictionary<string, string>>();
        foreach (var language in languages)
        {
            UiLanguage.Set(language);
            queries.Add(ExileCore.Tests.QueryGolden.Capture(repo));
        }
        var queryDiffs = queries[0].Where(p => !queries[1].TryGetValue(p.Key, out var other) || other != p.Value).Select(p => p.Key).ToList();
        Check("E", queries[0].Count > 20 && queryDiffs.Count == 0, "торговые запросы одинаковы на обоих языках", $"{queries[0].Count} запросов; различий {queryDiffs.Count}");
        var goldenPath = Path.Combine(repo, "tests", "Fixtures", "Queries", "default-queries-2.16.json");
        if (File.Exists(goldenPath) && JsonSerializer.Deserialize<SortedDictionary<string, string>>(File.ReadAllText(goldenPath)) is { } golden)
        {
            // The fixture set grew since 2.16: only the pinned ones are compared.
            var drift = golden.Where(p => queries[1].TryGetValue(p.Key, out var now) && now != p.Value).Select(p => p.Key).ToList();
            Check("E", drift.Count == 0, "английский интерфейс даёт запросы, закреплённые в 2.16", $"{golden.Count} закреплённых; расхождений {drift.Count}");
        }

        // F — price estimation parity
        var estimates = new List<string>();
        foreach (var language in languages)
        {
            UiLanguage.Set(language);
            var prices = new[] { 1.0, 1.1, 1.2, 1.3, 1.25, 0.01, 50, 2.5, 3.75, 162.3 };
            var listings = prices.Select((p, i) => new MarketListing { Id = "l" + i, Account = "acc" + i, Amount = p, Currency = "divine", Divine = p }).ToList();
            var item = PriceItemParser.Parse(PriceCheckerTests.StrongRing);
            var estimate = PriceEstimator.Estimate(listings, listings.Count, [], item);
            estimates.Add(JsonSerializer.Serialize(new { estimate.Median, estimate.QuickSale, estimate.Market, estimate.NoRush, estimate.Q1, estimate.Q3, estimate.Min, estimate.Max, estimate.Outliers, estimate.Used, estimate.Reliability }, Json));
        }
        Check("F", estimates[0] == estimates[1], "рыночная оценка одинакова на обоих языках", estimates[0]);

        // G/H — item import parity: Russian and English item texts parse the same under both interface languages
        foreach (var (name, text) in new[] { ("русский предмет", PriceCheckerTests.StrongRingRu), ("английский предмет", PriceCheckerTests.StrongRing) })
        {
            var parsed = new List<string>();
            foreach (var language in languages)
            {
                UiLanguage.Set(language);
                GameLocalization.SetLanguage(language == UiLanguage.English ? GameLocalization.English : GameLocalization.Russian);
                var item = PriceItemParser.Parse(text);
                parsed.Add(JsonSerializer.Serialize(item, Json));
            }
            Check(name.StartsWith("р", StringComparison.Ordinal) ? "G" : "H", parsed[0] == parsed[1] && parsed[0].Length > 50,
                $"{name}: разбор не зависит от языка интерфейса", $"{parsed[0].Length} bytes");
        }

        // L — crafting parity: the same seed gives the same simulation
        if (await CraftEngine.LoadAsync() is { } data)
        {
            var plans = new List<string>();
            foreach (var language in languages)
            {
                UiLanguage.Set(language);
                var ring = CraftEngine.Variants(data, "Кольцо").Single(x => x.Label == "Ruby Ring");
                var item = CraftEngine.Create(data, "Кольцо", ring.Id, 80);
                var pool = CraftEngine.Pool(data, ring, item.ItemLevel);
                var life = pool.First(x => x.Stats.Any(s => s.Id == "base_maximum_life"));
                var result = CraftPlan.Run(data, item, [new() { Mod = life, MinLevel = life.MinLevel }], CraftPlan.Route("standard"), 3000, 1400, null, null, default);
                plans.Add(JsonSerializer.Serialize(new { result.Trials, result.Successes, result.Steps, result.Low, result.High, result.Censored }, Json));
            }
            Check("L", plans[0] == plans[1], "симуляция крафта с одним зерном одинакова на обоих языках", plans[0]);
        }
        else report.AppendLine("BLOCKED L craft data are not available");

        // The Russian language pack of this computer is loaded once; the language of the game texts then follows the interface
        GameLocalization.Initialize(GameLocalization.Russian);
        var packPresent = GameLocalization.PackLoaded;
        report.AppendLine(packPresent ? "INFO language pack: loaded" : "INFO language pack: not present — the Russian side of I/J/K is BLOCKED");

        // I — passive tree: the original English text in English, the pack's text in Russian, same node ids
        if (await HubTreeService.LoadAsync() is { } tree)
        {
            var nodes = tree.Nodes.Values.Where(n => n.NumericId > 0 && n.Name.Length > 0).ToList();
            GameLocalization.SetLanguage(GameLocalization.English);
            var english = nodes.Select(n => GameLocalization.Text.PassiveNode(n.NumericId, n.Name, n.Stats)).ToList();
            // The original text is shown without the markup of the export ("[Hit|Hits]" → "Hits"): the same words, no Russian, no markup.
            static string Words(string text) => new(GameMarkup.Plain(text).Where(char.IsLetterOrDigit).ToArray());
            bool Original(PassiveText shown, HubTreeNode node) =>
                Words(shown.Name + string.Concat(shown.Lines)) == Words(node.Name + string.Concat(node.Stats)) &&
                shown.Lines.All(l => !l.Contains('[') && !l.Contains('|') && !UiText.ContainsCyrillic(l));
            var englishSame = english.Zip(nodes).Count(p => Original(p.First, p.Second));
            foreach (var (shown, node) in english.Zip(nodes).Where(p => !Original(p.First, p.Second)).Take(4))
                report.AppendLine($"INFO tree difference: «{node.Name}» [{string.Join(" | ", node.Stats)}] → «{shown.Name}» [{string.Join(" | ", shown.Lines)}]");
            Check("I", englishSame == nodes.Count, "дерево пассивов: английский показ — оригинальные названия и описания всех узлов (без разметки экспорта)", $"{englishSame} из {nodes.Count}");
            if (packPresent)
            {
                GameLocalization.SetLanguage(GameLocalization.Russian);
                var russian = nodes.Select(n => GameLocalization.Text.PassiveNode(n.NumericId, n.Name, n.Stats)).ToList();
                var named = russian.Count(r => r.NameTranslated);
                Check("I", named > nodes.Count * 0.95, "дерево пассивов: русский показ из пакета (названия)", $"{named} из {nodes.Count}");
                string Show(string name) => nodes.Zip(russian).Where(p => p.First.Name == name).Select(p => p.Second.Name).FirstOrDefault() ?? "?";
                report.AppendLine($"INFO tree samples: Chaos Inoculation = {Show("Chaos Inoculation")}; Mind Over Matter = {Show("Mind Over Matter")}; Avatar of Fire = {Show("Avatar of Fire")}");
            }
        }
        else report.AppendLine("BLOCKED I passive tree data are not available");

        // J — skills and support gems: English is the original name, Russian the pack's name
        {
            var skills = new[] { "Spark", "Comet", "Firestorm", "Frost Bomb", "Elemental Storm", "Power Siphon", "Cast on Elemental Ailment" };
            var gems = new[] { "Heightened Charges", "Cold Mastery", "Spell Cascade", "Spell Echo", "Pierce III", "Efficiency II" };
            GameLocalization.SetLanguage(GameLocalization.English);
            var enOk = skills.All(n => GameNames.Skill(n) == n) && gems.All(n => GameNames.Gem(n) == n);
            Check("J", enOk, "умения и камни: английский показ — оригинальные названия");
            if (packPresent)
            {
                GameLocalization.SetLanguage(GameLocalization.Russian);
                var ruSkills = skills.Select(GameNames.Skill).Concat(gems.Select(GameNames.Gem)).ToList();
                Check("J", ruSkills.All(n => UiText.ContainsCyrillic(n)), "умения и камни: русский показ из пакета", string.Join(", ", ruSkills.Take(6)));
            }
        }

        // K — currencies: the same ids, the original English name and the Russian name of the pack
        {
            var ids = new[] { "divine", "exalted", "chaos", "mirror", "alch", "regal", "vaal", "annul", "chance", "transmute", "aug", "alteration", "artificer", "gcp",
                              "greater-exalted-orb", "perfect-exalted-orb", "greater-chaos-orb", "perfect-chaos-orb" };
            GameLocalization.SetLanguage(GameLocalization.English);
            var enNames = ids.Select(GameDisplay.CurrencyName).ToList();
            Check("K", enNames.Zip(ids).All(p => p.First.Length > 0 && !UiText.ContainsCyrillic(p.First)) && GameDisplay.CurrencyName("divine") == "Divine Orb" &&
                       GameDisplay.CurrencyName("mirror") == "Mirror of Kalandra", "валюты: английские названия оригинальные", string.Join(", ", enNames.Take(4)));
            Check("K", GameDisplay.Unit("divine") == "div" && GameDisplay.Unit("exalted") == "exalt" && GameDisplay.Unit("chaos") == "chaos", "валюты: компактные обозначения div / exalt / chaos");
            if (packPresent)
            {
                GameLocalization.SetLanguage(GameLocalization.Russian);
                var ruNames = ids.Select(GameDisplay.CurrencyName).ToList();
                Check("K", ruNames.All(UiText.ContainsCyrillic), "валюты: русские названия из пакета", string.Join(", ", ruNames.Take(4)));
            }
        }

        // M — optimizer parity: the search engine of the gear optimizer runs its own checks in both languages with the same outcome
        {
            var codes = new List<int>();
            foreach (var language in languages)
            {
                UiLanguage.Set(language);
                var folder = Path.Combine(output, "optimizer-" + language);
                Directory.CreateDirectory(folder);
                var writer = Console.Out;
                Console.SetOut(TextWriter.Null);
                try { codes.Add(await GearOptimizerTests.Run(folder)); }
                finally { Console.SetOut(writer); }
            }
            Check("M", codes.All(c => c == 0), "оптимизатор экипировки: набор собственных проверок проходит на обоих языках", string.Join(" / ", codes));
        }

        // B/Y — the saved choice survives; an old settings file (no choice) stays Russian; a new installation follows Windows
        {
            var cultureRu = new System.Globalization.CultureInfo("ru-RU");
            var de = new System.Globalization.CultureInfo("de-DE");
            Check("B", AppServices.ResolveLanguage("en-US", false, cultureRu) == UiLanguage.English && AppServices.ResolveLanguage("ru-RU", true, de) == UiLanguage.Russian,
                "сохранённый выбор побеждает язык Windows и признак новой установки");
            Check("Y", AppServices.ResolveLanguage(null, false, de) == UiLanguage.Russian, "файл настроек прежней версии без выбора: остаётся русский");
            Check("Y", AppServices.ResolveLanguage(null, true, cultureRu) == UiLanguage.Russian && AppServices.ResolveLanguage(null, true, de) == UiLanguage.English,
                "новая установка: язык Windows, если поддерживается, иначе English");
            var named = new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
            var json = JsonSerializer.Serialize(new AppSettings { ApplicationLanguage = "en-US" }, named);
            Check("B", JsonSerializer.Deserialize<AppSettings>(json, named)!.ApplicationLanguage == "en-US" && JsonSerializer.Deserialize<AppSettings>("{\"League\":\"x\"}")!.ApplicationLanguage is null,
                "поле ApplicationLanguage записывается и читается; в старом файле его нет");
            Check("Y", File.ReadAllText(Path.Combine(repo, "src", "ExileCore.Core", "Updates", "UpdateBackup.cs")).Contains("\"settings.json\""),
                "settings.json входит в копию профиля при обновлении (язык сохраняется)");
        }

        // V — number input and output
        foreach (var language in languages)
        {
            UiLanguage.Set(language);
            Check("V", CraftPrices.TryMoney("0,015", out var a) & CraftPrices.TryMoney("0.015", out var b) && a == 15 && b == 15,
                $"ввод 0,015 и 0.015 даёт одно значение ({language})", $"{a}/{b}");
            Check("V", (1.5).ToString(CultureInfo.InvariantCulture) == "1.5" && 162.3.ToString("0.0", CultureInfo.InvariantCulture) == "162.3",
                $"инвариантный формат не меняется ({language})");
        }
        UiLanguage.Set(UiLanguage.Russian);
        var ruFormat = 27454.ToString("N0", CultureInfo.CurrentCulture) + "|" + 162.3.ToString("0.0", CultureInfo.CurrentCulture) + "|" + 0.95.ToString("0.00", CultureInfo.CurrentCulture);
        UiLanguage.Set(UiLanguage.English);
        var enFormat = 27454.ToString("N0", CultureInfo.CurrentCulture) + "|" + 162.3.ToString("0.0", CultureInfo.CurrentCulture) + "|" + 0.95.ToString("0.00", CultureInfo.CurrentCulture);
        Check("V", ruFormat.Replace(' ', ' ') == "27 454|162,3|0,95" && enFormat == "27,454|162.3|0.95", "27 454 / 162,3 / 0,95 ↔ 27,454 / 162.3 / 0.95", $"{ruFormat} | {enFormat}");

        report.AppendLine($"TOTAL failed {failed}");
        File.WriteAllText(Path.Combine(output, "bilingual-parity.txt"), report.ToString(), Encoding.UTF8);
        Console.Write(report);
        return failed == 0 ? 0 : 1;
    }
}
