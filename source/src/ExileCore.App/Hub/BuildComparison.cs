using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExileCore.Core.Advisor;
using System.Xml.Linq;

namespace ExileCore.App.Hub;

internal sealed record OptimizerRequest(string Xml, string Operation = "read", string? Item = null, string? Slot = null,
    int[]? Nodes = null, int[]? Choices = null, int Mode = 0, bool Remove = false, bool Alternate = false,
    int Budget = 5, bool Alternatives = false, GearChange[]? Equipment = null, string[]? Items = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Modification? Changes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Modification[]? Candidates = null);

internal sealed record GearChange(string Slot, string Item);
internal sealed record InspectedItem(string? Error, string? Name, string? Base, string? Rarity, string? Type, List<string> Slots);

internal sealed record OptimizerOutput(string? Error, string Runtime, string Lua, Dictionary<string, JsonElement> Outputs,
    List<string> Warnings, List<string> Blocking, string? Skill, string? SkillId, int BuildLevel, int Weapon, int Group,
    int SkillSet, int ItemSet, int Spec, string Tree, int Config, int EnemyLevel, PassiveCosts Points,
    string? Xml, List<int>? Added, List<int>? Removed, List<string>? Notes, List<OptimizerNode>? Nodes,
    List<string>? Slots, string? ItemName, List<InspectedItem>? Inspected = null, List<string>? ClearedSlots = null,
    string? Incompatible = null, BuildProfile? Profile = null, List<ScreenedOutput>? Screened = null,
    List<GemCheck>? GemChecks = null);

/// <summary>One pre-selection result of the batch operation.</summary>
internal sealed record ScreenedOutput(string? Error, string? Incompatible, Dictionary<string, JsonElement>? Outputs,
    List<string>? Blocking, string? SkillId, bool Applied, PassiveCosts? Points, List<int>? Added, List<int>? Removed);

internal sealed record GemCheck(int Group, int Position, bool Present, bool Applied, string? Message);

internal sealed record OptimizerNode(int Id, string Name, string Kind, bool Allocated, string? Ascendancy,
    List<string> Options, List<int[]> Paths, int Mode);

internal sealed record PassiveCosts(int Normal, int Ascendancy, int Secondary, int Weapon1, int Weapon2)
{
    internal int Added => Math.Max(0, Normal) + Math.Max(0, Ascendancy) + Math.Max(0, Secondary) +
        Math.Max(0, Weapon1) + Math.Max(0, Weapon2);
    public override string ToString() => string.Join(" · ", new (string Name, int Points)[]
        { ("Обычные", Normal), ("Восх.", Ascendancy), ("Вторичное", Secondary), ("I", Weapon1), ("II", Weapon2) }
        .Where(p => p.Points != 0).Select(p => $"{p.Name} {p.Points:+#;-#;0}").DefaultIfEmpty("0"));
    internal static PassiveCosts Difference(PassiveCosts a, PassiveCosts b) => new(
        b.Normal - a.Normal, b.Ascendancy - a.Ascendancy, b.Secondary - a.Secondary, b.Weapon1 - a.Weapon1, b.Weapon2 - a.Weapon2);
}

internal sealed record ImmutableBuild(string BuildId, string Name, string Xml, string Hash, string ConfigHash)
{
    internal static ImmutableBuild Capture(HubBuild build, HubTreeData? tree = null)
        => FromXml(build.Id, build.Name, HubPob.Export(build.Snapshot(), tree));

