using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 2) throw new ArgumentException("Usage: CraftDataExport <unpacked poe2-0.5.5.10> <output.json>");
var source = Path.GetFullPath(args[0]);
const string expectedVersion = "0.5.5.10";
using var normalized = Read("normalized/base_items.min.json");
var versions = normalized.RootElement.EnumerateArray().Select(baseItem =>
    baseItem.GetProperty("version").GetProperty("gameVersion").GetString()).Distinct().ToArray();
if (versions is not [expectedVersion]) throw new InvalidDataException("Unexpected ExileData version.");
using var mods = Read("mods.min.json");
using var bases = Read("base_items.min.json");
using var sourceProfiles = Read("mods_by_base.min.json");
using var essences = Read("essences.min.json");
var wanted = new Dictionary<string, string> {
    ["Ring"] = "Кольцо", ["Amulet"] = "Амулет", ["Belt"] = "Пояс", ["Wand"] = "Жезл",
    ["Bow"] = "Лук", ["Shield"] = "Щит", ["Boots"] = "Сапоги", ["Body Armour"] = "Нагрудник",
};
var profiles = new Dictionary<string, object>();
var variants = new Dictionary<string, object>();
var classes = new Dictionary<string, object>();
var modelBlocked = new HashSet<string>();
var affixes = new Dictionary<string, object>();
foreach (var (gameClass, name) in wanted)
{
    var sourceClass = gameClass == "Boots" ? gameClass : gameClass + "s";
    if (!sourceProfiles.RootElement.TryGetProperty(sourceClass, out var profilesForClass))
        throw new InvalidDataException(gameClass + " missing: " + string.Join(", ", sourceProfiles.RootElement.EnumerateObject().Select(x => x.Name)));
    var catalogue = new List<object>();
    foreach (var profile in profilesForClass.EnumerateObject())
    {
        var profileId = gameClass + ":" + profile.Name;
        var tags = profile.Name.Split(',').ToHashSet(StringComparer.Ordinal);
        var pool = new List<object>();
        foreach (var side in profile.Value.GetProperty("mods").EnumerateObject().Where(p => p.Name is "prefix" or "suffix"))
        foreach (var family in side.Value.EnumerateObject())
        foreach (var entry in family.Value.EnumerateObject())
        {
            if (!mods.RootElement.TryGetProperty(entry.Name, out var mod)) continue;
            var type = Text(mod, "generation_type");
            if (type is not ("prefix" or "suffix") || Text(mod,"domain") != "item" ||
                mod.GetProperty("is_essence_only").GetBoolean()) continue;
            var weights = mod.GetProperty("spawn_weights");
            var weight = weights.EnumerateArray().FirstOrDefault(w => tags.Contains(w.GetProperty("tag").GetString()!));
            if (weight.ValueKind != JsonValueKind.Object || weight.GetProperty("weight").GetInt32() <= 0) continue;
            if (mod.GetProperty("generation_weights").GetArrayLength() > 0 || mod.GetProperty("adds_tags").GetArrayLength() > 0)
                modelBlocked.Add(profileId);
            pool.Add(Row(entry.Name, mod, weight.GetProperty("weight").GetInt32()));
        }
        pool = pool.DistinctBy(row => JsonSerializer.Serialize(row)).ToList();
        if (pool.Count == 0) continue;
        var entries = new List<object>();
        foreach (var nameId in profile.Value.GetProperty("bases").EnumerateArray())
        {
            var id = nameId.GetString()!;
            if (!bases.RootElement.TryGetProperty(id, out var item) || Text(item,"release_state") != "released") continue;
            var label = Text(item, "name");
            if (label.Length == 0 || label.StartsWith("[DNT]", StringComparison.Ordinal)) continue;
            var implicitLines = item.GetProperty("implicit_text").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
            var special = implicitLines.Any(x => x.Contains("Modifier allowed", StringComparison.OrdinalIgnoreCase));
            entries.Add(new { id, label, profile = profileId, tags, dropLevel = item.GetProperty("drop_level").GetInt32(),
                itemClass = gameClass, releaseState = "released", properties = item.GetProperty("properties"), implicitsText = implicitLines,
                unsupportedCapacity = special });
        }
        if (entries.Count == 0) continue;
        profiles[profileId] = pool;
        catalogue.AddRange(entries);
    }
    variants[name] = catalogue;
    classes[name] = Array.Empty<object>();
}
var essenceRules = new List<object>();
foreach (var entry in essences.RootElement.EnumerateObject())
{
    var essence = entry.Value;
    if (essence.GetProperty("is_perfect").GetBoolean() ||
        !bases.RootElement.TryGetProperty(entry.Name, out var item) || Text(item, "release_state") != "released" ||
        !Text(item.GetProperty("properties"), "description").Contains("Magic] item", StringComparison.Ordinal)) continue;
    foreach (var row in essence.GetProperty("mods").EnumerateArray())
    {
        var id = Text(row, "mod");
        if (id.Length == 0 || row.GetProperty("outcomes").GetArrayLength() != 0 ||
            !mods.RootElement.TryGetProperty(id, out var mod) || Text(mod,"generation_type") is not ("prefix" or "suffix")) continue;
        var validClasses = row.GetProperty("item_classes").EnumerateArray().Select(x => x.GetString())
            .Where(x => x is not null && wanted.ContainsKey(x)).ToArray();
        if (validClasses.Length == 0) continue;
        affixes[id] = Row(id, mod, 0);
        essenceRules.Add(new { currency = entry.Name, name = Text(essence, "name"), itemClasses = validClasses, modId = id });
    }
}
string[] inputs = ["base_items.min.json","normalized/base_items.min.json","mods.min.json","mods_by_base.min.json","essences.min.json"];
var currencyNames = new HashSet<string>(["Orb of Transmutation","Orb of Augmentation","Regal Orb","Orb of Alchemy",
    "Exalted Orb","Orb of Annulment","Chaos Orb","Divine Orb"]);
