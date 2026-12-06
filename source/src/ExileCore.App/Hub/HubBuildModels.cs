using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public sealed class HubBuild
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = ExileCore.Core.Localization.UiText.Shared.Display("Новый билд");
    public string ClassName { get; set; } = "";
    public string Ascendancy { get; set; } = "";
    public int Level { get; set; } = 1;
    public string Notes { get; set; } = "";
    public List<HubGearItem> Gear { get; set; } = new();
    public int GearVersion { get; set; }
    public int ActiveGearSet { get; set; }
    public List<HubSkillGroup> Skills { get; set; } = new();
    public List<HubSkillSet> SkillSets { get; set; } = [];
    public int ActiveSkillSet { get; set; } = 1;
    public string? ActiveItemSet { get; set; }
    public string? CombatConfigXml { get; set; }
    public List<int> PassiveNodes { get; set; } = new();
    public Dictionary<int, int> PassiveWeaponSets { get; set; } = new();
    public int PassiveWeaponSet { get; set; }
    public List<HubPassiveSpec> PassiveSpecs { get; set; } = [];
    public int ActivePassiveSpec { get; set; }
    [JsonIgnore] public HubPassiveSpec CurrentPassiveSpec => PassiveSpecs[ActivePassiveSpec];

    internal void CapturePassiveSpec()
    {
        var active = CurrentPassiveSpec;
        active.ClassName = ClassName;
        active.Ascendancy = Ascendancy;
        active.Nodes = [.. PassiveNodes];
        active.WeaponSets = new(PassiveWeaponSets);
    }

    internal void SelectPassiveSpec(int index)
    {
        if (index == ActivePassiveSpec || index < 0 || index >= PassiveSpecs.Count) return;
        CapturePassiveSpec();
        ActivePassiveSpec = index;
        var spec = CurrentPassiveSpec;
        PassiveNodes = [.. spec.Nodes];
        PassiveWeaponSets = new(spec.WeaponSets);
        ClassName = spec.ClassName ?? ClassName;
        Ascendancy = spec.Ascendancy ?? "";
    }
    public string? PobSourceXml { get; set; }
    public List<HubStat> Stats { get; set; } = new();
    public DateTime Updated { get; set; } = DateTime.Now;

    [JsonIgnore]
    public string Subtitle => string.IsNullOrWhiteSpace(ClassName)
        ? "Класс не задан"
        : $"{ExileCore.App.Services.GameNames.Character(ClassName, Ascendancy)} · ур. {Level}";

    internal HubBuild Snapshot() => new()
    {
        Id = Id, Name = Name, ClassName = ClassName, Ascendancy = Ascendancy, Level = Level, Notes = Notes,
        PassiveNodes = [.. PassiveNodes], PassiveWeaponSets = new(PassiveWeaponSets), PassiveWeaponSet = PassiveWeaponSet,
        PassiveSpecs = PassiveSpecs.Select(s => s.Copy()).ToList(), ActivePassiveSpec = ActivePassiveSpec,
        PobSourceXml = PobSourceXml, Updated = Updated, GearVersion = GearVersion, ActiveGearSet = ActiveGearSet,
        Gear = Gear.Select(g => new HubGearItem { Slot = g.Slot, Name = g.Name, BaseType = g.BaseType,
            Rarity = g.Rarity, ItemLevel = g.ItemLevel, RawText = g.RawText, OriginalText = g.OriginalText }).ToList(),
        Skills = Skills.Select(s => s.Copy()).ToList(),
        SkillSets = SkillSets.Select(s => s.Copy()).ToList(), ActiveSkillSet = ActiveSkillSet,
        ActiveItemSet = ActiveItemSet, CombatConfigXml = CombatConfigXml,
        Stats = Stats.Select(s => new HubStat { Name = s.Name, Value = s.Value }).ToList()
    };
}

public sealed class HubGearItem
{
    public string Slot { get; set; } = "";
    public string Name { get; set; } = "";
    public string BaseType { get; set; } = "";
    public string Rarity { get; set; } = "";
    public int? ItemLevel { get; set; }
    public string RawText { get; set; } = "";
    /// <summary>The text as copied from the Russian client, when <see cref="RawText"/> is its English rewrite.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalText { get; set; }

    [JsonIgnore] public bool IsEmpty => string.IsNullOrWhiteSpace(Name) && string.IsNullOrWhiteSpace(BaseType);
    [JsonIgnore] public string Display => IsEmpty ? "Пусто" : (string.IsNullOrWhiteSpace(Name) ? BaseType : Name);
    [JsonIgnore] public string Detail => IsEmpty ? "Нажми «Из буфера»" : $"{BaseType} · {Rarity}";
}

public sealed class HubSkillGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? SourceXml { get; set; }
    public string Label { get; set; } = "Основная группа";
    public string Gems { get; set; } = "";
    internal HubSkillGroup Copy() => (HubSkillGroup)MemberwiseClone();
}

public sealed class HubSkillSet
{
    public int Id { get; set; } = 1;
    public string? Title { get; set; }
    public string? MainGroupId { get; set; }
    public List<HubSkillGroup> Groups { get; set; } = [];
    internal HubSkillSet Copy() => new()
    {
        Id = Id, Title = Title, MainGroupId = MainGroupId, Groups = Groups.Select(g => g.Copy()).ToList()
    };
}

