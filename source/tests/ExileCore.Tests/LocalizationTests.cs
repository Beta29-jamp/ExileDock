using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Localization;
using ExileCore.Core.SmartPrice;

/// <summary>
/// The localization engine. The first part uses synthetic data only (formats, matching, pack safety); the second part
/// needs a language pack built from the installed client and checks real names, terminology and import parity.
/// </summary>
internal static class LocalizationTests
{
    internal static int Run(string repo, string? packFolder, string output)
    {
        Directory.CreateDirectory(output);
        var log = new StringBuilder();
        var passed = 0;
        var failed = 0;
        void Check(string id, bool ok, string what, string? detail = null)
        {
            if (ok) passed++; else failed++;
            log.AppendLine($"{(ok ? "PASS" : "FAIL")} {id} — {what}{(detail is null ? "" : " :: " + detail.Replace("\n", " / "))}");
        }
        try
        {
            Engine(Check);
            Files(output, Check);
            // A ".ru.json" file name makes MSBuild move a resource into the satellite assembly unless told not to.
            var resources = typeof(ExileCore.App.Hub.CalcsView).Assembly.GetManifestResourceNames();
            foreach (var name in new[] { "calcs-labels.ru.json", "config-labels.ru.json" })
                Check("W", resources.Contains("ExileCore.Localization." + name), "подписи встроены в основную сборку приложения: " + name);
            if (packFolder is null) log.AppendLine("SKIP проверки по настоящему пакету: папка пакета не указана");
            else Pack(repo, packFolder, output, Check, log);
        }
        catch (Exception ex)
        {
            failed++;
            log.AppendLine("FAIL exception " + ex);
        }
        log.AppendLine($"TOTAL {passed} passed, {failed} failed");
        File.WriteAllText(Path.Combine(output, "localization-tests.txt"), log.ToString());
        Console.Write(log.ToString());
        return failed == 0 ? 0 : 1;
    }

    /// <summary>
    /// The update the «Обновления» page runs, against the installed game (read only): install, update again keeping the
    /// previous pack, roll back, and leave no extracted game files behind.
    /// </summary>
    internal static int Update(string repo, string game, string toolsFolder, string output)
    {
        Directory.CreateDirectory(output);
        var tools = LanguagePackUpdater.FindTools([toolsFolder], Path.Combine(repo, "tools", "localization", "extract_game_files.py"), null, out var missing);
        if (tools is null)
        {
            Console.WriteLine("FAIL не найдено: " + string.Join(", ", missing));
            return 1;
        }
        var target = Path.Combine(output, "ru-RU");
        var work = Path.Combine(output, "work");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        PackBuildReport Install() => LanguagePackUpdater.UpdateAsync(game, tools, work, target, "0_5").GetAwaiter().GetResult();
        var first = Install();
        var firstSeconds = clock.Elapsed.TotalSeconds;
        var second = Install();
        var kept = Directory.Exists(target + PackInstaller.Previous);
        var rolled = PackInstaller.Rollback(target);
        var loads = LanguagePack.TryLoad(target, out var problem) is not null;
        var clean = !Directory.Exists(work) || !Directory.EnumerateFileSystemEntries(work).Any();
        var ok = first.Manifest.ContentVersion == second.Manifest.ContentVersion && kept && rolled && loads && clean;
        var text = $"{(ok ? "PASS" : "FAIL")} обновление из клиента: {first.Manifest.GameVersion}, версия {first.Manifest.ContentVersion} " +
                   $"(повторно {second.Manifest.ContentVersion}), первая сборка {firstSeconds:F0} с; прежний пакет сохранён: {kept}; " +
                   $"откат: {rolled}; пакет открывается: {loads} {problem}; извлечённые файлы удалены: {clean}";
        File.WriteAllText(Path.Combine(output, "update-test.txt"), text + "\n");
        Console.WriteLine(text);
        return ok ? 0 : 1;
    }

    private delegate void Checker(string id, bool ok, string what, string? detail = null);

