using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using ExileCore.Core.Gear;

namespace ExileCore.Core.Advisor;

/// <summary>
/// The user's own targets. Nothing here has a universal default: a goal that is not set is reported as N/A,
/// never as a failure.
/// </summary>
public sealed record AdvisorGoals(string DpsMetric = "CombinedDPS", double? Dps = null, double? Ehp = null,
    double? Life = null, double? EnergyShield = null, double? ElementalResist = null, double? ChaosResist = null,
    double? MaxHit = null, double? HitChance = null, bool Sustain = true,
    double OffenceWeight = 1, double DefenceWeight = 1, double ResourceWeight = 0.5, double RequirementsWeight = 1,
    ImmutableArray<MetricFloor> Floors = default, ImmutableArray<MetricRetention> Retain = default,
    bool KeepSkill = true, bool KeepRequirements = true,
    int FreePoints = 0, int FreeAscendancy = 0, int MaxRespec = 0, int SupportSockets = 0,
    decimal Budget = 0, decimal Reserve = 0, bool LineageSupports = false, bool LowerTiers = false)
{
    public static readonly string[] Elements = ["Fire", "Cold", "Lightning"];

    /// <summary>Hard upper limits the user set, for example on mana cost.</summary>
    public ImmutableArray<MetricCeiling> Ceilings { get; init; }

    public void Validate()
    {
        if (OffenceWeight < 0 || DefenceWeight < 0 || ResourceWeight < 0 || RequirementsWeight < 0)
            throw new ArgumentException("Веса не могут быть отрицательными.");
        if (FreePoints < 0 || FreeAscendancy < 0 || MaxRespec < 0)
            throw new ArgumentException("Количество очков не может быть отрицательным.");
        if (SupportSockets is < 0 or > 6) throw new ArgumentException("Гнёзд поддержки может быть от 0 до 6.");
        if (Budget < 0 || Reserve < 0 || Reserve > Budget)
            throw new ArgumentException("Бюджет и резерв неотрицательны, резерв не больше бюджета.");
    }
}

public sealed record ArchetypeTag(string Name, string Evidence);

public static class ArchetypeDetector
{
    private static readonly (string Type, string Flag, string Name)[] Delivery =
    [
        ("Attack", "attack", "Атака"), ("Spell", "spell", "Заклинание"), ("Projectile", "projectile", "Снаряды"),
        ("Melee", "melee", "Ближний бой"), ("Area", "area", "Область"), ("Channel", "", "Поддерживаемое"),
        ("SummonsTotem", "totem", "Тотем"), ("Trapped", "trap", "Ловушка"), ("RemoteMined", "mine", "Мина"),
        ("CreatesMinion", "minion", "Приспешники"), ("Triggered", "triggered", "Срабатывающее")
    ];

    public static readonly (string Key, string Name)[] DamageTypes =
        [("Physical", "Физический"), ("Fire", "Огонь"), ("Cold", "Холод"), ("Lightning", "Молния"), ("Chaos", "Хаос")];

