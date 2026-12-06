using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;

namespace ExileCore.Tests;

/// <summary>
/// Diagnostic: how the trade site answers one item's filters under different search conditions. Only the search endpoint is
/// called (match counts), through the app's own rate-limited client; no account or cookie is used.
/// </summary>
internal static class PriceTrace
{
    internal static async Task<int> Run(string repo, string output, string league, string itemFile)
    {
        Directory.CreateDirectory(output);
        var log = new StringBuilder();
        var schema = PriceCheckerTests.LoadSchema(repo);
        var item = PriceItemParser.Parse(File.ReadAllText(itemFile));
        var rows = PriceRowBuilder.Build(item, schema, null, out _);
        log.AppendLine($"Item: {item.DisplayName} / {item.BaseType} / ilvl {item.ItemLevel} / quality {item.Quality} {item.QualityKind}");
        foreach (var r in rows)
            log.AppendLine($"  row {r.TradeId,-44} value {r.Value} {(r.Resolved ? "" : "UNRESOLVED ")}{r.Source} | {r.ItemText}");

        using var trade = new TradeClient(Path.Combine(output, "cache"));
        var leagues = await trade.GetLeaguesAsync();
        log.AppendLine("Leagues: " + string.Join(", ", leagues.Select(l => l.Id)));

        // The three properties both programs had selected in the screenshots.
        var wanted = new[] { "#% increased Fire Damage", "# to maximum Mana", "Adds # to # Physical Damage to Attacks" };
        var state = new PriceQueryState { Rows = rows };
        PriceRowBuilder.ApplyProfile(state, item, PriceProfile.Quick);
        foreach (var r in state.Rows)
            r.Enabled = r.Resolved && r.Kind == FilterKind.Stat &&
                        wanted.Any(w => r.TextEn.Replace("+", "").Equals(w, StringComparison.OrdinalIgnoreCase));
        var current = TradeQueryBuilder.Build(item, state, schema);
        log.AppendLine("Current query: " + current.Json);

        var variants = new List<(string Name, JsonObject Body)> { ("current query as built", (JsonObject)current.Body.DeepClone()) };
        foreach (var status in new[] { "securable", "available" })
        {
            var body = (JsonObject)current.Body.DeepClone();
            body["query"]!["status"]!["option"] = status;
            variants.Add(($"current filters, status {status}", body));
        }
        var shown = state.Clone();
        foreach (var r in shown.Rows.Where(r => r.Enabled))
            r.Min = r.TextEn.Contains("Fire Damage") ? 36 : r.TextEn.Contains("Mana") ? 169 : 23;
        foreach (var status in new[] { "securable", "online" })
        {
            var body = TradeQueryBuilder.Build(item, shown, schema).Body;
            body["query"]!["status"]!["option"] = status;
            variants.Add(($"fire>=36 mana>=169 phys>=23, status {status}", (JsonObject)body.DeepClone()));
        }

        if (Environment.GetEnvironmentVariable("EXILECORE_TRACE_SET") == "groups")
        {
            // Does an explicit stat filter also match crafted modifiers, and does the site accept a weighted sum of one stat's ids?
            variants.Clear();
            JsonObject Base()
            {
                var body = TradeQueryBuilder.Build(item, shown, schema).Body;
                body["query"]!["status"]!["option"] = "securable";
                return (JsonObject)body.DeepClone();
            }
            JsonObject Filter(string id, int? min, int? weight = null)
            {
                var filter = new JsonObject { ["id"] = id, ["disabled"] = false };
                if (min is { } m) filter["value"] = new JsonObject { ["min"] = m };
                if (weight is { } w) filter["value"] = new JsonObject { ["weight"] = w };
                return filter;
            }
            const string rarity = "stat_3917489142";
            foreach (var id in new[] { "explicit." + rarity, "crafted." + rarity })
            {
                var body = Base();
                body["query"]!["stats"]![0]!["filters"]!.AsArray().Add(Filter(id, 16));
                variants.Add(($"three filters + {id} >= 16", body));
            }
            var weighted = Base();
            weighted["query"]!["stats"]!.AsArray().Add(new JsonObject
            {
                ["type"] = "weight", ["value"] = new JsonObject { ["min"] = 24 },
                ["filters"] = new JsonArray(Filter("explicit." + rarity, null, 1), Filter("implicit." + rarity, null, 1), Filter("crafted." + rarity, null, 1))
            });
            variants.Add(("three filters + weighted rarity sum >= 24", weighted));
            var any = Base();
            any["query"]!["stats"]!.AsArray().Add(new JsonObject
            {
                ["type"] = "count", ["value"] = new JsonObject { ["min"] = 1 },
                ["filters"] = new JsonArray(Filter("explicit." + rarity, 16), Filter("crafted." + rarity, 16))
            });
            variants.Add(("three filters + count 1 of explicit/crafted rarity >= 16", any));
        }

        if (Environment.GetEnvironmentVariable("EXILECORE_TRACE_SET") == "domains")
        {
            // If "explicit" covers fractured and desecrated modifiers, adding it to a fractured or desecrated filter
            // keeps (almost) every match; if it does not, nothing is left.
            variants.Clear();
            foreach (var (domain, stat, min) in new[] { ("fractured", "stat_1050105434", 150), ("desecrated", "stat_1004011302", 8) })
                foreach (var both in new[] { false, true })
                {
                    var filters = new JsonArray(new JsonObject { ["id"] = $"{domain}.{stat}", ["disabled"] = false, ["value"] = new JsonObject { ["min"] = min } });
                    if (both) filters.Add(new JsonObject { ["id"] = $"explicit.{stat}", ["disabled"] = false, ["value"] = new JsonObject { ["min"] = min } });
                    variants.Add(($"rings {domain} {stat} >= {min}{(both ? " AND explicit" : "")}", new JsonObject
                    {
                        ["query"] = new JsonObject
                        {
                            ["status"] = new JsonObject { ["option"] = "securable" },
                            ["stats"] = new JsonArray(new JsonObject { ["type"] = "and", ["filters"] = filters }),
                            ["filters"] = new JsonObject
                            {
                                ["type_filters"] = new JsonObject
                                {
                                    ["filters"] = new JsonObject { ["category"] = new JsonObject { ["option"] = "accessory.ring" } }
                                }
                            }
                        },
                        ["sort"] = new JsonObject { ["price"] = "asc" }
                    }));
                }
        }

        foreach (var (name, body) in variants)
        {
            try
            {
                var answer = await trade.SearchAsync(league, body);
                log.AppendLine($"{name}: total {answer.Total}");
                if (answer.Total is > 0 and <= 3)
                    foreach (var entry in await trade.FetchAsync(league, answer.Ids, answer.QueryId))
                        log.AppendLine("  listing: " + JsonSerializer.Serialize(new
                        {
                            price = entry.Listing?.Price, entry.Listing?.Indexed, entry.Item?.TypeLine, entry.Item?.Ilvl, entry.Item?.Properties,
                            entry.Item?.ImplicitMods, entry.Item?.ExplicitMods, entry.Item?.CraftedMods, entry.Item?.DesecratedMods,
                            entry.Item?.FracturedMods, entry.Item?.Extended
                        }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            catch (TradeApiException ex)
            {
                log.AppendLine($"{name}: error {ex.StatusCode} {ex.Message}");
            }
            log.AppendLine("  " + body.ToJsonString());
            Console.WriteLine(log.ToString().Split('\n').Reverse().Skip(2).First());
        }
        File.WriteAllText(Path.Combine(output, "price-trace.txt"), log.ToString());
        Console.Write(log.ToString());
        return 0;
    }
}
