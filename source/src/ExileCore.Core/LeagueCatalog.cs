using System.Text.Json;

namespace ExileCore.Core;

/// <summary>
/// League names for every selector. The trade provider no longer downloads its catalog, so the current list
/// comes from poe.ninja; a catalog cached by an older version is used only when that list is unavailable.
/// </summary>
public static class LeagueCatalog
{
    /// <summary>Reads <c>economyLeagues</c> of poe.ninja's index state. Throws on text that is not JSON.</summary>
    public static IReadOnlyList<TradeLeague> ParseNinja(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object ||
            !document.RootElement.TryGetProperty("economyLeagues", out var leagues) ||
            leagues.ValueKind != JsonValueKind.Array) return [];
        return leagues.EnumerateArray()
            .Where(entry => entry.ValueKind == JsonValueKind.Object &&
                entry.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            .Select(entry => entry.GetProperty("name").GetString()!.Trim())
            .Where(name => name.Length is > 0 and <= 100 && !name.Any(char.IsControl))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(Entry).ToArray();
    }

    /// <summary>The fresh list in its own order, otherwise the cached one. Permanent leagues are always offered.</summary>
    public static List<TradeLeague> Merge(IReadOnlyList<TradeLeague> fresh, IReadOnlyList<TradeLeague> cached)
    {
        var source = fresh.Count > 0 ? fresh : cached;
        if (source.Count == 0) return [];
        var result = source.ToList();
        foreach (var permanent in new[] { "Standard", "Hardcore" })
            if (!result.Any(l => l.Text.Equals(permanent, StringComparison.OrdinalIgnoreCase))) result.Add(Entry(permanent));
        return result;
    }

    /// <summary>The first temporary softcore league of the list: poe.ninja puts the current one first.</summary>
    public static string? CurrentSoftcore(IEnumerable<TradeLeague> leagues) => leagues
        .Select(l => l.Text)
        .FirstOrDefault(name => !name.StartsWith("HC ", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("Hardcore", StringComparison.OrdinalIgnoreCase) &&
            !name.Equals("Standard", StringComparison.OrdinalIgnoreCase));

    private static TradeLeague Entry(string name) => new() { Id = name, Text = name, Realm = "poe2" };
}
