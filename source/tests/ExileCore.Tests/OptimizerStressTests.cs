using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ExileCore.App.Hub;

/// <summary>
/// Repeats the optimizer's PoB2 calculation many times, one process at a time: the same request must give the same numbers,
/// a cancelled request must leave no process behind, bad input must end in an ordinary error and the host must not keep growing.
/// </summary>
internal static class OptimizerStressTests
{
    private const string Ring = "Item Class: Rings\nRarity: Rare\nStress Loop\nGold Ring\n--------\nItem Level: 80\n--------\n+80 to maximum Life\n+35% to Fire Resistance";

    internal static async Task<int> Run(string runtimePath, string fixtures, string output, int count)
    {
        var failures = 0;
        Directory.CreateDirectory(output);
        var log = Path.Combine(output, "optimizer-stress.txt");
        File.Delete(log);
        void Note(string text)
        {
            Console.WriteLine(text);
            File.AppendAllText(log, text + Environment.NewLine);
        }
        void Check(bool condition, string label)
        {
            if (!condition) failures++;
            Note((condition ? "PASS " : "FAIL ") + label);
        }

        var basis = ImmutableBuild.Capture(HubPob.Import(await File.ReadAllTextAsync(Path.Combine(fixtures, "A-user-power-siphon.xml"))).Build!);
        var runtime = new PobRuntime(runtimePath);
        var requests = new[] { new OptimizerRequest(basis.Xml), new OptimizerRequest(basis.Xml, "item", Item: Ring, Slot: "Ring 1") };
        var expected = new string?[requests.Length];
        var engines = Process.GetProcessesByName("luajit").Length;
        using var host = Process.GetCurrentProcess();
        (long Bytes, int Handles) Measure()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            host.Refresh();
            return (host.PrivateMemorySize64, host.HandleCount);
        }

        // ---- repeated runs
        var times = new List<double>();
        var wrong = 0;
        var errors = new List<string>();
        var samples = new List<(int Run, long Bytes, int Handles)>();
        for (var i = 0; i < count; i++)
        {
            var which = i % requests.Length;
            try
            {
                var answer = await runtime.CalculateOptimizerAsync(requests[which], CancellationToken.None);
                var numbers = JsonSerializer.Serialize(answer.Result.Outputs.OrderBy(p => p.Key, StringComparer.Ordinal));
                if (expected[which] is null) expected[which] = numbers;
                else if (expected[which] != numbers) wrong++;
                times.Add(answer.ElapsedMs);
            }
            catch (Exception ex) { errors.Add($"run {i}: {ex.Message}"); }
            if (i % 10 == 9)
            {
                var (bytes, handles) = Measure();
                samples.Add((i + 1, bytes, handles));
                Note($"     run {i + 1}: host {bytes / 1048576.0:F1} MiB private, {handles} handles");
            }
        }
        foreach (var error in errors.Take(5)) Note("     " + error);
        times.Sort();
        Check(errors.Count == 0, $"{count} sequential optimizer runs without an error ({errors.Count} failed)");
        Check(wrong == 0, $"the same request gives the same numbers every time ({wrong} different)");
        if (times.Count > 0) Note($"     time: median {times[times.Count / 2]:F0} ms, p95 {times[(int)(times.Count * 0.95)]:F0} ms, max {times[^1]:F0} ms");
        if (samples.Count >= 4)
        {
            // growth is judged over the second half: the first runs fill caches
            var middle = samples[samples.Count / 2];
            var last = samples[^1];
            Check(last.Bytes - middle.Bytes < 40 * 1048576 && last.Handles - middle.Handles < 100,
                $"host memory and handles settle (second half: {(last.Bytes - middle.Bytes) / 1048576.0:+0.0;-0.0} MiB, {last.Handles - middle.Handles:+0;-0} handles)");
        }

        // ---- start and cancel
        var random = new Random(20261203);
        int cancelled = 0, finished = 0, other = 0;
        var slowest = 0.0;
        for (var i = 0; i < count; i++)
        {
            using var cancel = new CancellationTokenSource();
            var delay = random.Next(0, 1200);
            cancel.CancelAfter(delay);
            var clock = Stopwatch.StartNew();
            try
            {
                await runtime.CalculateOptimizerAsync(requests[i % requests.Length], cancel.Token);
                finished++;
            }
            catch (OperationCanceledException)
            {
                cancelled++;
                slowest = Math.Max(slowest, clock.Elapsed.TotalMilliseconds - delay);
            }
            catch (Exception ex)
            {
                other++;
                if (other <= 3) Note("     cancel cycle: " + ex.Message);
            }
        }
        await Task.Delay(2000);
        Check(other == 0, $"{count} start/cancel cycles: {cancelled} cancelled, {finished} finished before the cancel, {other} other errors");
        Check(slowest < 3000, $"a cancel returns quickly (slowest {slowest:F0} ms after the request)");
        Check(Process.GetProcessesByName("luajit").Length <= engines, "no luajit process is left behind");

        // ---- bad and empty input
        foreach (var (label, request) in new (string, OptimizerRequest)[]
                 {
                     ("empty XML", new("")),
                     ("text that is not a build", new("not a build")),
                     ("an empty build element", new("<PathOfBuilding2/>")),
                     ("truncated XML", new(basis.Xml[..(basis.Xml.Length / 2)])),
                     ("unknown operation", new(basis.Xml, "does-not-exist")),
                     ("item text that is not an item", new(basis.Xml, "item", Item: "hello", Slot: "Ring 1")),
                     ("a very long item text", new(basis.Xml, "item", Item: new string('x', 400_000), Slot: "Ring 1")),
                     ("an unknown slot", new(basis.Xml, "item", Item: Ring, Slot: "Slot 99"))
                 })
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                var answer = await runtime.CalculateOptimizerAsync(request, limit.Token);
                // Text that is not a complete build must never come back as numbers; a complete empty build is a build.
                var mustFail = label is "empty XML" or "text that is not a build" or "truncated XML";
                Check(!mustFail && answer.Result.Outputs.Count > 0, $"{label}: answered ({(answer.Result.Incompatible ?? "calculated")})");
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                var text = ex.Message.ReplaceLineEndings(" ");
                Check(ex is InvalidOperationException, $"{label}: an ordinary error: {text[..Math.Min(90, text.Length)]}");
            }
            catch (Exception ex) { Check(false, $"{label}: {ex.GetType().Name}: {ex.Message}"); }
        }

        // ---- inputs of different sizes
        var files = Directory.GetFiles(fixtures, "*.xml").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var broken = 0;
        foreach (var file in files)
        {
            try
            {
                var build = ImmutableBuild.Capture(HubPob.Import(await File.ReadAllTextAsync(file)).Build!);
                await runtime.CalculateOptimizerAsync(new OptimizerRequest(build.Xml), CancellationToken.None);
            }
            catch (Exception ex)
            {
                broken++;
                Note($"     {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        Check(broken == 0, $"{files.Length} different builds calculate ({broken} failed)");

        Note(failures == 0 ? "Optimizer stress: all passed." : $"Optimizer stress: {failures} failed.");
        return failures == 0 ? 0 : 1;
    }
}
