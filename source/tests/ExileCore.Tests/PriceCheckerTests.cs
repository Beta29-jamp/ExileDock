using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;

/// <summary>
/// Control tests A–W of the Advanced Smart Price Checker. They run offline against the trade site's public catalogues saved in
/// tests/Fixtures/Trade (stats, items, filters in English and Russian, and one fetch response).
/// </summary>
internal static class PriceCheckerTests
{
    internal const string WeakRing = """
        Item Class: Rings
        Rarity: Rare
        Storm Circle
        Sapphire Ring
        --------
        Requires: Level 40
        --------
        Item Level: 79
        --------
        +25% to Cold Resistance (implicit)
        --------
        +12 to maximum Life
        +8% to Fire Resistance
        +5 to Intelligence
        """;

    internal const string StrongRing = """
        Item Class: Rings
        Rarity: Rare
        Storm Circle
        Sapphire Ring
        --------
        Requires: Level 40
        --------
        Item Level: 79
        --------
        +25% to Cold Resistance (implicit)
        --------
        +68 to maximum Life
        +38% to Fire Resistance
        +33% to Lightning Resistance
        +19 to Intelligence
        """;

    internal const string StrongRingRu = """
        Класс предмета: Кольца
        Редкость: Редкий
        Грозовой круг
        Кольцо с сапфиром
        --------
        Требуется: Уровень 40
        --------
        Уровень предмета: 79
        --------
        +25% к сопротивлению холоду (implicit)
        --------
        +68 к максимуму здоровья
        +38% к сопротивлению огню
        +33% к сопротивлению молнии
        +19 к интеллекту
        """;

    private const string ResA = """
        Item Class: Rings
        Rarity: Rare
        Woe Loop
        Sapphire Ring
        --------
        Item Level: 75
        --------
        +40% to Fire Resistance
        +30% to Cold Resistance
        +50 to maximum Life
        """;

    private const string ResB = """
        Item Class: Rings
        Rarity: Rare
        Bane Loop
        Sapphire Ring
        --------
        Item Level: 75
        --------
        +35% to Fire Resistance
        +35% to Lightning Resistance
        +50 to maximum Life
        """;

    internal const string Mace = """
        Item Class: One Hand Maces
        Rarity: Rare
        Skull Smasher
        Flanged Mace
        --------
        Physical Damage: 100-150 (augmented)
        Lightning Damage: 10-50 (augmented)
        Critical Hit Chance: 5.00%
        Attacks per Second: 1.40 (augmented)
        --------
        Requires: Level 60
        --------
        Item Level: 81
        --------
        120% increased Physical Damage
        Adds 10 to 20 Physical Damage
        Adds 10 to 50 Lightning Damage
        10% increased Attack Speed
        """;

    private const string AdvancedArmour = """
        Item Class: Body Armours
        Rarity: Rare
        Doom Shell
        Conqueror Plate
        --------
        Armour: 812 (augmented)
        --------
        Item Level: 82
        --------
        { Prefix Modifier "Rhino's" (Tier: 3) — Defences, Armour }
        +56(46-60)% increased Armour
        +21(19-23) to Stun Threshold
        { Prefix Modifier "Virile" (Tier: 2) — Life }
        +101(100-119) to maximum Life
        { Suffix Modifier "of the Kraken" (Tier: 4) — Elemental, Cold, Resistance }
        +30(26-30)% to Cold Resistance
        """;

    private const string Fractured = """
        Item Class: Boots
        Rarity: Rare
        Gale Stride
        Rough Greaves
        --------
        Item Level: 80
        --------
        +68 to maximum Life (fractured)
        30% increased Movement Speed
        +20% to Fire Resistance
        --------
        Fractured Item
        """;

    private static string Adonia(int mana, int cast, int baseMana = 100) => $"""
        Item Class: Wands
        Rarity: Unique
        Adonia's Ego
        Siphoning Wand
        --------
        Requires: Level 65, 23 Int
        --------
        Item Level: 82
        --------
        +1 to Level of all Spell Skills
        --------
        +{mana}({baseMana}-150) to maximum Mana
        +3 to Level of all Spell Skills
        {cast}(15-30)% increased Cast Speed
        --------
        Corrupted
        """;

    private sealed class Log
    {
        public int Passed, Failed;
        public readonly StringBuilder Text = new();
        public void Check(string id, bool ok, string what, string? details = null)
        {
            if (ok) Passed++; else Failed++;
            Text.AppendLine($"{(ok ? "PASS" : "FAIL")} {id} — {what}{(details is null ? "" : " :: " + details)}");
        }
    }