    /// <summary>Several tags may apply at once; each carries the engine fact it comes from.</summary>
    public static IReadOnlyList<ArchetypeTag> Detect(BuildFacts facts)
    {
        var tags = new List<ArchetypeTag>();
        var profile = facts.Profile;
        if (facts.Skill is { } skill)
        {
            foreach (var (type, flag, name) in Delivery)
                if (profile.Type(type)) tags.Add(new(name, $"PoB2: тип умения {type} у «{skill}»."));
                else if (flag.Length > 0 && profile.Flag(flag)) tags.Add(new(name, $"PoB2: признак {flag} у «{skill}»."));
        }
        if (profile.HasMinion && tags.All(t => t.Name != "Приспешники"))
            tags.Add(new("Приспешники", "PoB2 рассчитывает приспешника."));

        var shares = DamageShares(facts);
        foreach (var (name, share) in shares.Where(s => s.Share >= 0.2))
            tags.Add(new("Урон: " + name, $"{share:P0} среднего урона удара (StoredCombinedAvg)."));
        var combined = facts.Metric("CombinedDPS");
        foreach (var (key, name) in new[] { ("IgniteDPS", "Поджог"), ("PoisonDPS", "Яд"), ("BleedDPS", "Кровотечение"),
                     ("TotalDot", "Периодический урон") })
            if (facts.Metric(key) is double dot && dot > 0 && combined > 0 && dot / combined >= 0.2)
                tags.Add(new(name, $"{key} = {Number(dot)} из CombinedDPS {Number(combined.Value)}."));
        if (facts.Metric("CritChance") is double crit && crit >= 20)
            tags.Add(new("Критический урон", $"Шанс крита {Number(crit)}% (порог метки 20%)."));

        var life = facts.Metric("Life") ?? 0;
        var shield = facts.Metric("EnergyShield") ?? 0;
        if (life > 0 || shield > 0)
            tags.Add(shield >= life ? new("Энергетический щит", $"ES {Number(shield)} ≥ здоровья {Number(life)}.")
                : shield >= life * 0.25 ? new("Здоровье + ES", $"ES {Number(shield)}, здоровье {Number(life)}.")
                : new("Здоровье", $"Здоровье {Number(life)}, ES {Number(shield)}."));
        var armour = facts.Metric("Armour") ?? 0;
        var evasion = facts.Metric("Evasion") ?? 0;
        if (armour > 0 && armour >= evasion * 2) tags.Add(new("Броня", $"Броня {Number(armour)}, уклонение {Number(evasion)}."));
        else if (evasion > 0 && evasion >= armour * 2) tags.Add(new("Уклонение", $"Уклонение {Number(evasion)}, броня {Number(armour)}."));
        else if (armour > 0 && evasion > 0) tags.Add(new("Броня + уклонение", $"Броня {Number(armour)}, уклонение {Number(evasion)}."));
        if (profile.Weapon1 is { } weapon && profile.Type("Attack"))
            tags.Add(new(weapon == "None" ? "Без оружия" : "Оружие: " + weapon, "Тип оружия основной руки по PoB2."));
        foreach (var keystone in profile.Keystones ?? [])
            tags.Add(new("Ключевое: " + keystone, "Выделенный ключевой узел."));
        return tags;
    }

    public static IReadOnlyList<(string Name, double Share)> DamageShares(BuildFacts facts)
    {
        var values = DamageTypes.Select(t => (t.Name, Value: facts.Metric(t.Key + "StoredCombinedAvg") ?? 0)).ToArray();
        var total = values.Sum(v => v.Value);
        return total <= 0 ? [] : values.Where(v => v.Value > 0).OrderByDescending(v => v.Value)
            .Select(v => (v.Name, v.Value / total)).ToArray();
    }

    private static string Number(double value) => value.ToString("#,0.##", CultureInfo.CurrentCulture);
}

/// <summary>Finds problems from engine facts and the user's goals.</summary>
public static partial class HealthAnalyzer
{
    private static readonly string[] CoreSlots =
        ["Weapon 1", "Helmet", "Body Armour", "Gloves", "Boots", "Amulet", "Ring 1", "Ring 2", "Belt"];

    private static readonly string[] ConditionPrefixes = ["condition", "buff", "use", "multiplier", "override"];

    private static readonly (string Key, string Name)[] Resists =
        [("Fire", "огню"), ("Cold", "холоду"), ("Lightning", "молнии"), ("Chaos", "хаосу")];

    /// <summary>A configuration input that assumes a combat situation the build state does not guarantee.</summary>
    public static bool IsConditionalInput(ConfigFact input) =>
        ConditionPrefixes.Any(p => input.Name.StartsWith(p, StringComparison.Ordinal)) &&
        input.Value.ToString() is not ("" or "False" or "false" or "0" or "None" or "NONE");

    public static IReadOnlyList<BuildIssue> Analyze(BuildFacts facts, AdvisorGoals goals)
    {
        var issues = new List<BuildIssue>();
        Requirements(facts, issues);
        Offence(facts, goals, issues);
        Defence(facts, goals, issues);
        Resources(facts, goals, issues);
        Skills(facts, issues);
        Passives(facts, issues);
        Equipment(facts, issues);
        Configuration(facts, issues);
        var order = 0;
        foreach (var warning in facts.Warnings)
            issues.Add(new($"POB-WARNING-{++order}", IssueCategory.Data, Severity.Medium, "Предупреждение PoB2", warning,
                "Проверьте это место в билде.", Verification.Verified));
        return issues.OrderBy(i => i.Severity).ThenBy(i => i.Category).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();
    }

