using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public sealed class HubTreeData
{
    [JsonPropertyName("nodes")] public Dictionary<string, HubTreeNode> Nodes { get; set; } = new();
    public List<HubTreeEdge> Edges { get; set; } = new();
    public List<HubTreeClass> Classes { get; set; } = new();
    [JsonPropertyName("min_x")] public double MinX { get; set; }
    [JsonPropertyName("min_y")] public double MinY { get; set; }
    [JsonPropertyName("max_x")] public double MaxX { get; set; }
    [JsonPropertyName("max_y")] public double MaxY { get; set; }
}

public sealed class HubTreeClass
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("image")] public string Image { get; set; } = "";
    [JsonPropertyName("image_offset_x")] public double ImageOffsetX { get; set; }
    [JsonPropertyName("image_offset_y")] public double ImageOffsetY { get; set; }
    [JsonPropertyName("ascendancies")] public List<HubTreeAscendancy> Ascendancies { get; set; } = new();
}

public sealed class HubTreeAscendancy
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("image")] public string? Image { get; set; }
    [JsonPropertyName("offsetX")] public double OffsetX { get; set; }
    [JsonPropertyName("offsetY")] public double OffsetY { get; set; }
}

public sealed class HubTreeNode
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("icon")] public string Icon { get; set; } = "";
    [JsonPropertyName("stats")] public List<string> Stats { get; set; } = new();
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("group")] public int Group { get; set; }
    [JsonPropertyName("orbit")] public int Orbit { get; set; }
    [JsonPropertyName("orbitIndex")] public int OrbitIndex { get; set; }
    [JsonPropertyName("isNotable")] public bool IsNotable { get; set; }
    [JsonPropertyName("isKeystone")] public bool IsKeystone { get; set; }
    [JsonPropertyName("isAscendancyStart")] public bool IsAscendancyStart { get; set; }
    [JsonPropertyName("isMastery")] public bool IsMastery { get; set; }
    [JsonPropertyName("isJewelSocket")] public bool IsJewelSocket { get; set; }
    [JsonPropertyName("isGenericAttribute")] public bool IsGenericAttribute { get; set; }
    [JsonPropertyName("isMultipleChoice")] public bool IsMultipleChoice { get; set; }
    [JsonPropertyName("isMultipleChoiceOption")] public bool IsMultipleChoiceOption { get; set; }
    [JsonPropertyName("multipleChoiceParent")] public JsonElement? MultipleChoiceParent { get; set; }
    [JsonPropertyName("activeEffectImage")] public string? ActiveEffectImage { get; set; }
    [JsonPropertyName("unlockConstraint")] public JsonElement? UnlockConstraint { get; set; }
    [JsonPropertyName("hideConnection")] public bool HideConnection { get; set; }
    [JsonPropertyName("ascendancyId")] public string? AscendancyId { get; set; }
    [JsonPropertyName("classStartIndex")] public List<int> ClassStartIndex { get; set; } = new();
    [JsonPropertyName("classesStart")] public List<string> ClassesStart { get; set; } = new();
    [JsonIgnore] public int NumericId => int.TryParse(Id, out var id) ? id : 0;
    [JsonIgnore] public string StatsText => string.Join("\n", Stats);
    [JsonIgnore] public PassiveAttributeOption[]? AttributeOptions => PassiveAttributes.For(PassiveAttributes.TreeVersion, NumericId);
}

public sealed class HubTreeEdge
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public int? Orbit { get; set; }
    public double? OrbitX { get; set; }
    public double? OrbitY { get; set; }
    public bool HideConnection { get; set; }
}

public static class HubTreeService
{
    private const string Source = "https://raw.githubusercontent.com/grindinggear/poe2-skilltree-export/main/data.json";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static HubTreeData? _memory;

    public static string CachePath => Path.Combine(AppPaths.DataDir, "poe2-skilltree.json");
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "hub", "site", "poe2-skilltree.json");

    public static async Task<HubTreeData?> LoadAsync()
    {
        if (_memory is not null) return _memory;
        Directory.CreateDirectory(AppPaths.DataDir);
        try
        {
            if (!File.Exists(CachePath) && File.Exists(BundledPath))
            {
                try { File.Copy(BundledPath, CachePath, false); } catch { }
            }
            string? json = null;
            // The bundled export is the version-matched source for the bundled atlases.
            // Read it first so a stale cache or an offline session cannot desync data and artwork.
            if (File.Exists(BundledPath))
            {
                try { json = await File.ReadAllTextAsync(BundledPath); } catch { }
            }
            if (string.IsNullOrWhiteSpace(json) && File.Exists(CachePath))
            {
                try { json = await File.ReadAllTextAsync(CachePath); } catch { }
            }
            if (string.IsNullOrWhiteSpace(json))
            {
                json = await Http.GetStringAsync(Source);
                await File.WriteAllTextAsync(CachePath, json);
            }
            _memory = Parse(json);
            return _memory;
        }
        catch (Exception ex)
        {
            AppPaths.Log("hub tree: " + ex);
            if (File.Exists(CachePath))
            {
                try { return _memory = Parse(await File.ReadAllTextAsync(CachePath)); } catch { }
            }
            return null;
        }
    }

    public static HubTreeData ParseJson(string json) => Parse(json);

    private static HubTreeData Parse(string json)
    {        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var data = new HubTreeData
        {
            MinX = root.GetProperty("min_x").GetDouble(),
            MinY = root.GetProperty("min_y").GetDouble(),
            MaxX = root.GetProperty("max_x").GetDouble(),
            MaxY = root.GetProperty("max_y").GetDouble()
        };

        foreach (var property in root.GetProperty("nodes").EnumerateObject())
        {
            var node = property.Value.Deserialize<HubTreeNode>() ?? new HubTreeNode();
            node.Id = property.Name;
            data.Nodes[property.Name] = node;
        }

        if (root.TryGetProperty("classes", out var classes))
            data.Classes = classes.Deserialize<List<HubTreeClass>>() ?? new List<HubTreeClass>();

        foreach (var edge in root.GetProperty("edges").EnumerateArray())
        {
            var item = new HubTreeEdge
            {
                From = edge.GetProperty("from").ToString(),
                To = edge.GetProperty("to").ToString()
            };
            if (edge.TryGetProperty("orbit", out var orbit) && orbit.TryGetInt32(out var orbitNumber)) item.Orbit = orbitNumber;
            if (edge.TryGetProperty("orbitX", out var orbitX) && orbitX.TryGetDouble(out var ox)) item.OrbitX = ox;
            if (edge.TryGetProperty("orbitY", out var orbitY) && orbitY.TryGetDouble(out var oy)) item.OrbitY = oy;
            if (edge.TryGetProperty("hideConnection", out var hidden) && hidden.ValueKind == JsonValueKind.True) item.HideConnection = true;
            data.Edges.Add(item);
        }
        return data;
    }
}
