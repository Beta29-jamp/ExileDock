using System.Text.RegularExpressions;

namespace ExileCore.Core.SmartPrice;

/// <summary>Pseudo stat computed from the item's own lines (the trade site sums the same lines on its side).</summary>
public sealed record PseudoValue(string Id, string Label, double Value, List<string> Contributors)
{
    public List<ResolvedStat> Stats { get; init; } = [];
}

public static class PseudoStats
{
    private static readonly string[] Elements = ["fire", "cold", "lightning"];

    public static List<PseudoValue> Compute(IEnumerable<ResolvedStat> stats, TradeSchema? schema = null)
    {
        var res = new Dictionary<string, double> { ["fire"] = 0, ["cold"] = 0, ["lightning"] = 0, ["chaos"] = 0 };
        var attr = new Dictionary<string, double> { ["strength"] = 0, ["dexterity"] = 0, ["intelligence"] = 0 };
        double allAttr = 0, life = 0, mana = 0, es = 0, move = 0;
        var resCount = new HashSet<string>();
        var contributors = new Dictionary<string, List<ResolvedStat>>();
        void Note(string key, ResolvedStat s)
        {
            if (!contributors.TryGetValue(key, out var list)) contributors[key] = list = [];
            list.Add(s);
        }
        foreach (var s in stats)
        {
            if (s.Value is not { } v || s.Def.IsLocal) continue;
            var text = s.Def.TextEn.ToLowerInvariant().Replace("+", "");
            Match m;
            if (text == "#% to all elemental resistances")
            {
                foreach (var e in Elements) { res[e] += v; resCount.Add(e); Note("res:" + e, s); }
                Note("res", s);
            }
            else if ((m = Regex.Match(text, @"^#% to (fire|cold|lightning|chaos) resistance$")).Success)
            {
                res[m.Groups[1].Value] += v; resCount.Add(m.Groups[1].Value); Note("res", s); Note("res:" + m.Groups[1].Value, s);
            }
            else if ((m = Regex.Match(text, @"^#% to (fire|cold|lightning|chaos) and (fire|cold|lightning|chaos) resistances$")).Success)
            {
                res[m.Groups[1].Value] += v; res[m.Groups[2].Value] += v;
                resCount.Add(m.Groups[1].Value); resCount.Add(m.Groups[2].Value); Note("res", s);
                Note("res:" + m.Groups[1].Value, s); Note("res:" + m.Groups[2].Value, s);
            }
            else if (text == "# to all attributes") { allAttr += v; foreach (var k in attr.Keys) { attr[k] += v; Note("attr:" + k, s); } Note("attr", s); }
            else if ((m = Regex.Match(text, @"^# to (strength|dexterity|intelligence)$")).Success) { attr[m.Groups[1].Value] += v; Note("attr", s); Note("attr:" + m.Groups[1].Value, s); }
            else if ((m = Regex.Match(text, @"^# to (strength|dexterity|intelligence) and (strength|dexterity|intelligence)$")).Success)
            {
                attr[m.Groups[1].Value] += v; attr[m.Groups[2].Value] += v; Note("attr", s);
                Note("attr:" + m.Groups[1].Value, s); Note("attr:" + m.Groups[2].Value, s);
            }
            else if (text == "# to maximum life") { life += v; Note("life", s); }
            else if (text == "# to maximum mana") { mana += v; Note("mana", s); }
            else if (text == "# to maximum energy shield") { es += v; Note("es", s); }
            else if (text == "#% increased movement speed") { move += v; Note("move", s); }
        }
        var list = new List<PseudoValue>();
        List<ResolvedStat> C(string key) => contributors.TryGetValue(key, out var l) ? l : [];
        void Add(string id, string label, double value, string key)
        {
            if (Math.Abs(value) < 1e-9) return;
            if (schema is not null && schema.ById(id) is null) return;
            var from = C(key);
            list.Add(new PseudoValue(id, label, value, from.Select(s => s.Line.DisplayText()).ToList()) { Stats = from });
        }
        var elemental = Elements.Sum(e => res[e]);
        Add("pseudo.pseudo_total_elemental_resistance", "+#% к сопротивлению стихиям (сумма)", elemental, "res");
        if (Math.Abs(res["chaos"]) > 1e-9) Add("pseudo.pseudo_total_resistance", "+#% ко всем сопротивлениям (сумма)", elemental + res["chaos"], "res");
        foreach (var (element, label) in new[] { ("fire", "огню"), ("cold", "холоду"), ("lightning", "молнии"), ("chaos", "хаосу") })
            Add($"pseudo.pseudo_total_{element}_resistance", $"+#% к сопротивлению {label} (сумма)", res[element], "res:" + element);
        if (resCount.Count > 1) Add("pseudo.pseudo_count_resistances", "# сопротивлений", resCount.Count, "res");
        Add("pseudo.pseudo_total_attributes", "+# к характеристикам (сумма)", attr.Values.Sum(), "attr");
        foreach (var (a, label) in new[] { ("strength", "силе"), ("dexterity", "ловкости"), ("intelligence", "интеллекту") })
            Add($"pseudo.pseudo_total_{a}", $"+# к {label} (сумма)", attr[a], "attr:" + a);
        Add("pseudo.pseudo_total_life", "+# к максимуму здоровья (сумма)", life, "life");
        Add("pseudo.pseudo_total_mana", "+# к максимуму маны (сумма)", mana, "mana");
        Add("pseudo.pseudo_total_energy_shield", "+# к максимуму энергетического щита (сумма)", es, "es");
        Add("pseudo.pseudo_increased_movement_speed", "#% повышение скорости передвижения", move, "move");
        return list;
    }