    private static void Requirements(BuildFacts facts, List<BuildIssue> issues)
    {
        var index = 0;
        foreach (var blocking in facts.Blocking)
        {
            var match = AttributeRequirement().Match(blocking);
            if (match.Success)
            {
                var attribute = match.Groups[1].Value;
                var needed = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var have = facts.Metric(attribute);
                var name = attribute switch { "Str" => "Сила", "Dex" => "Ловкость", _ => "Интеллект" };
                issues.Add(new("REQ-" + attribute, IssueCategory.Attributes, Severity.Critical, $"Не хватает характеристики: {name}",
                    have is double value ? $"Нужно {Number(needed)}, есть {Number(value)} (не хватает {Number(needed - value)})."
                        : $"Нужно {Number(needed)}.",
                    "Добавьте характеристику узлом дерева или предметом, либо смените камень или предмет.", Verification.Verified, attribute));
            }
            else
                issues.Add(new($"REQ-{++index}", IssueCategory.Requirements, Severity.Critical, "Требование PoB2 не выполнено",
                    blocking, "Пока требование не выполнено, билд в игре не соберётся.", Verification.Verified));
        }
    }

    private static void Offence(BuildFacts facts, AdvisorGoals goals, List<BuildIssue> issues)
    {
        if (facts.Skill is null)
        {
            issues.Add(new("OFF-NOSKILL", IssueCategory.Offence, Severity.Critical, "Основное умение не определено",
                "PoB2 не вернул активное умение.", "Выберите основное умение в билде.", Verification.Verified));
            return;
        }
        var metric = goals.DpsMetric;
        var dps = facts.Metric(metric) ?? (facts.Profile.HasMinion ? facts.Metric("Minion." + metric) : null);
        if (dps is null)
            issues.Add(new("OFF-NODPS", IssueCategory.Data, Severity.Info, $"{metric} недоступен",
                "PoB2 не рассчитывает эту метрику для выбранного умения.", "Выберите другую метрику урона.",
                Verification.Unsupported, metric));
        else if (dps <= 0)
            issues.Add(new("OFF-ZERO", IssueCategory.Offence, Severity.High, $"{metric} равен нулю",
                $"Умение «{facts.Skill}» не наносит урон в текущей конфигурации по расчёту PoB2.",
                "Проверьте оружие, камень и выбранную часть умения.", Verification.Verified, metric));
        else if (goals.Dps is double wanted && dps < wanted)
            issues.Add(new("OFF-GOAL", IssueCategory.Offence, Severity.High, "Урон ниже вашей цели",
                $"{metric} {Number(dps.Value)} из {Number(wanted)}.", "Сравните камни поддержки, пассивы и экипировку.",
                Verification.Verified, metric));
        if (facts.Metric("HitChance") is double hit && facts.Profile.Type("Attack") && hit < 100)
        {
            var below = goals.HitChance is double goal && hit < goal;
            issues.Add(new("OFF-HIT", IssueCategory.Offence, below ? Severity.High : Severity.Info, "Часть атак промахивается",
                $"Шанс попадания {Number(hit)}%" + (goals.HitChance is double g ? $", цель {Number(g)}%." : "."),
                "Меткость повышает шанс попадания.", Verification.Verified, "HitChance"));
        }
    }

