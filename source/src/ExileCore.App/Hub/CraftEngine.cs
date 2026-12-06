using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public sealed class CraftData
{
    [JsonPropertyName("classes")] public Dictionary<string, List<CraftMod>> Classes { get; set; } = new();
    [JsonPropertyName("profiles")] public Dictionary<string, List<CraftMod>> Profiles { get; set; } = new();
    [JsonPropertyName("variants")] public Dictionary<string, List<CraftVariant>> Variants { get; set; } = new();
    public List<CraftCurrency> Currencies { get; set; } = new();
    public string Version { get; set; } = "";
    public int Schema { get; set; }
    public Dictionary<string, string> Hashes { get; set; } = new();
    public HashSet<string> ModelBlocked { get; set; } = new();
    public List<CraftEssenceRule> EssenceRules { get; set; } = new();
    public List<CraftOmenRule> OmenRules { get; set; } = new();
    public Dictionary<string, CraftMod> Affixes { get; set; } = new();
}

public sealed record CraftEssenceRule(string Currency, string Name, List<string> ItemClasses, string ModId);
public sealed record CraftOmenRule(string Id, string Name, string Action, string Side, string Description);
public sealed record CraftStat(string Id, double Min, double Max);

public sealed class CraftMod
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("group")] public string Group { get; set; } = "";
    [JsonPropertyName("weight")] public double Weight { get; set; }
    [JsonPropertyName("minLevel")] public int MinLevel { get; set; }
    [JsonPropertyName("modGroup")] public string ModGroup { get; set; } = "";
    [JsonPropertyName("tier")] public string Tier { get; set; } = "";
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();

    public List<string> Groups { get; set; } = new();
    public List<CraftStat> Stats { get; set; } = new();
    [JsonIgnore] public IEnumerable<string> Exclusions => Groups.Count == 0 ? [FamilyKey] : Groups;

    [JsonIgnore] public string CleanName => Clean(Name);
    [JsonIgnore] public string Display => $"{Group} · {(Tier.Length == 0 ? "ilvl " + MinLevel : Tier + " · ilvl " + MinLevel)} · w={Weight:G} · {CleanName}";
    [JsonIgnore] public string FamilyKey => string.IsNullOrWhiteSpace(ModGroup) ? Id : ModGroup;
    [JsonIgnore] public string SearchText => CleanName + " " + string.Join(" ", Tags);

    public static string Clean(string value) =>
        Regex.Replace(value ?? "", @"\[(?:[^\]|]*\|)?([^\]]+)\]", "$1");

    public string RollText(Random? random = null)
    {
        random ??= Random.Shared;
        var text = Clean(Name);
        text = Regex.Replace(text, @"\((\d+(?:\.\d+)?)-(\d+(?:\.\d+)?)\)",
            match => RollRange(match.Groups[1].Value, match.Groups[2].Value, match.Value, random));
        text = Regex.Replace(text, @"\((-?\d+(?:\.\d+)?)-(-?\d+(?:\.\d+)?)\)",
            match => RollRange(match.Groups[1].Value, match.Groups[2].Value, match.Value, random));
        return text;
    }

    private static string RollRange(string minText, string maxText, string fallback, Random random)
    {
        if (!double.TryParse(minText, NumberStyles.Float, CultureInfo.InvariantCulture, out var min) ||
            !double.TryParse(maxText, NumberStyles.Float, CultureInfo.InvariantCulture, out var max))
            return fallback;
        // Integer ranges roll integers; only ranges written with decimals roll fractions.
        if (!minText.Contains('.') && !maxText.Contains('.'))
            return random.Next((int)Math.Min(min, max), (int)Math.Max(min, max) + 1)
                .ToString(CultureInfo.InvariantCulture);
        var value = min + random.NextDouble() * (max - min);
        return Math.Abs(value - Math.Round(value)) < 0.0001
            ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

public sealed class CraftVariant
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("profile")] public string Profile { get; set; } = "";
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();
    [JsonPropertyName("dropLevel")] public int DropLevel { get; set; }
    [JsonPropertyName("itemClass")] public string ItemClass { get; set; } = "";
    [JsonPropertyName("releaseState")] public string ReleaseState { get; set; } = "";
    [JsonPropertyName("properties")] public Dictionary<string, JsonElement> Properties { get; set; } = new();
    [JsonPropertyName("implicitsText")] public List<string> ImplicitsText { get; set; } = new();

    public bool UnsupportedCapacity { get; set; }
    [JsonIgnore] public string Display => Label + (DropLevel > 0 ? $" · ур. {DropLevel}" : "");
}