    private static readonly Regex RarityText = new(@"^#% increased Rarity of Items found$", RegexOptions.IgnoreCase);

    /// <summary>
    /// Totals the trade site has no filter for (item rarity from several modifiers). They are shown for information only;
    /// no filter id is made up for them.
    /// </summary>
    public static List<PseudoValue> Informational(IEnumerable<ResolvedStat> stats)
    {
        var rarity = stats.Where(s => s.Value is not null && RarityText.IsMatch(s.Def.TextEn)).ToList();
        return rarity.Count < 2
            ? []
            : [new PseudoValue("", "#% к редкости предметов (сумма)", rarity.Sum(s => s.Value!.Value), rarity.Select(s => s.Line.DisplayText()).ToList()) { Stats = rarity }];
    }
}

/// <summary>Importance of a modifier for the item's category, with the reason shown in the table.</summary>
public static class ModifierScorer
{
    private sealed record Rule(string Pattern, double Score, string Reason, PriceCategoryKind[]? Only = null);

    private static readonly PriceCategoryKind[] Attack = [PriceCategoryKind.AttackWeapon, PriceCategoryKind.Quiver];
    private static readonly PriceCategoryKind[] Caster = [PriceCategoryKind.CasterWeapon, PriceCategoryKind.Focus];
    private static readonly PriceCategoryKind[] Jewellery = [PriceCategoryKind.Ring, PriceCategoryKind.Amulet, PriceCategoryKind.Belt];
    private static readonly PriceCategoryKind[] Armour =
        [PriceCategoryKind.Body, PriceCategoryKind.Helmet, PriceCategoryKind.Gloves, PriceCategoryKind.Boots, PriceCategoryKind.Shield, PriceCategoryKind.Focus];

