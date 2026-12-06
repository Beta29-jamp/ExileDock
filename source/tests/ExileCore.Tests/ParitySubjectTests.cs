using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using ExileCore.App.Hub;

internal static class ParitySubjectTests
{
    internal static async Task<int> Run(string runtimePath, string batch)
    {
        var runtime = new PobRuntime(runtimePath);
        var tree = HubTreeService.ParseJson(await File.ReadAllTextAsync(HubTreeService.BundledPath));
        var failures = 0;
        foreach (var line in File.ReadLines(batch))
        {
            var fields = line.Split('\t');
            if (fields.Length != 2) throw new InvalidDataException("Expected input XML and output report.");
            var input = fields[0];
            var output = fields[1];
            var id = Path.GetFileNameWithoutExtension(input);
            try
            {
                var source = await File.ReadAllTextAsync(input);
                var imported = HubPob.Import(source).Build ?? throw new InvalidDataException("HubBuild import failed.");
                var before = JsonSerializer.Serialize(imported);
                var exported = HubPob.Export(imported, tree);
                await File.WriteAllTextAsync(output + ".xml", exported);
                var reopened = HubPob.Import(exported).Build ?? throw new InvalidDataException("Second HubBuild import failed.");
                var second = HubPob.Export(reopened, tree);
                var stable = XNode.DeepEquals(Canonical(PobXml.Parse(exported)), Canonical(PobXml.Parse(second)));

                string? raw = null;
                var watch = Stopwatch.StartNew();
                var calculation = await runtime.CalculateDetailedAsync(exported, CancellationToken.None, json => raw = json);
                var mainMs = watch.Elapsed.TotalMilliseconds;
                using var nativeMain = JsonDocument.Parse(raw ?? throw new InvalidDataException("Missing bridge payload."));
                var calcs = await runtime.CalculateCalcsAsync(exported, CancellationToken.None);
                var report = new
                {
                    Id = id,
                    StableRoundTrip = stable,
                    Immutable = before == JsonSerializer.Serialize(imported),
                    Context = new { calculation.MainGroup, calculation.SkillSet, calculation.ItemSet, calculation.TreeSpec, calculation.WeaponSet },
                    Main = nativeMain.RootElement.GetProperty("Raw"),
                    MainMinion = calculation.Minion,
                    MainSkill = calculation.SkillName,
                    Summary = calculation.Stats!.ToDictionary(s => s.Name, s => s.Value),
                    Calcs = calcs.Result,
                    MainMilliseconds = mainMs,
                    CalcsMilliseconds = calcs.ElapsedMs,
                    calcs.PeakWorkingSetBytes,
                    calcs.CpuMs,
                };
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report));
                Console.WriteLine($"{id}: MAIN {mainMs:F0} ms, CALCS {calcs.ElapsedMs:F0} ms, round trip {stable}.");
                if (!stable || !report.Immutable) { await File.WriteAllTextAsync(output + ".second.xml", second); failures++; }
            }
            catch (Exception ex)
            {
                failures++;
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { Error = ex.ToString() }));
                Console.Error.WriteLine($"{id}: {ex}");
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static XElement Canonical(XElement element) => new(element.Name,
        element.Attributes().OrderBy(a => a.Name.ToString(), StringComparer.Ordinal),
        element.Nodes().Select(node => node is XElement child ? Canonical(child) : node));
}