    // A small description file in the client's format, written for the test.
    private const string Sample = """
        description
        	1 test_fire_damage_+%
        	2
        		1|# "{0}% increased [Fire] Damage"
        		#|-1 "{0}% reduced [Fire] Damage" negate 1
        	lang "Russian"
        	2
        		1|# "{0}% увеличение урона от [Fire|огня]"
        		#|-1 "{0}% уменьшение урона от [Fire|огня]" negate 1

        description
        	1 test_fire_damage_+%_final
        	2
        		1|# "{0}% more [Fire] Damage"
        		#|-1 "{0}% less [Fire] Damage" negate 1
        	lang "Russian"
        	2
        		1|# "{0}% больше урона от [Fire|огня]"
        		#|-1 "{0}% меньше урона от [Fire|огня]" negate 1

        description
        	1 test_life
        	1
        		# "{0:+d} to maximum Life"
        	lang "Russian"
        	1
        		# "{0:+d} к максимуму здоровья"

        description
        	2 test_min_fire test_max_fire
        	1
        		# # "Adds {0} to {1} Fire Damage"
        	lang "Russian"
        	1
        		# # "Добавляет от {0} до {1} урона от огня"

        description
        	1 test_regeneration_per_minute
        	1
        		# "Regenerate {0} Life per second" per_minute_to_per_second 1
        	lang "Russian"
        	1
        		# "Регенерация {0} здоровья в секунду" per_minute_to_per_second 1

        description
        	1 test_keystone
        	1
        		1|# "Maximum Life is 1\nImmune to Chaos Damage"
        	lang "Russian"
        	1
        		1|# "Максимум здоровья равен 1\nИммунитет к урону хаосом"

        description
        	1 test_projectiles
        	2
        		1 "Fires an additional Projectile"
        		2|# "Fires {0} additional Projectiles"
        	lang "Russian"
        	3
        		1 "Выпускает дополнительный снаряд"
        		2|4 "Выпускает {0} дополнительных снаряда"
        		5|# "Выпускает {0} дополнительных снарядов"
        """;

    private static void Engine(Checker check)
    {
        check("MARKUP", GameMarkup.Plain("[Fire|огня] [Spirit] <enchanted>{{[Rune]}} <grey>{{({0})}}") == "огня Spirit Rune ({0})", "Разметка игры убирается",
            GameMarkup.Plain("[Fire|огня] [Spirit] <enchanted>{{[Rune]}} <grey>{{({0})}}"));
        check("MARKUP", GameMarkup.Inflect("<if:MS>{Бушующий}<elif:FS>{Бушующая}<elif:NS>{Бушующее}", "FS") == "Бушующая", "Прилагательное согласуется по роду");

        var file = StatDescriptionFile.Parse("data/statdescriptions/stat_descriptions.csd", Sample);
        var scope = StatScope.Of(file.Path, new Dictionary<string, StatDescriptionFile> { [file.Path] = file });
        check("PARSE", file.Descriptions.Count == 7 && file.Descriptions.All(d => d.In("Russian").Count > 0), "Файл описаний разобран", file.Descriptions.Count.ToString());
        string Ru(params (string, double, double)[] stats) => string.Join("\n", StatDescriber.Describe(scope, stats, "Russian").Lines);
        check("J", Ru(("test_fire_damage_+%", -10, -10)) == "10% уменьшение урона от огня", "Отрицательное значение: своя ветка и смена знака", Ru(("test_fire_damage_+%", -10, -10)));
        check("J", Ru(("test_life", 10, 20)) == "+(10-20) к максимуму здоровья" && Ru(("test_life", -5, -5)) == "-5 к максимуму здоровья", "Диапазон и знак");
        check("J", Ru(("test_min_fire", 5, 5), ("test_max_fire", 9, 9)) == "Добавляет от 5 до 9 урона от огня", "Два значения в одном описании");
        check("J", Ru(("test_regeneration_per_minute", 210, 210)) == "Регенерация 3.5 здоровья в секунду", "Преобразование «в минуту → в секунду», десятичная точка как в игре");
        check("J", Ru(("test_keystone", 1, 1)) == "Максимум здоровья равен 1\nИммунитет к урону хаосом", "Многострочное описание");

        var translator = new StatTranslator(scope);
        string T(string line) => translator.Translate(line) is { Status: LineStatus.Translated } r ? r.Text! : "—";
        check("J", T("36% increased Fire Damage") == "36% увеличение урона от огня" && T("+169 to maximum Life") == "+169 к максимуму здоровья", "Перевод строки: числа сохраняются");
        check("K", T("10% increased Fire Damage").Contains("увеличение") && T("10% reduced Fire Damage").Contains("уменьшение") &&
                   T("10% more Fire Damage").Contains("больше") && T("10% less Fire Damage").Contains("меньше"), "Increased, Reduced, More и Less различаются");
        check("J", T("+(10-20) to maximum Life") == "+(10-20) к максимуму здоровья" && T("Regenerate 3.5 Life per second") == "Регенерация 3.5 здоровья в секунду", "Диапазоны и десятичные числа");
        check("J", T("Fires 3 additional Projectiles") == "Выпускает 3 дополнительных снаряда" && T("Fires 7 additional Projectiles") == "Выпускает 7 дополнительных снарядов" &&
                   T("Fires an additional Projectile") == "Выпускает дополнительный снаряд", "Русские формы числа выбираются по значению");
        check("J", T("Maximum Life is 1\nImmune to Chaos Damage") == "Максимум здоровья равен 1\nИммунитет к урону хаосом" && T("Immune to Chaos Damage") == "Иммунитет к урону хаосом",
            "Многострочное свойство и его отдельная строка");
        check("Q", translator.Translate("12% increased Nonsense").Status == LineStatus.NotFound, "Неизвестная строка не угадывается");
        var back = new StatTranslator(scope, "Russian", "English");
        check("G", back.Translate("36% увеличение урона от огня").Text == "36% increased Fire Damage" && back.Translate("10% уменьшение урона от огня").Text == "10% reduced Fire Damage" &&
                   back.Translate("Добавляет от 15 до 31 урона от огня").Text == "Adds 15 to 31 Fire Damage", "Обратный перевод русских строк");
    }

