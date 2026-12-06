using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using ExileCore.Core;
using ExileCore.Core.Localization;

namespace ExileCore.ReleaseTools;

internal sealed record GateCheck(string Name, string Status, string Detail);

/// <summary>
/// The release localization gate. It keeps the 2.19.0 situation from repeating (a local build with the Russian pack, a
/// distributed one without it, nobody told): the package is checked against the profile it claims to be.
/// PASS / FAIL (the package is wrong) / BLOCKED (the package is sound but a condition for the release is not met).
/// </summary>
internal static class Gate
{
    private const int MinimumEnglishResources = 80;
    private const int MinimumHelpResources = 15;

    public static int Run(string package, string profileName, Dictionary<string, string> options)
    {
        if (!Enum.TryParse<DistributionProfile>(profileName, true, out var profile)) throw new ArgumentException("unknown profile " + profileName);
        var root = Path.GetFullPath(package);
        var checks = new List<GateCheck>();
        var isPublic = profile is DistributionProfile.PublicBeta or DistributionProfile.PublicStable;
        var tree = options.GetValueOrDefault("tree", "0_5");

        checks.Add(File.Exists(Path.Combine(root, "ExileDock.exe"))
            ? new("application", "PASS", "ExileDock.exe is present")
            : new("application", "FAIL", "ExileDock.exe is missing"));

        // nothing a developer needs may reach an ordinary package
        if (profile != DistributionProfile.Developer)
        {
            var forbidden = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
                .Where(p => p.StartsWith("localization-tools", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("pyooz", StringComparison.OrdinalIgnoreCase) || p.Contains("dat-schema", StringComparison.OrdinalIgnoreCase)
                    || p.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".snk", StringComparison.OrdinalIgnoreCase)
                    || Path.GetFileName(p).Contains("private", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".pem", StringComparison.OrdinalIgnoreCase))
                .Take(10).ToList();
            checks.Add(forbidden.Count == 0
                ? new("no-developer-tools", "PASS", "no Python, pyooz, dat-schema, extraction scripts or private keys in the package")
                : new("no-developer-tools", "FAIL", "found: " + string.Join(", ", forbidden)));
        }

        if (options.TryGetValue("assembly", out var assembly) && File.Exists(assembly))
        {
            using var stream = File.OpenRead(assembly);
            using var pe = new PEReader(stream);
            var reader = pe.GetMetadataReader();
            var resources = reader.ManifestResources.Select(h => reader.GetString(reader.GetManifestResource(h).Name)).ToList();
            var english = resources.Count(r => r.StartsWith("ExileCore.Localization.en-US.", StringComparison.Ordinal));
            var helpEn = resources.Count(r => r.StartsWith("ExileCore.Help.en-US.", StringComparison.Ordinal));
            var helpRu = resources.Count(r => r.StartsWith("ExileCore.Help.ru-RU.", StringComparison.Ordinal));
            var labels = resources.Contains("ExileCore.Localization.calcs-labels.ru.json") && resources.Contains("ExileCore.Localization.config-labels.ru.json");
            checks.Add(english >= MinimumEnglishResources && helpEn >= MinimumHelpResources && helpRu >= MinimumHelpResources && labels
                ? new("interface-resources", "PASS", $"English interface {english} files, help ru {helpRu} / en {helpEn}, calcs and configuration labels present")
                : new("interface-resources", "FAIL", $"English interface {english} (need {MinimumEnglishResources}), help ru {helpRu} / en {helpEn} (need {MinimumHelpResources}), labels {labels}"));

            var declared = DeclaredProfile(reader);
            checks.Add(string.Equals(declared, profile.ToString(), StringComparison.OrdinalIgnoreCase)
                ? new("profile-metadata", "PASS", "the program was built for the profile " + profile)
                : new("profile-metadata", "FAIL", $"the package claims {profile}, the program was built for {declared ?? "(none)"}"));
        }
        else checks.Add(new("interface-resources", "NOT TESTED", "no --assembly given"));

        var pack = Path.Combine(root, "localization", "ru-RU");
        var hasPack = Directory.Exists(pack);
        if (hasPack)
        {
            var loaded = LanguagePack.TryLoad(pack, out var problem);
            var distribution = PackDistribution.TryRead(pack);
            if (loaded is null) checks.Add(new("russian-pack", "FAIL", "the pack is damaged or incompatible: " + problem));
            else if (loaded.Manifest.TreeVersion != tree) checks.Add(new("russian-pack", "FAIL", $"the pack is for the passive tree {loaded.Manifest.TreeVersion}, the program uses {tree}"));
            else if (distribution is null) checks.Add(new("russian-pack", "FAIL", "distribution.json is missing: the status of the rights is not recorded"));
            else if (isPublic && !distribution.IsCleared)
                checks.Add(new("russian-pack", "FAIL", $"a public package carries a pack whose distribution is '{distribution.Status}': the pack must be removed or its permission recorded"));
            else if (distribution.Status == PackDistribution.Cleared && string.IsNullOrWhiteSpace(distribution.Reference))
                checks.Add(new("russian-pack", "FAIL", "status 'cleared' without a reference to the written permission"));
            else
                checks.Add(new("russian-pack", "PASS", $"{loaded.Manifest.Files.Count} files verified, content {loaded.Manifest.ContentVersion}, game {loaded.Manifest.GameVersion}, distribution '{distribution.Status}'"));
        }
        else if (isPublic)
            checks.Add(new("russian-pack", "BLOCKED", "the Russian game texts are not in the package (their distribution is not cleared): this release must not be announced as fully Russian"));
        else if (profile == DistributionProfile.InternalTest)
            checks.Add(new("russian-pack", "FAIL", "an internal test package must carry the Russian pack (localization/ru-RU)"));
        else checks.Add(new("russian-pack", "PASS", "developer package: the pack is read from the user's folder"));

        var overall = checks.Any(c => c.Status == "FAIL") ? "FAIL" : checks.Any(c => c.Status == "BLOCKED") ? "BLOCKED" : "PASS";
        foreach (var check in checks) Console.WriteLine($"{check.Status,-10} {check.Name}: {check.Detail}");
        Console.WriteLine($"GATE {overall} ({profile})");
        if (options.TryGetValue("report", out var report))
            File.WriteAllText(report, JsonSerializer.Serialize(new { profile = profile.ToString(), overall, checks }, new JsonSerializerOptions { WriteIndented = true }));
        return overall switch { "PASS" => 0, "BLOCKED" => 2, _ => 1 };
    }

    /// <summary>Reads [AssemblyMetadata("DistributionProfile", value)] from the metadata without loading the assembly.</summary>
    private static string? DeclaredProfile(MetadataReader reader)
    {
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
            if (parent.Kind != HandleKind.TypeReference || reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name) != "AssemblyMetadataAttribute") continue;
            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1) continue;
            var key = blob.ReadSerializedString();
            var value = blob.ReadSerializedString();
            if (key == ReleasePolicy.MetadataKey) return value;
        }
        return null;
    }
}