    internal static ImmutableBuild FromXml(string id, string title, string xml)
    {
        var root = PobXml.Parse(xml);
        // Engine input excludes old display summaries. They must not invalidate a preview after an ordinary recalculation.
        root.Element("Build")?.Elements().Where(n => n.Name.LocalName is "PlayerStat" or "MinionStat" or "FullDPSSkill").Remove();
        root.Elements("Notes").Remove();
        foreach (var element in root.DescendantsAndSelf())
        {
            var attributes = element.Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal).ToArray();
            element.ReplaceAttributes(attributes);
        }
        var canonical = PobXml.Write(root);
        return new(id, title, canonical, Digest(canonical), Digest(root.Element("Config")?.ToString(SaveOptions.DisableFormatting) ?? ""));
    }

    internal static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal ImmutableBuild WithConfiguration(ImmutableBuild other)
    {
        var root = PobXml.Parse(Xml);
        root.Elements("Config").Remove();
        if (PobXml.Parse(other.Xml).Element("Config") is { } config) root.Add(new XElement(config));
        return FromXml(BuildId, Name, PobXml.Write(root));
    }

    internal void ApplyTo(HubBuild target)
    {
        var model = HubPob.Import(Xml).Build ?? throw new InvalidOperationException("PoB2 не распознал XML кандидата.");
        target.PobSourceXml = model.PobSourceXml;
        target.ClassName = model.ClassName;
        target.Ascendancy = model.Ascendancy;
        target.Level = model.Level;
        target.Gear = model.Gear;
        target.GearVersion = model.GearVersion;
        target.ActiveItemSet = model.ActiveItemSet;
        target.ActiveGearSet = model.ActiveGearSet;
        target.PassiveNodes = model.PassiveNodes;
        target.PassiveWeaponSets = model.PassiveWeaponSets;
        target.PassiveSpecs = model.PassiveSpecs;
        target.ActivePassiveSpec = model.ActivePassiveSpec;
        target.Skills = model.Skills;
        target.SkillSets = model.SkillSets;
        target.ActiveSkillSet = model.ActiveSkillSet;
        target.CombatConfigXml = model.CombatConfigXml;
        target.Stats = [];
    }
}

internal sealed record OptimizationProfile(string Target = "CombinedDPS", int Points = 5, int Limit = 24,
    double Life = 0, double Ehp = 0, double Dps = 0, double Resist = double.NegativeInfinity,
    double Str = 0, double Dex = 0, double Int = 0, bool KeepSkill = true, bool KeepRequirements = true,
    double DpsWeight = 1, double DefenceWeight = 1, double AttributeWeight = 0, bool Soft = false,
    bool PerPoint = false)
{
    internal List<string> Violations(OptimizerOutput a, OptimizerOutput b, PassiveCosts cost)
    {
        var values = new List<string>();
        Check("Life", Life); Check("TotalEHP", Ehp); Check("CombinedDPS", Dps);
        Check("Str", Str); Check("Dex", Dex); Check("Int", Int);
        foreach (var element in new[] { "Fire", "Cold", "Lightning", "Chaos" }) Check(element + "Resist", Resist);
        if (KeepSkill && a.SkillId != b.SkillId) values.Add("Основное умение изменилось.");
        if (KeepRequirements) values.AddRange(b.Blocking.Except(a.Blocking).Select(s => "PoB2 · " + s));
        if (cost.Added > Points) values.Add($"Путь требует {cost.Added} очков при бюджете {Points}.");
        return values;

        void Check(string key, double minimum)
        {
            if (!double.IsFinite(minimum) || (minimum == 0 && !key.EndsWith("Resist", StringComparison.Ordinal))) return;
            if (OptimizerMetric.Get(b.Outputs, key) is not double v || v < minimum)
                values.Add($"{OptimizerMetric.Label(key)} ≥ {minimum:G}.");
        }
    }

    internal double? Rank(OptimizerOutput a, OptimizerOutput b, PassiveCosts cost)
    {
        double? score;
        if (Target == "Balanced")
        {
            var dps = Ratio("CombinedDPS");
            var defence = Ratio("TotalEHP");
            var str = Ratio("Str"); var dex = Ratio("Dex"); var intelligence = Ratio("Int");
            if (DpsWeight == 0 && DefenceWeight == 0 && AttributeWeight == 0) return null;
            if (DpsWeight != 0 && !dps.HasValue || DefenceWeight != 0 && !defence.HasValue ||
                AttributeWeight != 0 && (!str.HasValue || !dex.HasValue || !intelligence.HasValue)) return null;
            score = (dps ?? 0) * DpsWeight + (defence ?? 0) * DefenceWeight +
                ((str ?? 0) + (dex ?? 0) + (intelligence ?? 0)) / 3 * AttributeWeight;
        }
        else
        {
            var after = OptimizerMetric.Get(b.Outputs, Target);
            var before = OptimizerMetric.Get(a.Outputs, Target);
            score = after.HasValue && before.HasValue ? (after.Value - before.Value) * OptimizerMetric.Direction(Target) : null;
        }
        return PerPoint && cost.Added > 0 ? score / cost.Added : score;

        double? Ratio(string key)
        {
            var before = OptimizerMetric.Get(a.Outputs, key);
            var after = OptimizerMetric.Get(b.Outputs, key);
            return before is double x && after is double y && x != 0 ? (y - x) / Math.Abs(x) : null;
        }
    }
}