    private static void Defence(BuildFacts facts, AdvisorGoals goals, List<BuildIssue> issues)
    {
        foreach (var (element, name) in Resists)
        {
            var value = facts.Metric(element + "Resist");
            if (value is null) continue;
            var goal = element == "Chaos" ? goals.ChaosResist : goals.ElementalResist;
            var missing = facts.Metric($"Missing{element}Resist") ?? 0;
            if (goal is double wanted && value < wanted)
                issues.Add(new("DEF-RES-" + element, IssueCategory.Defence, Severity.High, $"Сопротивление {name} ниже цели",
                    $"{Number(value.Value)}% из {Number(wanted)}%.", "Добавьте сопротивление экипировкой или узлом.",
                    Verification.Verified, element + "Resist"));
            else if (value < 0)
                issues.Add(new("DEF-RES-" + element, IssueCategory.Defence, Severity.High, $"Отрицательное сопротивление {name}",
                    $"{Number(value.Value)}%: персонаж получает увеличенный урон этого типа.",
                    "Добавьте сопротивление экипировкой или узлом.", Verification.Verified, element + "Resist"));
            else if (goal is null && missing > 0)
                issues.Add(new("DEF-RES-" + element, IssueCategory.Defence, element == "Chaos" ? Severity.Low : Severity.Medium,
                    $"Сопротивление {name} ниже максимума", $"{Number(value.Value)}%, до максимума {Number(missing)} п. п.",
                    "Задайте цель по сопротивлениям, если это для вас проблема.", Verification.Verified, element + "Resist"));
            if (facts.Metric(element + "ResistOverCap") is double over && over > 0)
                issues.Add(new("DEF-OVER-" + element, IssueCategory.Defence, Severity.Info, $"Запас сопротивления {name}",
                    $"{Number(over)} п. п. выше максимума: их можно обменять на другие свойства.",
                    "Учитывайте при замене экипировки.", Verification.Verified, element + "ResistOverCap"));
        }
        Goal("DEF-EHP", "TotalEHP", goals.Ehp, "Эффективный запас здоровья");
        Goal("DEF-LIFE", "Life", goals.Life, "Здоровье");
        Goal("DEF-ES", "EnergyShield", goals.EnergyShield, "Энергетический щит");
        var hits = ArchetypeDetector.DamageTypes
            .Select(t => (t.Name, Key: t.Key + "MaximumHitTaken", Value: facts.Metric(t.Key + "MaximumHitTaken")))
            .Where(h => h.Value.HasValue).OrderBy(h => h.Value).ToArray();
        if (hits.Length > 0)
        {
            var weakest = hits[0];
            var below = goals.MaxHit is double goal && weakest.Value < goal;
            issues.Add(new("DEF-MAXHIT", IssueCategory.Defence, below ? Severity.High : Severity.Info,
                "Самый слабый тип удара: " + weakest.Name,
                string.Join(" · ", hits.Select(h => $"{h.Name} {Number(h.Value!.Value)}")) +
                (goals.MaxHit is double g ? $" · цель {Number(g)}" : ""),
                "Это наибольший одиночный удар, который PoB2 считает переживаемым.", Verification.Verified, weakest.Key));
        }

        void Goal(string id, string key, double? wanted, string name)
        {
            if (wanted is not double goal || facts.Metric(key) is not double value || value >= goal) return;
            issues.Add(new(id, IssueCategory.Defence, Severity.High, name + " ниже цели",
                $"{Number(value)} из {Number(goal)}.", "Сравните пассивы и экипировку.", Verification.Verified, key));
        }
    }

    private static void Resources(BuildFacts facts, AdvisorGoals goals, List<BuildIssue> issues)
    {
        foreach (var (resource, name, regenKeys, gainKey) in new[]
                 {
                     ("Mana", "маны", new[] { "NetManaRegen", "ManaRegenRecovery" }, "ManaLeechGainRate"),
                     ("Life", "здоровья", new[] { "NetLifeRegen", "LifeRegenRecovery" }, "LifeLeechGainRate"),
                     ("ES", "энергощита", new[] { "NetEnergyShieldRegen", "EnergyShieldRegenRecovery" }, "EnergyShieldLeechGainRate")
                 })
        {
            var cost = facts.Metric(resource + "Cost");
            var pool = facts.Metric(resource == "ES" ? "EnergyShield" : resource + "Unreserved");
            if (cost > 0 && pool is double available && cost > available)
                issues.Add(new($"RES-{resource}-POOL", IssueCategory.Resources, Severity.Critical, $"Запаса {name} не хватает на одно применение",
                    $"Стоимость {Number(cost.Value)}, свободно {Number(available)}.",
                    "Уменьшите стоимость или резервирование.", Verification.Verified, resource + "Cost"));
            if (!goals.Sustain || !facts.Flags.Contains(resource + "PerSecondHasCost") ||
                facts.Metric(resource + "PerSecondCost") is not double spend || spend <= 0) continue;
            var regen = regenKeys.Select(facts.Metric).FirstOrDefault(v => v.HasValue);
            if (regen is null)
            {
                issues.Add(new($"RES-{resource}-UNKNOWN", IssueCategory.Resources, Severity.Info, $"Восстановление {name} неизвестно",
                    $"Расход {Number(spend)}/с.", "Проверьте раздел «Расчёты».", Verification.Unverified, resource + "PerSecondCost"));
                continue;
            }
            if (spend <= regen) continue;
            var onHit = facts.Metric(gainKey) ?? 0;
            var covered = spend <= regen + onHit;
            issues.Add(new($"RES-{resource}-SUSTAIN", IssueCategory.Resources, covered ? Severity.Medium : Severity.High,
                covered ? $"Расход {name} покрывается только при попаданиях" : $"Расход {name} выше восстановления",
                $"Расход {Number(spend)}/с при непрерывном применении, постоянное восстановление {Number(regen.Value)}/с" +
                (onHit > 0 ? $", от похищения и попаданий {Number(onHit)}/с (только пока удары достигают цели)." : "."),
                "Паузы, фляги и эффекты вне конфигурации здесь не учтены.",
                covered ? Verification.Conditional : Verification.Estimated, resource + "PerSecondCost"));
        }
    }

