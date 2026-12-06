using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;

/// <summary>
/// Control tests of the 2.16 correction (catalyst quality, trade query parity, results processing, cache). They run
/// offline on the reconstructed Storm Circle fixtures, the saved trade catalogues and one real listing saved from the
/// public search. Tests S–X (the overlay itself) are in <see cref="EvaluateUiTests"/>.
/// </summary>
internal static class EvaluateTests
{
    private const string Fire = "explicit.stat_3962278098";
    private const string Mana = "explicit.stat_1050105434";
    private const string Physical = "explicit.stat_3032590688";
    private const string AllElemental = "explicit.stat_2901986750";
    private const string Lightning = "explicit.stat_1671376347";
    private const string Rarity = "explicit.stat_3917489142";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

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

    internal static string Fixture(string repo, string name) => File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Items", name));

    internal static TradeFetchEntry RealListing(string repo) => JsonSerializer.Deserialize<TradeFetchRoot>(
        File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Trade", "fetch-fire-ring.json")), Json)!.Result[0];

    internal static CurrencySnapshot Rates() => new()
    {
        League = "Forbidden Rites",
        DivineById = new(StringComparer.OrdinalIgnoreCase) { ["divine"] = 1, ["exalted"] = 1 / 400.0, ["chaos"] = 1 / 8.0 }
    };

    private static (PriceItem Item, PriceQueryState State, TradeQuery Query) Prepare(string text, TradeSchema schema, ITierResolver? tiers = null,
        PriceProfile profile = PriceProfile.Quick)
    {
        var item = PriceItemParser.Parse(text);
        var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, tiers, out _) };
        PriceRowBuilder.ApplyProfile(state, item, profile);
        return (item, state, TradeQueryBuilder.Build(item, state, schema));
    }

    /// <summary>The three properties both programs had selected in the user's screenshots.</summary>
    internal static void SelectScreenshotRows(PriceItem item, PriceQueryState state)
    {
        foreach (var row in state.Rows) PriceRowBuilder.SetEnabled(state, row, row.TradeId is Fire or Mana or Physical && row.Kind == FilterKind.Stat);
    }

    private static JsonNode? FilterOf(TradeQuery q, string id) => q.Body["query"]!["stats"]!.AsArray()
        .SelectMany(g => g!["filters"]!.AsArray()).FirstOrDefault(f => (string?)f!["id"] == id);

    private static double Number(JsonNode node) => double.Parse(node.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private static double? MinOf(TradeQuery q, string id) => FilterOf(q, id)?["value"]?["min"] is { } v ? Number(v) : null;

    internal static async Task<int> Run(string repo, string output)
    {
        Directory.CreateDirectory(output);
        var log = new Log();
        var schema = PriceCheckerTests.LoadSchema(repo);
        var craftFile = Path.Combine(repo, "hub", "site", "craft-rules-v1.json");
        var tiers = new ExileCore.App.Services.CraftTierResolver(JsonSerializer.Deserialize<ExileCore.App.Hub.CraftData>(File.ReadAllText(craftFile), Json)!);

        var advancedText = Fixture(repo, "storm-circle-advanced.reconstructed.txt");
        var plainText = Fixture(repo, "storm-circle-plain.reconstructed.txt");
        var storm = Prepare(advancedText, schema, tiers);
        var plain = Prepare(plainText, schema, tiers);
        FilterRow Row((PriceItem Item, PriceQueryState State, TradeQuery Query) p, string id) => p.State.Rows.First(r => r.TradeId == id);

        log.Check("0", storm.Item.Quality == 20 && storm.Item.CatalystKind == "fire" && storm.Item.Mods.Count == 7 &&
                       storm.State.Rows.All(r => !r.ItemText.Contains("Quality", StringComparison.Ordinal)),
            "Строка качества — качество и его тип, а не модификатор", $"quality {storm.Item.Quality} {storm.Item.QualityKind} → {storm.Item.CatalystKind}, mods {storm.Item.Mods.Count}");
        log.Check("0", storm.State.Rows.All(r => r.Resolved || r.InfoOnly), "Все строки предмета сопоставлены с фильтрами",
            string.Join(", ", storm.State.Rows.Where(r => !r.Resolved).Select(r => r.ItemText)));

        // A / B / C — catalyst quality by the header's increase.
        var fire = Row(storm, Fire);
        log.Check("A", fire is { BaseValue: 30, Value: 36, QualityApplied: 20 } && fire.ShownText.StartsWith("36%", StringComparison.Ordinal),
            "Огонь 30 с качеством огня 20% → 36", $"base {fire.BaseValue}, effective {fire.Value}, «{fire.ShownText}»");
        var all = Row(storm, AllElemental);
        log.Check("B", all is { BaseValue: 11, Value: 13 }, "Все сопротивления 11 → 13 (13.2 округлено вниз)", $"{all.BaseValue} → {all.Value}");
        var mana = Row(storm, Mana);
        var phys = Row(storm, Physical);
        log.Check("C", mana is { Value: 169, BaseValue: 169, QualityApplied: 0 } && phys.Value == 23 && Row(storm, Lightning).Value == 39 &&
                       storm.State.Rows.Where(r => r.TradeId == Rarity).All(r => r.Value == 16),
            "Мана, физ. урон, молния и редкость не меняются от качества огня", $"mana {mana.Value}, phys {phys.Value}");

        // D — never applied twice.
        var plainFire = Row(plain, Fire);
        log.Check("D", plainFire is { Value: 36, QualityApplied: 0 } && Row(plain, AllElemental).Value == 13,
            "Обычное описание: 36 остаётся 36, а не 43", $"{plainFire.Value}");
        var already = PriceItemParser.Parse(advancedText.Replace("30(27-30)% increased Fire Damage", "36(27-30)% increased Fire Damage"));
        var alreadyLine = already.Mods.SelectMany(m => m.Lines).First(l => l.Text.Contains("Fire Damage"));
        log.Check("D", alreadyLine.Effective[0] == 36 && alreadyLine.ValueNote is not null,
            "Значение выше диапазона ролла не увеличивается второй раз", $"{alreadyLine.Effective[0]} «{alreadyLine.ValueNote}»");
        var noMarker = PriceItemParser.Parse(advancedText.Replace(" — 20% Increased }", " }"));
        var byTag = noMarker.Mods.SelectMany(m => m.Lines).First(l => l.Text.Contains("Fire Damage"));
        var untagged = noMarker.Mods.SelectMany(m => m.Lines).First(l => l.Text.Contains("maximum Mana"));
        log.Check("D", byTag.Effective[0] == 36 && byTag.Origin == ValueOrigin.CatalystTag && byTag.ValueNote is not null && untagged.Effective[0] == 169,
            "Без пометки в заголовке — по тегам и только в пределах базового диапазона, с отметкой неопределённости", byTag.ValueNote);
        var plainNoRange = PriceItemParser.Parse(advancedText.Replace(" — 20% Increased }", " }").Replace("30(27-30)%", "36%"));
        log.Check("D", plainNoRange.Mods.SelectMany(m => m.Lines).First(l => l.Text.Contains("Fire Damage")).Effective[0] == 36,
            "Без диапазона и пометки значение не меняется");
        var unscalable = PriceItemParser.Parse(advancedText.Replace("30(27-30)% increased Fire Damage", "30(27-30)% increased Fire Damage — Unscalable Value"));
        log.Check("D", unscalable.Mods.SelectMany(m => m.Lines).First(l => l.Text.Contains("Fire Damage")) is { Origin: ValueOrigin.Unscalable } u && u.Effective[0] == 30,
            "Помеченное игрой неизменяемое значение не увеличивается");
        log.Check("D", fire.Tier is { Min: <= 30, Max: >= 30 } || fire.Tier is null, "Тир определяется по базовому значению 30, а не по 36", $"{fire.Tier}");
        log.Check("D", fire.RollRange is { Min: 27, Max: 30 } && fire.RollQuality == 1, "Ролл 30 из 27–30 — 100%, качество его не завышает", $"{fire.RollRange} {fire.RollQuality}");
        log.Check("D", plain.State.Rows.Where(r => r.Kind == FilterKind.Stat && r.Source != ModSource.Implicit).All(r => r.Tier is null) &&
                       plain.Item.Notes.Count > 0, "Обычное описание с катализатором: тиры по усиленным значениям не приписываются");
        log.Check("D", CatalystQuality.Boost(30, 20) == 36 && CatalystQuality.Boost(11, 20) == 13 && CatalystQuality.Boost(-11, 20) == -13 &&
                       Math.Abs(CatalystQuality.Boost(1.5, 20) - 1.8) < 1e-9 && CatalystQuality.Boost(19, 20) == 22,
            "Округление вниз к нулю; дробные значения — до сотых");
        log.Check("D", CatalystQuality.KindOf("Fire Modifiers") == "fire" && CatalystQuality.KindOf("Mana Modifiers") == "mana" &&
                       CatalystQuality.KindOf("Armour, Evasion and Energy Shield Modifiers") == "defences" && CatalystQuality.KindOf("Attribute Modifiers") == "attribute" &&
                       CatalystQuality.KindOf("Attack Modifiers") == "attack" && CatalystQuality.KindOf("свойства молнии") == "lightning" &&
                       CatalystQuality.KindOf("Minion Modifiers") == "minion" && CatalystQuality.KindOf("Caster Modifiers") == "caster" &&
                       CatalystQuality.KindOf("Speed Modifiers") == "speed" && CatalystQuality.KindOf("Chaos Modifiers") == "chaos" &&
                       CatalystQuality.KindOf("Cold Modifiers") == "cold" && CatalystQuality.KindOf("Physical Modifiers") == "physical" &&
                       CatalystQuality.KindOf("Life Modifiers") == "life" && CatalystQuality.KindOf("something else") is null,
            "Все 13 видов качества катализаторов распознаются");
        log.Check("D", CatalystQuality.Applies("fire", ["Damage", "Elemental", "Fire"]) && CatalystQuality.Applies("fire", ["Урон", "Огонь"]) &&
                       !CatalystQuality.Applies("fire", ["Elemental", "Lightning"]) && !CatalystQuality.Applies("mana", ["Life"]),
            "Применимость качества — по тегам модификатора");

        // E — pseudo totals from effective values.
        double? Pseudo(string id) => storm.State.Rows.FirstOrDefault(r => r.TradeId == id)?.Value;
        var info = storm.State.Rows.FirstOrDefault(r => r.InfoOnly);
        log.Check("E", Pseudo("pseudo.pseudo_total_lightning_resistance") == 52 && Pseudo("pseudo.pseudo_total_elemental_resistance") == 78,
            "Молния 52, стихии 78", $"{Pseudo("pseudo.pseudo_total_lightning_resistance")} / {Pseudo("pseudo.pseudo_total_elemental_resistance")}");
        log.Check("E", info is { Value: 24, TradeId: "" } && !info.Selectable, "Редкость 8 + 16 = 24 — информация без выдуманного фильтра", info?.ShownText);
        info!.Enabled = true;
        log.Check("E", TradeQueryBuilder.Build(storm.Item, storm.State, schema).Json == storm.Query.Json, "Информационная сумма в запрос не попадает");
        info.Enabled = false;
        var redundant = storm.State.Clone();
        foreach (var row in redundant.Rows.Where(r => r.TradeId is "pseudo.pseudo_total_elemental_resistance" or Lightning)) row.Enabled = true;
        log.Check("E", PriceRowBuilder.Redundant(redundant).Any(r => r.Total.TradeId == "pseudo.pseudo_total_elemental_resistance" && r.Parts.Any(p => p.TradeId == Lightning)),
            "Сумма и входящая в неё строка отмечаются как повтор");

        // Affixes (spec section 7).
        var affixes = storm.Item.Affixes();
        log.Check("7", affixes is { Prefixes: 3, Suffixes: 3, Crafted: 0 } && !storm.State.Rows.Any(r => r.Key.StartsWith("o:")),
            "3 префикса и 3 суффикса — свободных мест нет", $"{affixes}");
        var craftedText = advancedText.Replace("{ Suffix Modifier \"of Plunder\" (Tier: 1) }", "{ Crafted Suffix Modifier \"of Plunder\" (Tier: 1) }");
        var crafted = Prepare(craftedText, schema);
        var craftedRow = crafted.State.Rows.First(r => r.TradeId == Rarity && r.Source == ModSource.Crafted);
        log.Check("7", crafted.Item.Affixes() is { Suffixes: 3, Crafted: 1 } && !crafted.State.Rows.Any(r => r.Key.StartsWith("o:")),
            "Ремесленный суффикс занимает суффикс и не даёт «свободное место»", $"{crafted.Item.Affixes()}");
        log.Check("7", craftedRow.TradeId.StartsWith("explicit.", StringComparison.Ordinal), "Ремесленное свойство ищется фильтром явных (площадка находит любое происхождение)", craftedRow.TradeId);
        var unknownAffix = PriceItemParser.Parse(advancedText.Replace("{ Suffix Modifier \"of Plunder\" (Tier: 1) }", "{ Crafted Modifier }"));
        log.Check("7", unknownAffix.Affixes() is null && !PriceRowBuilder.Build(unknownAffix, schema, null, out _).Any(r => r.Key.StartsWith("o:")),
            "Неясный вид модификатора — свободные места не показываются");
        log.Check("7", plain.Item.Affixes() is null, "Обычное описание — число аффиксов не определяется");
        var jewel = Prepare("Item Class: Jewels\nRarity: Rare\nX\nRuby\n--------\n{ Prefix Modifier \"a\" (Tier: 1) }\n10(5-15)% increased Fire Damage\n{ Suffix Modifier \"b\" (Tier: 1) }\n+10(5-15) to maximum Mana", schema);
        log.Check("7", jewel.State.Rows.Where(r => r.Key.StartsWith("o:")).Select(r => r.Value).SequenceEqual([1d, 1d]),
            "Редкий самоцвет: максимум 2 префикса и 2 суффикса");

        // F — ids of the three chosen properties.
        var chosen = storm.State.Clone();
        SelectScreenshotRows(storm.Item, chosen);
        var query = TradeQueryBuilder.Build(storm.Item, chosen, schema);
        var ids = query.Body["query"]!["stats"]![0]!["filters"]!.AsArray().Select(f => (string)f!["id"]!).ToList();
        log.Check("F", ids.Order().SequenceEqual(new[] { Fire, Mana, Physical }.Order()), "В запросе ровно три выбранных фильтра", string.Join(", ", ids));
        log.Check("F", schema.ById(Fire)!.TextEn == "#% increased Fire Damage" && schema.ById(Mana)!.TextEn.EndsWith("to maximum Mana", StringComparison.Ordinal) &&
                       schema.ById(Physical)!.TextEn == "Adds # to # Physical Damage to Attacks" && !schema.ById(Physical)!.IsLocal,
            "Глобальные фильтры: урон от огня, мана, физ. урон к атакам (не локальный урон оружия)");
        log.Check("F", MinOf(query, Fire) == 36 && MinOf(query, Mana) == 169 && MinOf(query, Physical) == 23,
            "Значения запроса: 36 / 169 / 23, как в PoE Overlay II", query.Json);
        log.Check("F", (string?)query.Body["query"]!["status"]!["option"] == "securable" && !query.Json.Contains("\"name\"") && !query.Json.Contains("\"lvl\""),
            "Мгновенная покупка по умолчанию; имя редкого предмета и требуемый уровень не ограничивают поиск");
        var broken = new[] { "trade_filters", "online" };
        log.Check("F", broken.All(x => !query.Json.Contains(x)), "Скрытых ограничений по возрасту, цене и «только в сети» нет");
        File.WriteAllText(Path.Combine(output, "query-storm-circle.json"), query.Json);

        // G — "# to #" semantics.
        var listing = ListingReader.From(RealListing(repo), Rates());
        log.Check("G", phys.Value == 23 && MinOf(query, Physical) == 23 && FilterOf(query, Physical)!["value"]!["max"] is null,
            "15–31 → один порог по среднему 23, а не min 15 / max 31");
        log.Check("G", PriceEstimator.ValueOf(listing, Physical) == 24, "Объявление «Adds 16 to 32» читается как 24", $"{PriceEstimator.ValueOf(listing, Physical)}");
        log.Check("G", PriceEstimator.ValueOf(listing, Fire) == 36 && listing.Quality == 20 && listing.QualityName == "Quality (Fire Modifiers)",
            "Реальное объявление: урон от огня 36 при базовом диапазоне 27–30 — площадка сравнивает итоговые значения", $"{PriceEstimator.ValueOf(listing, Fire)} {listing.QualityName}");
        log.Check("G", PriceEstimator.ValueOf(listing, Rarity) == 16 && listing.Details.Any(d => d.Domain == "crafted"),
            "Ремесленная редкость объявления учитывается в явном фильтре");

        // H — the same settings give the same query (the two windows share one session; see EvaluateUI).
        var again = Prepare(advancedText, schema, tiers);
        SelectScreenshotRows(again.Item, again.State);
        log.Check("H", TradeQueryBuilder.Build(again.Item, again.State, schema).Json == query.Json, "Одинаковые настройки — одинаковый запрос");

        // I — a looser query never loses a listing the stricter one keeps (fixed data set).
        var broad = chosen.Clone();
        PriceRowBuilder.ApplyProfile(broad, storm.Item, PriceProfile.Broad);
        var broadQuery = TradeQueryBuilder.Build(storm.Item, broad, schema);
        var random = new Random(7);
        var data = Enumerable.Range(0, 2000).Select(i => new Dictionary<string, double>
        {
            [Fire] = random.Next(20, 41), [Mana] = random.Next(120, 185), [Physical] = random.Next(15, 30)
        }).Append(new() { [Fire] = 36, [Mana] = 172, [Physical] = 24 }).ToList();
        bool Matches(TradeQuery q, Dictionary<string, double> item) => q.Body["query"]!["stats"]![0]!["filters"]!.AsArray().All(f =>
            item.TryGetValue((string)f!["id"]!, out var v) && (f["value"]?["min"] is not { } min || v >= Number(min)) &&
            (f["value"]?["max"] is not { } max || v <= Number(max)));
        var strict = data.Where(d => Matches(query, d)).ToList();
        var loose = data.Where(d => Matches(broadQuery, d)).ToList();
        log.Check("I", MinOf(broadQuery, Fire) == 32 && MinOf(broadQuery, Mana) == 152 && MinOf(broadQuery, Physical) == 20,
            "Широкий −10%: 32 / 152 / 20", broadQuery.Json);
        log.Check("I", strict.All(loose.Contains) && loose.Count > strict.Count, $"Всё найденное строгим запросом есть в широком ({strict.Count} ⊆ {loose.Count})");
        var old = PriceQueryStateOf(storm.Item, chosen, schema, Fire, 27, Mana, 152, Physical, 20);
        log.Check("I", Matches(old, data[^1]) && Matches(query, data[^1]) && (string?)old.Body["query"]!["status"]!["option"] == "securable",
            "Объявление из сравнения (36 / 172 / 24) проходит и прежние пороги 27 / 152 / 20: числа не были причиной нуля");

        // J — instant buyout listings are processed.
        var fake = new FakeProvider(() => Found(RealListing(repo)));
        var service = new SmartPriceService(fake, (_, _) => Task.FromResult(Rates()));
        var one = await service.CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        log.Check("J", one.Status == PriceRunStatus.Ok && one.Listings.Count == 1 && one.Listings[0].PriceType == "~b/o" && fake.LastQuery!.Contains("securable"),
            "Лот выкупа (~b/o) разобран и учтён", $"{one.Status} {one.Listings.Count}");

        // K — an old listing is not dropped for its age.
        var aged = RealListing(repo);
        aged.Listing!.Indexed = DateTimeOffset.UtcNow.AddDays(-90);
        var agedResult = await new SmartPriceService(new FakeProvider(() => Found(aged)), (_, _) => Task.FromResult(Rates()))
            .CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        log.Check("K", agedResult.Estimate.Used == 1 && !agedResult.Listings[0].Excluded && !agedResult.Query.Json.Contains("indexed"),
            "«Любое время»: объявление трёхмесячной давности учтено", string.Join(" ", agedResult.Estimate.Reasons));
        var week = chosen.Clone();
        week.ListedWithin = "1week";
        week.PriceCurrency = "exalted";
        var filtered = TradeQueryBuilder.Build(storm.Item, week, schema);
        log.Check("K", filtered.Json.Contains("\"trade_filters\":{\"filters\":{\"indexed\":{\"option\":\"1week\"},\"price\":{\"option\":\"exalted\"}}}"),
            "Срок и валюта попадают в запрос только по выбору", filtered.Json);

        // L — a single listing is shown.
        log.Check("L", one.Pipeline is { ReportedTotal: 1, Fetched: 1, Parsed: 1, Used: 1, Displayed: 1 } && one.Estimate.Market == 15 &&
                       one.Estimate.Reliability == Reliability.Low,
            "Один лот: показан с его ценой 15 divine и низкой надёжностью", string.Join("; ", one.Pipeline.Lines()));

        // M — a switched-off row is not sent.
        var two = chosen.Clone();
        PriceRowBuilder.SetEnabled(two, two.Rows.First(r => r.TradeId == Mana), false);
        log.Check("M", FilterOf(TradeQueryBuilder.Build(storm.Item, two, schema), Mana) is null && two.Active.Count() == 2, "Отключённое свойство не в запросе");

        // N — errors are not "no results".
        async Task<SmartPriceResult> Failing(int status) => await new SmartPriceService(
                new FakeProvider(() => throw new TradeApiException("ошибка " + status, status, null, status == 429 ? TimeSpan.FromSeconds(60) : null)),
                (_, _) => Task.FromResult(Rates())).CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        var invalid = await Failing(400);
        log.Check("N", invalid.Status == PriceRunStatus.InvalidQuery && invalid.Message!.Contains("400") && !invalid.Pipeline.ResponseReceived,
            "Ошибка 400 — «запрос отклонён», а не «ничего не найдено»", $"{invalid.Status}");
        log.Check("N", (await Failing(429)).Status == PriceRunStatus.RateLimited && (await Failing(401)).Status == PriceRunStatus.AuthRequired &&
                       (await Failing(403)).Status == PriceRunStatus.ProviderUnavailable && (await Failing(0)).Status == PriceRunStatus.ProviderUnavailable,
            "429 / 401 / 403 / нет связи различаются");
        async Task<SmartPriceResult> With(Func<MarketSearchResult> answer) => await new SmartPriceService(new FakeProvider(answer), (_, _) => Task.FromResult(Rates()))
            .CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        var none = await With(() => new MarketSearchResult { Total = 0 });
        var lost = await With(() => new MarketSearchResult { Total = 12, IdsReturned = 12, Requested = 12, FetchError = new TradeApiException("сбой", 500) });
        var unpriced = RealListing(repo);
        unpriced.Listing!.Price = null;
        var priceless = await With(() => Found(unpriced));
        var unknownCurrency = RealListing(repo);
        unknownCurrency.Listing!.Price = new TradePrice { Type = "~b/o", Amount = 3, Currency = "mystery-orb" };
        var rejected = await With(() => Found(unknownCurrency));
        log.Check("N", none.Status == PriceRunStatus.NoListings && lost.Status == PriceRunStatus.FetchFailed && priceless.Status == PriceRunStatus.AllRejected &&
                       priceless.Pipeline.PriceUnavailable == 1 && rejected.Status == PriceRunStatus.AllRejected && rejected.Listings.Count == 1 &&
                       rejected.Pipeline.RejectedLocally.ContainsKey("нет курса валюты"),
            "Нет аналогов / не загружено / без цены / неизвестная валюта — разные исходы",
            $"{none.Status}, {lost.Status}, {priceless.Status}, {rejected.Status}");
        var partial = await With(() => new MarketSearchResult { Total = 30, Entries = [RealListing(repo)], IdsReturned = 30, Requested = 20, FetchError = new TradeApiException("лимит", 429) });
        log.Check("N", partial.Status == PriceRunStatus.Ok && partial.Message!.Contains("часть"), "Загруженные лоты сохраняются при частичной ошибке");

        // O — cache keys and refresh.
        var key = service.CacheKey("Forbidden Rites", storm.Item, query, schema);
        var changed = chosen.Clone();
        PriceRowBuilder.SetBounds(changed, changed.Rows.First(r => r.TradeId == Fire), 30, null);
        var listingChanged = chosen.Clone();
        listingChanged.Listing = ListingMode.InPersonOnline;
        var otherQuality = Prepare(advancedText.Replace("+20% (augmented)", "+10% (augmented)").Replace("— 20% Increased }", "— 10% Increased }"), schema, tiers);
        SelectScreenshotRows(otherQuality.Item, otherQuality.State);
        var keys = new[]
        {
            key, service.CacheKey("Standard", storm.Item, query, schema),
            service.CacheKey("Forbidden Rites", storm.Item, TradeQueryBuilder.Build(storm.Item, changed, schema), schema),
            service.CacheKey("Forbidden Rites", storm.Item, TradeQueryBuilder.Build(storm.Item, listingChanged, schema), schema),
            service.CacheKey("Forbidden Rites", otherQuality.Item, TradeQueryBuilder.Build(otherQuality.Item, otherQuality.State, schema), schema),
            service.CacheKey("Forbidden Rites", plain.Item, query, schema)
        };
        log.Check("O", keys.Distinct().Count() == keys.Length, "Лига, значения, тип торговли, качество и текст предмета меняют ключ кэша");
        var calls = fake.Calls;
        var cached = await service.CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        var refreshed = await service.CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None, bypassCache: true);
        log.Check("O", cached.FromCache && fake.Calls == calls + 1 && !refreshed.FromCache, "Повтор — из кэша; «Обновить» делает новый запрос");
        var empty = new FakeProvider(() => new MarketSearchResult { Total = 0 });
        var emptyService = new SmartPriceService(empty, (_, _) => Task.FromResult(Rates())) { EmptyCacheTtl = TimeSpan.Zero };
        await emptyService.CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        await emptyService.CheckAsync(storm.Item, chosen, schema, "Forbidden Rites", CancellationToken.None);
        log.Check("O", empty.Calls == 2, "Пустой ответ не кэшируется навсегда (отдельный короткий срок)");

        // Q — profiles keep the choice.
        var profiles = storm.State.Clone();
        SelectScreenshotRows(storm.Item, profiles);
        var selected = profiles.Active.Select(r => r.Key).ToList();
        PriceRowBuilder.ApplyProfile(profiles, storm.Item, PriceProfile.Broad);
        var kept = profiles.Active.Select(r => r.Key).SequenceEqual(selected);
        var widened = profiles.Rows.First(r => r.TradeId == Fire).Min;
        PriceRowBuilder.ApplyProfile(profiles, storm.Item, PriceProfile.Quick);
        log.Check("Q", kept && widened == 32 && profiles.Rows.First(r => r.TradeId == Fire).Min == 36 && profiles.Active.Select(r => r.Key).SequenceEqual(selected),
            "Широкий сохраняет выбор и меняет границы; быстрый возвращает 36");
        PriceRowBuilder.SetBounds(profiles, profiles.Rows.First(r => r.TradeId == Mana), 160, 175);
        PriceRowBuilder.ApplyProfile(profiles, storm.Item, PriceProfile.Broad);
        var manualMana = profiles.Rows.First(r => r.TradeId == Mana);
        log.Check("Q", manualMana is { Min: 144, Max: 193 }, "Широкий расширяет и введённые вручную границы", $"{manualMana.Min}–{manualMana.Max}");
        PriceRowBuilder.ApplyProfile(profiles, storm.Item, PriceProfile.Exact);
        PriceRowBuilder.ApplyProfile(profiles, storm.Item, PriceProfile.Quick);
        log.Check("Q", profiles.Active.Select(r => r.Key).SequenceEqual(selected) && profiles.Rows.First(r => r.TradeId == Mana).Min == 160,
            "После «Точного» выбор и ручные числа возвращаются");
        PriceRowBuilder.RestoreAuto(profiles, storm.Item);
        log.Check("Q", profiles.Rows.First(r => r.TradeId == Mana) is { IsManual: false } && profiles.Active.Select(r => r.Key).Order()
            .SequenceEqual(storm.State.Active.Select(r => r.Key).Order()), "«Восстановить автовыбор» возвращает автоматические значения");

        // R — Russian and English.
        var ru = Prepare(Fixture(repo, "storm-circle-advanced-ru.reconstructed.txt"), schema, tiers);
        SelectScreenshotRows(ru.Item, ru.State);
        var ruQuery = TradeQueryBuilder.Build(ru.Item, ru.State, schema);
        log.Check("R", ru.Item is { Language: "ru", Quality: 20, CatalystKind: "fire" } && ru.Item.Affixes() is { Prefixes: 3, Suffixes: 3 },
            "Русское расширенное описание: качество огня и аффиксы", $"{ru.Item.CatalystKind} {ru.Item.Affixes()}");
        log.Check("R", ruQuery.Json == query.Json, "Русский и английский предмет дают один запрос", ruQuery.Json);
        log.Check("R", ru.State.Rows.Select(r => (r.TradeId, r.Value)).SequenceEqual(storm.State.Rows.Select(r => (r.TradeId, r.Value))),
            "Одинаковые строки и значения, включая суммы", string.Join(", ", ru.State.Rows.Select(r => $"{r.TradeId}={r.Value}")));

        // Query trace (spec section 8).
        var trace = QueryTrace.Build(storm.Item, chosen, query, "Forbidden Rites", one, "2.16.0", "тест");
        var needed = new[]
        {
            "Лига: Forbidden Rites", "Realm: poe2", "Редкость", "Тип торговли: Мгновенная покупка", "Время размещения: Любое время", "Валюта цены",
            "Качество: 20%", "Осквернён", "гнёзда", "требуемый уровень: 60", "Отключённые строки", query.Hash, "Провайдер", "Найдено по данным площадки: 1",
            "Отклонено локальными правилами", Fire, "min 36", "в тексте 30, качество +20%"
        };
        log.Check("8", needed.All(trace.Contains), "Диагностика содержит все условия, отключённые строки, запрос и этапы ответа",
            string.Join(", ", needed.Where(n => !trace.Contains(n))));
        log.Check("8", !trace.Contains("POESESSID", StringComparison.OrdinalIgnoreCase) && !trace.Contains("cookie", StringComparison.OrdinalIgnoreCase),
            "Секретов в диагностике нет");
        File.WriteAllText(Path.Combine(output, "storm-circle-trace.txt"), trace);

        // Fetch batches: twenty ids are two requests of ten, not the first ten only.
        var sample = PriceEstimator.SampleIds(Enumerable.Range(0, 91).Select(i => "id" + i).ToList(), 20);
        log.Check("12", sample.Count == 20 && sample.Chunk(TradeClient.FetchBatch).Count() == 2 && sample.Contains("id90"),
            "Выборка из 20 лотов включает дорогой край и загружается двумя запросами по 10");

        // Storm Circle before / after table for the report.
        var table = new StringBuilder("| Свойство | Фильтр | Было (2.15) | Стало |\n|---|---|---|---|\n");
        void Line(string name, string id, string before, Func<FilterRow?, string> after) =>
            table.AppendLine($"| {name} | `{(id.Length > 0 ? id : "—")}` | {before} | {after(storm.State.Rows.FirstOrDefault(r => r.TradeId == id && (id.Length > 0 || r.InfoOnly)))} |");
        string Shown(FilterRow? r) => r is null ? "—" : TradeQueryBuilder.Format(r.Value ?? 0) + (r.QualityApplied != 0 ? $" (база {r.BaseValue} +{r.QualityApplied}%)" : "");
        Line("Урон от огня", Fire, "30", Shown);
        Line("Максимум маны", Mana, "169", Shown);
        Line("Физ. урон к атакам (среднее 15–31)", Physical, "23", Shown);
        Line("Сопротивление молнии", Lightning, "39", Shown);
        Line("Все сопротивления", AllElemental, "11", Shown);
        Line("Сумма сопротивления молнии", "pseudo.pseudo_total_lightning_resistance", "50", Shown);
        Line("Сумма сопротивлений стихиям", "pseudo.pseudo_total_elemental_resistance", "72", Shown);
        Line("Сумма редкости (информация)", "", "не показывалась", Shown);
        File.WriteAllText(Path.Combine(output, "storm-circle-values.md"), table.ToString());

        log.Text.AppendLine($"TOTAL {log.Passed} passed, {log.Failed} failed");
        File.WriteAllText(Path.Combine(output, "evaluate-tests.txt"), log.Text.ToString());
        Console.Write(log.Text.ToString());
        return log.Failed == 0 ? 0 : 1;
    }

    private static TradeQuery PriceQueryStateOf(PriceItem item, PriceQueryState from, TradeSchema schema, string a, double va, string b, double vb, string c, double vc)
    {
        var state = from.Clone();
        foreach (var (id, min) in new[] { (a, va), (b, vb), (c, vc) })
            PriceRowBuilder.SetBounds(state, state.Rows.First(r => r.TradeId == id), min, null);
        return TradeQueryBuilder.Build(item, state, schema);
    }

    internal static MarketSearchResult Found(params TradeFetchEntry[] entries) => new()
    {
        Total = entries.Length, Entries = entries.ToList(), IdsReturned = entries.Length, Requested = entries.Length
    };

    internal sealed class FakeProvider(Func<MarketSearchResult> answer) : IMarketDataProvider
    {
        public int Calls;
        public int Delay;
        public string? LastQuery;
        public string Name => "Тестовые данные (не рынок)";
        public bool IsLive => true;
        public string SearchUrl(string league, JsonObject query) => new TradeClient(live: false).SearchUrl(league, query);

        public async Task<MarketSearchResult> SearchAsync(string league, JsonObject query, int fetchLimit, CancellationToken ct)
        {
            Calls++;
            LastQuery = query.ToJsonString();
            if (Delay > 0) await Task.Delay(Delay, ct);
            return answer();
        }
    }
}
