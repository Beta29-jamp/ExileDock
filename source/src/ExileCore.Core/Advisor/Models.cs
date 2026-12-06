using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExileCore.Core.Advisor;

public enum Severity { Critical, High, Medium, Low, Info }

/// <summary>How far a statement can be trusted. No numeric confidence is invented.</summary>
public enum Verification
{
    /// <summary>Calculated or reported by the original PoB2 engine for the stated context.</summary>
    Verified,
    /// <summary>True only while a condition holds that the application cannot check.</summary>
    Conditional,
    /// <summary>Derived by comparing engine values; the comparison itself is a simplification.</summary>
    Estimated,
    /// <summary>A theoretical modifier that is not tied to any item, gem or node.</summary>
    Hypothetical,
    Unverified,
    Unsupported
}

public enum IssueCategory { Requirements, Offence, Defence, Resources, Attributes, Skills, Passives, Equipment, Configuration, Data }

public sealed record BuildIssue(string Id, IssueCategory Category, Severity Severity, string Title, string Evidence,
    string Action, Verification Status, string? Metric = null);

// ---- Engine facts. Property names match the PoB2 adapter output. ----

public sealed record GemFact(int Position, string Name, int Level, int Quality, bool Enabled, bool Support,
    string? EffectId, bool Applied, string? Message, bool FromItem, bool Known);

public sealed record GroupFact(int Index, string? Label, bool Enabled, bool SlotEnabled, bool FromItem,
    List<GemFact>? Gems);

/// <summary>A support gem PoB2 allows on the main skill. Supports of one family replace each other.</summary>
public sealed record SupportOption(string Key, string Name, string EffectId, string Tags, int Level,
    string? Family = null, int Tier = 0, bool Lineage = false);

public sealed record ConfigFact(string Name, string Label, string? Type, JsonElement Value, bool Known);

public sealed record PassiveFact(int Id, string Name, string Kind, string? Ascendancy);

/// <summary>Point use as PoB2 counts it. The points available at the current level depend on quests.</summary>
public sealed record PointFact(int Used, int Maximum, int Ascendancy, int AscendancyMaximum, int RequiredLevel);

public sealed record BuildProfile(string? ClassName, string? Ascendancy, int Level, List<string>? SkillFlags,
    List<string>? SkillTypes, int MainGroup, List<GroupFact>? Groups, List<SupportOption>? Supports,
    List<ConfigFact>? Config, List<string>? BossChoices, List<string>? Keystones, List<PassiveFact>? Leaves,
    List<string>? Uniques, string? Weapon1, bool HasMinion, PointFact? Progress, string? SkillTags = null)
{
    [JsonIgnore] public GroupFact? Main => Groups?.FirstOrDefault(g => g.Index == MainGroup);
    public bool Flag(string name) => SkillFlags?.Contains(name) == true;
    public bool Type(string name) => SkillTypes?.Contains(name) == true;
}

/// <summary>Everything the advisor knows about one calculated build state. A missing metric stays missing.</summary>
public sealed record BuildFacts(string BaselineHash, string Runtime, IReadOnlyDictionary<string, double> Metrics,
    IReadOnlySet<string> Flags, IReadOnlyList<string> Blocking, IReadOnlyList<string> Warnings, string? Skill,
    string? SkillId, int Level, int EnemyLevel, BuildProfile Profile, IReadOnlyDictionary<string, string> Worn)
{
    public double? Metric(string key) => Metrics.TryGetValue(key, out var value) && double.IsFinite(value) ? value : null;
}

// ---- Modifications. Property names match the PoB2 adapter input. ----

/// <summary><see cref="Position"/> is the 1-based gem position in the group; one past the end appends.</summary>
public sealed record GemEdit(int Group, int Position, string? Key, int Level = 1, int Quality = 0, bool Remove = false);

public sealed record ConfigEdit(string Name, string? Text = null, double? Number = null, bool? Flag = null,
    bool Remove = false);

public sealed record EquipEdit(string Slot, string Item);

/// <summary>A passive node to allocate; <see cref="Choice"/> picks the attribute of an attribute node.</summary>
public sealed record NodePick(int Id, int Choice = 0);

