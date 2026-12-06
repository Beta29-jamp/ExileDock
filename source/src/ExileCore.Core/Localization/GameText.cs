using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>What kind of game entity a name is — the same English word can differ between kinds.</summary>
public enum GameKind
{
    Base, ItemClass, Currency, Unique, Item, Skill, Gem, GemTag, Passive, Ascendancy, Class, Buff, Keyword, Area, Mod
}

/// <summary>The stat description scope a modifier line belongs to.</summary>
public enum StatContext
{
    Item, Passive, Gem, Skill, Map, Relic, Tablet
}

public sealed record GameLine(string English, string Text, bool Translated, bool Ambiguous);

/// <param name="Exact">The lines came from the client's own row for this node, not from line-by-line translation.</param>
public sealed record PassiveText(string Name, IReadOnlyList<string> Lines, string? Flavour, string? Reminder, bool NameTranslated,
    int Untranslated, bool Exact);

/// <summary>
/// The single place the interface asks for game texts. It reads one verified language pack; without a pack (or for an
/// entity the pack does not have) the original English text is returned unchanged and noted as missing. Ids, calculation
/// input and trade queries never pass through here.
/// </summary>
public sealed partial class GameText : SmartPrice.IRussianItemNames
{
    private ILookup<string, string>? _baseOriginals;
    private ILookup<string, string>? _uniqueOriginals;

    private ILookup<string, string> Originals(string category) => _pack!.Entries(category).Where(e => e.En.Length > 0 && e.Ru.Length > 0)
        .ToLookup(e => Fold(GameMarkup.Plain(e.Ru)), e => GameMarkup.Plain(e.En));

    /// <summary>Every English base type the client pairs with this Russian one (a few share a Russian name).</summary>
    public IReadOnlyList<string> BaseTypes(string russian) => _pack is null ? []
        : (_baseOriginals ??= Originals(GameCategory.Bases))[Fold(russian)].Distinct(StringComparer.Ordinal).ToList();

    public IReadOnlyList<string> Uniques(string russian) => _pack is null ? []
        : (_uniqueOriginals ??= Originals(GameCategory.Uniques))[Fold(russian)].Distinct(StringComparer.Ordinal).ToList();

    public IReadOnlyList<string> BaseTypesWithin(string russianName)
    {
        if (_pack is null) return [];
        var name = " " + Fold(russianName) + " ";
        return (_baseOriginals ??= Originals(GameCategory.Bases)).Where(group => name.Contains(" " + group.Key + " ", StringComparison.Ordinal))
            .OrderByDescending(group => group.Key.Length).FirstOrDefault()?.Distinct(StringComparer.Ordinal).ToList() ?? [];
    }

    /// <summary>No localization: every text stays as the data wrote it.</summary>
    public static readonly GameText Original = new(null);

    private static readonly Dictionary<GameKind, string[]> Categories = new()
    {
        [GameKind.Base] = [GameCategory.Bases],
        [GameKind.ItemClass] = [GameCategory.ItemClasses],
        [GameKind.Currency] = [GameCategory.Currencies, GameCategory.Bases],
        [GameKind.Unique] = [GameCategory.Uniques],
        [GameKind.Item] = [GameCategory.Uniques, GameCategory.Bases],
        [GameKind.Skill] = [GameCategory.Skills, GameCategory.Gems],
        [GameKind.Gem] = [GameCategory.Gems, GameCategory.Skills],
        [GameKind.GemTag] = [GameCategory.GemTags],
        [GameKind.Passive] = [GameCategory.Passives],
        [GameKind.Ascendancy] = [GameCategory.Ascendancies],
        [GameKind.Class] = [GameCategory.Characters],
        [GameKind.Buff] = [GameCategory.Buffs],
        [GameKind.Keyword] = [GameCategory.Keywords],
        [GameKind.Area] = [GameCategory.Areas],
        [GameKind.Mod] = [GameCategory.ModNames]
    };

