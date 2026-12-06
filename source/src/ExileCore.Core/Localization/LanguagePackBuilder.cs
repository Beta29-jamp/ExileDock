using System.Text;
using System.Text.Json;

namespace ExileCore.Core.Localization;

public sealed record PackBuildReport(PackManifest Manifest, IReadOnlyDictionary<string, List<string>> Missing, string Folder);

/// <summary>
/// Builds a Russian language pack from files extracted out of the installed client (tools/localization/extract_game_files.py).
/// Every entry pairs the English and Russian row of the same game table, matched by the row's technical id; a pack is
/// written to a new folder and verified before it can replace an older one.
/// </summary>
public static class LanguagePackBuilder
{
    private const string Balance = "data/balance/";

    /// <summary>The virtual client paths the builder reads; the extractor takes exactly this request.</summary>
    public static readonly string[] Tables =
    [
        "activeskills", "ascendancy", "baseitemtypes", "buffdefinitions", "characters", "clientstrings", "currencyitems", "flavourtext",
        "gemeffects", "gemtags", "grantedeffects", "itemclasses", "keywordpopups", "mods", "passiveskills", "remindertext", "skillgems",
        "stats", "tags", "words", "worldareas"
    ];

    public static string ExtractionRequest() => JsonSerializer.Serialize(new
    {
        files = Tables.SelectMany(t => new[] { $"{Balance}{t}.datc64", $"{Balance}russian/{t}.datc64" }).ToArray(),
        patterns = new[] { @"^data/statdescriptions/.*\.csd$" }
    }, new JsonSerializerOptions { WriteIndented = true });