    private static readonly Rule[] Rules =
    [
        new(@"level of all (spell|minion|melee|projectile|attack)? ?skills|to level of all", 10, "уровень умений — главный модификатор цены"),
        new(@"increased physical damage", 9, "основной множитель физического урона оружия", Attack),
        new(@"adds # to # physical damage", 9, "плоский физический урон оружия", Attack),
        new(@"adds # to # (fire|cold|lightning|chaos) damage", 7, "плоский урон стихий оружия", Attack),
        new(@"increased attack speed", 7, "скорость атаки оружия", Attack),
        new(@"critical hit chance", 6, "шанс критического удара"),
        new(@"critical (damage|hit) bonus|critical damage", 5, "бонус критического урона"),
        new(@"increased spell damage", 8, "урон от чар для заклинателя", Caster),
        new(@"increased (fire|cold|lightning|chaos) damage", 6, "урон стихии для заклинателя", Caster),
        new(@"increased cast speed", 7, "скорость сотворения чар", Caster),
        new(@"to spirit|increased spirit", 8, "дух — редкий модификатор"),
        new(@"movement speed", 9, "скорость передвижения обуви", [PriceCategoryKind.Boots]),
        new(@"to maximum life", 8, "здоровье ценится почти на всех предметах"),
        new(@"to (fire|cold|lightning) resistance|elemental resistances|to (fire|cold|lightning) and", 7, "сопротивления стихиям"),
        new(@"to chaos resistance|and chaos resistances", 7, "сопротивление хаосу встречается реже"),
        new(@"to maximum energy shield", 6, "энергетический щит"),
        new(@"increased (armour|evasion rating|energy shield)|increased armour and|increased evasion rating and", 6, "процент защиты предмета", Armour),
        new(@"to (armour|evasion rating)", 5, "плоская защита предмета", Armour),
        new(@"rarity of items", 6, "редкость предметов ценится на украшениях", Jewellery),
        new(@"adds # to # (physical|fire|cold|lightning|chaos) damage to attacks", 6, "добавленный урон атак на украшении",
            [PriceCategoryKind.Ring, PriceCategoryKind.Amulet, PriceCategoryKind.Gloves]),
        new(@"increased (fire|cold|lightning|chaos|physical|spell|elemental) damage", 5, "увеличение урона на украшении", Jewellery),
        new(@"to maximum mana", 4, "мана на украшении", Jewellery),
        new(@"to (strength|dexterity|intelligence)|to all attributes", 4, "характеристики"),
        new(@"to maximum mana", 3, "мана"),
        new(@"accuracy", 2, "точность"),
        new(@"(life|mana) (gained|leech|on kill|regeneration)", 2, "восполнение")
    ];

    public static (double Score, string Reason) Score(PriceCategory category, ResolvedStat stat, PriceMod mod)
    {
        var text = stat.Def.TextEn.ToLowerInvariant().Replace("(local)", "").Replace("+", "").Trim();
        double score = 1;
        var reason = "второстепенный модификатор для этой категории";
        foreach (var rule in Rules)
        {
            if (rule.Only is not null && !rule.Only.Contains(category.Kind)) continue;
            if (!Regex.IsMatch(text, rule.Pattern)) continue;
            score = rule.Score;
            reason = rule.Reason;
            break;
        }
        if (stat.Def.Group == "rune") { score = Math.Max(0, score - 4); reason += "; руна — можно заменить"; }
        if (mod.Source == ModSource.Implicit) { score = Math.Max(0, score - 3); reason += "; собственное свойство базы"; }
        if (mod.Source is ModSource.Enchant or ModSource.Corruption) score = Math.Max(0, score - 1);
        if (mod.Source == ModSource.Fractured) { score += 0.5; reason += "; расколотый — не изменится при крафте"; }
        if (mod.GameTier is { } tier && tier <= 2) { score += 1; reason += $"; высокий тир (T{tier})"; }
        if (stat.Negated) { score = Math.Max(0, score - 3); reason = "отрицательное значение снижает цену"; }
        if (stat.Def.Group == "skill") score = 0;
        return (Math.Round(Math.Clamp(score, 0, 11), 1), reason);
    }
}