/// <summary>A set of changes that is applied to the original build and calculated once, as a whole.</summary>
public sealed record Modification(ImmutableArray<GemEdit> Gems, ImmutableArray<NodePick> Nodes,
    ImmutableArray<int> RemoveNodes, ImmutableArray<EquipEdit> Equipment, ImmutableArray<ConfigEdit> Config)
{
    public static readonly Modification None = new([], [], [], [], []);

    [JsonIgnore]
    public bool Empty => Gems.IsEmpty && Nodes.IsEmpty && RemoveNodes.IsEmpty && Equipment.IsEmpty && Config.IsEmpty;

    public static Modification Of(params GemEdit[] gems) => None with { Gems = [.. gems] };
    public static Modification Allocate(params int[] nodes) => None with { Nodes = [.. nodes.Select(n => new NodePick(n))] };
    public static Modification Allocate(int node, int choice) => None with { Nodes = [new(node, choice)] };
    public static Modification Deallocate(params int[] nodes) => None with { RemoveNodes = [.. nodes] };
    public static Modification Equip(string slot, string item) => None with { Equipment = [new(slot, item)] };
    public static Modification Configure(params ConfigEdit[] inputs) => None with { Config = [.. inputs] };

    /// <summary>Joins independent changes. Two different values for one target cannot be joined.</summary>
    public Modification? Merge(Modification other)
    {
        if (Gems.Any(a => other.Gems.Any(b => a.Group == b.Group && a.Position == b.Position && a != b)) ||
            Equipment.Any(a => other.Equipment.Any(b => a.Slot == b.Slot && a != b)) ||
            Config.Any(a => other.Config.Any(b => a.Name == b.Name && a != b)) ||
            Nodes.Any(a => other.Nodes.Any(b => a.Id == b.Id && a != b)) ||
            Nodes.Any(a => other.RemoveNodes.Contains(a.Id)) || other.Nodes.Any(a => RemoveNodes.Contains(a.Id)))
            return null;
        return new([.. Gems.Concat(other.Gems).Distinct().OrderBy(g => g.Group).ThenBy(g => g.Position)],
            // Attribute picks go first, so a path through them does not take the engine default.
            [.. Nodes.Concat(other.Nodes).Distinct().OrderByDescending(n => n.Choice > 0).ThenBy(n => n.Id)],
            [.. RemoveNodes.Concat(other.RemoveNodes).Distinct().Order()],
            [.. Equipment.Concat(other.Equipment).Distinct().OrderBy(e => e.Slot, StringComparer.Ordinal)],
            [.. Config.Concat(other.Config).Distinct().OrderBy(c => c.Name, StringComparer.Ordinal)]);
    }

    public string Serialize() => JsonSerializer.Serialize(this);
    public static Modification Parse(string text) => JsonSerializer.Deserialize<Modification>(text)
        ?? throw new InvalidOperationException("Пустое описание изменения.");

    [JsonIgnore]
    public string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Serialize())));
}

/// <summary>Points spent by one state, as counted by PoB2.</summary>
public sealed record PointUse(int Normal, int Ascendancy, int Secondary, int Weapon1, int Weapon2);

/// <summary>One complete calculation of a modification.</summary>
public sealed record Calculation(IReadOnlyDictionary<string, double> Metrics, IReadOnlyList<string> Blocking,
    string? SkillId, PointUse Points, string? Error = null, bool Permanent = false,
    IReadOnlyList<string>? UnusedGems = null, string? Xml = null, IReadOnlyList<int>? Added = null,
    IReadOnlyList<int>? Removed = null)
{
    public double? Metric(string key) => Metrics.TryGetValue(key, out var value) && double.IsFinite(value) ? value : null;

    public static Calculation Failed(string error, bool permanent = false) =>
        new(ImmutableDictionary<string, double>.Empty, [], null, new(0, 0, 0, 0, 0), error, permanent);
}

/// <summary>Calculates whole modifications with the original engine. It must never add up separate deltas.</summary>
public interface IAdvisorEvaluator
{
    /// <summary>An isolated calculation used for every recommendation that is shown as verified.</summary>
    Task<Calculation> CalculateAsync(Modification change, CancellationToken token);

    /// <summary>Faster batch calculation used only to pre-select candidates.</summary>
    Task<IReadOnlyList<Calculation>> ScreenAsync(IReadOnlyList<Modification> changes, CancellationToken token);
}

/// <summary>One budget for the whole analysis session. Every stage draws from it.</summary>
public sealed class WorkBudget(int limit, TimeSpan duration)
{
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private int _used, _screened;

    public int Limit { get; } = limit;
    public TimeSpan Duration { get; } = duration;
    public int Used => _used;
    public int Screened => _screened;
    public int Remaining => Math.Max(0, Limit - _used);
    public TimeSpan Elapsed => _clock.Elapsed;
    public bool Exhausted => Remaining == 0 || _clock.Elapsed >= Duration;

    /// <summary>Reserves up to <paramref name="wanted"/> calculations and returns how many were granted.</summary>
    public int Take(int wanted, bool screening = false)
    {
        while (true)
        {
            if (_clock.Elapsed >= Duration) return 0;
            var used = _used;
            var granted = Math.Clamp(wanted, 0, Math.Max(0, Limit - used));
            if (Interlocked.CompareExchange(ref _used, used + granted, used) != used) continue;
            if (screening) Interlocked.Add(ref _screened, granted);
            return granted;
        }
    }
}

public enum AdvisorMode { Quick, Balanced, Deep }

/// <summary>Modes change how much is searched, never how a result is calculated.</summary>
public sealed record AdvisorSettings(AdvisorMode Mode, int Calculations, TimeSpan Duration, int SupportShortlist,
    int SupportSets, int PassiveCandidates, int RespecCandidates, int Verified, int GlobalCalculations, int Batch = 8)
{
    public static AdvisorSettings For(AdvisorMode mode) => mode switch
    {
        AdvisorMode.Quick => new(mode, 340, TimeSpan.FromMinutes(5), 6, 60, 24, 8, 3, 60),
        AdvisorMode.Balanced => new(mode, 900, TimeSpan.FromMinutes(20), 10, 80, 60, 16, 5, 220),
        _ => new(mode, 2400, TimeSpan.FromMinutes(60), 16, 250, 150, 40, 8, 700)
    };
}

public sealed record AnalysisProgress(string Stage, int Used, int Limit, int Done, int Total, TimeSpan Elapsed);