public sealed class HubStat
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class HubBuildStore
{
    private readonly string? _path;
    private readonly object _saveGate = new();
    private long _saveRevision;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public List<HubBuild> Builds { get; private set; } = new();

    public static string PathFile => Path.Combine(AppPaths.DataDir, "hub-builds.json");
    public HubBuildStore() { }
    internal HubBuildStore(string path) => _path = path;
    private string StoreFile => _path ?? PathFile;

    public void Load()
    {
        try
        {
            if (File.Exists(StoreFile))
            {
                Builds = JsonSerializer.Deserialize<List<HubBuild>>(File.ReadAllText(StoreFile), Options) ?? new();
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log("hub builds load: " + ex);
            AppPaths.PreserveUnreadable(StoreFile);
            Builds = new();
        }

        foreach (var build in Builds) Normalize(build);
        if (Builds.Count == 0) Builds.Add(NewBuild());
        lock (_saveGate)
        {
            _writtenState.Clear();
            foreach (var copy in Builds.Select(b => b.Snapshot()))
            {
                copy.Updated = default;
                _writtenState[copy.Id] = JsonSerializer.Serialize(copy, Options);
            }
        }
    }

    public void Save()
        => WriteSnapshot(Interlocked.Increment(ref _saveRevision), TakeSnapshot());

    internal void QueueSave()
    {
        var revision = Interlocked.Increment(ref _saveRevision);
        var builds = TakeSnapshot();
        _ = Task.Run(() => WriteSnapshot(revision, builds));
    }

    // The content of each build at its last write, without the time stamp. Only a build whose content changed
    // gets a new "Updated" time; before UI 2.0 every save stamped every build with the current time.
    private readonly Dictionary<string, string> _writtenState = new(StringComparer.Ordinal);

    private List<HubBuild> TakeSnapshot() => Builds.Select(b => b.Snapshot()).ToList();

    private void StampChanged(List<HubBuild> builds)
    {
        foreach (var build in builds)
        {
            var updated = build.Updated;
            build.Updated = default;
            var state = JsonSerializer.Serialize(build, Options);
            var changed = !_writtenState.TryGetValue(build.Id, out var previous) || previous != state;
            build.Updated = changed ? DateTime.Now : _changed.TryGetValue(build.Id, out var earlier) ? earlier : updated;
            _writtenState[build.Id] = state;
            if (changed) _changed[build.Id] = build.Updated;
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _changed = new(StringComparer.Ordinal);

    /// <summary>The last time this build's content changed, as written to disk.</summary>
    internal DateTime LastChanged(HubBuild build) => _changed.TryGetValue(build.Id, out var at) ? at : build.Updated;

    private void WriteSnapshot(long revision, List<HubBuild> builds)
    {
        try
        {
            lock (_saveGate)
            {
                if (revision != Interlocked.Read(ref _saveRevision)) return;
                StampChanged(builds);
                Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
                AppPaths.WriteJsonFile(StoreFile, JsonSerializer.Serialize(builds, Options));
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log("hub builds save: " + ex);
        }
    }

    public static HubBuild NewBuild()
    {
        var build = new HubBuild();
        Normalize(build);
        return build;
    }

    public static void Normalize(HubBuild build)
    {
        if (string.IsNullOrWhiteSpace(build.Id)) build.Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(build.Name)) build.Name = ExileCore.Core.Localization.UiText.Shared.Display("Новый билд");
        build.Gear ??= new();
        build.Skills ??= new();
        build.SkillSets ??= [];
        if (build.SkillSets.Count == 0) HubPob.UpgradeOffence(build);
        build.PassiveNodes ??= new();
        build.PassiveWeaponSets ??= new();
        build.PassiveWeaponSets = build.PassiveWeaponSets.Where(x => x.Value is 1 or 2 && build.PassiveNodes.Contains(x.Key))
            .ToDictionary(x => x.Key, x => x.Value);
        build.PassiveWeaponSet = Math.Clamp(build.PassiveWeaponSet, 0, 2);
        build.PassiveSpecs ??= [];
        if (build.PassiveSpecs.Count == 0) HubPob.UpgradePassiveSpecs(build);
        build.ActivePassiveSpec = Math.Clamp(build.ActivePassiveSpec, 0, build.PassiveSpecs.Count - 1);
        foreach (var spec in build.PassiveSpecs)
        {
            spec.TreeVersion ??= PassiveAttributes.TreeVersion;
            spec.Attributes ??= [];
            spec.Nodes ??= [];
            spec.WeaponSets ??= [];
            if (spec.LastSelectedAttribute is < AttributeChoice.Strength or > AttributeChoice.Intelligence)
                spec.LastSelectedAttribute = AttributeChoice.Strength;
            foreach (var invalid in spec.Attributes.Where(pair => pair.Value is < AttributeChoice.Strength or > AttributeChoice.Intelligence ||
                (PassiveAttributes.SupportsVersion(spec.TreeVersion) && PassiveAttributes.For(spec.TreeVersion, pair.Key) is null))
                .Select(pair => pair.Key).ToArray())
                spec.Attributes.Remove(invalid);
        }
        build.Stats ??= new();
        if (build.GearVersion == 0) HubPob.UpgradeGear(build);
        if (build.ActiveGearSet is not (1 or 2)) build.ActiveGearSet = 1;

        foreach (var slot in GearSlots.All)
            if (!build.Gear.Any(x => string.Equals(x.Slot, slot, StringComparison.OrdinalIgnoreCase)))
                build.Gear.Add(new HubGearItem { Slot = slot });

        build.Gear = build.Gear.OrderBy(x => Array.IndexOf(GearSlots.All, x.Slot)).ToList();
        if (build.Skills.Count == 0) build.Skills.Add(new HubSkillGroup());
    }
}

public static class GearSlots
{
    public static readonly string[] All =
    {
        "Оружие", "Щит / фокус", "Шлем", "Нагрудник", "Перчатки", "Сапоги",
        "Амулет", "Кольцо 1", "Кольцо 2", "Пояс", "Флакон жизни", "Флакон маны",
        "Чарм 1", "Чарм 2", "Чарм 3", "Оружие II", "Щит / фокус II"
    };
}