    private static void Skills(BuildFacts facts, List<BuildIssue> issues)
    {
        foreach (var group in facts.Profile.Groups ?? [])
        foreach (var gem in group.Gems ?? [])
        {
            var id = $"SKILL-{group.Index}-{gem.Position}";
            if (!gem.Known)
                issues.Add(new(id, IssueCategory.Skills, Severity.High, $"PoB2 не знает камень «{gem.Name}»",
                    $"Группа {group.Index}.", "Его действие не входит в расчёт.", Verification.Unsupported));
            else if (gem.Message is { Length: > 0 } message)
                issues.Add(new(id, IssueCategory.Skills, Severity.Medium, $"Замечание PoB2 к камню «{gem.Name}»",
                    message, "Проверьте камень.", Verification.Verified));
            else if (group.Index == facts.Profile.MainGroup && gem.Support && gem.Enabled && !gem.Applied)
                issues.Add(new(id, IssueCategory.Skills, Severity.Medium, $"Поддержка «{gem.Name}» не действует на основное умение",
                    "PoB2 не включил её в расчёт основного умения (несовместима, перекрыта другой или действует на другое умение группы).",
                    "Сравните замену во вкладке «Умения».", Verification.Verified));
            else if (group.Index == facts.Profile.MainGroup && !gem.Enabled)
                issues.Add(new(id, IssueCategory.Skills, Severity.Info, $"Камень «{gem.Name}» выключен",
                    "Он не участвует в расчёте.", "Включите, если используете его в игре.", Verification.Verified));
        }
    }

    private static void Passives(BuildFacts facts, List<BuildIssue> issues)
    {
        if (facts.Profile.Progress is not { } points) return;
        if (points.Used > points.Maximum)
            issues.Add(new("PASSIVE-LIMIT", IssueCategory.Passives, Severity.Critical, "Выделено больше пассивных очков, чем возможно",
                $"{points.Used} из {points.Maximum}.", "Уберите лишние узлы.", Verification.Verified));
        if (points.Ascendancy > points.AscendancyMaximum)
            issues.Add(new("PASSIVE-ASC-LIMIT", IssueCategory.Passives, Severity.Critical, "Выделено больше очков восхождения, чем возможно",
                $"{points.Ascendancy} из {points.AscendancyMaximum}.", "Уберите лишние узлы.", Verification.Verified));
        if (points.RequiredLevel > facts.Level)
            issues.Add(new("PASSIVE-LEVEL", IssueCategory.Passives, Severity.Info, "Дерево рассчитано на более высокий уровень",
                $"По оценке PoB2 выделенные очки соответствуют уровню {points.RequiredLevel}, в билде {facts.Level}.",
                "Очки от заданий зависят от прохождения.", Verification.Estimated));
    }

    private static void Equipment(BuildFacts facts, List<BuildIssue> issues)
    {
        var empty = CoreSlots.Where(slot => !facts.Worn.ContainsKey(slot)).ToArray();
        if (empty.Length > 0)
            issues.Add(new("EQUIP-EMPTY", IssueCategory.Equipment, Severity.Low, "Пустые слоты экипировки",
                string.Join(", ", empty), "Любой подходящий предмет заполнит пробел.", Verification.Verified));
    }

