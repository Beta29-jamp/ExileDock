using System.Text.RegularExpressions;

namespace ExileCore.Core.SmartPrice;

/// <summary>One trade stat from the trade site's stat catalogue (the id is shared by the English and Russian catalogues).</summary>
public sealed class TradeStatDef
{
    public string Id { get; init; } = "";
    /// <summary>Catalogue group: explicit, implicit, fractured, crafted, enchant, rune, desecrated, pseudo, skill, sanctum.</summary>
    public string Group { get; init; } = "";
    public string TextEn { get; init; } = "";
    public string? TextRu { get; set; }
    public bool IsLocal { get; init; }
    public int Placeholders { get; init; }
    public string Display(string lang) => lang == "ru" && !string.IsNullOrEmpty(TextRu) ? TextRu! : TextEn;
}

/// <summary>A modifier line matched to a trade stat. Value is what the trade filter compares (the average for "# to #").</summary>
public sealed class ResolvedStat
{
    public ModLine Line { get; init; } = new();
    public TradeStatDef Def { get; init; } = new();
    public double? Value { get; init; }
    /// <summary>The same number as written by the item text (the base roll in the advanced description).</summary>
    public double? BaseValue { get; init; }
    /// <summary>Roll range of the base value shown by the advanced item text, averaged the same way as the value.</summary>
    public (double Min, double Max)? Range { get; init; }
    /// <summary>Percent quality added to reach <see cref="Value"/>.</summary>
    public double QualityApplied { get; init; }
    /// <summary>The item says "reduced"/"уменьшение" and the catalogue only has "increased": the value is negated.</summary>
    public bool Negated { get; init; }
    public List<string> Alternatives { get; init; } = [];
    public bool GroupFallback { get; init; }
}

public sealed class ResolvedMod
{
    public PriceMod Mod { get; init; } = new();
    public List<ResolvedStat> Stats { get; } = [];
    public List<ModLine> Unresolved { get; } = [];
    public string? Problem { get; set; }
    public bool IsResolved => Stats.Count > 0 && Unresolved.Count == 0;
}

/// <summary>
/// The trade site's stat, item and filter catalogues (English plus Russian), used to resolve item text into real trade ids.
/// Ids are never invented: a line that does not match a catalogue text is reported as unresolved.
/// </summary>
/// <summary>
/// The English names behind a Russian item name or base type, as the client's own tables pair them (the language pack).
/// The trade site's item catalogues carry no ids and list items in different orders, so they cannot pair the languages.
/// </summary>
public interface IRussianItemNames
{
    IReadOnlyList<string> BaseTypes(string russian);
    /// <summary>The bases found inside a magic item's name, which wraps the base in affix words; the longest one.</summary>
    IReadOnlyList<string> BaseTypesWithin(string russianName);
    IReadOnlyList<string> Uniques(string russian);
}

public sealed class TradeSchema
{
    public const string UnresolvedText = "Не удалось определить торговый фильтр для этого свойства";

    private readonly Dictionary<string, TradeStatDef> _byId = new(StringComparer.Ordinal);
    // normalized text → stats; English and Russian keys share one table (the scripts never collide).
    private readonly Dictionary<string, List<TradeStatDef>> _byText = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _typeGroup = new(StringComparer.OrdinalIgnoreCase);
    // English unique name → the base types the catalogue lists it on.
    private readonly Dictionary<string, HashSet<string>> _uniqueBases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads Russian item names; without it only English items get a base type and a name in their search.</summary>
    public IRussianItemNames? ClientNames { get; set; }

    public int Count => _byId.Count;
    public bool HasRussian { get; private set; }
    public DateTimeOffset LoadedAt { get; private set; } = DateTimeOffset.UtcNow;
    public IEnumerable<TradeStatDef> All => _byId.Values;

