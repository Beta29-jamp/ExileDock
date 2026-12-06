using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExileCore.Core.Security;

public sealed record ManifestFile(string Path, long Size, string Sha256);

/// <summary>A part of a release that is versioned and can be updated on its own (the application, PoB2, a language pack).</summary>
public sealed record ManifestComponent(string Id, string Version, Dictionary<string, string>? Details = null);

/// <summary>
/// The list of everything in a release with its checksums, signed by the publisher. Schema 2; the application archive
/// manifest of schema 1 (PortableApplication) keeps verifying the self-update of the program.
/// </summary>
public sealed class ReleaseManifest
{
    public const int CurrentSchema = 2;
    public const string ProductName = "ExileDock";
    public static readonly string[] Channels = ["stable", "beta", "developer"];

    public int Schema { get; set; } = CurrentSchema;
    public string Product { get; set; } = ProductName;
    public string Version { get; set; } = "";
    public string Commit { get; set; } = "";
    /// <summary>stable | beta | developer</summary>
    public string Channel { get; set; } = "stable";
    /// <summary>Developer | InternalTest | PublicBeta | PublicStable</summary>
    public string Profile { get; set; } = "";
    public DateTimeOffset IssuedAt { get; set; }
    /// <summary>After this moment the manifest is refused: an old signed manifest cannot be replayed for ever.</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    /// <summary>SHA-256 of the public key that signed it (hex).</summary>
    public string KeyId { get; set; } = "";
    public List<ManifestComponent> Components { get; set; } = [];
    public List<ManifestFile> Files { get; set; } = [];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);
}

public sealed record ManifestCheck(bool Ok, string? Error, ReleaseManifest? Manifest)
{
    public static ManifestCheck Fail(string error) => new(false, error, null);
}

public static class ManifestSigning
{
    public const int MaxManifestBytes = 4 * 1024 * 1024;

    /// <summary>A new ECDSA P-256 key pair as PEM (private, public). The private key must be kept out of the repository and the package.</summary>
    public static (string PrivatePem, string PublicPem) NewKeyPair()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportPkcs8PrivateKeyPem(), key.ExportSubjectPublicKeyInfoPem());
    }

    public static string KeyId(string publicPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(publicPem);
        return Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
    }

    public static byte[] Sign(byte[] manifest, string privatePem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        if (key.KeySize != 256) throw new CryptographicException("Ключ подписи должен быть ECDSA P-256.");
        return key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    /// <param name="channels">The channels this installation accepts (stable only, or stable and beta).</param>
    public static ManifestCheck Verify(byte[] manifest, byte[] signature, string publicPem, DateTimeOffset now,
        IReadOnlyCollection<string> channels)
    {
        try
        {
            if (manifest.Length is 0 or > MaxManifestBytes) return ManifestCheck.Fail("Размер манифеста недопустим.");
            if (signature.Length != 64) return ManifestCheck.Fail("Подпись имеет недопустимый размер.");
            using var key = ECDsa.Create();
            key.ImportFromPem(publicPem);
            if (key.KeySize != 256 ||
                !key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return ManifestCheck.Fail("Подпись манифеста не прошла проверку.");
            var parsed = JsonSerializer.Deserialize<ReleaseManifest>(manifest, ReleaseManifest.Json);
            if (parsed is null) return ManifestCheck.Fail("Манифест пуст.");
            if (parsed.Schema != ReleaseManifest.CurrentSchema || parsed.Product != ReleaseManifest.ProductName)
                return ManifestCheck.Fail("Манифест другого формата или другого продукта.");
            if (parsed.ExpiresAt <= parsed.IssuedAt) return ManifestCheck.Fail("Срок действия манифеста задан неверно.");
            if (now > parsed.ExpiresAt) return ManifestCheck.Fail("Срок действия манифеста истёк.");
            if (parsed.IssuedAt > now.AddMinutes(10)) return ManifestCheck.Fail("Манифест выпущен в будущем.");
            if (!channels.Contains(parsed.Channel)) return ManifestCheck.Fail($"Канал «{parsed.Channel}» не разрешён для этой установки.");
            if (!Version.TryParse(parsed.Version, out _)) return ManifestCheck.Fail("Версия в манифесте недопустима.");
            if (parsed.KeyId.Length != 0 && !string.Equals(parsed.KeyId, KeyId(publicPem), StringComparison.OrdinalIgnoreCase))
                return ManifestCheck.Fail("Манифест выпущен другим ключом.");
            return new ManifestCheck(true, null, parsed);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or ArgumentException or FormatException)
        {
            return ManifestCheck.Fail("Манифест или подпись повреждены: " + ex.Message);
        }
    }

    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>Compares the files of a folder with the manifest; returns the problems (empty when everything matches).</summary>
    public static List<string> VerifyFiles(ReleaseManifest manifest, string directory)
    {
        var problems = new List<string>();
        var root = Path.GetFullPath(directory);
        foreach (var file in manifest.Files)
        {
            var path = Path.GetFullPath(Path.Combine(root, file.Path));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) { problems.Add("путь вне каталога: " + file.Path); continue; }
            if (!File.Exists(path)) { problems.Add("нет файла: " + file.Path); continue; }
            if (new FileInfo(path).Length != file.Size || !string.Equals(Sha256(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                problems.Add("контрольная сумма не совпадает: " + file.Path);
        }
        return problems;
    }
}