internal sealed record OptimizerMetric(string Key, string Name, string Before, string After, double? Absolute,
    double? Relative, bool PercentagePoints, int Quality)
{
    private static readonly Dictionary<string, string> Translations = new()
    {
        ["CombinedDPS"] = "Совокупный DPS", ["TotalDPS"] = "DPS от попаданий", ["FullDPS"] = "Full DPS",
        ["AverageHit"] = "Средний удар", ["CritChance"] = "Шанс крита", ["CritMultiplier"] = "Множитель крита",
        ["TotalDotDPS"] = "Периодический DPS", ["Speed"] = "Частота использования",
        ["SkillTriggerRate"] = "Частота срабатывания", ["HitChance"] = "Шанс попадания",
        ["Life"] = "Здоровье", ["Mana"] = "Мана", ["EnergyShield"] = "Энергетический щит", ["Armour"] = "Броня",
        ["Evasion"] = "Уклонение", ["TotalEHP"] = "Эффективный запас здоровья", ["Str"] = "Сила",
        ["Dex"] = "Ловкость", ["Int"] = "Интеллект", ["PhysicalMaximumHitTaken"] = "Макс. физический удар",
        ["LightningMaximumHitTaken"] = "Макс. удар молнии", ["ColdMaximumHitTaken"] = "Макс. удар холода",
        ["FireMaximumHitTaken"] = "Макс. удар огня", ["ChaosMaximumHitTaken"] = "Макс. удар хаоса",
        ["FireResist"] = "Сопротивление огню", ["ColdResist"] = "Сопротивление холоду",
        ["LightningResist"] = "Сопротивление молнии", ["ChaosResist"] = "Сопротивление хаосу",
        ["ManaCost"] = "Расход маны", ["SpiritUnreserved"] = "Свободный дух",
        ["Minion.CombinedDPS"] = "Совокупный DPS приспешника", ["Minion.Life"] = "Здоровье приспешника"
    };
    internal static string Label(string key) => Translations.GetValueOrDefault(key, key);
    internal static double? Get(IReadOnlyDictionary<string, JsonElement> values, string key)
        => values.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
    internal static int Direction(string key)
    {
        if (key is "ManaCost" or "LifeCost" or "ESCost" or "RageCost" or "Cooldown" or "LifeReserved" or "ManaReserved" or "SpiritReserved") return -1;
        return Translations.ContainsKey(key) || key.EndsWith("Resist", StringComparison.Ordinal) ||
            key.EndsWith("MaximumHitTaken", StringComparison.Ordinal) || key is "BlockChance" or "SpellBlockChance" ? 1 : 0;
    }
    public string Change => Absolute is double d ? d.ToString("+#,0.####;-#,0.####;0", CultureInfo.CurrentCulture)
        + (PercentagePoints ? " п. п." : "") + (Relative is double r ? $" ({r:+0.##;-0.##;0}%)" : Before == "0" && d != 0 ? " · новый" : "")
        : Before == After ? "—" : Before == "—" || After == "—" ? "недоступно" : "изменён";
    public string DirectionMark => Quality > 0 ? "↑ лучше" : Quality < 0 ? "↓ хуже" : "—";

    internal static IReadOnlyList<OptimizerMetric> Compare(Dictionary<string, JsonElement> a, Dictionary<string, JsonElement> b)
        => a.Keys.Union(b.Keys, StringComparer.Ordinal).Where(k => !k.EndsWith("String", StringComparison.Ordinal))
            .Select(k =>
            {
                var old = Get(a, k); var next = Get(b, k);
                var absolute = next - old;
                var relative = old is double v && v != 0 ? absolute / v * 100 : null;
                var before = CalcsDisplay.Text(a.GetValueOrDefault(k));
                var after = CalcsDisplay.Text(b.GetValueOrDefault(k));
                var pct = k is "CritChance" or "HitChance" or "BlockChance" or "SpellBlockChance" ||
                    k.EndsWith("Resist", StringComparison.Ordinal) || k.EndsWith("ResistMax", StringComparison.Ordinal);
                return new OptimizerMetric(k, Label(k), before, after, absolute, relative, pct,
                    absolute is double d ? Math.Sign(d) * Direction(k) : 0);
            })
            .Where(r => Translations.ContainsKey(r.Key) || r.Before != r.After)
            .OrderBy(r => Translations.ContainsKey(r.Key) ? 0 : 1).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
}