    private static readonly Dictionary<StatContext, string> Scopes = new()
    {
        [StatContext.Item] = "data/statdescriptions/stat_descriptions.csd",
        [StatContext.Passive] = "data/statdescriptions/passive_skill_stat_descriptions.csd",
        [StatContext.Gem] = "data/statdescriptions/gem_stat_descriptions.csd",
        [StatContext.Skill] = "data/statdescriptions/skill_stat_descriptions.csd",
        [StatContext.Map] = "data/statdescriptions/map_stat_descriptions.csd",
        [StatContext.Relic] = "data/statdescriptions/sanctum_relic_stat_descriptions.csd",
        [StatContext.Tablet] = "data/statdescriptions/tablet_stat_descriptions.csd"
    };

    private readonly LanguagePack? _pack;
    private readonly ConcurrentDictionary<string, Dictionary<string, GameEntry>> _byEnglish = new();
    private readonly ConcurrentDictionary<int, GameEntry?> _passives = new();
    private Dictionary<int, GameEntry>? _passiveIndex;
    private Dictionary<string, (string Ru, string? Gender)>? _suffixes;
    private Dictionary<string, string>? _prefixes;
    private readonly ConcurrentDictionary<(StatContext, string), Lazy<StatTranslator>> _translators = new();
    private readonly ConcurrentDictionary<(StatContext, bool, string), GameLine> _lines = new();
    private readonly ConcurrentDictionary<StatContext, Lazy<StatScope>> _scopes = new();

    /// <summary>Texts asked for and not found, as "kind|english": the source of the missing translation report.</summary>
    public ConcurrentDictionary<string, int> Missing { get; } = new(StringComparer.Ordinal);

    public GameText(LanguagePack? pack) => _pack = pack;

    public bool Active => _pack is not null;
    public LanguagePack? Pack => _pack;

    private Dictionary<string, GameEntry> Index(string category) => _byEnglish.GetOrAdd(category, c =>
    {
        var map = new Dictionary<string, GameEntry>(StringComparer.OrdinalIgnoreCase);
        if (_pack is null) return map;
        // Several rows can share an English name; the most common Russian form wins.
        foreach (var group in _pack.Entries(c).Where(e => e.En.Length > 0 && e.Ru.Length > 0).GroupBy(e => e.En, StringComparer.OrdinalIgnoreCase))
            map[group.Key] = group.GroupBy(e => e.Ru).OrderByDescending(g => g.Count()).First().First();
        return map;
    });

    /// <summary>The pack entry behind an English name, or null.</summary>
    public GameEntry? Entry(GameKind kind, string? english)
    {
        if (_pack is null || string.IsNullOrWhiteSpace(english)) return null;
        var key = english.Trim();
        foreach (var category in Categories[kind])
            if (Index(category).TryGetValue(key, out var entry)) return entry;
        return null;
    }

    /// <summary>The official Russian name, or null when the client has none.</summary>
    public string? Find(GameKind kind, string? english)
    {
        if (_pack is null || string.IsNullOrWhiteSpace(english)) return null;
        if (Entry(kind, english) is { } entry) return entry.Ru;
        var text = english.Trim();
        // "Uncut Skill Gem (Level 19)": the game's own item name followed by its level.
        if (LevelSuffix().Match(text) is { Success: true } level && Find(kind, level.Groups["n"].Value) is { } named)
            return $"{named} (уровень {level.Groups["l"].Value})";
        if (kind == GameKind.Item && RareName(text) is { } rare) return rare;
        return null;
    }

    /// <summary>The Russian name, or the original text when there is no official one (recorded as missing).</summary>
    public string Name(GameKind kind, string? english)
    {
        if (string.IsNullOrEmpty(english)) return english ?? "";
        if (Find(kind, english) is { } found) return found;
        if (_pack is not null && Latin().IsMatch(english)) Missing.AddOrUpdate($"{kind}|{english}", 1, (_, n) => n + 1);
        return english;
    }

    [GeneratedRegex(@"^(?<n>.+?)\s*\(Level (?<l>\d+)\)$")]
    private static partial Regex LevelSuffix();

    [GeneratedRegex("[A-Za-z]")]
    private static partial Regex Latin();