public sealed class CraftCurrency
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("description")] public string Description { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
}

public sealed class CraftAffix
{
    public CraftMod Mod { get; set; } = new();
    public string Text { get; set; } = "";
    [JsonIgnore] public string Group => Mod.Group;
    [JsonIgnore] public string FamilyKey => Mod.FamilyKey;
}

public sealed class CraftItem
{
    public string BaseClass { get; set; } = "";
    public string VariantId { get; set; } = "";
    public string VariantLabel { get; set; } = "";
    public int ItemLevel { get; set; } = 80;
    public string Rarity { get; set; } = "normal";
    public List<CraftAffix> Prefixes { get; set; } = new();
    public List<CraftAffix> Suffixes { get; set; } = new();
    public string Implicit { get; set; } = "";
    public string BaseStats { get; set; } = "";
    public int Armour { get; set; }
    public int Evasion { get; set; }
    public int EnergyShield { get; set; }
    public int Ward { get; set; }
    public int Block { get; set; }
    public double PhysicalMin { get; set; }
    public double PhysicalMax { get; set; }
    public double AttackTimeMs { get; set; }
    public double CritChance { get; set; }
    public bool Corrupted { get; set; }
    public int Quality { get; set; }
    public int Spent { get; set; }
    public bool Mirrored { get; set; }

    [JsonIgnore] public string DefenseSummary
    {
        get
        {
            var parts = new List<string>();
            if (Armour > 0) parts.Add($"Броня {Armour}");
            if (Evasion > 0) parts.Add($"Уклонение {Evasion}");
            if (EnergyShield > 0) parts.Add($"ЭЩ {EnergyShield}");
            if (Ward > 0) parts.Add($"Ward {Ward}");
            if (Block > 0) parts.Add($"Блок {Block}%");
            return parts.Count == 0 ? "" : string.Join(" · ", parts);
        }
    }

    [JsonIgnore] public string WeaponSummary
    {
        get
        {
            if (PhysicalMax <= 0 || AttackTimeMs <= 0) return "";
            var dps = (PhysicalMin + PhysicalMax) / 2.0 * (1000.0 / AttackTimeMs);
            return $"Физ. урон {PhysicalMin:0.#}-{PhysicalMax:0.#} · DPS {dps:0.#}" +
                   (CritChance > 0 ? $" · крит {CritChance:0.#}%" : "");
        }
    }

    [JsonIgnore] public int Count => Prefixes.Count + Suffixes.Count;
    [JsonIgnore] public int MaxAffixes => Rarity == "magic" ? 2 : Rarity == "rare" ? 6 : 0;
    [JsonIgnore] public string RarityRu => Rarity switch
    {
        "normal" => "Обычный",
        "magic" => "Волшебный",
        "rare" => "Редкий",
        _ => Rarity
    };
}

public enum CraftAction
{
    Transmutation,
    Augmentation,
    Regal,
    Alchemy,
    Exalted,
    Annulment,
    Chaos,
    Divine,
    Scouring
}

public sealed class CraftActionResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
}

public sealed class CraftTarget
{
    public required CraftMod Mod { get; init; }
    public string Group => Mod.Group;
    public string FamilyKey => Mod.FamilyKey;
    public int MinLevel { get; init; }
    public string Display => Mod.Display;
}

public static partial class CraftEngine
{
    private static CraftData? _data;
    private static readonly object Lock = new();

    public static string DataPath => Path.Combine(AppContext.BaseDirectory, "hub", "site", "craft-rules-v1.json");

