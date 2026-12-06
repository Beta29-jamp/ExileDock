using System.IO;
using System.Text.Json;

namespace ExileCore.App.Hub;

public enum AttributeChoice { Strength = 1, Dexterity = 2, Intelligence = 3 }

public sealed record PassiveAttributeOption(string Name, string Icon, List<string> Stats);

public sealed class HubPassiveSpec
{
    public string TreeVersion { get; set; } = PassiveAttributes.TreeVersion;
    public string? Title { get; set; }
    public string? ClassName { get; set; }
    public string? Ascendancy { get; set; }
    public AttributeChoice LastSelectedAttribute { get; set; } = AttributeChoice.Strength;
    public Dictionary<int, AttributeChoice> Attributes { get; set; } = [];
    public List<int> Nodes { get; set; } = [];
    public Dictionary<int, int> WeaponSets { get; set; } = [];

    internal HubPassiveSpec Copy() => new()
    {
        TreeVersion = TreeVersion, Title = Title, ClassName = ClassName, Ascendancy = Ascendancy,
        LastSelectedAttribute = LastSelectedAttribute, Attributes = new(Attributes),
        Nodes = [.. Nodes], WeaponSets = new(WeaponSets)
    };
}

internal static class PassiveAttributes
{
    internal const string TreeVersion = "0_5";
    internal static readonly (AttributeChoice Choice, string Xml, string Label)[] Options =
    [
        (AttributeChoice.Strength, "strNodes", "Сила"),
        (AttributeChoice.Dexterity, "dexNodes", "Ловкость"),
        (AttributeChoice.Intelligence, "intNodes", "Интеллект")
    ];

    private static readonly Lazy<Dictionary<string, Dictionary<int, PassiveAttributeOption[]>>> Catalog = new(() =>
    {
        using var stream = typeof(PassiveAttributes).Assembly.GetManifestResourceStream("ExileCore.App.Assets.passive-attributes.json")
            ?? throw new FileNotFoundException("PoB2 passive attribute data");
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, PassiveAttributeOption[]>>>(stream)!;
    });

    internal static PassiveAttributeOption[]? For(string version, int node) =>
        Catalog.Value.GetValueOrDefault(version)?.GetValueOrDefault(node);
    internal static bool SupportsVersion(string version) => Catalog.Value.ContainsKey(version);
}