    /// <summary>
    /// A rare item's random name ("Storm Circle"): the game builds it from a prefix and a suffix word and agrees the
    /// adjective with the noun's gender. Only names made of exactly those official parts are composed.
    /// </summary>
    public string? RareName(string english)
    {
        if (_pack is null) return null;
        if (_prefixes is null || _suffixes is null)
        {
            var words = _pack.Entries(GameCategory.RareWords);
            _prefixes = words.Where(w => w.Group == "prefix").GroupBy(w => w.En.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Ru, StringComparer.OrdinalIgnoreCase);
            _suffixes = words.Where(w => w.Group == "suffix").GroupBy(w => w.En.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (Ru: g.First().Ru, g.First().Gender), StringComparer.OrdinalIgnoreCase);
        }
        var text = english.Trim();
        for (var space = text.IndexOf(' '); space > 0; space = text.IndexOf(' ', space + 1))
        {
            if (!_prefixes.TryGetValue(text[..space], out var prefix) || !_suffixes.TryGetValue(text[(space + 1)..].Trim(), out var suffix)) continue;
            var adjective = GameMarkup.Plain(GameMarkup.Inflect(prefix, suffix.Gender));
            var noun = GameMarkup.Plain(suffix.Ru).Trim();
            if (adjective.Length == 0 || noun.Length == 0) return null;
            return char.ToUpper(adjective[0]) + adjective[1..] + " " + noun;
        }
        return null;
    }

    private readonly ConcurrentDictionary<GameKind, Dictionary<string, string>> _byRussian = new();