    public static async Task<CraftData?> LoadAsync()
    {
        if (_data is not null) return _data;
        return await Task.Run(() =>
        {
            lock (Lock)
            {
                if (_data is not null) return _data;
                try
                {
                    var json = File.ReadAllText(DataPath);
                    var data = JsonSerializer.Deserialize<CraftData>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    }) ?? new CraftData();
                    if (data.Schema != 1 || data.Version != "0.5.5.10" || data.Hashes.Count != 5)
                        throw new InvalidDataException("Unsupported crafting dataset identity.");
                    _data = data;
                    return data;
                }
                catch (Exception ex)
                {
                    AppPaths.Log("craft data: " + ex);
                    return null;
                }
            }
        });
    }

    public static List<CraftVariant> Variants(CraftData data, string baseClass) =>
        data.Variants.TryGetValue(baseClass, out var list)
            ? list.Where(v => v.ReleaseState != "unreleased" && !v.Label.StartsWith("[DNT]", StringComparison.OrdinalIgnoreCase))
                .OrderBy(v => v.DropLevel).ThenBy(v => v.Label).ToList()
            : new List<CraftVariant>();

    public static List<CraftMod> Pool(CraftData data, CraftVariant? variant, int itemLevel)
    {
        if (variant is null) return new List<CraftMod>();
        var source = data.Profiles.TryGetValue(variant.Profile, out var profile) && profile.Count > 0
            ? profile
            : new List<CraftMod>();
        return source.Where(m => m.Weight > 0 && m.MinLevel <= itemLevel &&
                                  (m.Group == "prefix" || m.Group == "suffix")).ToList();
    }

    public static CraftItem Create(CraftData data, string baseClass, string variantId, int itemLevel)
    {
        var variant = Variants(data, baseClass).FirstOrDefault(v => v.Id == variantId)
                      ?? Variants(data, baseClass).FirstOrDefault();
        var item = new CraftItem
        {
            BaseClass = baseClass,
            VariantId = variant?.Id ?? "",
            VariantLabel = variant?.Label ?? baseClass,
            ItemLevel = Math.Clamp(itemLevel, Math.Max(1, variant?.DropLevel ?? 1), 100),
            Rarity = "normal",
            Implicit = variant is null ? "" : string.Join("\n", variant.ImplicitsText.Select(text => new CraftMod { Name = text }.MidpointText())),
            BaseStats = FormatStats(variant)
        };
        if (variant is not null)
        {
            item.Armour = GetNumber(variant, "armour");
            item.Evasion = GetNumber(variant, "evasion");
            item.EnergyShield = GetNumber(variant, "energy_shield");
            item.Ward = GetNumber(variant, "ward");
            item.Block = GetNumber(variant, "block");
            item.PhysicalMin = GetDouble(variant, "physical_damage_min");
            item.PhysicalMax = GetDouble(variant, "physical_damage_max");
            item.AttackTimeMs = GetDouble(variant, "attack_time");
            item.CritChance = GetDouble(variant, "critical_strike_chance") / 100.0;
        }
        return item;
    }

    private static int GetNumber(CraftVariant variant, string key)
    {
        if (!variant.Properties.TryGetValue(key, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("max", out var max) &&
            max.TryGetInt32(out var maxNumber)) return maxNumber;
        return 0;
    }

    private static double GetDouble(CraftVariant variant, string key)
    {
        if (!variant.Properties.TryGetValue(key, out var value)) return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return 0;
    }

    private static string FormatStats(CraftVariant? variant)
    {
        if (variant is null) return "";
        var parts = new List<string>();
        foreach (var (key, value) in variant.Properties)
        {
            if (key is "socket_limit" or "max_quality" or "range" or "movement_speed") continue;
            var label = key switch
            {
                "armour" => "Броня",
                "evasion" => "Уклонение",
                "energy_shield" => "Энергощит",
                "ward" => "Защита",
                "physical_damage_min" => "Физ. урон мин.",
                "physical_damage_max" => "Физ. урон макс.",
                "attack_time" => "Время атаки, мс",
                "critical_strike_chance" => "Крит, %",
                "block" => "Блок, %",
                _ => key
            };
            if (value.ValueKind == JsonValueKind.Object &&
                value.TryGetProperty("min", out var min) && value.TryGetProperty("max", out var max))
                parts.Add($"{label}: {min}-{max}");
            else if (key == "critical_strike_chance" && value.ValueKind == JsonValueKind.Number)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{label}: {value.GetDouble() / 100.0:0.##}"));
            else if (value.ValueKind == JsonValueKind.Number)
                parts.Add($"{label}: {value}");
        }
        return string.Join(" · ", parts.Take(6));
    }

    internal static IEnumerable<CraftMod> Available(CraftData data, CraftItem item)
    {
        var variant = FindVariant(data, item);
        if (variant is null || !data.Profiles.TryGetValue(variant.Profile, out var pool)) yield break;
        var blocked = item.Prefixes.Concat(item.Suffixes).SelectMany(a => a.Mod.Exclusions)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var mod in pool)
            if (mod.MinLevel <= item.ItemLevel && mod.Weight > 0 &&
                (mod.Groups.Count == 0 ? !blocked.Contains(mod.FamilyKey) : !mod.Groups.Exists(blocked.Contains)))
                yield return mod;
    }

    private static CraftMod? PickWeighted(List<CraftMod> pool, Random random)
    {
        var sum = pool.Sum(m => m.Weight);
        if (sum <= 0) return null;
        var roll = random.NextDouble() * sum;
        var chosen = pool.LastOrDefault();
        foreach (var mod in pool)
        {
            roll -= mod.Weight;
            if (roll < 0) { chosen = mod; break; }
        }
        return chosen;
    }

    private static CraftAffix? AddRandom(CraftData data, CraftItem item, Random random, bool rollValues, string? side)
    {
        if (item.Count >= item.MaxAffixes) return null;
        var chosen = PickWeighted(Eligible(data, item, side).ToList(), random);
        if (chosen is null) return null;
        var affix = new CraftAffix { Mod = chosen, Text = rollValues ? chosen.MidpointText() : "" };
        (chosen.Group == "prefix" ? item.Prefixes : item.Suffixes).Add(affix);
        return affix;
    }

    internal static IEnumerable<CraftMod> Eligible(CraftData data, CraftItem item, string? side = null)
    {
        var limit = item.Rarity == "magic" ? 1 : item.Rarity == "rare" ? 3 : 0;
        return Available(data, item).Where(mod => (side is null || mod.Group == side) &&
            (mod.Group == "prefix" ? item.Prefixes.Count : item.Suffixes.Count) < limit);
    }

    internal static bool SupportsModel(CraftData data, CraftItem item) =>
        FindVariant(data, item) is { UnsupportedCapacity: false } variant &&
        !data.ModelBlocked.Contains(variant.Profile) && data.Profiles.ContainsKey(variant.Profile);

    public static bool RemoveAffix(CraftItem item, string? side = null, Random? random = null)
    {
        var prefixes = side is null or "prefix" ? item.Prefixes.Count : 0;
        var suffixes = side is null or "suffix" ? item.Suffixes.Count : 0;
        if (prefixes + suffixes == 0) return false;
        // Every affix has the same chance, whichever side it is on.
        var index = (random ?? Random.Shared).Next(prefixes + suffixes);
        if (index < prefixes) item.Prefixes.RemoveAt(index);
        else item.Suffixes.RemoveAt(index - prefixes);
        return true;
    }

    public static CraftActionResult Apply(CraftData data, CraftItem item, CraftAction action, Random? random = null, bool rollValues = true, string? omenId = null)
    {
        random ??= Random.Shared;
        if (action is CraftAction.Scouring or CraftAction.Divine || !SupportsModel(data, item))
            return Failure("Механика или профиль базы не подтверждены для модели 0.5.5.10.");
        if (item.Corrupted || item.Mirrored)
            return new CraftActionResult { Ok = false, Message = "Осквернённый предмет нельзя изменить." };

        var omen = FindOmen(data, omenId, action);
        if (omenId is not null && omen is null) return Failure("Выбранное предзнаменование требует другой валюты.");
        var addSide = action is CraftAction.Regal or CraftAction.Exalted ? omen?.Side : null;
        var removeSide = action is CraftAction.Annulment or CraftAction.Chaos ? omen?.Side : null;
        var before = Clone(item);
        var ok = false;
        switch (action)
        {
            case CraftAction.Transmutation when item.Rarity == "normal":
                item.Rarity = "magic";
                ok = AddRandom(data, item, random, rollValues, addSide) is not null;
                break;
            case CraftAction.Augmentation when item.Rarity == "magic" && item.Count < 2:
                ok = AddRandom(data, item, random, rollValues, addSide) is not null;
                break;
            case CraftAction.Regal when item.Rarity == "magic":
                item.Rarity = "rare";
                ok = AddRandom(data, item, random, rollValues, addSide) is not null;
                break;
            case CraftAction.Alchemy when item.Rarity is "normal" or "magic":
                item.Prefixes.Clear();
                item.Suffixes.Clear();
                item.Rarity = "rare";
                var added = 0;
                for (var i = 0; i < 4; i++) if (AddRandom(data, item, random, rollValues, addSide) is not null) added++;
                ok = added == 4;
                break;
            case CraftAction.Exalted when item.Rarity == "rare":
                ok = AddRandom(data, item, random, rollValues, addSide) is not null;
                break;
            case CraftAction.Annulment when item.Rarity != "normal":
                ok = RemoveAffix(item, removeSide, random);
                break;
            case CraftAction.Chaos when item.Rarity == "rare":
                ok = RemoveAffix(item, removeSide, random) && AddRandom(data, item, random, rollValues, addSide) is not null;
                break;

        }

        if (!ok)
        {
            Copy(before, item);
            return new CraftActionResult { Ok = false, Message = "Действие недоступно для текущей редкости и свободных мест." };
        }
        item.Spent++;
        return new CraftActionResult { Ok = true, Message = omen is null ? ActionName(action) : $"{ActionName(action)} · {omen.Name}" };
    }

    private static CraftActionResult Failure(string message) => new() { Message = message };

    public static bool Matches(CraftItem item, IReadOnlyList<CraftTarget> targets) =>
        targets.Count > 0 && targets.All(t => item.Prefixes.Concat(item.Suffixes)
            .Any(a => Meets(a.Mod, t)));

    internal static CraftVariant? FindVariant(CraftData data, CraftItem item) =>
        data.Variants.TryGetValue(item.BaseClass, out var list)
            ? list.FirstOrDefault(v => v.Id == item.VariantId)
            : null;

    public static CraftItem Clone(CraftItem item) => new()
    {
        BaseClass = item.BaseClass,
        VariantId = item.VariantId,
        VariantLabel = item.VariantLabel,
        ItemLevel = item.ItemLevel,
        Rarity = item.Rarity,
        Implicit = item.Implicit,
        BaseStats = item.BaseStats,
        Armour = item.Armour,
        Evasion = item.Evasion,
        EnergyShield = item.EnergyShield,
        Ward = item.Ward,
        Block = item.Block,
        PhysicalMin = item.PhysicalMin,
        PhysicalMax = item.PhysicalMax,
        AttackTimeMs = item.AttackTimeMs,
        CritChance = item.CritChance,
        Corrupted = item.Corrupted,
        Mirrored = item.Mirrored,
        Quality = item.Quality,
        Spent = item.Spent,
        Prefixes = item.Prefixes.Select(a => new CraftAffix { Mod = a.Mod, Text = a.Text }).ToList(),
        Suffixes = item.Suffixes.Select(a => new CraftAffix { Mod = a.Mod, Text = a.Text }).ToList()
    };

    private static void Copy(CraftItem source, CraftItem target)
    {
        target.Rarity = source.Rarity;
        target.Prefixes = source.Prefixes;
        target.Suffixes = source.Suffixes;
        target.Corrupted = source.Corrupted;
        target.Spent = source.Spent;
    }

    public static string ActionName(CraftAction action) => action switch
    {
        CraftAction.Transmutation => "Orb of Transmutation",
        CraftAction.Augmentation => "Orb of Augmentation",
        CraftAction.Regal => "Regal Orb",
        CraftAction.Alchemy => "Orb of Alchemy",
        CraftAction.Exalted => "Exalted Orb",
        CraftAction.Annulment => "Orb of Annulment",
        CraftAction.Chaos => "Chaos Orb",
        CraftAction.Divine => "Divine Orb",
        CraftAction.Scouring => "Orb of Scouring",
        _ => action.ToString()
    };
}
