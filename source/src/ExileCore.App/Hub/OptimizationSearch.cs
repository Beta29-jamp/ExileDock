using System.Diagnostics;
using System.Xml.Linq;

namespace ExileCore.App.Hub;

internal sealed record OptimizationCandidate(string Label, OptimizerRequest Request);
internal sealed record OptimizationProgress(int Evaluated, int Total, int Failed, TimeSpan Elapsed, OptimizerComparison? Result, string? Error);

internal static class OptimizationSearch
{
    internal static IReadOnlyList<OptimizationCandidate> Rankable(OptimizerOutput plan, OptimizationProfile profile, int mode,
        string? query)
    {
        var nodes = (plan.Nodes ?? []).Where(n => !n.Allocated && n.Paths.Count > 0 &&
            (string.IsNullOrWhiteSpace(query) || n.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
             || n.Id.ToString() == query.Trim()));
        var ordered = nodes.OrderBy(n => n.Paths[0].Length)
            .ThenBy(n => n.Kind is "Keystone" or "Notable" ? 0 : 1).ThenBy(n => n.Id);
        return ordered.SelectMany(n => n.Paths.Select((_, i) => new OptimizationCandidate(
            $"{n.Name} · {n.Id}{(i == 0 ? "" : " · маршрут " + (i + 1))}",
            new("", "passives", Nodes: [n.Id], Mode: mode, Alternate: i != 0, Budget: profile.Points))))
            .ToList();
    }

    internal static async Task EvaluateAsync(BuildComparisonService service, ImmutableBuild basis,
        IReadOnlyList<OptimizationCandidate> options, OptimizationProfile profile, IProgress<OptimizationProgress> progress, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var bound = Math.Min(options.Count, profile.Limit);
        var failed = 0;
        for (var i = 0; i < bound; i++)
        {
            token.ThrowIfCancellationRequested();
            OptimizerComparison? result = null;
            string? error = null;
            try
            {
                var choice = options[i];
                result = await service.CompareAsync(basis, basis, choice.Request, choice.Label, profile,
                    background: bound > 1, canApply: true, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                error = ex.Message;
            }
            progress.Report(new(i + 1, options.Count, failed, clock.Elapsed, result, error));
        }
    }

    internal static async Task<OptimizerComparison?> CoordinatesAsync(BuildComparisonService service, ImmutableBuild basis,
        IReadOnlyList<OptimizerNode> nodes, OptimizationProfile profile, IProgress<OptimizationProgress> progress, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        OptimizerComparison? best = null;
        var tested = 0;
        var failed = 0;
        var possible = nodes.Sum(n => n.Options.Count);
        var state = basis;
        foreach (var node in nodes)
        {
            var bestHere = best;
            for (var option = 1; option <= node.Options.Count && tested < profile.Limit; option++)
            {
                token.ThrowIfCancellationRequested();
                OptimizerComparison? result = null;
                string? error = null;
                try
                {
                    var request = new OptimizerRequest("", "passives", Nodes: [node.Id], Choices: [option]);
                    result = await service.CompareAsync(basis, state, request, $"{node.Name} · {node.Id} · {node.Options[option - 1]}",
                        profile, true, true, token).ConfigureAwait(false);
                    if (result.CanApply && result.Score is double score && score > (bestHere?.Score ?? 0))
                        bestHere = result;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    error = ex.Message;
                }
                progress.Report(new(++tested, possible, failed, clock.Elapsed, result, error));
            }
            if (bestHere != best && bestHere is not null)
            {
                var previous = best?.Targets ?? [];
                best = bestHere with { Targets = previous.Append(node.Id).Distinct().ToArray() };
                state = best.Candidate;
            }
            if (tested >= profile.Limit) break;
        }
        return best;
    }

    internal static IReadOnlyList<(string Label, ImmutableBuild State)> ContextVariants(ImmutableBuild basis)
    {
        var root = XElement.Parse(basis.Xml);
        var result = new List<(string, ImmutableBuild)>();
        Add("Items", "ItemSet", "activeItemSet", "Предметы", id => id);
        Add("Skills", "SkillSet", "activeSkillSet", "Умения", id => id);
        Add("Config", "ConfigSet", "activeConfigSet", "Конфигурация", id => id);
        AddSection("Tree", "Spec", "activeSpec", "Дерево", (_, i) => (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (root.Element("Items") is { } items)
        {
            var clone = new XElement(root);
            var target = clone.Element("Items")!;
            var setId = (string?)target.Attribute("activeItemSet") ?? "1";
            var set = target.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == setId);
            var other = ((string?)set?.Attribute("useSecondWeaponSet") ?? (string?)items.Attribute("useSecondWeaponSet")) != "true";
            target.SetAttributeValue("useSecondWeaponSet", other);
            set?.SetAttributeValue("useSecondWeaponSet", other);
            result.Add(("Комплект оружия " + (other ? "II" : "I"), New(clone)));
        }
        return result;

        void Add(string section, string child, string attribute, string label, Func<string, string> idTransform)
            => AddSection(section, child, attribute, label, (id, _) => idTransform(id));

        void AddSection(string section, string child, string attribute, string label, Func<string, int, string> idTransform)
        {
            if (root.Element(section) is not { } parent) return;
            foreach (var (entry, index) in parent.Elements(child).Select((e, i) => (e, i)))
            {
                var id = idTransform((string?)entry.Attribute("id") ?? "", index);
                if (id == "" || id == ((string?)parent.Attribute(attribute) ?? "1")) continue;
                var clone = new XElement(root);
                clone.Element(section)!.SetAttributeValue(attribute, id);
                result.Add(($"{label} · {(string?)entry.Attribute("title") ?? id}", New(clone)));
            }
        }

        ImmutableBuild New(XElement root) => ImmutableBuild.FromXml(basis.BuildId, basis.Name, root.ToString(SaveOptions.DisableFormatting));
    }
}