/// <summary>Builds the modifier table for an item: resolved stats, pseudo totals, item properties and open affixes.</summary>
public static class PriceRowBuilder
{
    public static List<FilterRow> Build(PriceItem item, TradeSchema schema, ITierResolver? tiers, out List<ResolvedMod> resolved)
    {
        resolved = schema.ResolveAll(item);
        var category = ItemCategories.Of(item);
        var rows = new List<FilterRow>();
        var baseEn = schema.TradeType(item) ?? item.BaseType;
        var index = 0;
        var keys = new Dictionary<ResolvedStat, string>(ReferenceEqualityComparer.Instance);
        // The plain description of a catalyst item shows raised values: a tier read from them would be too high.
        var boostedUnknown = item.CatalystKind is not null && !item.Advanced;
        foreach (var mod in resolved)
        {
            foreach (var stat in mod.Stats)
            {
                var (score, reason) = ModifierScorer.Score(category, stat, mod.Mod);
                // Crafted modifiers have their own ladders, not the natural ones.
                var skipTier = boostedUnknown && mod.Mod.Source != ModSource.Implicit || mod.Mod.Source == ModSource.Crafted;
                var tier = skipTier ? null : tiers?.Resolve(item, baseEn, stat, mod.Mod.Affix);
                var range = stat.Range ?? (tier is not null ? (tier.Min, tier.Max) : null);
                // Tier and roll quality describe the base roll, never the value raised by quality.
                var quality = RollQuality.Of(stat.BaseValue ?? stat.Value, range?.Min, range?.Max);
                if (quality is { } q && !item.IsUnique) score = Math.Round(score * (0.75 + 0.25 * q), 1);
                var note = stat.Line.ValueNote;
                if (mod.Mod.Source is ModSource.Crafted or ModSource.Desecrated)
                    note = Join(note, "Ищется фильтром явных свойств: он находит это свойство любого происхождения.");
                var key = $"m{index++}";
                keys[stat] = key;
                rows.Add(new FilterRow
                {
                    Key = key, Kind = FilterKind.Stat, TradeId = stat.Def.Id, Label = stat.Def.Display(item.Language), TextEn = stat.Def.TextEn,
                    ItemText = stat.Line.Text, ShownText = stat.Line.DisplayText(), Value = stat.Value, BaseValue = stat.BaseValue,
                    QualityApplied = stat.QualityApplied, ValueNote = note, Score = score, Reason = reason, Source = mod.Mod.Source,
                    Affix = mod.Mod.Affix, Tier = tier, GameTier = mod.Mod.GameTier, RollQuality = quality, RollRange = range,
                    Alternatives = stat.Alternatives,
                    Problem = stat.GroupFallback ? "Отдельного фильтра для этого типа нет — использован фильтр явного свойства." : null
                });
            }
            foreach (var line in mod.Unresolved)
                rows.Add(new FilterRow
                {
                    Key = $"m{index++}", Kind = FilterKind.Stat, Label = line.DisplayText(), ItemText = line.Text, ShownText = line.DisplayText(),
                    Value = line.Effective.Count > 0 ? line.Effective[0] : null, BaseValue = line.Values.Count > 0 ? line.Values[0] : null,
                    QualityApplied = line.QualityApplied, Resolved = false, Problem = TradeSchema.UnresolvedText, Source = mod.Mod.Source,
                    Affix = mod.Mod.Affix, Reason = "нет совпадения в каталоге торговой площадки"
                });
        }

        var all = resolved.SelectMany(r => r.Stats).ToList();
        List<string> Keys(PseudoValue p) => p.Stats.Select(s => keys.GetValueOrDefault(s)).OfType<string>().ToList();
        foreach (var pseudo in PseudoStats.Compute(all, schema))
        {
            var isSum = pseudo.Contributors.Count > 1 || pseudo.Id is "pseudo.pseudo_total_elemental_resistance" or "pseudo.pseudo_total_resistance";
            if (!isSum) continue;
            var score = pseudo.Id switch
            {
                "pseudo.pseudo_total_elemental_resistance" or "pseudo.pseudo_total_resistance" => 8.5,
                "pseudo.pseudo_total_life" => 8.5,
                "pseudo.pseudo_total_attributes" => 5,
                _ => 4
            };
            rows.Add(new FilterRow
            {
                Key = "p:" + pseudo.Id, Kind = FilterKind.Pseudo, TradeId = pseudo.Id, Label = pseudo.Label, Value = pseudo.Value,
                ItemText = string.Join(" + ", pseudo.Contributors), ShownText = Filled(pseudo.Label, pseudo.Value), Score = score,
                Source = ModSource.Explicit, ContributorKeys = Keys(pseudo),
                Reason = "сумма по всем строкам: находит предметы с тем же итогом, но другим набором модов"
            });
        }
        foreach (var info in PseudoStats.Informational(all))
            rows.Add(new FilterRow
            {
                Key = "i:rarity", Kind = FilterKind.Pseudo, Label = info.Label, Value = info.Value, InfoOnly = true,
                ItemText = string.Join(" + ", info.Contributors), ShownText = Filled(info.Label, info.Value), Source = ModSource.Explicit,
                ContributorKeys = Keys(info), Reason = "суммарного фильтра редкости на площадке нет — показано для информации"
            });

        AddProperties(item, category, rows);
        AddOpenAffixes(item, schema, rows);
        return rows;
    }