    private static void Files(string output, Checker check)
    {
        // A one-column table: row count, two 4-byte rows, the variable data marker.
        var schema = DatSchema.Parse(Encoding.UTF8.GetBytes("""{"createdAt":1,"tables":[{"validFor":2,"name":"T","columns":[{"name":"V","type":"i32","array":false}]}]}"""));
        var bytes = new byte[4 + 8 + 8];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, 2);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 7);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 9);
        bytes.AsSpan(12, 8).Fill(0xBB);
        var table = DatTable.Read("T", bytes, schema);
        check("DAT", table.Rows == 2 && table.Int(1, "V") == 9 && table.RowLength == table.SchemaRowLength, "Таблица клиента читается по схеме");

        var folder = Path.Combine(output, "synthetic-pack");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Write(folder, 1);
        check("P", LanguagePack.TryLoad(folder, out var ok) is not null, "Полный пакет с верными суммами открывается", ok);
        File.AppendAllText(Path.Combine(folder, "bases.json"), " ");
        check("P", LanguagePack.TryLoad(folder, out var damaged) is null && damaged.Contains("bases.json"), "Изменённый файл: пакет не подключается", damaged);
        Write(folder, PackManifest.CurrentSchema + 1);
        check("P", LanguagePack.TryLoad(folder, out var foreign) is null && foreign.Contains("не поддерживается"), "Другая версия формата: пакет не подключается", foreign);

        var target = Path.Combine(output, "synthetic-installed");
        foreach (var stale in new[] { target, target + PackInstaller.Previous })
            if (Directory.Exists(stale)) Directory.Delete(stale, true);
        var first = target + "-first";
        var second = target + "-second";
        Write(first, 1, "steam:1");
        PackInstaller.Replace(first, target);
        Write(second, 1, "steam:2");
        PackInstaller.Replace(second, target);
        var updated = LanguagePack.TryLoad(target, out _)?.Manifest.GameVersion;
        var rolled = PackInstaller.Rollback(target) ? LanguagePack.TryLoad(target, out _)?.Manifest.GameVersion : null;
        check("P", updated == "steam:2" && rolled == "steam:1", "Обновление пакета и откат", $"{updated} → {rolled}");
    }

    private static void Write(string folder, int schema, string version = "steam:1")
    {
        Directory.CreateDirectory(folder);
        var manifest = new PackManifest { SchemaVersion = schema, GameVersion = version };
        foreach (var name in GameCategory.All.Select(c => c + ".json").Append(LanguagePack.StatsFile))
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, name == LanguagePack.StatsFile ? "{}" : "[]");
            manifest.Files[name] = new PackFileInfo { Size = new FileInfo(path).Length, Sha256 = LanguagePack.Checksum(path) };
        }
        File.WriteAllText(Path.Combine(folder, LanguagePack.ManifestFile), JsonSerializer.Serialize(manifest));
    }

    private static void Pack(string repo, string folder, string output, Checker check, StringBuilder log)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var pack = LanguagePack.TryLoad(folder, out var problem);
        check("R", pack is not null, "Пакет из клиента открывается без сети", pack is null ? problem : $"{pack.Manifest.GameVersion}, {pack.Manifest.ContentVersion}, {clock.ElapsedMilliseconds} мс");
        if (pack is null) return;
        var game = new GameText(pack);

        // The examples named in the task, in the client's own words.
        (string En, string Ru)[] currencies =
        [
            ("Mirror of Kalandra", "Зеркало Каландры"), ("Divine Orb", "Божественная сфера"), ("Exalted Orb", "Сфера возвышения"),
            ("Greater Exalted Orb", "Большая сфера возвышения"), ("Perfect Exalted Orb", "Совершенная сфера возвышения"), ("Chaos Orb", "Сфера хаоса"),
            ("Greater Chaos Orb", "Большая сфера хаоса"), ("Perfect Chaos Orb", "Совершенная сфера хаоса")
        ];
        var wrong = currencies.Where(c => game.Find(GameKind.Currency, c.En) != c.Ru).Select(c => $"{c.En}: {game.Find(GameKind.Currency, c.En)}").ToList();
        check("E", wrong.Count == 0, "Валюты из задания названы как в игре", string.Join("; ", wrong));
        check("E", game.Entry(GameKind.Currency, "Divine Orb") is { TextRu.Length: > 0, Id: "Metadata/Items/Currency/CurrencyModValues" or { Length: > 0 } },
            "Описание валюты и технический id сохранены", game.Entry(GameKind.Currency, "Divine Orb")?.Id + " · " + game.Entry(GameKind.Currency, "Divine Orb")?.TextRu);
        (string En, string Ru)[] passives =
        [
            ("Chaos Inoculation", "Иммунитет к хаосу"), ("Mind Over Matter", "Разум превыше материи"), ("Resolute Technique", "Точные удары"),
            ("Avatar of Fire", "Воплощение огня"), ("Eldritch Battery", "Мистический накопитель")
        ];
        wrong = passives.Where(p => game.Find(GameKind.Passive, p.En) != p.Ru).Select(p => $"{p.En}: {game.Find(GameKind.Passive, p.En)}").ToList();
        check("E", wrong.Count == 0, "Ключевые пассивы из задания названы как в игре", string.Join("; ", wrong));
        check("E", game.Find(GameKind.Class, "Ranger") == "Охотница" && game.Find(GameKind.Class, "Huntress") == "Копейщица" &&
                   game.Find(GameKind.Ascendancy, "Deadeye") == "Снайпер", "Классы и восхождения");

        (string En, string Ru)[] lines =
        [
            ("36% increased Fire Damage", "36% увеличение урона от огня"), ("+169 to maximum Mana", "+169 к максимуму маны"),
            ("+39% to Lightning Resistance", "+39% к сопротивлению молнии"), ("Adds 5 to 9 Fire Damage", "Добавляет от 5 до 9 урона от огня"),
            ("10% reduced Fire Damage", "10% уменьшение урона от огня"), ("+(10-20) to maximum Life", "+(10-20) к максимуму здоровья")
        ];
        wrong = lines.Where(l => game.Line(l.En).Text != l.Ru).Select(l => $"{l.En}: {game.Line(l.En).Text}").ToList();
        check("J", wrong.Count == 0, "Контрольные строки свойств", string.Join("; ", wrong));
        // The same English name belongs to a passive node too; a skill line must take the skill gem's name.
        var gemLine = game.Line("+2 to Level of all Whirling Assault Skills").Text;
        check("J", gemLine.Contains(game.Name(GameKind.Gem, "Whirling Assault")) && game.Name(GameKind.Gem, "Whirling Assault") != game.Name(GameKind.Passive, "Whirling Assault"),
            "В строке об уровне умения стоит название умения, а не пассивного узла", gemLine);
        var terms = new[] { "15% increased Attack Damage", "15% reduced Attack Speed", "15% more Attack Damage", "15% less Attack Damage" }.Select(l => game.Line(l)).ToList();
        check("K", terms.All(t => t.Translated) && terms.Select(t => t.Text).Distinct().Count() == 4 && terms[2].Text.Contains("больше", StringComparison.OrdinalIgnoreCase) &&
                   terms[3].Text.Contains("меньше", StringComparison.OrdinalIgnoreCase), "Игровые термины различаются", string.Join(" | ", terms.Select(t => t.Text)));

        // The ring of the price check tests: language changes, numbers do not.
        var english = EvaluateTests.Fixture(repo, "storm-circle-advanced.reconstructed.txt");
        var item = PriceItemParser.Parse(english);
        var numbers = new Regex(@"\d+(?:\.\d+)?");
        var shown = item.Mods.SelectMany(m => m.Lines).Select(l => (l.Clean, Ru: game.Line(l.Clean))).ToList();
        check("L", shown.Count > 0 && shown.All(s => s.Ru.Translated && numbers.Matches(s.Clean).Select(m => m.Value).SequenceEqual(numbers.Matches(s.Ru.Text).Select(m => m.Value))),
            "Кольцо Storm Circle: все свойства переведены, значения не изменены", string.Join(" | ", shown.Select(s => s.Ru.Text)));

        var russian = EvaluateTests.Fixture(repo, "storm-circle-advanced-ru.reconstructed.txt");
        var converted = RussianItemText.ToEnglish(game, russian);
        File.WriteAllText(Path.Combine(output, "russian-item-converted.txt"), converted.Text);
        var back = PriceItemParser.Parse(converted.Text);
        check("G", converted.BaseFound && converted.Unrecognised.Count == 0 && back.Language == "en", "Предмет русского клиента распознан полностью",
            string.Join("; ", converted.Unrecognised));
        // PoB2 scales a modifier with catalyst quality by the English tags in its header and finds it by the affix name.
        var headers = converted.Text.Split('\n').Where(l => l.StartsWith('{')).ToList();
        check("G", headers.Count == 7 && headers.All(h => !Regex.IsMatch(h, "[А-Яа-яЁё]")) &&
                   headers.Contains("{ Prefix Modifier \"Blazing\" (Tier: 1) — Damage, Elemental, Fire — 20% Increased }") &&
                   headers.Contains("{ Prefix Modifier \"Zaffre\" (Tier: 1) — Mana }"),
            "Заголовки свойств переведены: английские аффиксы и метки", string.Join(" | ", headers));
        check("H", item.BaseType == "Gold Ring" && game.Find(GameKind.Base, item.BaseType) == "Золотое кольцо", "Предмет английского клиента показывается по-русски");
        string State(PriceItem p) => $"{p.BaseType}|{p.Rarity}|{p.ItemLevel}|{p.Quality}|{p.RequiredLevel}|" +
            string.Join(";", p.Mods.SelectMany(m => m.Lines.Select(l => $"{m.Source}:{l.Clean}:{string.Join(",", l.Effective)}")));
        check("I", State(back) == State(item), "Один предмет на двух языках даёт одно состояние", $"EN {State(item)}\nRU→EN {State(back)}");
        TradeParity(repo, game, item, back, output, check);
        ItemNames(repo, game, output, check);
        CalculationParity(repo, english, converted.Text, output, check);
        DisplayOnly(repo, game, output, check);

        File.WriteAllText(Path.Combine(output, "russian-item-parity.md"),
            $"# Импорт предмета: английский и русский клиент\n\nАнглийский разбор:\n\n```\n{State(item)}\n```\n\nРусский текст, переписанный в английский и разобранный:\n\n```\n{State(back)}\n```\n\nСовпадение: {(State(back) == State(item) ? "да" : "нет")}\n");

        var rare = game.RareName("Storm Circle");
        check("E", rare is not null && Regex.IsMatch(rare, "^[А-ЯЁ]"), "Имя редкого предмета из официальных частей", rare);
        check("E", game.RareName("My Own Ring Name") is null && game.Name(GameKind.Item, "My Own Ring Name") == "My Own Ring Name", "Чужие имена не переводятся");
        check("Q", game.Missing.ContainsKey("Item|My Own Ring Name"), "Отсутствующий перевод записан в отчёт");
        check("O", GameText.Matches("божественная", "Divine Orb", game.Find(GameKind.Currency, "Divine Orb")) && GameText.Matches("divine", "Divine Orb", game.Find(GameKind.Currency, "Divine Orb")) &&
                   GameText.Matches("щелкните", "Щёлкните"), "Двуязычный поиск, ё как е");
        check("C", game.OriginalName(GameKind.Currency, "Божественная сфера") == "Divine Orb", "Русское название ведёт к тому же предмету");
        check("S", GameText.Original.Line("36% increased Fire Damage").Text == "36% increased Fire Damage" && GameText.Original.Find(GameKind.Currency, "Divine Orb") is null,
            "Без пакета тексты не меняются");

        // Item text as the tooltip shows it.
        string Item(string line) => ItemTextLocalizer.Line(game, line);
        check("J", Item("Item Level: 80") == "Уровень предмета: 80" && Item("{crafted}+39% to Lightning Resistance") == "+39% к сопротивлению молнии (ремесленное)" &&
                   Item("Corrupted").StartsWith("Осквернено") && Item("Rarity: RARE") == "Редкость: Редкий", "Строки подсказки предмета",
            string.Join(" | ", new[] { "Item Level: 80", "{crafted}+39% to Lightning Resistance", "Corrupted", "Rarity: RARE" }.Select(Item)));
        log.AppendLine($"INFO за проверку не найдено: {game.Missing.Count}");
    }

    // B — the trade query built from the item of the Russian client is the one the English item gives.
    private static void TradeParity(string repo, GameText game, PriceItem english, PriceItem russian, string output, Checker check)
    {
        var schema = PriceCheckerTests.LoadSchema(repo);
        schema.ClientNames = game;
        var report = new StringBuilder("# Паритет торгового запроса: предмет английского и русского клиента\n\n| Профиль | Выбрано фильтров | Запросы совпали |\n|---|---:|---|\n");
        var same = true;
        var selected = 0;
        foreach (var profile in Enum.GetValues<PriceProfile>())
        {
            (string Json, int Filters) Query(PriceItem item)
            {
                var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, null, out _) };
                PriceRowBuilder.ApplyProfile(state, item, profile);
                return (TradeQueryBuilder.Build(item, state, schema).Json, state.Rows.Count(r => r.Enabled));
            }
            var (first, filters) = Query(english);
            var (second, _) = Query(russian);
            same &= first == second && !Regex.IsMatch(second, "[А-Яа-яЁё]");
            selected = Math.Max(selected, filters);
            report.Append($"| {profile} | {filters} | {(first == second ? "да" : "нет")} |\n");
            File.WriteAllText(Path.Combine(output, $"trade-query-{profile}.json"), second);
        }
        File.WriteAllText(Path.Combine(output, "trade-query-parity.md"), report.ToString());
        var totals = new PriceQueryState { Rows = PriceRowBuilder.Build(russian, schema, null, out _) }.Rows;
        double? Value(string id) => totals.FirstOrDefault(r => r.TradeId == id)?.Value;
        var fire = Value("explicit.stat_3962278098");
        var lightning = Value("pseudo.pseudo_total_lightning_resistance");
        var elemental = Value("pseudo.pseudo_total_elemental_resistance");
        var rarity = totals.FirstOrDefault(r => r.InfoOnly)?.Value;
        check("L", fire == 36 && lightning == 52 && elemental == 78 && rarity == 24,
            "Storm Circle из русского клиента: 36 / 52 / 78 / 24", $"{fire} / {lightning} / {elemental} / {rarity}");
        check("B", same && selected > 0, "Торговый запрос одинаков для русского и английского предмета и не содержит русских строк");
    }

    // RU — the price check names Russian items by the client's own pairs; every base the Russian site lists is covered.
    private static void ItemNames(string repo, GameText game, string output, Checker check)
    {
        // The application's own schema provider hands the pack to the schema, as the running program does.
        var cache = Path.Combine(output, "trade-cache");
        Directory.CreateDirectory(cache);
        var trade = Path.Combine(repo, "tests", "Fixtures", "Trade");
        foreach (var (from, to) in new[] { ("stats-en.json", "stats.json"), ("stats-ru.json", "stats-ru.json"), ("items-en.json", "items.json") })
            File.Copy(Path.Combine(trade, from), Path.Combine(cache, to), true);
        try
        {
            GameLocalization.Reset(game);
            using var client = new TradeClient(cache, live: false);
            var provided = new PriceSchemaProvider(client).GetAsync(CancellationToken.None).GetAwaiter().GetResult();
            var gloves = PriceItemParser.Parse(EvaluateTests.Fixture(repo, "Screens/maligaro-ru.reconstructed.txt"));
            check("RU", provided.ClientNames is not null && provided.TradeType(gloves) == "Fine Bracers" && provided.TradeName(gloves) == "Maligaro's Virtuosity",
                "Схема приложения получает названия из языкового пакета", provided.TradeType(gloves));
        }
        finally
        {
            GameLocalization.Reset();
        }
        var schema = PriceCheckerTests.LoadSchema(repo);
        schema.ClientNames = game;
        string? Type(string fixture) => schema.TradeType(PriceItemParser.Parse(EvaluateTests.Fixture(repo, "Screens/" + fixture + "-ru.reconstructed.txt")));
        var types = new[] { Type("tiara"), Type("maligaro"), Type("adonia") };
        check("RU", types.SequenceEqual(["Ancestral Tiara", "Fine Bracers", "Siphoning Wand"]), "Базы предметов со снимков пользователя",
            string.Join(", ", types));
        check("RU", schema.EnglishName("Виртуозность Малигаро") == "Maligaro's Virtuosity" && schema.EnglishName("Эго Адонии") == "Adonia's Ego",
            "Названия уникальных предметов");
        var magic = new PriceItem { Language = "ru", Rarity = ItemRarity.Magic, BaseType = "Тлеющее Золотое кольцо грабежа", Name = "Тлеющее Золотое кольцо грабежа" };
        check("RU", schema.TradeType(magic) == "Gold Ring", "База волшебного предмета внутри его названия", schema.TradeType(magic));
        var catalogue = JsonSerializer.Deserialize<TradeItemsRoot>(File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Trade", "items-ru.json")))!;
        var listed = catalogue.Result.SelectMany(g => g.Entries).Where(e => !string.IsNullOrEmpty(e.Type)).Select(e => e.Type!).Distinct().ToList();
        var unresolved = listed.Where(type => schema.EnglishType(type) is null).ToList();
        check("RU", unresolved.Count <= listed.Count / 50, "Почти каждая база русского каталога переводится в базу английского",
            $"{listed.Count - unresolved.Count} из {listed.Count}; не определены: {string.Join(", ", unresolved.Take(8))}");
    }

    // M, T — the craft simulator and a saved build file are the same with and without Russian texts on screen.
    private static void DisplayOnly(string repo, GameText game, string output, Checker check)
    {
        var data = CraftEngine.LoadAsync().GetAwaiter().GetResult() ?? throw new InvalidOperationException(CraftEngine.DataPath);
        (string Steps, string Plan, string Shown) Craft()
        {
            var ring = CraftEngine.Variants(data, "Кольцо").Single(v => v.Label == "Ruby Ring");
            var item = CraftEngine.Create(data, "Кольцо", ring.Id, 80);
            var life = CraftEngine.Pool(data, ring, 80).First(m => m.Stats.Any(s => s.Id == "base_maximum_life"));
            var random = new Random(1401);
            var steps = new StringBuilder();
            foreach (var action in new[] { CraftAction.Transmutation, CraftAction.Augmentation, CraftAction.Regal, CraftAction.Exalted, CraftAction.Chaos })
                steps.AppendLine($"{action} {CraftEngine.Apply(data, item, action, random).Ok} {JsonSerializer.Serialize(item)}");
            var plan = CraftPlan.Run(data, CraftEngine.Create(data, "Кольцо", ring.Id, 80), [new CraftTarget { Mod = life, MinLevel = life.MinLevel }],
                CraftPlan.Route("standard"), 500, 1400, null, null, CancellationToken.None);
            return (steps.ToString(), $"{plan.Successes}/{plan.Trials} шагов {plan.Steps}: " + string.Join(",", plan.Attempts.Select(a => a.Win ? 1 : 0)),
                ExileCore.App.Controls.CraftModConverter.Shown(life));
        }
        // A, N — one build and one candidate item calculated in both languages: every number PoB2 returns.
        var runtime = Path.Combine(repo, "vendor", "pob2");
        var ring = File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Items", "storm-circle-advanced.reconstructed.txt"));
        (string Build, string Candidate, int Count) Calculated()
        {
            var basis = ImmutableBuild.FromXml("parity", "parity", File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Builds", "B-spell.xml")));
            var result = new BuildComparisonService(new PobRuntime(runtime)).CompareAsync(basis, basis, new("", "item", Slot: "Ring 1", Item: ring),
                "parity", new OptimizationProfile(Target: "CombinedDPS"), false, true, CancellationToken.None).GetAwaiter().GetResult();
            static string Values(Dictionary<string, JsonElement> outputs) =>
                string.Join("\n", outputs.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value.GetRawText()}"));
            string[] named = ["CombinedDPS", "TotalEHP", "Life", "Mana", "EnergyShield", "Armour", "Evasion", "Str", "Dex", "Int", "FireResist",
                "PhysicalMaximumHitTaken", "ManaCost"];
            var present = named.Count(result.B.Outputs.ContainsKey);
            return (Values(result.A.Outputs), Values(result.B.Outputs), present == named.Length ? result.B.Outputs.Count : 0);
        }
        // C — the market rows keep their ids and numbers; only the label on screen is Russian.
        (string Row, string Label) Market()
        {
            var row = new CurrencyRateRow { Name = "Exalted Orb", DivineValue = 0.0025, ChaosValue = 0.02 };
            var label = (string)new ExileCore.App.Controls.RateLabelConverter().Convert(row, typeof(string), null!, System.Globalization.CultureInfo.InvariantCulture)!;
            return (JsonSerializer.Serialize(row), label);
        }
        string Saved(string name) => HubPob.Export(HubPob.Import(File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Builds", name + ".xml"))).Build!);

        string[] builds = ["K-bow", "L-melee", "S-weapon-set", "T-build-sets"];
        try
        {
            GameLocalization.Reset();
            var originalNumbers = Calculated();
            var originalMarket = Market();
            var original = Craft();
            var originalFiles = builds.Select(Saved).ToList();
            GameLocalization.Reset(game);
            var russianNumbers = Calculated();
            var russianMarket = Market();
            check("A", originalNumbers.Count > 20 && originalNumbers.Build == russianNumbers.Build,
                "Расчёт одного билда одинаков с русскими текстами и без них", $"показателей {originalNumbers.Count}");
            check("N", originalNumbers.Count > 20 && originalNumbers.Candidate == russianNumbers.Candidate && originalNumbers.Candidate != originalNumbers.Build,
                "Оценка предмета-кандидата одинакова в обоих языках");
            check("C", originalMarket.Row == russianMarket.Row && russianMarket.Row.Contains("Exalted Orb") && originalMarket.Label != russianMarket.Label,
                "Строка курса валюты не изменяется: другой только подпись", $"{originalMarket.Label} → {russianMarket.Label}");
            var russian = Craft();
            var russianFiles = builds.Select(Saved).ToList();
            var again = russianFiles.Select(xml => HubPob.Export(HubPob.Import(xml).Build!)).ToList();
            check("M", original.Steps == russian.Steps && original.Plan == russian.Plan && original.Shown != russian.Shown &&
                       Regex.IsMatch(russian.Shown, "[а-яё]"), "Крафт: те же результаты, русский только на экране", russian.Shown);
            check("T", originalFiles.SequenceEqual(russianFiles) && russianFiles.SequenceEqual(again),
                "XML билда: экспорт и повторный импорт не зависят от языка", string.Join(", ", builds));
            File.WriteAllText(Path.Combine(output, "craft-and-xml-parity.md"),
                "# Паритет крафта и XML билда с русским пакетом и без него\n\n" +
                $"* Пять действий крафта с зерном 1401: {(original.Steps == russian.Steps ? "одинаково" : "различается")}.\n" +
                $"* Расчёт маршрута, 500 попыток, зерно 1400: {(original.Plan == russian.Plan ? "одинаково" : "различается")}.\n" +
                $"* XML сборок {string.Join(", ", builds)}: {(originalFiles.SequenceEqual(russianFiles) ? "одинаково" : "различается")}, " +
                $"повторный импорт: {(russianFiles.SequenceEqual(again) ? "без изменений" : "изменяет")}.\n");
        }
        finally
        {
            GameLocalization.Reset();
        }
    }

    // A — PoB2 calculates the same numbers for the item copied from either client.
    private static void CalculationParity(string repo, string english, string russianAsEnglish, string output, Checker check)
    {
        var runtime = Path.Combine(repo, "vendor", "pob2");
        var build = ImmutableBuild.FromXml("parity", "parity", File.ReadAllText(Path.Combine(repo, "tests", "Fixtures", "Builds", "B-spell.xml")));
        var service = new BuildComparisonService(new PobRuntime(runtime));
        OptimizerComparison With(string item) => service.CompareAsync(build, build, new("", "item", Slot: "Ring 1", Item: item), "parity",
            new OptimizationProfile(Target: "CombinedDPS"), false, true, CancellationToken.None).GetAwaiter().GetResult();
        static string Values(Dictionary<string, JsonElement> outputs) =>
            string.Join("\n", outputs.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value.GetRawText()}"));
        var first = With(english);
        var second = With(russianAsEnglish);
        var baseline = Values(first.A.Outputs);
        var one = Values(first.B.Outputs);
        var two = Values(second.B.Outputs);
        var differences = one.Split('\n').Except(two.Split('\n')).Select(l => "EN " + l)
            .Concat(two.Split('\n').Except(one.Split('\n')).Select(l => "RU " + l)).ToList();
        File.WriteAllText(Path.Combine(output, "calculation-parity.md"),
            $"# Паритет расчёта PoB2: предмет английского и русского клиента\n\nСборка B-spell, слот Ring 1. Показателей: {first.B.Outputs.Count}. " +
            $"Предмет меняет расчёт относительно исходной сборки: {(one != baseline ? "да" : "нет")}. Результаты совпали: {(one == two ? "да" : "нет")}.\n\n" +
            (differences.Count == 0 ? $"```\n{two}\n```\n" : $"Различия:\n\n```\n{string.Join("\n", differences)}\n```\n"));
        check("A", first.CanApply && second.CanApply && first.B.Outputs.Count > 20 && one != baseline && one == two,
            "Расчёт PoB2 одинаков для русского и английского предмета",
            $"показателей {first.B.Outputs.Count}" + (differences.Count == 0 ? "" : ", различия: " + string.Join("; ", differences.Take(12))));
    }
}