    internal static TradeSchema LoadSchema(string repo)
    {
        var dir = Path.Combine(repo, "tests", "Fixtures", "Trade");
        T Read<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(dir, file)))!;
        var schema = TradeSchema.Build(Read<TradeStatsRoot>("stats-en.json"), Read<TradeStatsRoot>("stats-ru.json"),
            Read<TradeItemsRoot>("items-en.json"));
        schema.ClientNames = new FixtureNames();
        return schema;
    }

    /// <summary>The Russian names the fixtures use, as the client's tables pair them (the application reads the language pack).</summary>
    internal sealed class FixtureNames : IRussianItemNames
    {
        private static readonly Dictionary<string, string[]> Bases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Кольцо с сапфиром"] = ["Sapphire Ring"], ["Золотое кольцо"] = ["Gold Ring"], ["Искусные наручи"] = ["Fine Bracers"],
            ["Фамильная тиара"] = ["Ancestral Tiara"], ["Переливающий жезл"] = ["Siphoning Wand"]
        };
        private static readonly Dictionary<string, string> Unique = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Виртуозность Малигаро"] = "Maligaro's Virtuosity", ["Эго Адонии"] = "Adonia's Ego"
        };

        public IReadOnlyList<string> BaseTypes(string russian) => Bases.GetValueOrDefault(russian) ?? [];
        public IReadOnlyList<string> Uniques(string russian) => Unique.TryGetValue(russian, out var name) ? [name] : [];
        public IReadOnlyList<string> BaseTypesWithin(string russianName) =>
            Bases.Where(b => russianName.Contains(b.Key, StringComparison.OrdinalIgnoreCase)).SelectMany(b => b.Value).ToList();
    }

    // RU — a Russian item is searched under the English names the client pairs with its own, or not guessed at all.
    private static void RussianNames(string repo, TradeSchema schema, Action<string, bool, string, string?> check)
    {
        (PriceItem Item, PriceQueryState State, TradeQuery Query) Of(string name, TradeSchema with) =>
            Prepare(EvaluateTests.Fixture(repo, "Screens/" + name + "-ru.reconstructed.txt"), with);
        string? Field(TradeQuery query, string name) => (string?)query.Body["query"]![name];
        bool Cyrillic(TradeQuery query) => System.Text.RegularExpressions.Regex.IsMatch(query.Json, "[А-Яа-яЁё]");

        var glove = Of("maligaro", schema);
        check("RU", Field(glove.Query, "name") == "Maligaro's Virtuosity" && Field(glove.Query, "type") == "Fine Bracers" &&
                    glove.Query.Problem is null && !Cyrillic(glove.Query), "Уникальные наручи: название и база из пары клиента", glove.Query.Json);
        var gloveRows = glove.State.Rows.Select(r => r.TradeId).ToList();
        check("RU", gloveRows.Contains("explicit.stat_681332047") && !gloveRows.Any(id => id.EndsWith("stat_210067635")),
            "Скорость атаки на наручах ищется общим фильтром", string.Join(" | ", glove.State.Rows.Select(r => $"{r.ItemText} = {r.TradeId}")));
        var strict = Prepare(EvaluateTests.Fixture(repo, "Screens/maligaro-ru.reconstructed.txt"), schema, PriceProfile.Exact);
        check("RU", strict.Query.Json.Contains("{\"id\":\"explicit.stat_2516303866\",\"disabled\":false}"),
            "«Множитель равен 250%» ищется без порога", strict.Query.Json);
        var twin = Prepare("""
            Item Class: Gloves
            Rarity: Unique
            Maligaro's Virtuosity
            Fine Bracers
            --------
            Quality: +20% (augmented)
            --------
            Requires: Level 50
            --------
            Item Level: 82
            --------
            { Unique Modifier }
            68(60-80)% increased Evasion Rating
            { Unique Modifier }
            27(20-30)% increased Critical Hit Chance
            { Unique Modifier }
            5(5-10)% increased Attack Speed
            { Unique Modifier }
            +20(15-25) to Dexterity
            { Unique Modifier }
            Your Critical Hit Chance cannot be Rerolled
            { Unique Modifier }
            Your Critical Damage Bonus is 250%
            --------
            Corrupted
            """, schema, PriceProfile.Exact);
        string Search(TradeQuery query) => $"{Field(query, "name")}|{Field(query, "type")}|{query.Body["query"]!["stats"]!.ToJsonString()}";
        check("RU", Search(twin.Query) == Search(strict.Query), "Русские наручи и их английский двойник ищутся одним запросом",
            $"{Search(strict.Query)} <> {Search(twin.Query)}");
        // The ring copied from the Russian client (the user's own text) searches like the English item with the same lines:
        // "к сопротивлению всем стихиям" is a resistance, so the sum replaces the single lines in both languages.
        foreach (var profile in new[] { PriceProfile.Quick, PriceProfile.Broad, PriceProfile.Exact })
        {
            var ringRu = Prepare(EvaluateTests.Fixture(repo, "Screens/ring-ru.real.txt"), schema, profile);
            var ringEn = Prepare(EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt"), schema, profile);
            check("RU", Search(ringRu.Query) == Search(ringEn.Query) && !Cyrillic(ringRu.Query), $"Русское кольцо и его английский двойник — один запрос ({profile})",
                $"{ringRu.Query.Json} <> {ringEn.Query.Json}");
        }
        var wand = Of("adonia", schema);
        check("RU", Field(wand.Query, "name") == "Adonia's Ego" && Field(wand.Query, "type") == "Siphoning Wand", "Уникальный жезл: своя база", wand.Query.Json);
        check("RU", !wand.State.Rows.Any(r => r.ItemText.Contains("Адония") || r.ItemText.Contains("тронного") || r.ItemText.Contains("Думаешь")) &&
                    !glove.State.Rows.Any(r => r.ItemText.Contains("играючи")),
            "Художественное описание уникального предмета не становится свойством", string.Join(" | ", wand.State.Rows.Select(r => r.ItemText)));
        var charges = wand.State.Rows.FirstOrDefault(r => r.ItemText.Contains("зарядов энергии"));
        check("RU", charges is { Value: 1 } && charges.TradeId.Length > 0, "Диапазон «+1(-1-+1)» разобран и найден фильтр", $"{charges?.ItemText} {charges?.TradeId}");
        var tiara = Of("tiara", schema);
        check("RU", Field(tiara.Query, "type") == "Ancestral Tiara" || tiara.Query.Body["query"]!["filters"]!["type_filters"]!["filters"]!["category"] is not null,
            "Редкая тиара ищется по своей базе или категории", tiara.Query.Json);
        var exact = Prepare(EvaluateTests.Fixture(repo, "Screens/tiara-ru.reconstructed.txt"), schema, PriceProfile.Exact);
        check("RU", Field(exact.Query, "type") == "Ancestral Tiara" && !Cyrillic(exact.Query), "Точный профиль: база тиары не подменяется", exact.Query.Json);

        // Without the pack nothing is guessed from catalogue positions.
        var names = schema.ClientNames;
        schema.ClientNames = null;
        try
        {
            var rare = Prepare(EvaluateTests.Fixture(repo, "Screens/tiara-ru.reconstructed.txt"), schema, PriceProfile.Exact);
            var category = (string?)rare.Query.Body["query"]!["filters"]?["type_filters"]?["filters"]?["category"]?["option"];
            check("RU", Field(rare.Query, "type") is null && category == "armour.helmet" && rare.Query.Problem is null &&
                        rare.Query.Notes.Any(n => n.Contains("языковой пакет")) && !Cyrillic(rare.Query),
                "Без пакета редкий предмет ищется по категории, о чём сказано", rare.Query.Json);
            var unknown = Of("maligaro", schema);
            var provider = new CountingProvider();
            var result = new SmartPriceService(provider, (_, _) => Task.FromResult(Rates()))
                .CheckAsync(unknown.Item, unknown.State, schema, "Standard", CancellationToken.None).GetAwaiter().GetResult();
            check("RU", unknown.Query.Problem is not null && result.Status == PriceRunStatus.UnknownItem && provider.Calls == 0 &&
                        !Cyrillic(unknown.Query) && result.Message!.Contains("языковой пакет"),
                "Без пакета уникальный предмет не отправляется в поиск под чужим названием", result.Message);
        }
        finally
        {
            schema.ClientNames = names;
        }
    }

    private sealed class CountingProvider : IMarketDataProvider
    {
        public int Calls;
        public string Name => "тест";
        public bool IsLive => true;
        public string SearchUrl(string league, System.Text.Json.Nodes.JsonObject query) => "";
        public Task<MarketSearchResult> SearchAsync(string league, System.Text.Json.Nodes.JsonObject query, int fetchLimit, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new MarketSearchResult());
        }
    }

    private static (PriceItem Item, PriceQueryState State, TradeQuery Query) Prepare(string text, TradeSchema schema, PriceProfile profile = PriceProfile.Quick)
    {
        var item = PriceItemParser.Parse(text);
        var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, null, out _) };
        PriceRowBuilder.ApplyProfile(state, item, profile);
        return (item, state, TradeQueryBuilder.Build(item, state, schema));
    }

    private static CurrencySnapshot Rates() => new()
    {
        League = "Standard",
        DivineById = new(StringComparer.OrdinalIgnoreCase) { ["divine"] = 1, ["exalted"] = 1 / 500.0, ["chaos"] = 1 / 8.0 }
    };

    internal static async Task<int> Run(string repo, string output)
    {
        Directory.CreateDirectory(output);
        var log = new Log();
        var schema = LoadSchema(repo);
        log.Check("0", schema.Count > 8000 && schema.HasRussian, $"Каталог статов загружен: {schema.Count} статов, русский текст есть");

        // A — same base, ilvl and rarity; different modifiers.
        var weak = Prepare(WeakRing, schema);
        var strong = Prepare(StrongRing, schema);
        log.Check("A", weak.Item.SemanticKey() != strong.Item.SemanticKey(), "Разное состояние предмета");
        log.Check("A", weak.Query.Hash != strong.Query.Hash, "Разные хеши запросов", $"{weak.Query.Hash} / {strong.Query.Hash}");
        log.Check("A", !Enumerable.SequenceEqual(weak.State.Active.Select(r => r.TradeId), strong.State.Active.Select(r => r.TradeId)) ||
                       weak.Query.Json != strong.Query.Json, "Разный выбор свойств или значений");
        log.Check("A", strong.Query.Json.Contains("explicit.stat_3299347043") && strong.Query.Json.Contains("\"min\":68"),
            "Сильное кольцо ищется по здоровью ≥ 68 (быстрый профиль — от значений предмета)", strong.Query.Json);
        File.WriteAllText(Path.Combine(output, "query-weak-ring.json"), weak.Query.Json);
        File.WriteAllText(Path.Combine(output, "query-strong-ring.json"), strong.Query.Json);

        // B — Russian / English parity.
        var ru = Prepare(StrongRingRu, schema);
        log.Check("B", ru.Item.Language == "ru" && ru.Item.Rarity == ItemRarity.Rare && ru.Item.ItemLevel == 79 && ru.Item.Mods.Count == 5,
            "Русский текст разобран", $"mods {ru.Item.Mods.Count}");
        log.Check("B", ru.Query.Json == strong.Query.Json, "Быстрый профиль: русский и английский запросы совпадают", ru.Query.Json);
        var ruExact = Prepare(StrongRingRu, schema, PriceProfile.Exact);
        var enExact = Prepare(StrongRing, schema, PriceProfile.Exact);
        log.Check("B", ruExact.Query.Json == enExact.Query.Json && ruExact.Query.Json.Contains("\"type\":\"Sapphire Ring\""),
            "Точный профиль: тип переведён в английский, запросы совпадают", ruExact.Query.Json);

        RussianNames(repo, schema, log.Check);

        // C — the selected modifier is in the actual query.
        var lifeRow = strong.State.Rows.First(r => r.TradeId == "explicit.stat_3299347043");
        lifeRow.Enabled = true;
        var query = TradeQueryBuilder.Build(strong.Item, strong.State, schema);
        var filters = query.Body["query"]!["stats"]![0]!["filters"]!.AsArray();
        log.Check("C", filters.Any(f => (string?)f!["id"] == "explicit.stat_3299347043"), "Выбранный мод есть в теле запроса");

        // D — manual Min / Max.
        var custom = strong.State.Clone();
        custom.Profile = PriceProfile.Custom;
        custom.RangeMode = RangeMode.Custom;
        var row = custom.Rows.First(r => r.TradeId == "explicit.stat_3299347043");
        row.Enabled = true; row.Min = 50; row.Max = 70;
        var manual = TradeQueryBuilder.Build(strong.Item, custom, schema);
        var lifeFilter = manual.Body["query"]!["stats"]![0]!["filters"]!.AsArray().First(f => (string?)f!["id"] == "explicit.stat_3299347043")!;
        log.Check("D", (long?)lifeFilter["value"]!["min"] == 50 && (long?)lifeFilter["value"]!["max"] == 70 && manual.Hash != query.Hash,
            "Ручные Min/Max попали в фильтр", lifeFilter.ToJsonString());

        // E — automatic selection.
        var auto = strong.State.Active.Select(r => r.TradeId).ToList();
        log.Check("E", auto.Count is > 0 and <= 4 && auto.Contains("pseudo.pseudo_total_elemental_resistance") && auto.Contains("explicit.stat_3299347043"),
            "Быстрый профиль: ≤ 4 значимых свойств, сумма сопротивлений вместо отдельных строк", string.Join(", ", auto));
        log.Check("E", !auto.Contains("explicit.stat_3372524247") && !auto.Contains("explicit.stat_1671376347"),
            "Отдельные сопротивления заменены суммой");

        // F — exact match.
        var exactIds = enExact.State.Active.Select(r => r.TradeId).ToHashSet();
        var confirmed = enExact.State.Rows.Where(r => r.Resolved && r.Kind == FilterKind.Stat).Select(r => r.TradeId).ToList();
        log.Check("F", confirmed.All(exactIds.Contains) && confirmed.Count == 5, "Все распознанные моды включены в точный поиск",
            string.Join(", ", confirmed));

        // G — crafting base.
        var baseProfile = Prepare(Fractured, schema, PriceProfile.CraftingBase);
        var baseIds = baseProfile.State.Active.Select(r => r.TradeId).ToList();
        log.Check("G", baseIds.SequenceEqual(["fractured.stat_3299347043"]) && baseProfile.Query.Json.Contains("\"ilvl\":{\"min\":80}"),
            "Профиль «База»: только расколотый мод и ilvl, обычные моды исключены", baseProfile.Query.Json);

        // H — pseudo resistance.
        var a = Prepare(ResA, schema);
        var b = Prepare(ResB, schema);
        JsonNode? Pseudo(TradeQuery q) => q.Body["query"]!["stats"]![0]!["filters"]!.AsArray()
            .FirstOrDefault(f => (string?)f!["id"] == "pseudo.pseudo_total_elemental_resistance");
        log.Check("H", Pseudo(a.Query) is { } pa && Pseudo(b.Query) is { } pb && (long?)pa["value"]!["min"] == 70 && (long?)pb["value"]!["min"] == 70,
            "Разные сопротивления с одной суммой 70 → один суммарный фильтр ≥ 70");

        // I — hybrid modifier.
        var armour = Prepare(AdvancedArmour, schema);
        var hybrid = armour.Item.Mods.First(m => m.AffixName == "Rhino's");
        log.Check("I", armour.Item.Advanced && hybrid.IsHybrid && hybrid.GameTier == 3 && armour.Item.Mods.Count(m => m.Affix == AffixKind.Prefix) == 2,
            "Гибридный мод — один префикс из двух строк");
        var openPrefix = armour.State.Rows.FirstOrDefault(r => r.TradeId == "pseudo.pseudo_number_of_empty_prefix_mods");
        log.Check("I", openPrefix?.Value == 1, "Свободных префиксов 1 (гибрид не считается двумя)", $"{openPrefix?.Value}");
        log.Check("I", armour.State.Rows.Any(r => r.TradeId == "explicit.stat_1062208444"), "Процент брони на доспехе — локальный стат");
        var armourActive = armour.State.Active.Select(r => r.TradeId).ToList();
        log.Check("I", !(armourActive.Contains("equipment_filters/ar") && armourActive.Contains("explicit.stat_1062208444")),
            "Итоговая броня и локальный % брони не учитываются вместе", string.Join(", ", armourActive));
        var armourRow = armour.State.Rows.First(r => r.TradeId == "explicit.stat_3299347043");
        log.Check("I", armourRow.RollRange == (100, 119) && armourRow.GameTier == 2 && armourRow.RollQuality is > 0 and < 0.1,
            "Диапазон и тир из расширенного описания", $"{armourRow.RollRange} {armourRow.RollQuality}");

        // J — fractured.
        var fr = Prepare(Fractured, schema, PriceProfile.Exact);
        log.Check("J", fr.Item.FracturedItem && fr.Query.Json.Contains("fractured.stat_3299347043") && !fr.Query.Json.Contains("explicit.stat_3299347043"),
            "Расколотый мод ищется фильтром fractured");
        log.Check("J", fr.Query.Json.Contains("explicit.stat_2250533757"), "Скорость передвижения сапог в запросе");

        // K — weapon DPS.
        var mace = Prepare(Mace, schema);
        var pdps = mace.State.Rows.FirstOrDefault(r => r.TradeId == "equipment_filters/pdps");
        var edps = mace.State.Rows.FirstOrDefault(r => r.TradeId == "equipment_filters/edps");
        log.Check("K", pdps?.Value == 175 && edps?.Value == 42, "pDPS 175 и eDPS 42 из свойств оружия", $"{pdps?.Value} / {edps?.Value}");
        log.Check("K", mace.Query.Json.Contains("\"equipment_filters\":{\"filters\":{\"pdps\":{\"min\":175}"), "pDPS ≥ 175 в фильтре оружия", mace.Query.Json);
        log.Check("K", mace.State.Rows.Any(r => r.TradeId == "explicit.stat_210067635") && mace.State.Rows.Any(r => r.TradeId == "explicit.stat_1940865751"),
            "Скорость атаки и плоский урон оружия — локальные статы");
        log.Check("K", !mace.Query.Json.Contains("explicit.stat_1509134228") && !mace.Query.Json.Contains("explicit.stat_1940865751") &&
                       !mace.Query.Json.Contains("explicit.stat_210067635"), "Локальные моды урона не учитываются второй раз рядом с pDPS",
            string.Join(", ", mace.State.Active.Select(r => r.TradeId)));

        // K — a "(Local)" stat is the item's own only on the kind it changes: attack speed and accuracy on gloves are
        // the global filters (the local ones match no gloves at all), their defences stay local.
        var gloves = Prepare("""
            Item Class: Gloves
            Rarity: Rare
            Doom Grip
            Fine Bracers
            --------
            Item Level: 80
            --------
            +120 to Accuracy Rating
            12% increased Attack Speed
            40% increased Evasion Rating
            +50 to Evasion Rating
            """, schema, PriceProfile.Exact);
        var gloveIds = gloves.State.Rows.Select(r => r.TradeId).ToList();
        log.Check("K", new[] { "explicit.stat_803737631", "explicit.stat_681332047", "explicit.stat_124859000", "explicit.stat_53045048" }
                .All(gloveIds.Contains) && !gloveIds.Contains("explicit.stat_210067635") && !gloveIds.Contains("explicit.stat_691932474"),
            "На перчатках скорость атаки и меткость — общие статы, защита — локальные", string.Join(", ", gloveIds));

        // K — a number that belongs to the stat's own text is not a value to compare.
        var fixedText = Prepare("""
            Item Class: Gloves
            Rarity: Unique
            Doom Grip
            Fine Bracers
            --------
            Item Level: 80
            --------
            Your Critical Damage Bonus is 250%
            Every 3 seconds, Consume a nearby Corpse to Recover 5% of maximum Life
            """, schema, PriceProfile.Exact);
        var constant = fixedText.State.Rows.FirstOrDefault(r => r.TradeId == "explicit.stat_2516303866");
        var corpse = fixedText.State.Rows.FirstOrDefault(r => r.TradeId == "explicit.stat_3764198549");
        log.Check("K", constant is { Value: null } && corpse is { Value: 5 } &&
                       fixedText.Query.Json.Contains("{\"id\":\"explicit.stat_2516303866\",\"disabled\":false}") &&
                       fixedText.Query.Json.Contains("{\"id\":\"explicit.stat_3764198549\",\"disabled\":false,\"value\":{\"min\":5}}"),
            "Постоянное число из текста свойства не становится порогом поиска", fixedText.Query.Json);

        // L — unique rolls.
        var high = Prepare(Adonia(139, 30), schema);
        var low = Prepare(Adonia(101, 16), schema);
        log.Check("L", high.Query.Json != low.Query.Json && (string?)high.Query.Body["query"]!["name"] == "Adonia's Ego" &&
                       high.Query.Json.Contains("explicit.stat_1050105434"), "Разные роллы уникального предмета → разные фильтры", high.Query.Json);

        // M — open affixes.
        log.Check("M", armour.State.Rows.Any(r => r.TradeId == "pseudo.pseudo_number_of_empty_suffix_mods" && r.Value == 2),
            "Свободных суффиксов 2");
        var armourBase = Prepare(AdvancedArmour, schema, PriceProfile.CraftingBase);
        log.Check("M", armourBase.Query.Json.Contains("pseudo.pseudo_number_of_empty_prefix_mods"), "Профиль «База» ищет свободные места");

        // N — corruption.
        log.Check("N", high.Query.Json.Contains("\"corrupted\":{\"option\":\"true\"}") && strong.Query.Json.Contains("\"corrupted\":{\"option\":\"false\"}"),
            "Осквернённые и обычные предметы не смешиваются");

        // O — currency normalization.
        var rates = Rates();
        var listingEx = new MarketListing { Amount = 250, Currency = "exalted", Divine = rates.CurrencyToDivine("exalted", 250) };
        log.Check("O", Math.Abs(listingEx.Divine!.Value - 0.5) < 1e-9 && Math.Abs(rates.CurrencyToDivine("chaos", 4)!.Value - 0.5) < 1e-9,
            "250 exalted = 4 chaos = 0.5 divine по курсу");
        log.Check("O", rates.CurrencyToDivine("unknown-orb", 3) is null, "Неизвестная валюта не получает выдуманный курс");

        // P — outliers.
        var prices = new[] { 1.0, 1.1, 1.2, 1.3, 1.25, 0.01, 50 };
        var listings = prices.Select((p, i) => new MarketListing { Id = "l" + i, Account = "acc" + i, Amount = p, Currency = "divine", Divine = p }).ToList();
        var estimate = PriceEstimator.Estimate(listings, listings.Count, [], strong.Item);
        log.Check("P", estimate.Outliers == 2 && listings.Single(l => l.Amount == 0.01).IsOutlier && listings.Single(l => l.Amount == 50).IsOutlier &&
                       Math.Abs(estimate.Median!.Value - 1.2) < 1e-9, "Выбросы 0.01 и 50 исключены, медиана 1.2", $"median {estimate.Median}");

        // Q — insufficient data.
        var empty = PriceEstimator.Estimate([], 0, strong.State.Active.ToList(), strong.Item);
        log.Check("Q", empty.Market is null && empty.Reliability == Reliability.None && strong.Query.Json.Contains("explicit.stat_3299347043"),
            "Нет аналогов → нет цены; фильтры по модам не сняты");

        // R — cache collision.
        var service = new SmartPriceService(new OfficialTradeProvider(new TradeClient(Path.Combine(output, "cache"), live: false)),
            (_, _) => Task.FromResult(rates));
        log.Check("R", service.CacheKey("Standard", weak.Item, weak.Query) != service.CacheKey("Standard", strong.Item, strong.Query) &&
                       service.CacheKey("Standard", weak.Item, weak.Query) != service.CacheKey("Hardcore", weak.Item, weak.Query),
            "Ключ кэша зависит от модов, запроса и лиги");

        // S — unknown stat.
        var unknown = Prepare(StrongRing + "\nGain 3 Phantasmal Wombats per second", schema);
        var unresolved = unknown.State.Rows.FirstOrDefault(r => !r.Resolved);
        log.Check("S", unresolved is not null && unresolved.Problem == TradeSchema.UnresolvedText && !unresolved.Enabled,
            "Нераспознанный мод показан с предупреждением");

        // T — provider unavailable.
        var offline = await service.CheckAsync(strong.Item, strong.State, schema, "Standard", CancellationToken.None);
        log.Check("T", offline.Status == PriceRunStatus.ProviderUnavailable && offline.Listings.Count == 0 && offline.Estimate.Market is null &&
                       offline.TradeUrl.Contains("?q=", StringComparison.Ordinal), "Без провайдера: нет выдуманной цены, ссылка с фильтрами");
        var manualResult = service.FromManual(strong.Item, strong.State, schema, "Standard", "5 divine\n6 div\n3000 exalted\nмусор", rates);
        log.Check("T", manualResult.Listings.Count == 3 && Math.Abs(manualResult.Estimate.Median!.Value - 6) < 1e-9 && manualResult.Status == PriceRunStatus.Manual,
            "Ручной импорт цен работает", $"median {manualResult.Estimate.Median}");

        // U — stale request.
        var fake = new FakeProvider(Path.Combine(repo, "tests", "Fixtures", "Trade", "fetch-sample.json"));
        var fakeService = new SmartPriceService(fake, (_, _) => Task.FromResult(rates));
        var guard = new StaleGuard();
        SmartPriceResult? shown = null;
        async Task Run(PriceQueryState s, int delay)
        {
            var version = guard.Next();
            fake.Delay = delay;
            var r = await fakeService.CheckAsync(strong.Item, s, schema, "Standard", CancellationToken.None, bypassCache: true);
            if (guard.IsCurrent(version)) shown = r;
        }
        var older = Run(strong.State, 300);
        await Task.Delay(20);
        var newerState = strong.State.Clone();
        newerState.RangePercent = 80;
        RangeCalculator.Apply(newerState);
        var newer = Run(newerState, 10);
        await Task.WhenAll(older, newer);
        log.Check("U", shown?.State.RangePercent == 80, "Старый ответ не перезаписал новый");
        var debouncer = new Debouncer(TimeSpan.FromMilliseconds(80));
        var first = debouncer.WaitAsync();
        var second = debouncer.WaitAsync();
        log.Check("U", !await first && await second, "Debounce отменяет предыдущий вызов");

        // V — statistics against independent calculations.
        var nine = Enumerable.Range(1, 9).Select(i => (double)i).ToList();
        log.Check("V", PriceEstimator.Quantile(nine, 0.5) == 5 && PriceEstimator.Quantile(nine, 0.25) == 3 && PriceEstimator.Quantile(nine, 0.75) == 7,
            "Квантили 1..9: Q1 3, медиана 5, Q3 7");
        log.Check("V", PriceEstimator.WeightedMedian([(1, 1), (2, 1), (10, 5)]) == 10 && PriceEstimator.WeightedMedian([(1, 3), (2, 1), (10, 1)]) == 1,
            "Взвешенная медиана");
        var flat = new[] { 2.0, 4, 4, 6, 8, 10, 12 }.Select((p, i) => new MarketListing { Id = "v" + i, Account = "v" + i, Amount = p, Currency = "divine", Divine = p }).ToList();
        var stats = PriceEstimator.Estimate(flat, flat.Count, [], strong.Item);
        // numpy.percentile(linear): Q1 4, median 6, Q3 9; MAD = median(|x-6|) = median(4,2,2,0,2,4,6) = 2.
        log.Check("V", stats.Q1 == 4 && stats.Median == 6 && stats.Q3 == 9 && stats.Iqr == 5 && stats.Mad == 2 && stats.QuickSale == 4 && stats.NoRush == 9,
            "Q1/медиана/Q3/IQR/MAD совпадают с контрольным расчётом", $"{stats.Q1} {stats.Median} {stats.Q3} {stats.Iqr} {stats.Mad}");
        var dup = new List<MarketListing>
        {
            new() { Id = "d1", Account = "same", Divine = 3, Amount = 3, Currency = "divine" },
            new() { Id = "d2", Account = "same", Divine = 2, Amount = 2, Currency = "divine" },
            new() { Id = "d3", Account = "other", Divine = 4, Amount = 4, Currency = "divine" }
        };
        var dupEstimate = PriceEstimator.Estimate(dup, 3, [], strong.Item);
        log.Check("V", dupEstimate.Duplicates == 1 && dup[0].Excluded && !dup[1].Excluded, "Повторы продавца: остаётся самое дешёвое объявление");

        // W — profile switching.
        var switching = Prepare(StrongRing, schema);
        var quickSet = switching.State.Active.Select(r => r.Key).ToHashSet();
        PriceRowBuilder.ApplyProfile(switching.State, switching.Item, PriceProfile.Exact);
        var exactSet = switching.State.Active.Select(r => r.Key).ToHashSet();
        PriceRowBuilder.ApplyProfile(switching.State, switching.Item, PriceProfile.CraftingBase);
        var baseSet = switching.State.Active.Select(r => r.Key).ToHashSet();
        switching.State.Rows.First(r => r.TradeId == "explicit.stat_328541901").Enabled = true;
        PriceRowBuilder.ApplyProfile(switching.State, switching.Item, PriceProfile.Custom);
        var customSet = switching.State.Active.Select(r => r.Key).ToHashSet();
        log.Check("W", !quickSet.SetEquals(exactSet) && exactSet.Count > quickSet.Count && baseSet.Count == 0 && customSet.Count == 1,
            "Быстрый → Точный → База → Свой меняют набор фильтров", $"{quickSet.Count}/{exactSet.Count}/{baseSet.Count}/{customSet.Count}");
        PriceRowBuilder.ApplyProfile(switching.State, switching.Item, PriceProfile.Quick);
        log.Check("W", switching.State.Active.Select(r => r.Key).ToHashSet().SetEquals(quickSet), "Возврат в «Быстрый» восстанавливает автовыбор");

        // Listing reader against a real fetch response.
        var fetch = JsonSerializer.Deserialize<TradeFetchRoot>(File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Trade", "fetch-sample.json")))!;
        var read = ListingReader.From(fetch.Result[0], rates);
        log.Check("V", read.Stats.TryGetValue("explicit.stat_3299347043", out var life) && life == 101 && read.Stats["implicit.stat_4220027924"] == 23 &&
                       read.Divine is > 0, "Моды объявления прочитаны через hashes", string.Join(", ", read.Stats.Select(s => $"{s.Key}={s.Value}")));

        // Path of Building text (Equipment, Craft): same parser, same query.
        var pob = Prepare("Rarity: RARE\nStorm Circle\nSapphire Ring\nItem Level: 79\nImplicits: 1\n+25% to Cold Resistance\n" +
                          "+68 to maximum Life\n+38% to Fire Resistance\n+33% to Lightning Resistance\n+19 to Intelligence", schema);
        log.Check("B", pob.Item.BaseType == "Sapphire Ring" && pob.Item.Mods.Count == 5 && pob.Item.Mods[0].Source == ModSource.Implicit &&
                       pob.State.Active.Select(r => r.TradeId).SequenceEqual(strong.State.Active.Select(r => r.TradeId)),
            "Текст Path of Building разобран как игровой", pob.Query.Json);
        var pobCrafted = PriceItemParser.Parse("Rarity: RARE\nNew Item\nFlanged Mace\nItem Level: 80\nImplicits: 0\n{crafted}10% increased Attack Speed\n{fractured}{range:0.5}Adds 8 to 14 Physical Damage");
        log.Check("J", pobCrafted.Mods.Count == 2 && pobCrafted.Mods[0].Source == ModSource.Crafted && pobCrafted.Mods[1].Source == ModSource.Fractured,
            "Метки {crafted} и {fractured} из PoB сохраняются");

        // Tiers from the Smart Craft database (the same file the craft planner uses).
        var craftFile = Path.Combine(repo, "hub", "site", "craft-rules-v1.json");
        if (File.Exists(craftFile))
        {
            var craft = JsonSerializer.Deserialize<ExileCore.App.Hub.CraftData>(File.ReadAllText(craftFile),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            var resolver = new ExileCore.App.Services.CraftTierResolver(craft);
            var tierItem = PriceItemParser.Parse(StrongRing);
            var tierRows = PriceRowBuilder.Build(tierItem, schema, resolver, out _);
            var tierLife = tierRows.First(r => r.TradeId == "explicit.stat_3299347043");
            log.Check("T1", tierLife.Tier is { Min: 60, Max: 69 } && tierLife.RollQuality is > 0.85 and < 0.95,
                "Тир здоровья +68 на кольце: диапазон 60–69 из базы Smart Craft", $"{tierLife.Tier} ролл {tierLife.RollQuality:0.00}");
            var unknownTier = tierRows.First(r => r.TradeId == "explicit.stat_328541901");
            log.Check("T1", unknownTier.Tier is null || (unknownTier.Tier.Min <= 19 && unknownTier.Tier.Max >= 19),
                "Тир не выдумывается: либо найден диапазон с этим значением, либо не указан", $"{unknownTier.Tier}");
        }
        else log.Check("T1", false, "Нет базы Smart Craft: " + craftFile);

        // Parsing coverage of every fixture item (report input).
        var coverage = new StringBuilder();
        foreach (var (name, text) in new[] { ("weak ring", WeakRing), ("strong ring", StrongRing), ("strong ring RU", StrongRingRu), ("mace", Mace),
                     ("advanced armour", AdvancedArmour), ("fractured boots", Fractured), ("Adonia's Ego", Adonia(139, 30)) })
        {
            var p = Prepare(text, schema);
            var lines = p.Item.Mods.Sum(m => m.Lines.Count);
            var resolvedLines = p.State.Rows.Count(r => r.Kind == FilterKind.Stat && r.Resolved);
            coverage.AppendLine($"{name}: lines {lines}, resolved {resolvedLines}, unresolved {p.State.Rows.Count(r => !r.Resolved)}, " +
                                $"active [{string.Join(", ", p.State.Active.Select(r => r.TradeId + (r.Min is { } mn ? "≥" + mn : "")))}]");
            coverage.AppendLine("  query " + p.Query.Json);
        }
        File.WriteAllText(Path.Combine(output, "parsing-coverage.txt"), coverage.ToString());

        log.Text.AppendLine($"TOTAL {log.Passed} passed, {log.Failed} failed");
        File.WriteAllText(Path.Combine(output, "price-checker-tests.txt"), log.Text.ToString());
        Console.Write(log.Text.ToString());
        return log.Failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// Coverage of the stat resolver against every explicit modifier the Smart Craft database knows (English names,
    /// rolled to their middle value) and every Russian catalogue text, plus timing of parse → rows → query.
    /// </summary>
    internal static int Coverage(string repo, string output)
    {
        Directory.CreateDirectory(output);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var schema = LoadSchema(repo);
        var schemaMs = clock.ElapsedMilliseconds;
        var craft = JsonSerializer.Deserialize<ExileCore.App.Hub.CraftData>(File.ReadAllText(Path.Combine(repo, "hub", "site", "craft-rules-v1.json")),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var report = new StringBuilder();
        var unresolved = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int lines = 0, resolved = 0, mods = 0, modsResolved = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (profile, list) in craft.Profiles)
        {
            var armourLike = profile.StartsWith("Body", StringComparison.Ordinal) || profile.StartsWith("Helmet", StringComparison.Ordinal) ||
                             profile.StartsWith("Gloves", StringComparison.Ordinal) || profile.StartsWith("Boots", StringComparison.Ordinal) ||
                             profile.StartsWith("Shield", StringComparison.Ordinal);
            foreach (var mod in list.Where(m => m.Group is "prefix" or "suffix"))
            {
                var text = System.Text.RegularExpressions.Regex.Replace(ExileCore.App.Hub.CraftMod.Clean(mod.Name),
                    @"\((-?\d+(?:\.\d+)?)-(-?\d+(?:\.\d+)?)\)", m => m.Groups[2].Value);
                if (!seen.Add(text + "|" + armourLike)) continue;
                var item = PriceItemParser.Parse($"Item Class: {(armourLike ? "Body Armours" : "Rings")}\nRarity: Rare\nX\nY\n--------\n{text}");
                mods++;
                var all = true;
                foreach (var m in item.Mods)
                {
                    var r = schema.Resolve(m, item);
                    lines += m.Lines.Count;
                    resolved += r.Stats.Count == 1 && m.Lines.Count > 1 ? m.Lines.Count : r.Stats.Count;
                    foreach (var u in r.Unresolved)
                    {
                        all = false;
                        var key = TextUtil.NormalizeStat(u.Clean);
                        unresolved[key] = unresolved.GetValueOrDefault(key) + 1;
                    }
                }
                if (all) modsResolved++;
            }
        }
        report.AppendLine($"Каталог: {schema.Count} статов, построение {schemaMs} мс");
        report.AppendLine($"Моды Smart Craft (префиксы и суффиксы, уникальные тексты): {mods}, распознаны полностью {modsResolved} ({100.0 * modsResolved / Math.Max(1, mods):0.0}%)");
        report.AppendLine($"Строки: {lines}, сопоставлены {resolved} ({100.0 * resolved / Math.Max(1, lines):0.0}%)");
        report.AppendLine($"Нераспознанные тексты ({unresolved.Count}):");
        foreach (var (text, count) in unresolved.OrderByDescending(p => p.Value).Take(80)) report.AppendLine($"  {count,4}  {text}");

        // Russian: every Russian catalogue text, written as an item line, must come back to its own id (or one with the same text).
        int ru = 0, ruOk = 0;
        var ruFail = new List<string>();
        foreach (var def in schema.All.Where(d => d.Group is "explicit" && d.TextRu is { Length: > 0 } && !d.TextRu.Contains('\n') && d.Placeholders > 0))
        {
            ru++;
            var line = def.TextRu!.Replace("(На предмете)", "").Replace("#", "12").Trim();
            var item = PriceItemParser.Parse($"Класс предмета: {(def.IsLocal ? "Нательные доспехи" : "Кольца")}\nРедкость: Редкий\nX\nY\n--------\n{line}");
            var r = item.Mods.Count == 1 ? schema.Resolve(item.Mods[0], item) : null;
            var got = r?.Stats.FirstOrDefault()?.Def;
            if (got is not null && (got.Id == def.Id || TradeSchema.NormalizeLines(got.TextRu ?? "") == TradeSchema.NormalizeLines(def.TextRu!))) ruOk++;
            else if (ruFail.Count < 40) ruFail.Add($"{def.Id}: {def.TextRu} → {got?.Id ?? "нет"}");
        }
        report.AppendLine($"Русский каталог (explicit, однострочные): {ru}, обратное сопоставление {ruOk} ({100.0 * ruOk / Math.Max(1, ru):0.0}%)");
        foreach (var f in ruFail) report.AppendLine("  " + f);

        // Timing: parse + rows + query for the fixture items.
        var texts = new[] { StrongRing, StrongRingRu, Mace, AdvancedArmour, Fractured, Adonia(139, 30) };
        clock.Restart();
        var n = 0;
        for (var i = 0; i < 200; i++)
            foreach (var text in texts) { Prepare(text, schema); n++; }
        report.AppendLine($"Разбор + таблица + запрос: {n} предметов за {clock.ElapsedMilliseconds} мс, {clock.Elapsed.TotalMilliseconds / n:0.00} мс на предмет");
        File.WriteAllText(Path.Combine(output, "mapping-coverage.txt"), report.ToString());
        Console.Write(report.ToString());
        return 0;
    }

    private sealed class FakeProvider(string fetchFile) : IMarketDataProvider
    {
        public int Delay { get; set; }
        public string Name => "fake";
        public bool IsLive => true;
        public string SearchUrl(string league, JsonObject query) => "https://example.invalid/?q=";

        public async Task<MarketSearchResult> SearchAsync(string league, JsonObject query, int fetchLimit, CancellationToken ct)
        {
            await Task.Delay(Delay, ct);
            var fetch = JsonSerializer.Deserialize<TradeFetchRoot>(File.ReadAllText(fetchFile))!;
            return new MarketSearchResult { Total = fetch.Result.Count, Entries = fetch.Result };
        }
    }
}