    private static void AddProperties(PriceItem item, PriceCategory category, List<FilterRow> rows)
    {
        void Add(string id, string label, double? value, double score, string reason)
        {
            if (value is not { } v || v <= 0) return;
            rows.Add(new FilterRow
            {
                Key = "q:" + id, Kind = FilterKind.Property, TradeId = id, Label = label, Value = Math.Round(v, 1),
                ItemText = $"{label}: {TradeQueryBuilder.Format(Math.Round(v, 1))}", ShownText = $"{label}: {TradeQueryBuilder.Format(Math.Round(v, 1))}",
                Score = score, Reason = reason
            });
        }
        if (item.Weapon is { } w)
        {
            Add("equipment_filters/pdps", "Физический DPS", w.PhysicalDps, category.Kind == PriceCategoryKind.AttackWeapon ? 9.5 : 3,
                "итоговый физический урон оружия");
            Add("equipment_filters/edps", "Стихийный DPS", w.ElementalDps, category.Kind == PriceCategoryKind.AttackWeapon ? 8 : 3,
                "итоговый урон стихий оружия");
            if (w.PhysicalDps is > 0 && w.ElementalDps is > 0)
                Add("equipment_filters/dps", "Общий DPS", w.TotalDps, 7, "сумма физического и стихийного урона");
        }
        if (!item.IsUnique)
        {
            Add("equipment_filters/ar", "Броня", item.Armour, category.IsArmour ? 6.5 : 2, "итоговая броня предмета");
            Add("equipment_filters/ev", "Уклонение", item.Evasion, category.IsArmour ? 6.5 : 2, "итоговое уклонение предмета");
            Add("equipment_filters/es", "Энергетический щит", item.EnergyShield, category.IsArmour ? 7 : 2, "итоговый щит предмета");
        }
        Add("equipment_filters/spirit", "Дух", item.Spirit, 7, "дух предмета");
        Add("equipment_filters/block", "Шанс блока", item.Block, 3, "шанс блока щита");
        if (item.SocketCount > 0)
            Add("equipment_filters/rune_sockets", "Гнёзда для рун", item.SocketCount, 2, "число гнёзд");
    }

    private static void AddOpenAffixes(PriceItem item, TradeSchema schema, List<FilterRow> rows)
    {
        // Free slots are offered only when the text says which affix every modifier is.
        if (item.Corrupted || item.Affixes() is not { } affixes) return;
        var max = item.Rarity != ItemRarity.Rare ? 1 : ItemCategories.Of(item).Kind == PriceCategoryKind.Jewel ? 2 : 3;
        void Add(string id, string label, int open)
        {
            if (open <= 0 || schema.ById(id) is null) return;
            rows.Add(new FilterRow
            {
                Key = "o:" + id, Kind = FilterKind.Pseudo, TradeId = id, Label = label, Value = open, ItemText = $"{label}: {open}",
                ShownText = $"{label}: {open}", Score = 2, Reason = "свободные места для крафта повышают цену базы"
            });
        }
        Add("pseudo.pseudo_number_of_empty_prefix_mods", "Свободные префиксы", max - affixes.Prefixes);
        Add("pseudo.pseudo_number_of_empty_suffix_mods", "Свободные суффиксы", max - affixes.Suffixes);
    }

    private static string Filled(string template, double value)
    {
        var at = template.IndexOf('#');
        return at < 0 ? template : template[..at] + TradeQueryBuilder.Format(value) + template[(at + 1)..];
    }

    private static string Join(string? first, string second) => first is { Length: > 0 } ? first + " " + second : second;