    /// <summary>Russian name → original English name of one kind (for reading the Russian client's texts).</summary>
    public IReadOnlyDictionary<string, string> OriginalNames(GameKind kind) => _byRussian.GetOrAdd(kind, k =>
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_pack is null) return map;
        // Two English names with one Russian name cannot be told apart; such names are left out rather than guessed.
        foreach (var group in Categories[k].SelectMany(c => _pack.Entries(c)).Where(e => e.En.Length > 0 && e.Ru.Length > 0)
                     .GroupBy(e => e.Ru, StringComparer.OrdinalIgnoreCase))
        {
            var english = group.Select(e => e.En).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (english.Count == 1) map[group.Key] = english[0];
        }
        return map;
    });

    public string? OriginalName(GameKind kind, string? russian) =>
        russian is not null && OriginalNames(kind).TryGetValue(russian.Trim(), out var english) ? english : null;

    /// <summary>A passive node by its tree id (PassiveSkillGraphId).</summary>
    public GameEntry? Passive(int graphId)
    {
        if (_pack is null) return null;
        _passiveIndex ??= _pack.Entries(GameCategory.Passives).Where(p => p.Number is > 0)
            .GroupBy(p => p.Number!.Value).ToDictionary(g => g.Key, g => g.First());
        return _passives.GetOrAdd(graphId, id => _passiveIndex.GetValueOrDefault(id));
    }

    private StatScope? Scope(StatContext context) => _pack is null ? null
        : _scopes.GetOrAdd(context, c => new Lazy<StatScope>(() => StatScope.Of(Scopes[c], _pack.StatFiles))).Value;

    /// <summary>Russian description lines of stats with raw values (passive nodes), built from the game's templates.</summary>
    public StatText? Describe(IEnumerable<StatValue> stats, StatContext context, string language = StatDescriptionFile.Russian) =>
        Scope(context) is { } scope ? StatDescriber.Describe(scope, stats.Select(s => (s.Stat, (double)s.Value, (double)s.Value)), language) : null;

    private StatTranslator Translator(StatContext context, string from) => _translators.GetOrAdd((context, from), key => new Lazy<StatTranslator>(() =>
        new StatTranslator(Scope(key.Item1)!, key.Item2, key.Item2 == StatDescriptionFile.English ? StatDescriptionFile.Russian : StatDescriptionFile.English,
            key.Item2 == StatDescriptionFile.English ? TranslateName : null))).Value;

    private string? TranslateName(string captured, string template)
    {
        // "Whirling Assault" is both a skill and a passive: the wording around the name decides which is meant.
        GameKind[] order = template.Contains("Skill", StringComparison.Ordinal)
            ? [GameKind.Gem, GameKind.Skill, GameKind.Passive, GameKind.ItemClass, GameKind.Base]
            : [GameKind.Passive, GameKind.Skill, GameKind.ItemClass, GameKind.Base];
        foreach (var kind in order)
            if (Entry(kind, captured) is { Ru.Length: > 0 } entry) return entry.Ru;
        return null;
    }

    /// <summary>
    /// One modifier line as the game or Path of Building writes it, translated through the game's own description
    /// templates. An unknown or ambiguous line is returned as written.
    /// </summary>
    public GameLine Line(string english, StatContext context = StatContext.Item, bool preferLocal = false)
    {
        // Lines already in Russian (the Russian client) and lines without words stay as they are.
        if (_pack is null || string.IsNullOrWhiteSpace(english) || !Latin().IsMatch(english) || Cyrillic().IsMatch(english))
            return new GameLine(english, english, false, false);
        var line = Attempt(english, context, preferLocal);
        if (!line.Translated)
            Missing.AddOrUpdate($"{(line.Ambiguous ? "AmbiguousLine" : "Line")}|{english}", 1, (_, n) => n + 1);
        return line;
    }

    // A translation try that is not recorded as missing: a whole block is tried before its lines.
    private GameLine Attempt(string english, StatContext context, bool preferLocal) =>
        _lines.GetOrAdd((context, preferLocal, english), key => TranslateLine(key.Item3, key.Item1, key.Item2));

    [GeneratedRegex("[А-Яа-яЁё]")]
    private static partial Regex Cyrillic();

    /// <summary>A modifier of one or several lines for display: the whole block first, then line by line.</summary>
    public string Block(string? english, StatContext context = StatContext.Item, bool preferLocal = false)
    {
        if (_pack is null || string.IsNullOrEmpty(english)) return english ?? "";
        if (!english.Contains('\n')) return Line(english, context, preferLocal).Text;
        var whole = Attempt(english, context, preferLocal);
        return whole.Translated ? whole.Text : string.Join("\n", english.Split('\n').Select(l => Line(l.TrimEnd('\r'), context, preferLocal).Text));
    }

    // Tags Path of Building and the client append to a line.
    [GeneratedRegex(@"\s*\((?<t>implicit|rune|enchant|crafted|fractured|desecrated|augmented|corrupted|sanctified|mutated)\)\s*$|\s*(?<u>— Unscalable Value)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    private static readonly Dictionary<string, string> Tags = new(StringComparer.OrdinalIgnoreCase)
    {
        ["implicit"] = "собственное", ["rune"] = "руна", ["enchant"] = "зачарование", ["crafted"] = "ремесленное",
        ["fractured"] = "расколотое", ["desecrated"] = "очернённое", ["augmented"] = "усилено", ["corrupted"] = "осквернённое",
        ["sanctified"] = "освящённое", ["mutated"] = "изменённое"
    };

    private GameLine TranslateLine(string english, StatContext context, bool preferLocal)
    {
        var text = english.Trim();
        var tags = "";
        while (Tag().Match(text) is { Success: true } tag)
        {
            tags = (tag.Groups["u"].Success ? " — Неизменяемое значение" : $" ({Tags[tag.Groups["t"].Value]})") + tags;
            text = text[..tag.Index];
        }
        // Official composite wordings: a client string around a name or around an ordinary line.
        foreach (var template in ClientTemplates())
        {
            var match = template.Pattern.Match(text);
            if (!match.Success) continue;
            var wording = template.Russian;
            for (var i = 0; i < 2; i++)
            {
                var part = match.Groups["p" + i];
                if (!part.Success) continue;
                string? value;
                if (template.Inner == i)
                {
                    var inner = TranslateLine(part.Value, context, preferLocal);
                    value = inner.Translated ? inner.Text : null;
                }
                else value = int.TryParse(part.Value, out _) ? part.Value : Find(GameKind.Skill, part.Value) ?? Find(GameKind.Passive, part.Value);
                if (value is null) return Untranslated(english, false);
                wording = wording.Replace("{" + i + "}", value);
            }
            return new GameLine(english, wording + tags, true, false);
        }
        // The line's own scope first; content types with their own wording files are tried only for lines it does not know.
        var result = Translator(context, StatDescriptionFile.English).Translate(text, preferLocal);
        foreach (var other in context == StatContext.Item ? new[] { StatContext.Map, StatContext.Relic, StatContext.Tablet } : [StatContext.Item])
        {
            if (result.Status != LineStatus.NotFound) break;
            result = Translator(other, StatDescriptionFile.English).Translate(text, preferLocal);
        }
        return result.Status == LineStatus.Translated
            ? new GameLine(english, result.Text! + tags, true, false)
            : Untranslated(english, result.Status == LineStatus.Ambiguous);
    }

    private sealed record ClientTemplate(Regex Pattern, string Russian, int Inner);

    private List<ClientTemplate>? _templates;

    // Client strings that wrap a line of a modifier or node; the number is the placeholder holding a stat line (-1: none).
    // The more specific wording comes first.
    private static readonly (string Id, int Inner)[] TemplateIds =
    [
        ("ModStatJewelAddToSmall", 0), ("ModStatJewelAddToNotable", 0), ("ItemDisplayShamanOnly", 0),
        ("ItemDisplayGrantedSkill", -1), ("ItemDisplayGrantedSkillNoScaling", -1),
        ("PassiveNodeGrantsPassivePoints", -1), ("PassiveNodeGrantsPassivePoint", -1),
        ("PassiveNodeGrantsSpecialisationPoints", -1), ("PassiveNodeGrantsSpecialisationPoint", -1)
    ];

    private List<ClientTemplate> ClientTemplates()
    {
        if (_templates is not null) return _templates;
        var list = new List<ClientTemplate>();
        foreach (var (id, inner) in TemplateIds)
        {
            if (ClientEntry(id) is not { Ru.Length: > 0 } entry) continue;
            var english = GameMarkup.Plain(entry.En);
            var russian = GameMarkup.Plain(entry.Ru);
            // "Bonded:" stands before the line it marks.
            if (id == "ItemDisplayShamanOnly") (english, russian) = (english + " {0}", russian + " {0}");
            var pattern = "^" + Regex.Replace(Regex.Escape(english), @"\\\{(\d)\}", m => $"(?<p{m.Groups[1].Value}>.+?)") + "$";
            list.Add(new ClientTemplate(new Regex(pattern, RegexOptions.IgnoreCase), russian, inner));
        }
        return _templates = list;
    }

    private GameEntry? ClientEntry(string id)
    {
        if (_pack is null) return null;
        _strings ??= _pack.Entries(GameCategory.Strings).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return _strings.GetValueOrDefault(id);
    }

    private static GameLine Untranslated(string english, bool ambiguous) => new(english, english, false, ambiguous);

    /// <summary>The English wording of a Russian modifier line (items copied from the Russian client), or null.</summary>
    public string? ToEnglish(string russian, bool preferLocal = false) =>
        ReadRussian(russian, preferLocal) is { Status: LineStatus.Translated } result ? result.Text : null;

    /// <summary>A Russian modifier line matched against the item templates: its English wording and stat ids.</summary>
    public LineTranslation? ReadRussian(string russian, bool preferLocal = false) =>
        _pack is null ? null : Translator(StatContext.Item, StatDescriptionFile.Russian).Translate(russian.Trim(), preferLocal);

    private Dictionary<string, string>? _modTags;

    /// <summary>The English word of a modifier tag as a Russian item header lists it ("Огонь" → "Fire"), or null.</summary>
    public string? EnglishModTag(string russian)
    {
        if (_pack is null) return null;
        _modTags ??= _pack.Entries(GameCategory.ModTags).Where(e => e.En.Length > 0 && e.Ru.Length > 0)
            .GroupBy(e => Fold(e.Ru)).Where(g => g.Select(e => e.En).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().En);
        return _modTags.GetValueOrDefault(Fold(russian.Trim()));
    }

    private static readonly string[] Genders = ["MS", "FS", "NS", "MP", "FP", "NP"];
    private ILookup<string, GameEntry>? _affixes;

    /// <summary>
    /// The English affix name behind the one in a Russian modifier header. Several affixes can share a Russian word, so
    /// the header's kind and the stats of the lines below it narrow them down; null when that leaves more than one.
    /// </summary>
    public string? EnglishAffix(string russian, bool suffix, IReadOnlyCollection<string> stats)
    {
        if (_pack is null) return null;
        // The client agrees an adjective with the item's noun, so every form of it leads back to the affix.
        _affixes ??= _pack.Entries(GameCategory.ModNames).Where(e => e.En.Length > 0 && e.Ru.Length > 0)
            .SelectMany(e => Genders.Select(gender => Fold(GameMarkup.Plain(GameMarkup.Inflect(e.Ru, gender)).Trim())).Distinct()
                .Select(form => (form, e)))
            .ToLookup(pair => pair.form, pair => pair.e);
        var found = _affixes[Fold(russian.Trim())].ToList();
        List<GameEntry> Narrow(Func<GameEntry, bool> keep) => found.Where(keep).ToList() is { Count: > 0 } kept ? kept : found;
        found = Narrow(e => e.En.StartsWith("of ", StringComparison.Ordinal) == suffix);
        if (stats.Count > 0) found = Narrow(e => e.Stats?.Any(s => stats.Contains(s.Stat)) == true);
        var names = found.Select(e => GameMarkup.Plain(e.En)).Distinct(StringComparer.Ordinal).ToList();
        return names.Count == 1 ? names[0] : null;
    }

    private Dictionary<string, GameEntry>? _strings;

    /// <summary>A client interface string by its id (plain text), e.g. "ItemDisplayStringRarity".</summary>
    public string? ClientString(string id) => ClientEntry(id) is { Ru.Length: > 0 } entry ? GameMarkup.Plain(entry.Ru) : null;

    private readonly ConcurrentDictionary<(int, string, string), PassiveText> _nodes = new();

    /// <summary>
    /// A passive tree node as shown: <paramref name="name"/> and <paramref name="stats"/> are the node's English data from
    /// the calculation core's tree. When the client row of the same node id still describes exactly those lines, its
    /// Russian description is used; otherwise each line is translated on its own and unknown lines stay English.
    /// </summary>
    public PassiveText PassiveNode(int id, string name, IReadOnlyList<string> stats)
    {
        name = GameMarkup.Plain(name);
        var lines = stats.SelectMany(s => GameMarkup.Plain(s).Split('\n')).Where(l => l.Length > 0).ToList();
        if (_pack is null) return new PassiveText(name, lines, null, null, false, 0, false);
        return _nodes.GetOrAdd((id, name, string.Join("\n", lines)), _ =>
        {
            var row = Passive(id);
            // Node ids are reused between tree versions: the row counts only while it still carries this name.
            var same = row is not null && string.Equals(row.En, name, StringComparison.OrdinalIgnoreCase);
            var title = same && row!.Ru.Length > 0 ? row.Ru : Find(GameKind.Passive, name);
            var exact = false;
            IReadOnlyList<string>? russian = null;
            if (same && row!.Stats is { Count: > 0 } values &&
                Describe(values, StatContext.Passive, StatDescriptionFile.English) is { Undescribed.Count: 0 } english &&
                SameLines(english.Lines, lines) &&
                Describe(values, StatContext.Passive) is { Undescribed.Count: 0, Lines.Count: > 0 } translated)
            {
                russian = translated.Lines;
                exact = true;
            }
            var untranslated = 0;
            if (russian is null)
            {
                var result = new List<string>();
                // A description can span several lines of the node ("Maximum Life is 1" / "Immune to …").
                var whole = lines.Count > 1 ? Attempt(string.Join("\n", lines), StatContext.Passive, false) : null;
                if (whole is { Translated: true }) result.AddRange(whole.Text.Split('\n'));
                else
                    foreach (var line in lines)
                    {
                        var one = Line(line, StatContext.Passive);
                        if (!one.Translated) untranslated++;
                        result.AddRange(one.Text.Split('\n'));
                    }
                russian = result;
            }
            if (title is null && name.Length > 0) Missing.AddOrUpdate($"{GameKind.Passive}|{name}", 1, (_, n) => n + 1);
            return new PassiveText(title ?? name, russian, same ? row!.TextRu : null, same ? row!.NoteRu : null, title is not null, untranslated, exact);
        });
    }

    private static bool SameLines(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        static IEnumerable<string> Keys(IEnumerable<string> lines) => lines.Select(Fold).Order(StringComparer.Ordinal);
        return Keys(a).SequenceEqual(Keys(b));
    }

    /// <summary>Case-insensitive search over the Russian and the original text, treating ё as е.</summary>
    public static bool Matches(string query, params string?[] texts)
    {
        var wanted = Fold(query);
        return wanted.Length == 0 || texts.Any(t => t is not null && Fold(t).Contains(wanted, StringComparison.Ordinal));
    }

    public static string Fold(string text) => text.Trim().ToLowerInvariant().Replace('ё', 'е');
}
