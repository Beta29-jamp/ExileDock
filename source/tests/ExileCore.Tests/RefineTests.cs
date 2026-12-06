using System.IO;
using System.Text;
using System.Text.Json;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;

namespace ExileCore.Tests;

/// <summary>
/// The item header filters of 2.17 (spec tests A–L and Q): rarity, item level, required level and quality as search
/// conditions that never change the item, plus the default queries compared with the ones 2.16.0 sent.
/// </summary>
internal static class RefineTests
{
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

    internal static async Task<int> Run(string repo, string output)
    {
        Directory.CreateDirectory(output);
        var log = new Log();
        var schema = PriceCheckerTests.LoadSchema(repo);
        var text = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
        (PriceItem Item, PriceQueryState State) Prepare(string source, PriceProfile profile = PriceProfile.Quick)
        {
            var item = PriceItemParser.Parse(source);
            var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, null, out _) };
            PriceRowBuilder.ApplyProfile(state, item, profile);
            return (item, state);
        }
        var storm = Prepare(text);
        TradeQuery Query(PriceQueryState state, PriceItem? item = null) => TradeQueryBuilder.Build(item ?? storm.Item, state, schema);
        string? TypeFilter(TradeQuery q, string name) => q.Body["query"]!["filters"]?["type_filters"]?["filters"]?[name]?.ToJsonString();
        string? Requirement(TradeQuery q) => q.Body["query"]!["filters"]?["req_filters"]?["filters"]?["lvl"]?.ToJsonString();

        // Defaults.
        var s = storm.State;
        log.Check("0", s.Rarity is { Enabled: true, Option: "rare" } && s.ItemLevel is { Enabled: false, Min: 80, Max: null } &&
                       s.RequiredLevel is { Enabled: false, Min: null, Max: 60 } && s.Quality is { Enabled: false, Min: 20, Max: null },
            "Быстрый профиль: редкость предмета включена; уровни и качество выключены, в полях значения предмета");

        // A — rarity.
        var a = s.Clone();
        var rare = TypeFilter(Query(a), "rarity");
        ItemFilters.SetRarity(a, true, "magic");
        var magic = TypeFilter(Query(a), "rarity");
        ItemFilters.SetRarity(a, false, "any");
        var any = Query(a);
        log.Check("A", rare == """{"option":"rare"}""" && magic == """{"option":"magic"}""" && TypeFilter(any, "rarity") is null && !any.Json.Contains("Storm Circle"),
            "Редкая → Магическая → Любая: фильтр меняется и исчезает; имя редкого предмета не добавляется", $"{rare} {magic} {any.Json}");
        var catalogue = JsonDocument.Parse(File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Trade", "filters-en.json")));
        var groups = catalogue.RootElement.GetProperty("result").EnumerateArray().ToDictionary(g => g.GetProperty("id").GetString()!);
        string[] Options(string group, string filter) => groups[group].GetProperty("filters").EnumerateArray().First(f => f.GetProperty("id").GetString() == filter)
            .GetProperty("option").GetProperty("options").EnumerateArray().Select(o => o.GetProperty("id").GetString() ?? "any").ToArray();
        string[] Ids(string group) => groups[group].GetProperty("filters").EnumerateArray().Select(f => f.GetProperty("id").GetString()!).ToArray();
        log.Check("A", ItemFilters.Rarities.Select(r => r.Id).Order().SequenceEqual(Options("type_filters", "rarity").Order()),
            "Список редкостей совпадает с каталогом фильтров площадки", string.Join(", ", Options("type_filters", "rarity")));
        log.Check("A", Ids("type_filters").Contains("ilvl") && Ids("type_filters").Contains("quality") && Ids("req_filters").Contains("lvl"),
            "Ключи ilvl, quality и req_filters.lvl есть в каталоге площадки");

        // B, C — item level.
        var b = s.Clone();
        ItemFilters.Set(b, ItemFilterKind.ItemLevel, true, 80, 85);
        log.Check("B", TypeFilter(Query(b), "ilvl") == """{"min":80,"max":85}""", "ilvl 80–85", TypeFilter(Query(b), "ilvl"));
        ItemFilters.Set(b, ItemFilterKind.ItemLevel, true, 80, 80);
        log.Check("C", TypeFilter(Query(b), "ilvl") == """{"min":80,"max":80}""" && Query(b).Conditions.Any(c => c is { Name: "Уровень предмета", Value: "ровно 80" }),
            "ilvl ровно 80");

        // D — required level.
        var d = s.Clone();
        ItemFilters.Set(d, ItemFilterKind.RequiredLevel, true, null, 60);
        log.Check("D", Requirement(Query(d)) == """{"max":60}""" && TypeFilter(Query(d), "ilvl") is null, "Требуемый уровень до 60 — отдельный фильтр, не ilvl", Query(d).Json);

        // E — quality.
        var e = s.Clone();
        ItemFilters.Set(e, ItemFilterKind.Quality, true, 20, null);
        log.Check("E", TypeFilter(Query(e), "quality") == """{"min":20}""" && Query(e).Notes.Any(n => n.Contains("Тип качества")),
            "Качество от 20% с замечанием, что тип качества не фильтруется");
        ItemFilters.Set(e, ItemFilterKind.Quality, true, 40, 48);
        log.Check("E", TypeFilter(Query(e), "quality") == """{"min":40,"max":48}""", "Качество выше 20% допустимо");

        // F — disabled filters.
        var f = s.Clone();
        ItemFilters.Set(f, ItemFilterKind.ItemLevel, false, 10, 90);
        ItemFilters.Set(f, ItemFilterKind.RequiredLevel, false, 1, 99);
        ItemFilters.Set(f, ItemFilterKind.Quality, false, 5, 6);
        ItemFilters.SetRarity(f, false, "unique");
        var off = Query(f);
        log.Check("F", TypeFilter(off, "ilvl") is null && TypeFilter(off, "quality") is null && TypeFilter(off, "rarity") is null && Requirement(off) is null &&
                       !off.Json.Contains("req_filters"), "Выключенные условия не попадают в запрос", off.Json);

        // G — empty bounds.
        var g = s.Clone();
        ItemFilters.Set(g, ItemFilterKind.ItemLevel, true, null, null);
        ItemFilters.Set(g, ItemFilterKind.RequiredLevel, true, null, null);
        ItemFilters.Set(g, ItemFilterKind.Quality, true, null, 30);
        var empty = Query(g);
        log.Check("G", TypeFilter(empty, "ilvl") is null && Requirement(empty) is null && TypeFilter(empty, "quality") == """{"max":30}""" &&
                       !empty.Conditions.Any(c => c.Name is "Уровень предмета" or "Требуемый уровень"),
            "Пустые границы не превращаются в нули", empty.Json);

        // H — validation.
        var h = s.Clone();
        var refused = !ItemFilters.Set(h, ItemFilterKind.ItemLevel, true, 85, 80);
        log.Check("H", refused && h.ItemLevel is { Enabled: false, Min: 80, Max: null } && ItemFilters.Problem(ItemFilterKind.ItemLevel, 85, 80)!.Contains("минимум больше максимума"),
            "Min больше Max отклоняется с предупреждением, значения не подменяются", ItemFilters.Problem(ItemFilterKind.ItemLevel, 85, 80));
        log.Check("H", ItemFilters.Problem(ItemFilterKind.ItemLevel, 0, null) is not null && ItemFilters.Problem(ItemFilterKind.ItemLevel, 1, 100) is null &&
                       ItemFilters.Problem(ItemFilterKind.RequiredLevel, 0, 101) is not null && ItemFilters.Problem(ItemFilterKind.Quality, -1, null) is not null &&
                       ItemFilters.Problem(ItemFilterKind.Quality, 45, 48) is null,
            "Допустимые диапазоны: ilvl 1–100, требуемый уровень и качество 0–100");

        // I, J — the item stays itself.
        var itemKey = storm.Item.SemanticKey();
        var j = s.Clone();
        ItemFilters.Set(j, ItemFilterKind.Quality, true, 40, null);
        ItemFilters.Set(j, ItemFilterKind.ItemLevel, true, 82, null);
        ItemFilters.Set(j, ItemFilterKind.RequiredLevel, true, null, 40);
        ItemFilters.SetRarity(j, true, "magic");
        _ = Query(j);
        log.Check("I", storm.Item.SemanticKey() == itemKey && storm.Item is { ItemLevel: 80, RequiredLevel: 60, Quality: 20, Rarity: ItemRarity.Rare },
            "Условия поиска не меняют уровень, требуемый уровень, качество и редкость предмета");
        double? Value(string id) => j.Rows.FirstOrDefault(r => r.TradeId == id)?.Value;
        log.Check("J", Value("explicit.stat_3962278098") == 36 && Value("pseudo.pseudo_total_lightning_resistance") == 52 &&
                       Value("pseudo.pseudo_total_elemental_resistance") == 78 && j.Rows.First(r => r.InfoOnly).Value == 24,
            "Поиск качества 40% не пересчитывает предмет: огонь 36, молния 52, стихии 78, редкость 24");

        // K — one model, one builder.
        var left = Prepare(text);
        var right = Prepare(text);
        foreach (var state in new[] { left.State, right.State })
        {
            ItemFilters.Set(state, ItemFilterKind.ItemLevel, true, 80, 85);
            ItemFilters.Set(state, ItemFilterKind.Quality, true, 20, null);
        }
        log.Check("K", Query(left.State, left.Item).Json == Query(right.State, right.Item).Json, "Одинаковые условия — одинаковый запрос");

        // L — hash and cache.
        var baseHash = Query(s).Hash;
        string With(Action<PriceQueryState> change)
        {
            var state = s.Clone();
            change(state);
            return Query(state).Hash;
        }
        var hashes = new[]
        {
            baseHash, With(x => ItemFilters.Set(x, ItemFilterKind.ItemLevel, true, 80, null)), With(x => ItemFilters.Set(x, ItemFilterKind.ItemLevel, true, 80, 85)),
            With(x => ItemFilters.Set(x, ItemFilterKind.RequiredLevel, true, null, 60)), With(x => ItemFilters.Set(x, ItemFilterKind.Quality, true, 20, null)),
            With(x => ItemFilters.SetRarity(x, true, "magic")), With(x => ItemFilters.SetRarity(x, false, "rare"))
        };
        log.Check("L", hashes.Distinct().Count() == hashes.Length, "Каждое активное условие меняет хеш запроса");
        log.Check("L", With(x => ItemFilters.Set(x, ItemFilterKind.ItemLevel, false, 5, 6)) == baseHash, "Правка выключенного условия запрос не меняет");
        var provider = new EvaluateTests.FakeProvider(() => EvaluateTests.Found(EvaluateTests.RealListing(repo)));
        var service = new SmartPriceService(provider, (_, _) => Task.FromResult(EvaluateTests.Rates()));
        await service.CheckAsync(storm.Item, s, schema, "Forbidden Rites", CancellationToken.None);
        await service.CheckAsync(storm.Item, d, schema, "Forbidden Rites", CancellationToken.None);
        var repeated = await service.CheckAsync(storm.Item, s, schema, "Forbidden Rites", CancellationToken.None);
        log.Check("L", provider.Calls == 2 && repeated.FromCache && !repeated.Query.Json.Contains("req_filters"), "Кэш различает условия");

        // Profiles (spec section 11).
        var exact = Prepare(text, PriceProfile.Exact).State;
        var craft = Prepare(text, PriceProfile.CraftingBase).State;
        var broad = Prepare(text, PriceProfile.Broad).State;
        log.Check("P", exact.ItemLevel is { Enabled: true, Min: 80, Max: null } && !exact.RequiredLevel.Enabled && !exact.Quality.Enabled &&
                       craft is { Rarity.Option: "nonunique", ItemLevel.Enabled: true } && !broad.ItemLevel.Enabled,
            "Точный и База включают ilvl от предмета, База ищет не уникальные; Широкий уровни не включает");
        var kept = s.Clone();
        ItemFilters.Set(kept, ItemFilterKind.ItemLevel, true, 75, 85);
        PriceRowBuilder.ApplyProfile(kept, storm.Item, PriceProfile.Exact);
        var survived = kept.ItemLevel is { Enabled: true, Min: 75, Max: 85 };
        PriceRowBuilder.ApplyProfile(kept, storm.Item, PriceProfile.Broad);
        log.Check("P", survived && kept.ItemLevel is { Min: 75, Max: 85 } && ItemFilters.AnyManual(kept),
            "Введённые вручную условия сохраняются при смене режима и не расширяются «Широким»");
        PriceRowBuilder.RestoreAuto(kept, storm.Item);
        log.Check("P", !ItemFilters.AnyManual(kept) && kept.ItemLevel is { Enabled: false, Min: 80, Max: null }, "«Восстановить значения предмета» возвращает настройки режима");
        var next = Prepare(PriceCheckerTests.StrongRing).State;
        log.Check("P", next.ItemLevel is { Min: 79 } && !ItemFilters.AnyManual(next), "Новый предмет получает свои значения, а не прежние");

        // Rarity combinations are warned about, nothing is removed.
        var normal = s.Clone();
        EvaluateTests.SelectScreenshotRows(storm.Item, normal);
        ItemFilters.SetRarity(normal, true, "normal");
        var normalQuery = Query(normal);
        ItemFilters.SetRarity(normal, true, "magic");
        var magicQuery = Query(normal);
        log.Check("W", normalQuery.Notes.Any(n => n.Contains("обычных предметов")) && magicQuery.Notes.Any(n => n.Contains("волшебного")) && normal.Active.Count() == 3,
            "Несовместимая редкость: предупреждение, выбранные свойства остаются", string.Join(" | ", magicQuery.Notes));
        var unique = Prepare("""
            Item Class: Wands
            Rarity: Unique
            Adonia's Ego
            Siphoning Wand
            --------
            Item Level: 82
            --------
            +139(100-150) to maximum Mana
            """);
        var byName = Query(unique.State, unique.Item);
        ItemFilters.SetRarity(unique.State, false, "unique");
        var anyUnique = Query(unique.State, unique.Item);
        ItemFilters.SetRarity(unique.State, true, "rare");
        var asRare = Query(unique.State, unique.Item);
        log.Check("W", byName.Json.Contains("Adonia") && anyUnique.Json.Contains("Adonia") && !asRare.Json.Contains("Adonia") &&
                       asRare.Notes.Any(n => n.Contains("название уникального")), "Уникальный предмет: имя убирается только при другой редкости, с пометкой", asRare.Json);

        // Suggestions offer to drop a narrow header condition.
        var narrow = s.Clone();
        ItemFilters.Set(narrow, ItemFilterKind.ItemLevel, true, 99, null);
        ItemFilters.Set(narrow, ItemFilterKind.RequiredLevel, true, null, 1);
        ItemFilters.Set(narrow, ItemFilterKind.Quality, true, 90, null);
        var none = await new SmartPriceService(new EvaluateTests.FakeProvider(() => new MarketSearchResult()), (_, _) => Task.FromResult(EvaluateTests.Rates()))
            .CheckAsync(storm.Item, narrow, schema, "Forbidden Rites", CancellationToken.None);
        var labels = none.Suggestions.Select(x => x.Label).ToList();
        var widened = none.Suggestions.First(x => x.Label == "Без требуемого уровня").Apply(none.State);
        log.Check("O", labels.Contains("Без уровня предмета") && labels.Contains("Без требуемого уровня") && labels.Contains("Без качества") &&
                       !widened.RequiredLevel.Enabled && none.State.RequiredLevel.Enabled && widened.ItemLevel.Enabled,
            "Варианты расширения снимают одно условие и не трогают остальные", string.Join(", ", labels));

        // Requirements of a listing.
        var listing = EvaluateTests.RealListing(repo);
        listing.Item!.Requirements = JsonDocument.Parse("""[{"name":"Level","values":[["60",0]],"displayMode":0,"type":62}]""").RootElement.Clone();
        log.Check("R", ListingReader.From(listing, EvaluateTests.Rates()).RequiredLevel == 60, "Требуемый уровень объявления читается");

        // Query trace names the header filters.
        var trace = QueryTrace.Build(storm.Item, d, Query(d), "Forbidden Rites", null);
        log.Check("T", trace.Contains("требуемый уровень — до 60") && trace.Contains("уровень предмета — выключен") && trace.Contains("Требуемый уровень: до 60"),
            "Диагностика называет условия по предмету");

        // Q — the same default searches as 2.16.0.
        var golden = JsonSerializer.Deserialize<SortedDictionary<string, string>>(
            File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Queries", "default-queries-2.16.json")))!;
        var now = QueryGolden.Capture(repo);
        var different = golden.Where(p => !now.TryGetValue(p.Key, out var q) || q != p.Value).Select(p => p.Key).ToList();
        log.Check("Q", golden.Count == now.Count && different.Count == 0, $"Запросы по умолчанию совпадают с 2.16.0 байт в байт ({golden.Count} запросов)",
            different.Count == 0 ? null : string.Join(", ", different));

        // Example queries for the report.
        var example = s.Clone();
        EvaluateTests.SelectScreenshotRows(storm.Item, example);
        ItemFilters.Set(example, ItemFilterKind.ItemLevel, true, 80, 85);
        ItemFilters.Set(example, ItemFilterKind.RequiredLevel, true, null, 60);
        ItemFilters.Set(example, ItemFilterKind.Quality, true, 20, null);
        File.WriteAllText(Path.Combine(output, "query-with-item-filters.json"),
            Query(example).Body.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        log.Text.AppendLine($"TOTAL {log.Passed} passed, {log.Failed} failed");
        File.WriteAllText(Path.Combine(output, "refine-tests.txt"), log.Text.ToString());
        Console.Write(log.Text.ToString());
        return log.Failed == 0 ? 0 : 1;
    }
}