internal sealed record OptimizerComparison(string Label, ImmutableBuild Baseline, ImmutableBuild Candidate,
    OptimizerOutput A, OptimizerOutput B, IReadOnlyList<OptimizerMetric> Metrics, PassiveCosts Cost,
    IReadOnlyList<string> Violations, IReadOnlyList<string> Context, double? Score, double ElapsedMs, bool CanApply,
    IReadOnlyList<int> Targets, IReadOnlyList<int> Added, IReadOnlyList<int> Removed)
{
    public string RequestId { get; } = Guid.NewGuid().ToString("N");
    public string Dps => Value("CombinedDPS");
    public string Full => Value("FullDPS");
    public string Defence => Value("TotalEHP");
    public string DpsDelta => Compact("CombinedDPS");
    public string FullDelta => Compact("FullDPS");
    public string DefenceDelta => Compact("TotalEHP");
    public string Points => Cost.ToString();
    public string Rating => Score?.ToString("G6", CultureInfo.CurrentCulture) ?? "—";
    public string Note => string.Join(" · ", Violations.Concat(Context).Take(3));
    public string Efficiency => Cost.Added > 0 && Metrics.FirstOrDefault(m => m.Key == "CombinedDPS")?.Absolute is double delta
        ? (delta / Cost.Added).ToString("G6", CultureInfo.CurrentCulture) : "—";
    private string Value(string key) => Metrics.FirstOrDefault(m => m.Key == key)?.Change ?? "—";
    private string Compact(string key) => Metrics.FirstOrDefault(m => m.Key == key)?.Absolute is double value
        ? value.ToString("+#,0.##;-#,0.##;0", CultureInfo.CurrentCulture) : "—";
}

internal sealed record BreakdownChange(string Id, string Label, string Before, string After, string Sources);

