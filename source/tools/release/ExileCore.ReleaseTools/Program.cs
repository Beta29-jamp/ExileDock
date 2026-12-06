using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExileCore.Core.Localization;
using ExileCore.Core.Security;

namespace ExileCore.ReleaseTools;

/// <summary>
/// keygen | manifest | sign | verify | verify-files | gate | sbom | sums | scan.
/// Exit codes: 0 PASS, 1 FAIL, 2 BLOCKED (the build is sound, but a condition for the release is not met).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            return args switch
            {
                ["keygen", var dir] => KeyGen(dir),
                ["manifest", var package, var output, .. var options] => Manifest(package, output, Options(options)),
                ["pack-manifest", var archive, var packFolder, var output, .. var options] => PackManifest(archive, packFolder, output, Options(options)),
                ["sign", var manifest, var privateKey, var signature] => Sign(manifest, privateKey, signature),
                ["verify", var manifest, var signature, var publicKey, .. var options] => Verify(manifest, signature, publicKey, Options(options)),
                ["verify-files", var manifest, var directory] => VerifyFiles(manifest, directory),
                ["gate", var package, var profile, .. var options] => Gate.Run(package, profile, Options(options)),
                ["sbom", var repository, var package, var output, .. var options] => Sbom.Run(repository, package, output, Options(options)),
                ["sums", var directory, var output] => Sums(directory, output),
                ["scan", var output, .. var roots] when roots.Length > 0 => SecretScan.Run(output, roots),
                _ => Usage()
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: keygen <dir> | manifest <package> <out> [--version v --commit c --channel stable --profile P --days N --key public.pem --pob2 v]\n" +
            "       sign <manifest> <private.pem> <sig> | verify <manifest> <sig> <public.pem> [--channels stable,beta]\n" +
            "       verify-files <manifest> <dir> | gate <package> <profile> [--assembly ExileDock.dll --report out.json]\n" +
            "       sbom <repo> <package> <out.json> [--version v] | sums <dir> <out> | scan <report.json> <dir...>");
        return 1;
    }

    internal static Dictionary<string, string> Options(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < args.Length; i += 2)
            if (args[i].StartsWith("--", StringComparison.Ordinal)) options[args[i][2..]] = args[i + 1];
        return options;
    }

    internal static IEnumerable<string> PackageFiles(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith("release-manifest", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(f) != "SHA256SUMS.txt");

    private static int KeyGen(string directory)
    {
        Directory.CreateDirectory(directory);
        var (privatePem, publicPem) = ManifestSigning.NewKeyPair();
        File.WriteAllText(Path.Combine(directory, "publisher-private.pem"), privatePem);
        File.WriteAllText(Path.Combine(directory, "publisher-public.pem"), publicPem);
        Console.WriteLine($"key id {ManifestSigning.KeyId(publicPem)}");
        Console.WriteLine("The private key stays outside the repository and the package. A test key is not a production publisher key.");
        return 0;
    }

    private static int Manifest(string package, string output, Dictionary<string, string> options)
    {
        var root = Path.GetFullPath(package);
        var now = DateTimeOffset.UtcNow;
        var manifest = new ReleaseManifest
        {
            Version = options.GetValueOrDefault("version", "0.0.0"),
            Commit = options.GetValueOrDefault("commit", ""),
            Channel = options.GetValueOrDefault("channel", "stable"),
            Profile = options.GetValueOrDefault("profile", ""),
            IssuedAt = now,
            ExpiresAt = now.AddDays(int.Parse(options.GetValueOrDefault("days", "90"))),
            KeyId = options.TryGetValue("key", out var key) ? ManifestSigning.KeyId(File.ReadAllText(key)) : ""
        };
        manifest.Components.Add(new("application", manifest.Version));
        if (options.TryGetValue("pob2", out var pob2)) manifest.Components.Add(new("pob2-runtime", pob2));
        var pack = Path.Combine(root, "localization", "ru-RU");
        if (LanguagePack.TryLoad(pack, out _) is { } loaded)
        {
            var distribution = PackDistribution.TryRead(pack);
            manifest.Components.Add(new(LanguagePackBundle.ComponentId, loaded.Manifest.ContentVersion, new()
            {
                ["gameVersion"] = loaded.Manifest.GameVersion,
                ["treeVersion"] = loaded.Manifest.TreeVersion,
                ["distribution"] = distribution?.Status ?? "unknown"
            }));
        }
        foreach (var file in PackageFiles(root).OrderBy(f => f, StringComparer.Ordinal))
            manifest.Files.Add(new(Path.GetRelativePath(root, file).Replace('\\', '/'), new FileInfo(file).Length, ManifestSigning.Sha256(file)));
        File.WriteAllBytes(output, manifest.ToBytes());
        Console.WriteLine($"manifest: {manifest.Files.Count} files, {manifest.Components.Count} components, expires {manifest.ExpiresAt:yyyy-MM-dd}");
        return 0;
    }

    /// <summary>The manifest of a language pack archive (the update path). A pack that is not cleared is accepted only for the developer channel.</summary>
    private static int PackManifest(string archive, string packFolder, string output, Dictionary<string, string> options)
    {
        var pack = LanguagePack.TryLoad(packFolder, out var problem) ?? throw new InvalidDataException("the pack is not valid: " + problem);
        var channel = options.GetValueOrDefault("channel", "developer");
        var distribution = PackDistribution.TryRead(packFolder);
        if (channel != "developer" && distribution is not { IsCleared: true })
            throw new InvalidDataException($"the pack distribution is '{distribution?.Status ?? "not recorded"}': it cannot be published to the {channel} channel");
        var now = DateTimeOffset.UtcNow;
        var manifest = new ReleaseManifest
        {
            Version = options.GetValueOrDefault("version", "0.0.0"), Channel = channel, Profile = "LanguagePack", IssuedAt = now,
            ExpiresAt = now.AddDays(int.Parse(options.GetValueOrDefault("days", "90"))),
            KeyId = options.TryGetValue("key", out var key) ? ManifestSigning.KeyId(File.ReadAllText(key)) : "",
            Components = [new(LanguagePackBundle.ComponentId, pack.Manifest.ContentVersion, new()
            {
                ["gameVersion"] = pack.Manifest.GameVersion, ["treeVersion"] = pack.Manifest.TreeVersion, ["distribution"] = distribution?.Status ?? "unknown"
            })],
            Files = [new(Path.GetFileName(archive), new FileInfo(archive).Length, ManifestSigning.Sha256(archive))]
        };
        File.WriteAllBytes(output, manifest.ToBytes());
        Console.WriteLine($"pack manifest: content {pack.Manifest.ContentVersion}, channel {channel}, distribution {distribution?.Status ?? "unknown"}");
        return 0;
    }

    private static int Sign(string manifest, string privateKey, string signature)
    {
        File.WriteAllBytes(signature, ManifestSigning.Sign(File.ReadAllBytes(manifest), File.ReadAllText(privateKey)));
        Console.WriteLine("signed " + manifest);
        return 0;
    }

    private static int Verify(string manifest, string signature, string publicKey, Dictionary<string, string> options)
    {
        var channels = options.GetValueOrDefault("channels", "stable").Split(',', StringSplitOptions.RemoveEmptyEntries);
        var check = ManifestSigning.Verify(File.ReadAllBytes(manifest), File.ReadAllBytes(signature), File.ReadAllText(publicKey), DateTimeOffset.UtcNow, channels);
        Console.WriteLine(check.Ok ? $"PASS signature valid, {check.Manifest!.Files.Count} files, expires {check.Manifest.ExpiresAt:yyyy-MM-dd}" : "FAIL " + check.Error);
        return check.Ok ? 0 : 1;
    }

    private static int VerifyFiles(string manifestPath, string directory)
    {
        var manifest = JsonSerializer.Deserialize<ReleaseManifest>(File.ReadAllBytes(manifestPath), ReleaseManifest.Json) ?? throw new InvalidDataException("empty manifest");
        var problems = ManifestSigning.VerifyFiles(manifest, directory);
        problems.ForEach(Console.WriteLine);
        Console.WriteLine(problems.Count == 0 ? $"PASS {manifest.Files.Count} files match" : $"FAIL {problems.Count} problems");
        return problems.Count == 0 ? 0 : 1;
    }

    private static int Sums(string directory, string output)
    {
        var root = Path.GetFullPath(directory);
        var lines = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly).Where(f => Path.GetFileName(f) != Path.GetFileName(output))
            .OrderBy(f => f, StringComparer.Ordinal).Select(f => $"{ManifestSigning.Sha256(f)} *{Path.GetFileName(f)}");
        File.WriteAllLines(output, lines, new UTF8Encoding(false));
        Console.WriteLine("checksums: " + output);
        return 0;
    }
}