    /// <summary>
    /// Applies a profile. Quick and Broad keep the rows the user chose (or choose automatically): Quick searches from the
    /// item's own values, Broad loosens every bound by 10%. Exact and Base have their own choice. Custom changes nothing.
    /// </summary>
    public static void ApplyProfile(PriceQueryState state, PriceItem item, PriceProfile profile, int maxAutoMods = 4)
    {
        state.Profile = profile;
        state.MaxAutoMods = maxAutoMods;
        var category = ItemCategories.Of(item);
        state.IncludeBaseType = !(category.IsJewellery || category.Kind == PriceCategoryKind.Jewel) || item.IsUnique ||
                                profile is PriceProfile.Exact or PriceProfile.CraftingBase;
        if (profile == PriceProfile.Custom) return;
        ItemFilters.ApplyDefaults(state, item, profile);
        foreach (var row in state.Rows) row.Enabled = false;
        state.WidenPercent = 0;
        switch (profile)
        {
            case PriceProfile.Quick or PriceProfile.Broad:
                state.RangeMode = RangeMode.Percent;
                state.RangePercent = 100;
                state.WidenPercent = profile == PriceProfile.Broad ? 10 : 0;
                if (state.Selection is { } chosen)
                    foreach (var row in state.Rows) row.Enabled = row.Selectable && chosen.Contains(row.Key);
                else Preselect(state, item, maxAutoMods);
                break;
            case PriceProfile.Exact:
                state.RangeMode = RangeMode.Percent;
                state.RangePercent = 100;
                foreach (var row in state.Rows.Where(r => r.Selectable && r.Kind != FilterKind.Pseudo && r.Score > 0 &&
                                                          !(r.Kind == FilterKind.Property && r.Score < 5)))
                    row.Enabled = true;
                break;
            case PriceProfile.CraftingBase:
                state.RangeMode = RangeMode.MinOnly;
                foreach (var row in state.Rows.Where(r => r.Selectable && (r.Source == ModSource.Fractured || r.Key.StartsWith("o:"))))
                    row.Enabled = true;
                break;
        }
        RangeCalculator.Apply(state);
    }

    /// <summary>
    /// The user switched a row on or off. In Quick and Broad the choice is remembered for both; editing an Exact or Base
    /// choice makes it the user's own (Custom).
    /// </summary>
    public static void SetEnabled(PriceQueryState state, FilterRow row, bool enabled)
    {
        row.Enabled = enabled && row.Selectable;
        if (state.Profile is PriceProfile.Quick or PriceProfile.Broad)
        {
            state.Selection = state.Rows.Where(r => r.Enabled).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
            return;
        }
        state.Profile = PriceProfile.Custom;
    }

    /// <summary>The user typed bounds for a row; null leaves that side open.</summary>
    public static void SetBounds(PriceQueryState state, FilterRow row, double? min, double? max)
    {
        row.IsManual = true;
        // The typed numbers are what is searched now; a later Broad profile loosens them.
        row.ManualMin = min;
        row.ManualMax = max;
        row.Min = min;
        row.Max = max;
    }

    /// <summary>Back to the item's header values, the automatic choice of rows and the profile's ranges.</summary>
    public static void RestoreAuto(PriceQueryState state, PriceItem item)
    {
        ItemFilters.Reset(state);
        state.Selection = null;
        foreach (var row in state.Rows)
        {
            row.IsManual = false;
            row.ManualMin = row.ManualMax = null;
        }
        var profile = state.Profile == PriceProfile.Custom ? PriceProfile.Quick : state.Profile;
        ApplyProfile(state, item, profile, state.MaxAutoMods);
    }

    /// <summary>Single rows that an enabled total already includes: searching both counts the same property twice.</summary>
    public static List<(FilterRow Total, List<FilterRow> Parts)> Redundant(PriceQueryState state) =>
        state.Rows.Where(r => r.Enabled && r.Selectable && r.Kind == FilterKind.Pseudo && r.ContributorKeys.Count > 0)
            .Select(total => (total, state.Rows.Where(r => r.Enabled && total.ContributorKeys.Contains(r.Key)).ToList()))
            .Where(pair => pair.Item2.Count > 0).ToList();

