using System.IO;
using System.Text.Json;
using ExileCore.Core.SmartPrice;

namespace ExileCore.Tests;

/// <summary>
/// The default query of every fixture item under every profile. The file in tests/Fixtures/Queries was written by the
/// 2.16.0 sources, so a change of the interface cannot silently change what an untouched search asks for.
/// </summary>
internal static class QueryGolden
{
    internal static SortedDictionary<string, string> Capture(string repo)
    {
        var schema = PriceCheckerTests.LoadSchema(repo);
        var items = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["weak ring"] = PriceCheckerTests.WeakRing, ["strong ring"] = PriceCheckerTests.StrongRing,
            ["strong ring ru"] = PriceCheckerTests.StrongRingRu, ["mace"] = PriceCheckerTests.Mace
        };
        foreach (var file in Directory.GetFiles(Path.Combine(repo, "tests", "Fixtures", "Items"), "*.txt"))
            items[Path.GetFileNameWithoutExtension(file)] = File.ReadAllText(file);
        var queries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, text) in items)
            foreach (var profile in new[] { PriceProfile.Quick, PriceProfile.Broad, PriceProfile.Exact, PriceProfile.CraftingBase })
            {
                var item = PriceItemParser.Parse(text);
                var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, null, out _) };
                PriceRowBuilder.ApplyProfile(state, item, profile);
                queries[$"{name} / {profile}"] = TradeQueryBuilder.Build(item, state, schema).Json;
            }
        return queries;
    }

    internal static int Write(string repo, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var queries = Capture(repo);
        File.WriteAllText(file, JsonSerializer.Serialize(queries, new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }).Replace("\r\n", "\n") + "\n");
        Console.WriteLine($"{queries.Count} queries written to {file}");
        return 0;
    }
}