    public static PackBuildReport Build(string extraction, string schemaPath, string output, string treeVersion)
    {
        var schema = DatSchema.Parse(File.ReadAllBytes(schemaPath));
        var info = ReadExtraction(extraction);
        var warnings = new List<string>();
        var english = new Dictionary<string, DatTable>(StringComparer.Ordinal);
        var russian = new Dictionary<string, DatTable>(StringComparer.Ordinal);

        DatTable? Open(string name, bool ru)
        {
            var cache = ru ? russian : english;
            if (cache.TryGetValue(name, out var table)) return table;
            var path = Path.Combine(extraction, "data", "balance", ru ? "russian" : "", name + ".datc64");
            if (!File.Exists(path)) return null;
            table = DatTable.Read(name, File.ReadAllBytes(path), schema);
            if (table.RowLength != table.SchemaRowLength && table.Rows > 0)
                warnings.Add($"{name}: строка {table.RowLength} байт, схема ожидает {table.SchemaRowLength} — схема таблиц может быть старше клиента");
            return cache[name] = table;
        }
        DatTable En(string name) => Open(name, false) ?? throw new InvalidDataException($"в извлечении нет таблицы {name}");
        // A table without localized text (SkillGems, Stats …) has no Russian copy.
        DatTable Ru(string name)
        {
            var table = Open(name, true) ?? throw new InvalidDataException($"в извлечении нет русской таблицы {name}");
            if (table.Rows != En(name).Rows) throw new InvalidDataException($"{name}: в русской таблице другое число строк — версии не совпадают");
            return table;
        }
        // The same row in both languages must carry the same id; otherwise nothing from the table can be trusted.
        void SameIds(string name, string column = "Id")
        {
            var (en, ru) = (En(name), Ru(name));
            for (var i = 0; i < en.Rows; i++)
                if (en.Text(i, column) != ru.Text(i, column))
                    throw new InvalidDataException($"{name}: строка {i} — разные {column} в английской и русской таблицах");
        }
        string Id(DatTable table, int? row, string column = "Id") => row is { } r && r < table.Rows ? table.Text(r, column) : "";

        var categories = GameCategory.All.ToDictionary(c => c, _ => new List<GameEntry>(), StringComparer.Ordinal);

        // Item classes and base items (BaseItemTypes ids are the game's metadata paths).
        SameIds("itemclasses");
        for (var i = 0; i < En("itemclasses").Rows; i++)
            categories[GameCategory.ItemClasses].Add(Entry(En("itemclasses").Text(i, "Id"), En("itemclasses").Text(i, "Name"), Ru("itemclasses").Text(i, "Name")));
        SameIds("baseitemtypes");
        var bases = En("baseitemtypes");
        for (var i = 0; i < bases.Rows; i++)
        {
            var entry = Entry(bases.Text(i, "Id"), bases.Text(i, "Name"), Ru("baseitemtypes").Text(i, "Name"));
            entry.Group = Id(En("itemclasses"), bases.Key(i, "ItemClass"));
            entry.Gender = Ru("baseitemtypes").Has("Inflection") ? Ru("baseitemtypes").Text(i, "Inflection") : null;
            categories[GameCategory.Bases].Add(entry);
        }

        // Currencies and other items with a use text.
        var currency = En("currencyitems");
        var currencyRu = Ru("currencyitems");
        for (var i = 0; i < currency.Rows; i++)
        {
            if (currency.Key(i, "BaseItemType") is not { } row || currencyRu.Key(i, "BaseItemType") != row) continue;
            var entry = Entry(bases.Text(row, "Id"), bases.Text(row, "Name"), Ru("baseitemtypes").Text(row, "Name"));
            entry.TextEn = Text(currency.Text(i, "Description"));
            entry.TextRu = Text(currencyRu.Text(i, "Description"));
            entry.NoteEn = Text(currency.Text(i, "Directions"));
            entry.NoteRu = Text(currencyRu.Text(i, "Directions"));
            entry.Group = Id(En("itemclasses"), bases.Key(row, "ItemClass"));
            categories[GameCategory.Currencies].Add(entry);
        }

        // Words: unique item names and the parts of rare item names. Text is the English key, Text2 the shown form.
        var words = En("words");
        var wordsRu = Ru("words");
        for (var i = 0; i < words.Rows; i++)
        {
            if (words.Text(i, "Text") != wordsRu.Text(i, "Text")) throw new InvalidDataException("words: строки не совпадают");
            var list = words.Int(i, "Wordlist");
            var en = words.Text(i, "Text");
            var ru = wordsRu.Text(i, "Text2");
            // Wordlists (dat-schema): 1 ITEM_PREFIX, 2 ITEM_SUFFIX, 6 UNIQUE_ITEM.
            if (list == 6) categories[GameCategory.Uniques].Add(Entry("words:" + i, en, ru));
            else if (list is 1 or 2)
            {
                var entry = Entry("words:" + i, en, ru, keepMarkup: true);
                entry.Group = list == 1 ? "prefix" : "suffix";
                entry.Gender = wordsRu.Has("Inflection") ? wordsRu.Text(i, "Inflection") : null;
                categories[GameCategory.RareWords].Add(entry);
            }
        }

        SameIds("characters");
        for (var i = 0; i < En("characters").Rows; i++)
        {
            var entry = Entry(En("characters").Text(i, "Id"), En("characters").Text(i, "Name"), Ru("characters").Text(i, "Name"));
            entry.TextEn = Text(En("characters").Text(i, "Description"));
            entry.TextRu = Text(Ru("characters").Text(i, "Description"));
            categories[GameCategory.Characters].Add(entry);
        }
        SameIds("ascendancy");
        var ascendancy = En("ascendancy");
        for (var i = 0; i < ascendancy.Rows; i++)
        {
            var entry = Entry(ascendancy.Text(i, "Id"), ascendancy.Text(i, "Name"), Ru("ascendancy").Text(i, "Name"));
            entry.TextEn = Text(ascendancy.Text(i, "FlavourText"));
            entry.TextRu = Text(Ru("ascendancy").Text(i, "FlavourText"));
            entry.Group = Id(En("characters"), ascendancy.Key(i, "Character"), "Name");
            categories[GameCategory.Ascendancies].Add(entry);
        }

        // Passive skills, matched to tree nodes by PassiveSkillGraphId.
        SameIds("passiveskills");
        var passive = En("passiveskills");
        var passiveRu = Ru("passiveskills");
        var stats = En("stats");
        var reminder = En("remindertext");
        var reminderRu = Ru("remindertext");
        string[] valueColumns = ["Stat1Value", "Stat2Value", "Stat3Value", "Stat4Value", "Stat5Value", "Stat6Value", "Stat7Value"];
        for (var i = 0; i < passive.Rows; i++)
        {
            var entry = Entry(passive.Text(i, "Id"), passive.Text(i, "Name"), passiveRu.Text(i, "Name"));
            entry.Number = passive.Int(i, "PassiveSkillGraphId");
            entry.TextEn = Text(passive.Text(i, "FlavourText"));
            entry.TextRu = Text(passiveRu.Text(i, "FlavourText"));
            var reminders = passive.Has("ReminderStrings") ? passive.Keys(i, "ReminderStrings") : [];
            entry.NoteEn = Text(string.Join("\n", reminders.Where(r => r < reminder.Rows).Select(r => reminder.Text(r, "Text"))));
            entry.NoteRu = Text(string.Join("\n", reminders.Where(r => r < reminderRu.Rows).Select(r => reminderRu.Text(r, "Text"))));
            entry.Group = passive.Key(i, "Ascendancy") is { } a ? Id(ascendancy, a) : null;
            var keys = passive.Keys(i, "Stats");
            entry.Stats = keys.Select((k, at) => new StatValue(Id(stats, k), at < valueColumns.Length ? passive.Int(i, valueColumns[at]) : 0)).ToList();
            if (entry.Stats.Count == 0) entry.Stats = null;
            categories[GameCategory.Passives].Add(entry);
        }

        // Active skills and gems.
        SameIds("activeskills");
        var active = En("activeskills");
        var activeRu = Ru("activeskills");
        for (var i = 0; i < active.Rows; i++)
        {
            var entry = Entry(active.Text(i, "Id"), active.Text(i, "DisplayedName"), activeRu.Text(i, "DisplayedName"));
            entry.TextEn = Text(active.Text(i, "Description"));
            entry.TextRu = Text(activeRu.Text(i, "Description"));
            categories[GameCategory.Skills].Add(entry);
        }
        var gems = En("skillgems");
        var effects = En("gemeffects");
        var effectsRu = Ru("gemeffects");
        var granted = En("grantedeffects");
        SameIds("gemtags");
        for (var i = 0; i < En("gemtags").Rows; i++)
            categories[GameCategory.GemTags].Add(Entry(En("gemtags").Text(i, "Id"), En("gemtags").Text(i, "Name"), Ru("gemtags").Text(i, "Name")));
        for (var i = 0; i < gems.Rows; i++)
        {
            if (gems.Key(i, "BaseItemType") is not { } row) continue;
            var entry = Entry(bases.Text(row, "Id"), bases.Text(row, "Name"), Ru("baseitemtypes").Text(row, "Name"));
            var effect = gems.Keys(i, "GemEffects").FirstOrDefault(-1);
            if (effect >= 0 && effect < effects.Rows)
            {
                var support = effects.Text(effect, "SupportText");
                var isSupport = effects.Key(effect, "GrantedEffect") is { } g && g < granted.Rows && granted.Bool(g, "IsSupport");
                entry.Group = isSupport ? "support" : "skill";
                if (support.Length > 0)
                {
                    entry.TextEn = Text(support);
                    entry.TextRu = Text(effectsRu.Text(effect, "SupportText"));
                }
                else if (effects.Key(effect, "GrantedEffect") is { } own && own < granted.Rows && granted.Key(own, "ActiveSkill") is { } skill && skill < active.Rows)
                {
                    entry.TextEn = Text(active.Text(skill, "Description"));
                    entry.TextRu = Text(activeRu.Text(skill, "Description"));
                }
                var tags = effects.Keys(effect, "GemTags").Where(t => t < En("gemtags").Rows).Select(t => En("gemtags").Text(t, "Id"));
                var joined = string.Join(",", tags);
                if (joined.Length > 0) entry.NoteEn = joined;
            }
            categories[GameCategory.Gems].Add(entry);
        }

        SameIds("buffdefinitions");
        for (var i = 0; i < En("buffdefinitions").Rows; i++)
        {
            var entry = Entry(En("buffdefinitions").Text(i, "Id"), En("buffdefinitions").Text(i, "Name"), Ru("buffdefinitions").Text(i, "Name"));
            entry.TextEn = Text(En("buffdefinitions").Text(i, "Description"));
            entry.TextRu = Text(Ru("buffdefinitions").Text(i, "Description"));
            categories[GameCategory.Buffs].Add(entry);
        }
        SameIds("keywordpopups");
        for (var i = 0; i < En("keywordpopups").Rows; i++)
        {
            var entry = Entry(En("keywordpopups").Text(i, "Id"), En("keywordpopups").Text(i, "Term"), Ru("keywordpopups").Text(i, "Term"));
            entry.TextEn = Text(En("keywordpopups").Text(i, "Definition"));
            entry.TextRu = Text(Ru("keywordpopups").Text(i, "Definition"));
            categories[GameCategory.Keywords].Add(entry);
        }
        // Affix names, each with the stats of the modifiers that carry it: they tell apart names the languages share.
        SameIds("mods");
        var affixes = new Dictionary<(string, string), (GameEntry Entry, SortedSet<string> Stats)>();
        string[] modStats = ["Stat1", "Stat2", "Stat3", "Stat4", "Stat5", "Stat6", "Stat7", "Stat8"];
        var mods = En("mods");
        for (var i = 0; i < mods.Rows; i++)
        {
            var en = mods.Text(i, "Name");
            var ru = Ru("mods").Text(i, "Name");
            if (en.Length == 0) continue;
            if (!affixes.TryGetValue((en, ru), out var affix))
            {
                affixes[(en, ru)] = affix = (Entry(mods.Text(i, "Id"), en, ru, keepMarkup: true), new SortedSet<string>(StringComparer.Ordinal));
                categories[GameCategory.ModNames].Add(affix.Entry);
            }
            foreach (var column in modStats.Where(mods.Has))
                if (Id(stats, mods.Key(i, column)) is { Length: > 0 } stat) affix.Stats.Add(stat);
        }
        foreach (var (entry, set) in affixes.Values)
            if (set.Count > 0) entry.Stats = set.Select(s => new StatValue(s, 0)).ToList();
        // The words an item's modifier headers list ("Fire, Elemental").
        SameIds("tags");
        for (var i = 0; i < En("tags").Rows; i++)
            if (En("tags").Text(i, "DisplayString") is { Length: > 0 } shown)
                categories[GameCategory.ModTags].Add(Entry(En("tags").Text(i, "Id"), shown, Ru("tags").Text(i, "DisplayString")));
        SameIds("clientstrings");
        for (var i = 0; i < En("clientstrings").Rows; i++)
            categories[GameCategory.Strings].Add(Entry(En("clientstrings").Text(i, "Id"), En("clientstrings").Text(i, "Text"), Ru("clientstrings").Text(i, "Text"), keepMarkup: true));
        SameIds("worldareas");
        for (var i = 0; i < En("worldareas").Rows; i++)
            categories[GameCategory.Areas].Add(Entry(En("worldareas").Text(i, "Id"), En("worldareas").Text(i, "Name"), Ru("worldareas").Text(i, "Name")));
        SameIds("flavourtext");
        for (var i = 0; i < En("flavourtext").Rows; i++)
        {
            var entry = Entry(En("flavourtext").Text(i, "Id"), "", "");
            entry.TextEn = Text(En("flavourtext").Text(i, "Text"));
            entry.TextRu = Text(Ru("flavourtext").Text(i, "Text"));
            categories[GameCategory.Flavour].Add(entry);
        }

        // Entries the game marks as unused development leftovers are not part of the game's texts.
        foreach (var list in categories.Values)
            list.RemoveAll(e => e.En.Contains("[DNT", StringComparison.Ordinal) || (e.En.Length == 0 && string.IsNullOrEmpty(e.TextEn)));

        var statFiles = PackStats(extraction, warnings);

        // Write into a temporary folder first so a failed build never damages an existing pack.
        var parent = Path.GetDirectoryName(Path.GetFullPath(output))!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var missing = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var manifest = new PackManifest
        {
            GameVersion = info.Client, TreeVersion = treeVersion, TableSchemaCreatedAt = schema.CreatedAt,
            Source = "Path of Exile 2, русская локализация установленного клиента (локальное извлечение)",
            GeneratedAt = DateTimeOffset.UtcNow, Warnings = warnings
        };
        var content = new StringBuilder();
        void Save<T>(string name, T value)
        {
            var path = Path.Combine(staging, name);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, LanguagePack.Json));
            var file = new PackFileInfo { Size = new FileInfo(path).Length, Sha256 = LanguagePack.Checksum(path) };
            manifest.Files[name] = file;
            content.Append(name).Append(':').Append(file.Sha256).Append('\n');
        }
        foreach (var (category, list) in categories)
        {
            Save(category + ".json", list);
            manifest.Coverage[category] = Coverage(list, category, missing);
        }
        Save(LanguagePack.StatsFile, statFiles);
        var described = statFiles.Values.SelectMany(f => f.Descriptions).ToList();
        manifest.Coverage["stat-descriptions"] = new CategoryCoverage
        {
            Total = described.Count,
            Official = described.Count(d => d.Ru.Count > 0 && !SameTexts(d)),
            SameAsEnglish = described.Count(d => d.Ru.Count > 0 && SameTexts(d)),
            Missing = described.Count(d => d.Ru.Count == 0)
        };
        missing["stat-descriptions"] = described.Where(d => d.Ru.Count == 0).Select(d => d.Stats[0] + ": " + d.En.FirstOrDefault()?.T).ToList();
        manifest.ContentVersion = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString())))[..16].ToLowerInvariant();
        File.WriteAllBytes(Path.Combine(staging, LanguagePack.ManifestFile),
            JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions(LanguagePack.Json) { WriteIndented = true }));
        if (LanguagePack.TryLoad(staging, out var problem) is null) throw new InvalidDataException("собранный пакет не прошёл проверку: " + problem);
        PackInstaller.Replace(staging, Path.GetFullPath(output));
        return new PackBuildReport(manifest, missing, Path.GetFullPath(output));
    }

    private static bool SameTexts(PackDescription d) => d.Ru.Select(b => b.T).SequenceEqual(d.En.Select(b => b.T));

    private static Dictionary<string, PackStatFile> PackStats(string extraction, List<string> warnings)
    {
        var root = Path.Combine(extraction, "data", "statdescriptions");
        if (!Directory.Exists(root)) throw new InvalidDataException("в извлечении нет data/statdescriptions");
        var result = new SortedDictionary<string, PackStatFile>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(root, "*.csd", SearchOption.AllDirectories))
        {
            var virtualPath = "data/statdescriptions/" + Path.GetRelativePath(root, path).Replace('\\', '/').ToLowerInvariant();
            try
            {
                var parsed = StatDescriptionFile.Parse(virtualPath, File.ReadAllText(path, Encoding.Unicode));
                result[virtualPath] = new PackStatFile
                {
                    Includes = parsed.Includes,
                    Descriptions = parsed.Descriptions.Select(d => new PackDescription
                    {
                        Stats = d.Stats,
                        En = d.In(StatDescriptionFile.English).Select(LanguagePack.Pack).ToList(),
                        Ru = d.In(StatDescriptionFile.Russian).Select(LanguagePack.Pack).ToList()
                    }).ToList()
                };
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException)
            {
                warnings.Add($"{virtualPath}: {ex.Message}");
            }
        }
        if (!result.ContainsKey("data/statdescriptions/stat_descriptions.csd"))
            throw new InvalidDataException("не разобран основной файл описаний stat_descriptions.csd");
        return new Dictionary<string, PackStatFile>(result);
    }

    private static CategoryCoverage Coverage(List<GameEntry> list, string category, Dictionary<string, List<string>> missing)
    {
        var coverage = new CategoryCoverage();
        var gaps = new List<string>();
        foreach (var entry in list)
        {
            var textual = category is GameCategory.Flavour;
            var en = textual ? entry.TextEn : entry.En;
            var ru = textual ? entry.TextRu : entry.Ru;
            if (string.IsNullOrWhiteSpace(en)) continue;
            coverage.Total++;
            if (string.IsNullOrWhiteSpace(ru)) { coverage.Missing++; gaps.Add($"{entry.Id}: {en}"); }
            else if (ru == en) coverage.SameAsEnglish++;
            else coverage.Official++;
        }
        missing[category] = gaps;
        return coverage;
    }

    private static string? Text(string value) => GameMarkup.Plain(value) is { Length: > 0 } plain ? plain : null;

    private static GameEntry Entry(string id, string en, string ru, bool keepMarkup = false) => new()
    {
        Id = id, En = keepMarkup ? en : GameMarkup.Plain(en), Ru = keepMarkup ? ru : GameMarkup.Plain(ru)
    };

    private static (string Client, int Files) ReadExtraction(string extraction)
    {
        var path = Path.Combine(extraction, "extraction.json");
        if (!File.Exists(path)) throw new InvalidDataException("это не папка извлечения: нет extraction.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var client = root.TryGetProperty("client", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString()! : "unknown";
        var files = root.GetProperty("files");
        // The extracted files must be the ones the extractor wrote.
        var count = 0;
        foreach (var file in files.EnumerateObject())
        {
            var local = Path.Combine(extraction, file.Name.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(local) || new FileInfo(local).Length != file.Value.GetProperty("size").GetInt64())
                throw new InvalidDataException("извлечение неполное: " + file.Name);
            count++;
        }
        return (client, count);
    }
}

/// <summary>Swaps a verified pack into place, keeping the previous one for rollback.</summary>
public static class PackInstaller
{
    public const string Previous = ".previous";

    public static void Replace(string staging, string target)
    {
        var backup = target + Previous;
        if (Directory.Exists(target))
        {
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            Directory.Move(target, backup);
        }
        Directory.Move(staging, target);
    }

    /// <summary>Restores the pack replaced last; false when there is none or it does not pass verification.</summary>
    public static bool Rollback(string target)
    {
        var backup = target + Previous;
        if (!Directory.Exists(backup) || LanguagePack.TryLoad(backup, out _) is null) return false;
        var aside = target + ".rolled-back";
        if (Directory.Exists(aside)) Directory.Delete(aside, true);
        if (Directory.Exists(target)) Directory.Move(target, aside);
        Directory.Move(backup, target);
        if (Directory.Exists(aside)) Directory.Move(aside, backup);
        return true;
    }
}
