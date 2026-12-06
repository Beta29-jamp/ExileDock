using System.Diagnostics;
using System.Globalization;
using System.IO;
using ExileCore.App.Hub;
using ExileCore.Core;

internal static class SmartTradeBenchmark
{
    internal static async Task<int> Run(string runtime, string fixture, string output)
    {
        Directory.CreateDirectory(output);
        var basis = ImmutableBuild.Capture(HubPob.Import(await File.ReadAllTextAsync(fixture)).Build!);
        var source = new ClipboardSmartTradeProvider();
        var service = new BuildComparisonService(new PobRuntime(runtime));
        var engine = new SmartTradeAnalysis(service);
        var query = new SmartTradeRequest("Standard", "Ring 1", TradeSearchMode.Manual, "CombinedDPS", null, null, false);
        var preparation = new List<double>();
        var durations = new List<double>();
        var samples = new List<string>();
        int[] checkpoints = [10, 25, 50, 100, 250];
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var clock = Stopwatch.StartNew();
        var dps = 0d;
        double warmMs = 0;
        for (var i = 0; i < 250; i++)
        {
            var lap = Stopwatch.StartNew();
            var item = source.Import("Rarity: RARE\nTrade Benchmark Ring\nGold Ring\nImplicits: 0\n" +
                $"Adds 10 to 20 Lightning Damage to Spells\n+{i % 50 + 1} to maximum Mana\n+{i / 50 + 1} to maximum Life",
                new SmartTradePrice(1, "divine"), null);
            preparation.Add(lap.Elapsed.TotalMilliseconds);
            lap.Restart();
            var evaluation = await engine.EvaluateAsync(basis, query, item, [], timeout.Token);
            durations.Add(lap.Elapsed.TotalMilliseconds);
            if (!evaluation.Eligible) throw new InvalidOperationException(evaluation.Status);
            dps = evaluation.After("CombinedDPS") ?? throw new InvalidOperationException("No DPS");
            if (i == 0)
            {
                lap.Restart();
                var cached = await engine.EvaluateAsync(basis, query, item with { Price = new(2, "divine") }, [], timeout.Token);
                warmMs = lap.Elapsed.TotalMilliseconds;
                if (cached.After("CombinedDPS") != dps || cached.Value?.Divine != 2)
                    throw new InvalidOperationException("Price-only refresh changed the calculation.");
            }
            if (!checkpoints.Contains(i + 1)) continue;
            var order = durations.Order().ToArray();
            var line = string.Create(CultureInfo.InvariantCulture, $"{i + 1} candidates, elapsed {clock.Elapsed.TotalSeconds:F2} s, " +
                $"median {order[order.Length / 2]:F0} ms, P95 {order[(int)Math.Ceiling(order.Length * .95) - 1]:F0} ms, " +
                $"preparation mean {preparation.Average():F3} ms/item, {order.Length / clock.Elapsed.TotalSeconds:F2} items/s, warm price refresh {warmMs:F2} ms.");
            samples.Add(line);
            File.WriteAllLines(Path.Combine(output, "Smart-Trade-Benchmark.txt"), samples.Append(service.Diagnostics));
            Console.WriteLine(line);
        }
        Console.WriteLine(service.Diagnostics);
        return 0;
    }
}
