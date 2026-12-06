using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ExileCore.Core.Security;

namespace ExileCore.ReleaseTools;

/// <summary>
/// A CycloneDX 1.5 bill of materials: NuGet packages from project.assets.json (direct or transitive, hash, licence from the
/// nuspec) and the components NuGet does not manage, listed in docs/legal/non-nuget-components.json (hashes of their files
/// are taken from the package when it is given).
/// </summary>
internal static class Sbom
{
    public static int Run(string repository, string package, string output, Dictionary<string, string> options)
    {
        var version = options.GetValueOrDefault("version", "0.0.0");
        var components = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nugetRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var distributedNames = Directory.Exists(package)
            ? Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f).ToLowerInvariant()).ToHashSet()
            : [];

        foreach (var assetsPath in new[] { "src/ExileCore.App/obj/project.assets.json", "src/ExileCore.Core/obj/project.assets.json" })
        {
            var path = Path.Combine(repository, assetsPath);
            if (!File.Exists(path)) continue;
            var assets = JsonNode.Parse(File.ReadAllText(path))!;
            var direct = assets["project"]?["frameworks"]?.AsObject().SelectMany(f => f.Value?["dependencies"]?.AsObject().Select(d => d.Key) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            foreach (var (key, library) in assets["libraries"]!.AsObject())
            {
                if (library?["type"]?.GetValue<string>() != "package" || !seen.Add(key)) continue;
                var parts = key.Split('/');
                var (name, packageVersion) = (parts[0], parts[1]);
                var hashBase64 = library["sha512"]?.GetValue<string>();
                var nuspec = Path.Combine(nugetRoot, name.ToLowerInvariant(), packageVersion, name.ToLowerInvariant() + ".nuspec");
                string license = "NOASSERTION", repo = "";
                if (File.Exists(nuspec))
                {
                    var metadata = XDocument.Load(nuspec).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
                    license = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "license")?.Value
                        ?? metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "licenseUrl")?.Value ?? license;
                    repo = metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "repository")?.Attribute("url")?.Value
                        ?? metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == "projectUrl")?.Value ?? "";
                }
                var component = new JsonObject
                {
                    ["type"] = "library", ["bom-ref"] = $"pkg:nuget/{name}@{packageVersion}", ["name"] = name, ["version"] = packageVersion,
                    ["purl"] = $"pkg:nuget/{name}@{packageVersion}", ["publisher"] = "nuget.org",
                    ["licenses"] = new JsonArray(new JsonObject { ["license"] = license.Contains("://") ? new JsonObject { ["name"] = "see url", ["url"] = license } : new JsonObject { ["id"] = license } }),
                    ["properties"] = new JsonArray(
                        Property("exiledock:dependencyType", direct.Contains(name) ? "direct" : "transitive"),
                        Property("exiledock:distribution", name.StartsWith("Microsoft.NET.ILLink", StringComparison.OrdinalIgnoreCase) ? "build tool, not distributed" :
                            name.Contains("NativeAssets.macOS", StringComparison.OrdinalIgnoreCase) ? "not distributed (macOS asset)" :
                            name.Contains("NativeAssets.Win32", StringComparison.OrdinalIgnoreCase) && !distributedNames.Contains("libskiasharp.dll") ? "unknown" : "distributed"))
                };
                if (repo.Length > 0) component["externalReferences"] = new JsonArray(new JsonObject { ["type"] = "vcs", ["url"] = repo });
                if (hashBase64 is not null) component["hashes"] = new JsonArray(new JsonObject { ["alg"] = "SHA-512", ["content"] = Convert.ToHexString(Convert.FromBase64String(hashBase64)).ToLowerInvariant() });
                components.Add(component);
            }
        }

        var other = JsonNode.Parse(File.ReadAllText(Path.Combine(repository, "docs", "legal", "non-nuget-components.json")))!["components"]!.AsArray();
        foreach (var item in other)
        {
            var name = item!["name"]!.GetValue<string>();
            var component = new JsonObject
            {
                ["type"] = name.Contains("runtime", StringComparison.OrdinalIgnoreCase) || name.Contains("LuaJIT") ? "framework" : "library",
                ["bom-ref"] = "other:" + name, ["name"] = name, ["version"] = item["version"]?.GetValue<string>() ?? "unknown",
                ["publisher"] = item["supplier"]?.GetValue<string>() ?? "",
                ["licenses"] = new JsonArray(new JsonObject { ["license"] = new JsonObject { ["name"] = item["license"]?.GetValue<string>() ?? "NOASSERTION" } }),
                ["properties"] = new JsonArray(Property("exiledock:dependencyType", "not managed by NuGet"),
                    Property("exiledock:distribution", item["distributed"]?.GetValue<bool>() == true ? "distributed" : "developer-only, not distributed"))
            };
            if (item["source"]?.GetValue<string>() is { Length: > 0 } source && source.StartsWith("http", StringComparison.Ordinal))
                component["externalReferences"] = new JsonArray(new JsonObject { ["type"] = "website", ["url"] = source });
            if (item["note"]?.GetValue<string>() is { } note) ((JsonArray)component["properties"]!).Add(Property("exiledock:note", note));
            var hashes = new JsonArray();
            foreach (var file in item["files"]?.AsArray() ?? [])
            {
                var full = Path.Combine(package, file!.GetValue<string>());
                if (File.Exists(full)) hashes.Add(new JsonObject { ["alg"] = "SHA-256", ["content"] = ManifestSigning.Sha256(full) });
            }
            if (hashes.Count > 0) component["hashes"] = hashes;
            components.Add(component);
        }

        var bom = new JsonObject
        {
            ["bomFormat"] = "CycloneDX", ["specVersion"] = "1.5", ["serialNumber"] = "urn:uuid:" + Guid.NewGuid(), ["version"] = 1,
            ["metadata"] = new JsonObject
            {
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
                ["tools"] = new JsonObject { ["components"] = new JsonArray(new JsonObject { ["type"] = "application", ["name"] = "ExileCore.ReleaseTools", ["version"] = version }) },
                ["component"] = new JsonObject { ["type"] = "application", ["name"] = "ExileDock", ["version"] = version, ["bom-ref"] = "exilecore" },
                ["properties"] = new JsonArray(Property("exiledock:vulnerabilityScan", "dotnet package list --vulnerable --include-transitive: see Dependency-Security-Report"))
            },
            ["components"] = components,
            ["vulnerabilities"] = new JsonArray()
        };
        File.WriteAllText(output, bom.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"SBOM: {components.Count} components -> {output}");
        return 0;
    }

    private static JsonObject Property(string name, string value) => new() { ["name"] = name, ["value"] = value };
}
