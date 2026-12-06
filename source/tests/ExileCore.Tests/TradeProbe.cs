using System.IO;
using System.Text.Json.Nodes;
using ExileCore.Core;
using ExileCore.Core.Localization;
using ExileCore.Core.SmartPrice;

namespace ExileCore.Tests;

/// <summary>
/// Diagnostic: sends saved search bodies to the official trade search through the app's own rate-limited client and
/// prints the match counts. Only the search endpoint is called; no account or cookie is used.
/// </summary>
internal static class TradeProbe
{
    /// <summary>
    /// Item texts through the application's own price check steps: parse, rows, profile, query (with the language pack
    /// for Russian names), then the match count of the real search.
    /// </summary>
    internal static async Task<int> Items(string output, string league, string packFolder, string[] files)
    {
        Directory.CreateDirectory(output);
        using var trade = new TradeClient(Path.Combine(output, "cache"));
        var pack = LanguagePack.TryLoad(packFolder, out var problem) ?? throw new InvalidDataException(problem);
        var schema = TradeSchema.Build(await trade.GetStatsAsync(), await trade.GetStatsRuAsync(), await trade.GetItemsAsync());
        schema.ClientNames = new GameText(pack);
        var failed = 0;
        foreach (var file in files)
        {
            var item = PriceItemParser.Parse(File.ReadAllText(file));
            foreach (var profile in new[] { PriceProfile.Quick, PriceProfile.Broad, PriceProfile.Exact })
            {
                var state = new PriceQueryState { Rows = PriceRowBuilder.Build(item, schema, null, out _) };
                PriceRowBuilder.ApplyProfile(state, item, profile);
                var query = TradeQueryBuilder.Build(item, state, schema);
                var title = $"{Path.GetFileNameWithoutExtension(file)} / {profile}";
                if (query.Problem is { } reason)
                {
                    failed++;
                    Console.WriteLine($"{title}: NOT SENT {reason}");
                    continue;
                }
                try
                {
                    var answer = await trade.SearchAsync(league, query.Body);
                    Console.WriteLine($"{title}: total {answer.Total} :: {query.Json}");
                }
                catch (TradeApiException ex)
                {
                    failed++;
                    Console.WriteLine($"{title}: ERROR {ex.Message}");
                }
            }
        }
        return failed == 0 ? 0 : 1;
    }

    internal static async Task<int> Run(string output, string league, string[] files)
    {
        Directory.CreateDirectory(output);
        using var trade = new TradeClient(Path.Combine(output, "cache"));
        var failed = 0;
        foreach (var file in files)
        {
            var body = (JsonObject)JsonNode.Parse(File.ReadAllText(file))!;
            try
            {
                var answer = await trade.SearchAsync(league, body);
                Console.WriteLine($"{Path.GetFileNameWithoutExtension(file)}: total {answer.Total}, ids {answer.Ids.Count}");
            }
            catch (TradeApiException ex)
            {
                failed++;
                Console.WriteLine($"{Path.GetFileNameWithoutExtension(file)}: ERROR {ex.Message}");
            }
        }
        return failed == 0 ? 0 : 1;
    }
}