    /// <summary>
    /// Picks up to N rows by score. A pseudo total replaces the single lines it sums (resistances, attributes), so the
    /// search finds items with the same total split differently. Uniques use their rolled lines only in the Exact profile.
    /// </summary>
    public static void Preselect(PriceQueryState state, PriceItem item, int max)
    {
        if (item.Unidentified) return;
        if (item.IsUnique)
        {
            // A unique is found by its name; only lines with a visible roll range (advanced text) say how good this copy is.
            foreach (var row in state.Rows.Where(r => r.Selectable && r.Kind == FilterKind.Stat && r.RollRange is { } range &&
                                                      Math.Abs(range.Max - range.Min) > 1e-9 && r.Source != ModSource.Implicit)
                         .OrderByDescending(r => r.Score).Take(max))
                row.Enabled = true;
            return;
        }
        var candidates = state.Rows.Where(r => r.Selectable && r.Score >= 3).OrderByDescending(r => r.Score).ToList();
        var chosen = new List<FilterRow>();
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var pseudoRes = candidates.FirstOrDefault(r => r.TradeId == "pseudo.pseudo_total_elemental_resistance");
        // The catalogue's English text decides: the Russian wording differs ("к сопротивлению всем стихиям").
        var resLines = state.Rows.Where(r => r.Kind == FilterKind.Stat && r.Resolved && ResistanceText(r.TextEn + " " + r.Label + " " + r.ItemText)).ToList();
        if (pseudoRes is not null && resLines.Count >= 2) foreach (var r in resLines) covered.Add(r.Key);
        else if (pseudoRes is not null) covered.Add(pseudoRes.Key);
        var pseudoAttr = candidates.FirstOrDefault(r => r.TradeId == "pseudo.pseudo_total_attributes");
        if (pseudoAttr is not null) covered.Add(pseudoAttr.Key);
        foreach (var pseudo in candidates.Where(r => r.Kind == FilterKind.Pseudo && r.TradeId != "pseudo.pseudo_total_elemental_resistance"))
            covered.Add(pseudo.Key);
        foreach (var row in candidates)
        {
            if (chosen.Count >= max) break;
            if (covered.Contains(row.Key)) continue;
            // Weapon DPS already contains the local damage and attack speed lines: counting both would count them twice.
            if (row.Kind == FilterKind.Stat && chosen.Any(c => c.TradeId == "equipment_filters/pdps") && LocalPhysical.IsMatch(row.TextEn)) continue;
            if (row.Kind == FilterKind.Stat && chosen.Any(c => c.TradeId == "equipment_filters/edps") && LocalElemental.IsMatch(row.TextEn)) continue;
            // Armour, evasion and energy shield of the item already contain its local defence lines.
            if (row.Kind == FilterKind.Stat && LocalDefence.IsMatch(row.TextEn) &&
                chosen.Any(c => c.TradeId is "equipment_filters/ar" or "equipment_filters/ev" or "equipment_filters/es")) continue;
            if (row.TradeId is "equipment_filters/ar" or "equipment_filters/ev" or "equipment_filters/es" &&
                chosen.Any(c => c.Kind == FilterKind.Stat && LocalDefence.IsMatch(c.TextEn))) continue;
            // Total DPS is the sum of physical and elemental DPS: one or the other, never both.
            if (row.TradeId == "equipment_filters/dps" && chosen.Any(c => c.TradeId is "equipment_filters/pdps" or "equipment_filters/edps")) continue;
            chosen.Add(row);
        }
        foreach (var row in chosen) row.Enabled = true;
    }

    private static readonly Regex LocalPhysical = new(@"^(#% increased Physical Damage|Adds # to # Physical Damage|#% increased Attack Speed \(Local\))$",
        RegexOptions.IgnoreCase);
    private static readonly Regex LocalDefence = new(
        @"^#%? (to|increased) (maximum )?(Armour|Evasion Rating|Energy Shield)( and (Armour|Evasion Rating|Energy Shield|Evasion))?( \(Local\))?$",
        RegexOptions.IgnoreCase);
    private static readonly Regex LocalElemental = new(@"^Adds # to # (Fire|Cold|Lightning) Damage$", RegexOptions.IgnoreCase);

    private static bool ResistanceText(string text) =>
        Regex.IsMatch(text, "(fire|cold|lightning|elemental) resistance|сопротивлени[а-я]* (всем )?(огню|холоду|молнии|стихиям)", RegexOptions.IgnoreCase) &&
        !Regex.IsMatch(text, "chaos|хаос", RegexOptions.IgnoreCase) && !text.Contains("сумма") && !text.Contains("total");
}