    public static TradeSchema Build(TradeStatsRoot en, TradeStatsRoot? ru = null, TradeItemsRoot? itemsEn = null)
    {
        var schema = new TradeSchema();
        foreach (var group in en.Result)
            foreach (var entry in group.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Text) || schema._byId.ContainsKey(entry.Id)) continue;
                var text = entry.Text.Trim();
                var def = new TradeStatDef
                {
                    // The catalogue group id is the filter family ("rune" entries carry type "augment").
                    Id = entry.Id, Group = string.IsNullOrEmpty(group.Id) ? entry.Type : group.Id, TextEn = text,
                    IsLocal = text.EndsWith("(Local)", StringComparison.OrdinalIgnoreCase),
                    Placeholders = Regex.Matches(text, "#").Count
                };
                schema._byId[def.Id] = def;
                schema.Index(text, def);
            }
        if (ru is not null)
            foreach (var entry in ru.Result.SelectMany(g => g.Entries))
            {
                if (!schema._byId.TryGetValue(entry.Id, out var def) || string.IsNullOrWhiteSpace(entry.Text)) continue;
                def.TextRu = entry.Text.Trim();
                schema.Index(def.TextRu, def);
                schema.HasRussian = true;
            }
        if (itemsEn is not null)
            foreach (var group in itemsEn.Result)
                foreach (var entry in group.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Type)) continue;
                    schema._typeGroup.TryAdd(entry.Type, group.Id);
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    if (!schema._uniqueBases.TryGetValue(entry.Name, out var bases))
                        schema._uniqueBases[entry.Name] = bases = new(StringComparer.OrdinalIgnoreCase);
                    bases.Add(entry.Type);
                }
        return schema;
    }

    private void Index(string text, TradeStatDef def)
    {
        foreach (var key in Keys(text))
        {
            if (!_byText.TryGetValue(key, out var list)) _byText[key] = list = [];
            if (!list.Contains(def)) list.Add(def);
        }
    }

    /// <summary>Text keys of a catalogue entry: as written, and without the "(Local)" / «(локально)» marker the item text never shows.</summary>
    private static IEnumerable<string> Keys(string text)
    {
        var key = NormalizeLines(text);
        if (key.Length == 0) yield break;
        yield return key;
        // English "(Local)", Russian «(На предмете)».
        var stripped = Regex.Replace(key, @"\s*\((local|на предмете)\)", "", RegexOptions.IgnoreCase).Trim();
        if (stripped != key && stripped.Length > 0) yield return stripped;
    }

    public static string NormalizeLines(string text) =>
        string.Join("\n", text.Replace("\r", "").Split('\n').Select(TextUtil.NormalizeStat).Where(l => l.Length > 0));

    public TradeStatDef? ById(string id) => _byId.TryGetValue(id, out var def) ? def : null;

    /// <summary>
    /// The English base type the trade site lists for a base as item text writes it, or null when it cannot be told for
    /// certain. A unique's name tells apart bases that share one Russian name.
    /// </summary>
    public string? EnglishType(string type, string? uniqueName = null)
    {
        if (_typeGroup.ContainsKey(type)) return type;
        var found = Listed(ClientNames?.BaseTypes(type), _typeGroup.ContainsKey);
        if (found.Count > 1 && uniqueName is not null && EnglishName(uniqueName) is { } unique && _uniqueBases.TryGetValue(unique, out var bases))
            found = found.Where(bases.Contains).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>The English name of a unique item, or null when it cannot be told for certain.</summary>
    public string? EnglishName(string name)
    {
        if (_uniqueBases.ContainsKey(name)) return name;
        var found = Listed(ClientNames?.Uniques(name), _uniqueBases.ContainsKey);
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>The base type of the item's search: the item's own on an English item, resolved or null on a Russian one.</summary>
    public string? TradeType(PriceItem item)
    {
        if (item.Language != "ru") return item.BaseType;
        if (EnglishType(item.BaseType, item.IsUnique ? item.Name : null) is { } type) return type;
        if (item.Rarity != ItemRarity.Magic) return null;
        var within = Listed(ClientNames?.BaseTypesWithin(item.BaseType), _typeGroup.ContainsKey);
        return within.Count == 1 ? within[0] : null;
    }

    /// <summary>The unique's name of the item's search: resolved or null on a Russian item.</summary>
    public string? TradeName(PriceItem item) => item.Language != "ru" ? item.Name : EnglishName(item.Name);

    private static List<string> Listed(IReadOnlyList<string>? names, Func<string, bool> listed) =>
        names?.Where(listed).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];

    /// <summary>The English base type where it is known, otherwise the text as given (tiers, icons, reports).</summary>
    public string TypeForTrade(string type) => EnglishType(type) ?? type;
    public bool KnowsType(string type) => EnglishType(type) is not null;
    public string? ItemGroup(string type) => EnglishType(type) is { } english ? _typeGroup[english] : null;

    /// <summary>
    /// The filter family a modifier is searched in. The trade site's explicit filters also match crafted, desecrated and
    /// fractured modifiers (checked against live results), so crafted and desecrated lines are searched as explicit: how a
    /// modifier was made does not change what it does. Fractured keeps its own family because a fractured modifier cannot
    /// be changed and is priced differently.
    /// </summary>
    public static string GroupFor(ModSource source) => source switch
    {
        ModSource.Implicit => "implicit",
        ModSource.Fractured => "fractured",
        ModSource.Enchant or ModSource.Corruption => "enchant",
        ModSource.Rune => "rune",
        ModSource.Skill => "skill",
        _ => "explicit"
    };

    public List<ResolvedMod> ResolveAll(PriceItem item) => item.Mods.Select(m => Resolve(m, item)).ToList();

    public ResolvedMod Resolve(PriceMod mod, PriceItem item)
    {
        var result = new ResolvedMod { Mod = mod };
        var group = GroupFor(mod.Source);
        var local = LocalKinds(item);
        // A hybrid stat written on several lines can be one catalogue entry ("…\n…"); try the whole block first.
        if (mod.Lines.Count > 1 && Find(string.Join("\n", mod.Lines.Select(l => TextUtil.NormalizeStat(l.Clean))), group, local) is { } multi)
        {
            var values = mod.Lines.SelectMany(l => l.Effective).ToList();
            var written = mod.Lines.SelectMany(l => l.Values).ToList();
            var open = OpenNumbers(multi.Def, mod.Lines[0].Clean).Where(i => i < values.Count && i < written.Count).ToList();
            result.Stats.Add(new ResolvedStat
            {
                Line = mod.Lines[0], Def = multi.Def, Value = open.Count > 0 ? values[open[0]] : null,
                BaseValue = open.Count > 0 ? written[open[0]] : null, Alternatives = multi.Alternatives, GroupFallback = multi.Fallback,
                QualityApplied = mod.Lines[0].QualityApplied
            });
            return result;
        }
        foreach (var line in mod.Lines)
        {
            var resolved = ResolveLine(line, group, local);
            if (resolved is null) result.Unresolved.Add(line);
            else result.Stats.Add(resolved);
        }
        if (result.Unresolved.Count > 0) result.Problem = UnresolvedText;
        return result;
    }

    private ResolvedStat? ResolveLine(ModLine line, string group, (bool Weapon, bool Armour) local)
    {
        var key = TextUtil.NormalizeStat(line.Clean);
        if (key.Length == 0) return null;
        var negated = false;
        var hit = Find(key, group, local);
        if (hit is null && Opposite(key) is { } opposite)
        {
            hit = Find(opposite, group, local);
            negated = hit is not null;
        }
        if (hit is null) return null;
        var (value, written, range) = FilterValue(line, OpenNumbers(hit.Value.Def, line.Clean));
        if (negated)
        {
            value = -value;
            written = -written;
            if (range is { } r) range = (-r.Max, -r.Min);
        }
        return new ResolvedStat
        {
            Line = line, Def = hit.Value.Def, Value = value, BaseValue = written, Range = range, Negated = negated,
            Alternatives = hit.Value.Alternatives, GroupFallback = hit.Value.Fallback, QualityApplied = line.QualityApplied
        };
    }

    /// <summary>
    /// Trade filters compare one number: the value the item shows (quality included, as the trade site indexes it), or
    /// the average of "Adds # to #". The base value and its roll range stay separate for tiers and roll quality.
    /// </summary>
    internal static (double? Value, double? Base, (double Min, double Max)? Range) FilterValue(ModLine line, IReadOnlyList<int> open)
    {
        var at = open.Where(i => i < line.Values.Count).ToList();
        if (at.Count == 0) return (null, null, null);
        var effective = line.Effective.ToList();
        var value = at.Average(i => effective[i]);
        var written = at.Average(i => line.Values[i]);
        (double, double)? range = null;
        var ranges = at.Where(i => i < line.Ranges.Count).Select(i => line.Ranges[i]).ToList();
        if (ranges.Count == at.Count && ranges.All(r => r is not null))
            range = (ranges.Average(r => r!.Value.Min), ranges.Average(r => r!.Value.Max));
        return (value, written, range);
    }

    /// <summary>
    /// Which of the numbers a stat's text writes are the item's own ("#"), by position. The others are fixed words of the
    /// stat: "Your Critical Damage Bonus is 250%" takes no value at all (a minimum of 250 matches no listing), and
    /// "Every 3 seconds, … Recover #%" only its second number.
    /// </summary>
    private static List<int> OpenNumbers(TradeStatDef def, string itemLine)
    {
        // The line is matched in its own language, and the two languages may order their numbers differently.
        var text = Regex.IsMatch(itemLine, "[А-Яа-яЁё]") && !string.IsNullOrEmpty(def.TextRu) ? def.TextRu! : def.TextEn;
        return Regex.Matches(text, @"#|(?<![#\w])\d+(?:[.,]\d+)?").Select((m, i) => m.Value == "#" ? i : -1).Where(i => i >= 0).ToList();
    }

    private static string? Opposite(string key)
    {
        (string From, string To)[] pairs =
        [
            ("reduced", "increased"), ("less", "more"), ("уменьшение", "повышение"), ("меньше", "больше"), ("снижение", "повышение")
        ];
        foreach (var (from, to) in pairs)
            if (Regex.IsMatch(key, $@"\b{from}\b"))
                return Regex.Replace(key, $@"\b{from}\b", to);
        return null;
    }

    private (TradeStatDef Def, List<string> Alternatives, bool Fallback)? Find(string key, string group, (bool Weapon, bool Armour) item)
    {
        if (!_byText.TryGetValue(key, out var candidates) || candidates.Count == 0) return null;
        var inGroup = candidates.Where(c => c.Group == group).ToList();
        var fallback = false;
        if (inGroup.Count == 0)
        {
            // A fractured line can lack its own id; some stats exist only as crafted or desecrated ones.
            inGroup = group switch
            {
                "fractured" => candidates.Where(c => c.Group == "explicit").ToList(),
                "explicit" => candidates.Where(c => c.Group is "desecrated" or "crafted").Take(1).ToList(),
                _ => []
            };
            fallback = inGroup.Count > 0 && group == "fractured";
        }
        if (inGroup.Count == 0) return null;
        var preferLocal = inGroup.Any(c => c.IsLocal && IsOwnStat(c, item));
        var ordered = inGroup.OrderBy(c => c.IsLocal == preferLocal ? 0 : 1).ToList();
        var best = ordered[0];
        var alternatives = ordered.Skip(1).Where(c => c.IsLocal == best.IsLocal).Select(c => c.Id).ToList();
        return (best, alternatives, fallback);
    }

    /// <summary>
    /// Items show their local stats without the "(Local)" marker. A local stat is the item's own only on the kind it
    /// changes: defences and block on armour pieces, accuracy and attack speed on weapons. Gloves with attack speed or
    /// accuracy carry the global stat, which is a different trade filter.
    /// </summary>
    private static bool IsOwnStat(TradeStatDef local, (bool Weapon, bool Armour) item)
    {
        var defence = Regex.IsMatch(local.TextEn, "Armour|Evasion|Energy Shield|Block", RegexOptions.IgnoreCase);
        return defence ? item.Armour : item.Weapon;
    }

    private (bool Weapon, bool Armour) LocalKinds(PriceItem item)
    {
        var category = ItemCategories.Of(item);
        if (category.Kind != PriceCategoryKind.Unknown) return (category.IsWeapon, category.IsArmour);
        // Item text without a class line (Path of Building): the trade item catalogue knows the base's group.
        var group = ItemGroup(item.BaseType);
        return (group == "weapon", group == "armour");
    }
}