    private static void Configuration(BuildFacts facts, List<BuildIssue> issues)
    {
        foreach (var input in facts.Profile.Config ?? [])
            if (!input.Known)
                issues.Add(new("CONFIG-UNKNOWN-" + input.Name, IssueCategory.Configuration, Severity.Info,
                    $"Неизвестная настройка «{input.Name}»", "Этой версии PoB2 она неизвестна.",
                    "Её влияние на расчёт не подтверждено.", Verification.Unverified));
            else if (IsConditionalInput(input))
                issues.Add(new("CONFIG-" + input.Name, IssueCategory.Configuration, Severity.Info,
                    "Расчёт предполагает условие: " + input.Label.TrimEnd(':', '?', ' '),
                    $"Значение: {input.Value}.", "Приложение не проверяет, выполняется ли условие в бою.",
                    Verification.Conditional));
    }

    private static string Number(double value) => value.ToString("#,0.##", CultureInfo.CurrentCulture);

    [GeneratedRegex(@"^(Str|Dex|Int) ≥ (\d+)")]
    private static partial Regex AttributeRequirement();
}

public sealed record ScorePart(string Name, double Weight, int Met, int Total, IReadOnlyList<string> Details)
{
    public double? Score => Total == 0 ? null : 100d * Met / Total;
}

public sealed record QualityScore(IReadOnlyList<ScorePart> Parts, double? Total)
{
    public string Explanation => Total is null ? "N/A: нет ни одной заданной цели с известным значением." :
        "Доля выполненных ваших целей по группам, взвешенная вашими весами. Это не оценка силы билда.";
}

public static class QualityScorer
{
    /// <summary>Share of the user's own goals that the calculation meets. Unknown or unset goals are not counted.</summary>
    public static QualityScore Score(BuildFacts facts, AdvisorGoals goals)
    {
        var parts = new List<ScorePart>
        {
            Part("Требования", goals.RequirementsWeight,
                [("Все требования PoB2 выполнены", facts.Blocking.Count == 0),
                 ..facts.Profile.Progress is { } p
                     ? new (string, bool?)[] { ("Очки пассивов в пределах", p.Used <= p.Maximum && p.Ascendancy <= p.AscendancyMaximum) } : []]),
            Part("Урон", goals.OffenceWeight,
                [AtLeast(goals.DpsMetric, goals.Dps), AtLeast("HitChance", goals.HitChance)]),
            Part("Защита", goals.DefenceWeight,
                [AtLeast("TotalEHP", goals.Ehp), AtLeast("Life", goals.Life), AtLeast("EnergyShield", goals.EnergyShield),
                 ..AdvisorGoals.Elements.Select(e => AtLeast(e + "Resist", goals.ElementalResist)),
                 AtLeast("ChaosResist", goals.ChaosResist), MaxHit()]),
            Part("Ресурсы", goals.ResourceWeight, goals.Sustain ? [Sustain("Mana", "NetManaRegen", "ManaRegenRecovery"),
                Sustain("Life", "NetLifeRegen", "LifeRegenRecovery")] : [])
        };
        var known = parts.Where(p => p.Score.HasValue && p.Weight > 0).ToArray();
        double? total = known.Length == 0 ? null : known.Sum(p => p.Score!.Value * p.Weight) / known.Sum(p => p.Weight);
        return new(parts, total);

        (string, bool?) AtLeast(string metric, double? goal) => goal is double wanted
            ? ($"{metric} ≥ {wanted:G}", facts.Metric(metric) is double value ? value >= wanted : null) : ("", null);
        (string, bool?) MaxHit()
        {
            if (goals.MaxHit is not double wanted) return ("", null);
            var hits = ArchetypeDetector.DamageTypes.Select(t => facts.Metric(t.Key + "MaximumHitTaken"))
                .Where(v => v.HasValue).ToArray();
            return ($"Любой удар до {wanted:G}", hits.Length == 0 ? null : hits.Min() >= wanted);
        }
        (string, bool?) Sustain(string resource, string net, string regen) =>
            facts.Flags.Contains(resource + "PerSecondHasCost") && facts.Metric(resource + "PerSecondCost") is double spend &&
            (facts.Metric(net) ?? facts.Metric(regen)) is double gain
                ? ($"Расход {resource} не выше постоянного восстановления", spend <= gain) : ("", null);

        static ScorePart Part(string name, double weight, IEnumerable<(string Name, bool? Met)> checks)
        {
            var known = checks.Where(c => c.Met.HasValue).ToArray();
            return new(name, weight, known.Count(c => c.Met == true), known.Length,
                known.Select(c => (c.Met == true ? "✓ " : "✗ ") + c.Name).ToArray());
        }
    }
}