internal sealed class BuildComparisonService(PobRuntime runtime)
{
    private readonly SemaphoreSlim _workers = new(2);
    private readonly SemaphoreSlim _background = new(1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, PobProcessResult<OptimizerOutput>> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    private readonly Dictionary<string, IReadOnlyList<BreakdownChange>> _breakdownCache = new();
    private readonly ConcurrentQueue<double> _durations = new();
    private long _hits, _misses, _launches, _cancelled, _failed;
    private int _running, _peak, _queued;
    private long _maxRam, _totalCpu;

    internal string Diagnostics
    {
        get
        {
            var d = _durations.Order().ToArray();
            string Percentile(double k) => d.Length == 0 ? "—" : d[(int)Math.Ceiling(d.Length * k) - 1].ToString("F0");
            return $"PoB2 0.23.1 · очередь {_queued} · активны {_running}/2 · процессы (всего) {_launches} · пик {_peak}/2\n" +
                $"кэш {_hits} попаданий / {_misses} промахов · отменено {_cancelled} · ошибок {_failed}\n" +
                $"среднее {(d.Length == 0 ? "N/A" : d.Average().ToString("F0"))} · медиана {Percentile(.5)} / P95 {Percentile(.95)} мс · " +
                $"CPU {_totalCpu} мс · пик RAM по опросу {_maxRam / 1048576} МиБ";
        }
    }

    internal async Task<PobProcessResult<OptimizerOutput>> RunAsync(OptimizerRequest request, bool background, CancellationToken token)
    {
        var key = ImmutableBuild.Digest("7d6f530cbdab20389ff8bc6ba97a37ac27f74e41:" + JsonSerializer.Serialize(request));
        PobProcessResult<OptimizerOutput>? cached = null;
        if (TryCache()) { Interlocked.Increment(ref _hits); return cached!; }
        Interlocked.Increment(ref _queued);
        try
        {
            if (background) await _background.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { Interlocked.Decrement(ref _queued); Interlocked.Increment(ref _cancelled); throw; }
        try
        {
            try { await _workers.WaitAsync(token).ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref _queued); }
            try
            {
                if (TryCache()) { Interlocked.Increment(ref _hits); return cached!; }
                Interlocked.Increment(ref _misses);
                var running = Interlocked.Increment(ref _running);
                lock (_cacheLock) _peak = Math.Max(_peak, running);
                try
                {
                    var result = await runtime.CalculateOptimizerAsync(request, token,
                        () => Interlocked.Increment(ref _launches)).ConfigureAwait(false);
                    if (_durations.Count >= 512) _durations.TryDequeue(out _);
                    _durations.Enqueue(result.ElapsedMs);
                    lock (_cacheLock)
                    {
                        _maxRam = Math.Max(_maxRam, result.PeakWorkingSetBytes ?? 0);
                        _totalCpu += (long)(result.CpuMs ?? 0);
                        if (result.RawJson.Length <= 512 * 1024 && _cache.TryAdd(key, result))
                        {
                            _cacheOrder.Enqueue(key);
                            while (_cacheOrder.Count > 48) _cache.Remove(_cacheOrder.Dequeue());
                        }
                    }
                    return result;
                }
                catch (OperationCanceledException) { Interlocked.Increment(ref _cancelled); throw; }
                catch { Interlocked.Increment(ref _failed); throw; }
                finally { Interlocked.Decrement(ref _running); }
            }
            finally { _workers.Release(); }
        }
        finally { if (background) _background.Release(); }

        bool TryCache()
        {
            lock (_cacheLock) return _cache.TryGetValue(key, out cached);
        }
    }

    internal async Task<OptimizerComparison> CompareAsync(ImmutableBuild baseline, ImmutableBuild candidate,
        OptimizerRequest request, string label, OptimizationProfile profile, bool background, bool canApply,
        CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        var before = (await RunAsync(new(baseline.Xml), background, token).ConfigureAwait(false)).Result;
        var after = (await RunAsync(request with { Xml = candidate.Xml }, background, token).ConfigureAwait(false)).Result;
        var state = after.Xml is { } xml ? ImmutableBuild.FromXml(candidate.BuildId, candidate.Name, xml) : candidate;
        var cost = PassiveCosts.Difference(before.Points, after.Points);
        var constraints = profile.Violations(before, after, cost);
        var context = new List<string>();
        if (baseline.ConfigHash != state.ConfigHash) context.Add("Разные конфигурации.");
        if (before.EnemyLevel != after.EnemyLevel) context.Add($"Уровень противника {before.EnemyLevel} → {after.EnemyLevel}.");
        if (before.SkillId != after.SkillId) context.Add($"Умение {before.Skill} → {after.Skill}.");
        if (before.Weapon != after.Weapon) context.Add($"Оружие {before.Weapon} → {after.Weapon}.");
        if (before.Spec != after.Spec || before.Tree != after.Tree) context.Add($"Спецификация {before.Spec}/{before.Tree} → {after.Spec}/{after.Tree}.");
        if (before.SkillSet != after.SkillSet) context.Add("Разные наборы умений.");
        if (before.ItemSet != after.ItemSet) context.Add("Разные наборы предметов.");
        context.AddRange(after.Notes ?? []);
        var allowed = constraints.Count == 0 || profile.Soft;
        var unsafePoints = cost.Added > 0 && after.Warnings.Any(w =>
            w.Contains("too many", StringComparison.OrdinalIgnoreCase) && w.Contains("passiv", StringComparison.OrdinalIgnoreCase));
        var unsafeRequirements = after.Blocking.Except(before.Blocking).Any();
        return new(label, baseline, state, before, after, OptimizerMetric.Compare(before.Outputs, after.Outputs),
            cost, constraints, context, allowed ? profile.Rank(before, after, cost) : null, elapsed.Elapsed.TotalMilliseconds,
            canApply && allowed && !unsafePoints && !unsafeRequirements && cost.Added <= profile.Points,
            request.Nodes ?? [], after.Added ?? [], after.Removed ?? []);
    }

    internal async Task<IReadOnlyList<BreakdownChange>> BreakdownAsync(OptimizerComparison comparison, CancellationToken token)
    {
        var key = comparison.Baseline.Hash + ":" + comparison.Candidate.Hash;
        lock (_cacheLock)
            if (_breakdownCache.TryGetValue(key, out var existing)) return existing;
        await _background.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _workers.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var context = new CalcsContext(FollowOverview: true);
                var a = (await runtime.CalculateCalcsAsync(context.Apply(comparison.Baseline.Xml), token,
                    () => Interlocked.Increment(ref _launches)).ConfigureAwait(false)).Result;
                var b = (await runtime.CalculateCalcsAsync(context.Apply(comparison.Candidate.Xml), token,
                    () => Interlocked.Increment(ref _launches)).ConfigureAwait(false)).Result;
                var differences = Difference(a, b);
                lock (_cacheLock)
                {
                    if (_breakdownCache.Count >= 8) _breakdownCache.Remove(_breakdownCache.Keys.First());
                    _breakdownCache[key] = differences;
                }
                return differences;
            }
            finally { _workers.Release(); }
        }
        finally { _background.Release(); }
    }

    private static IReadOnlyList<BreakdownChange> Difference(CalcsResult a, CalcsResult b)
    {
        var left = Cells(a); var right = Cells(b);
        var changed = new List<BreakdownChange>();
        foreach (var id in left.Keys.Union(right.Keys).Order())
        {
            var old = left.GetValueOrDefault(id); var next = right.GetValueOrDefault(id);
            var aRows = old.Sources ?? [];
            var bRows = next.Sources ?? [];
            var sources = string.Join("\n", bRows.Except(aRows).Select(l => "+ " + l)
                .Concat(aRows.Except(bRows).Select(l => "− " + l)).Take(30));
            if (old.Text != next.Text || sources.Length != 0)
                changed.Add(new(id, Plain(next.Label ?? old.Label ?? id), Plain(old.Text ?? "—"), Plain(next.Text ?? "—"), Plain(sources)));
        }
        return changed;

        static string Plain(string value) => System.Text.RegularExpressions.Regex.Replace(value, @"\^(?:x[\dA-Fa-f]{6}|[0-9])", "");

        static Dictionary<string, (string? Label, string? Text, string[]? Sources)> Cells(CalcsResult result)
        {
            var map = new Dictionary<string, (string? Label, string? Text, string[]? Sources)>();
            foreach (var actor in result.Actors)
            foreach (var section in actor.Sections)
            foreach (var sub in section.Subsections)
            foreach (var row in sub.Rows)
            foreach (var cell in row.Cells)
            {
                var details = actor.Details.GetValueOrDefault(cell.Id);
                var rows = details?.SelectMany(d => d.Rows.Where(r => r.SourceId is not null).Select(r =>
                    $"{r.SourceId} · {r.ModName} · {r.ModType} · {CalcsDisplay.Text(r.Value)} · {r.Values.GetValueOrDefault("tags")}")).ToArray();
                var lines = string.Join("\n", details?.SelectMany(d => d.Lines) ?? []);
                map[actor.Actor + "/" + cell.Id] = (row.Label ?? sub.Title, lines.Length == 0 ? cell.Text : cell.Text + "\n" + lines, rows);
            }
            return map;
        }
    }
}