var currencies = bases.RootElement.EnumerateObject().Where(x => currencyNames.Contains(Text(x.Value,"name")) &&
    Text(x.Value,"release_state") == "released").Select(x => new { id = x.Name, name = Text(x.Value,"name"),
        description = Text(x.Value.GetProperty("properties"),"description") }).ToArray();
var omenActions = new[] {
    (Name: "Coronation", Currency: "Regal Orb", Action: "Regal", Verb: "add"),
    (Name: "Exaltation", Currency: "Exalted Orb", Action: "Exalted", Verb: "add"),
    (Name: "Annulment", Currency: "Orb of Annulment", Action: "Annulment", Verb: "remove"),
    (Name: "Erasure", Currency: "Chaos Orb", Action: "Chaos", Verb: "remove")
};
var omenRules = new List<object>();
foreach (var (orientation, side) in new[] { ("Sinistral", "prefix"), ("Dextral", "suffix") })
foreach (var action in omenActions)
{
    var name = $"Omen of {orientation} {action.Name}";
    var found = bases.RootElement.EnumerateObject().Where(e => Text(e.Value, "name") == name &&
        Text(e.Value, "release_state") == "released").ToArray();
    if (found is not [var raw]) continue;
    var description = Text(raw.Value.GetProperty("properties"), "description");
    if (!description.Contains($"{action.Currency} will {action.Verb} only {side} modifiers", StringComparison.Ordinal)) continue;
    omenRules.Add(new { id = raw.Name, name, action = action.Action, side, description });
}
var result = new { version = expectedVersion, schema = 1, source = "User-provided PoE 2 GGPK extract; static spawn-weight model",
    hashes = inputs.ToDictionary(name => name, name => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(source, name))))),
    profiles, variants, classes, modelBlocked, currencies, essenceRules, omenRules, affixes };
var path = Path.GetFullPath(args[1]);
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
File.WriteAllText(path, JsonSerializer.Serialize(result));
Console.WriteLine($"{expectedVersion}: {profiles.Count} profiles, {modelBlocked.Count} dynamic exclusions, {essenceRules.Count} deterministic essence rows, {omenRules.Count} side-specific omens.");

JsonDocument Read(string file) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source,file)));
static string Text(JsonElement value, string key) => value.TryGetProperty(key, out var prop) &&
    prop.ValueKind == JsonValueKind.String ? prop.GetString() ?? "" : "";
static object Row(string id, JsonElement value, int weight)
{
    var groups = value.GetProperty("groups").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
    return new { id, name = Text(value,"text"), group = Text(value,"generation_type"), weight,
        minLevel = value.GetProperty("required_level").GetInt32(), modGroup = groups.FirstOrDefault() ?? id,
        groups, tags = value.GetProperty("implicit_tags"), stats = value.GetProperty("stats") };
}
