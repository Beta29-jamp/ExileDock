using System.IO.Compression;
using System.Text.Json;
using ExileCore.Core.Security;
using ExileCore.Core.Updates;

namespace ExileCore.Core.Localization;

/// <summary>
/// Whether the texts of a pack may be handed to other people. It is a statement of the publisher kept next to the pack
/// (<c>distribution.json</c>); the pack manifest and its checksums are not changed by it. "cleared" requires a written
/// permission of the rights holder, named in <see cref="Reference"/>.
/// </summary>
public sealed record PackDistribution(string Language, string Status, string Basis, string? Reference, string ContentVersion)
{
    public const string FileName = "distribution.json";
    public const string Cleared = "cleared";
    public const string InternalOnly = "internal-only";

    public static PackDistribution? TryRead(string folder)
    {
        try
        {
            var path = Path.Combine(folder, FileName);
            return File.Exists(path) ? JsonSerializer.Deserialize<PackDistribution>(File.ReadAllText(path), LanguagePack.Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public bool IsCleared => Status == Cleared && !string.IsNullOrWhiteSpace(Reference);

    public static void Write(string folder, PackDistribution value) =>
        File.WriteAllText(Path.Combine(folder, FileName), JsonSerializer.Serialize(value, LanguagePack.Json));
}

/// <summary>Installs a language pack delivered as a signed archive (the update path for a pack that the user did not build).</summary>
public static class LanguagePackBundle
{
    public const string ComponentId = "language-pack-ru-RU";
    private const int MaxEntries = 64;
    private const long MaxExtracted = 256L * 1024 * 1024;

    /// <param name="archive">The .zip; beside it are <c>.manifest.json</c> and <c>.manifest.sig</c> of the publisher.</param>
    /// <param name="target">The folder of the installed pack (the previous pack stays beside it for a rollback).</param>
    public static async Task<PackManifest> InstallAsync(string archive, string target, string publisherPem, string treeVersion,
        DateTimeOffset now, IReadOnlyCollection<string> channels, bool requireCleared, CancellationToken token = default)
    {
        var manifestPath = archive + ".manifest.json";
        var signaturePath = archive + ".manifest.sig";
        if (!File.Exists(archive) || !File.Exists(manifestPath) || !File.Exists(signaturePath))
            throw new InvalidDataException("Для пакета нужны манифест и подпись издателя рядом с архивом.");
        foreach (var file in new[] { archive, manifestPath, signaturePath }) RuntimeBundle.NoLink(file);
        if (new FileInfo(manifestPath).Length > ManifestSigning.MaxManifestBytes) throw new InvalidDataException("Манифест слишком велик.");
        var check = ManifestSigning.Verify(await File.ReadAllBytesAsync(manifestPath, token).ConfigureAwait(false),
            await File.ReadAllBytesAsync(signaturePath, token).ConfigureAwait(false), publisherPem, now, channels);
        if (!check.Ok) throw new InvalidDataException(check.Error);
        var manifest = check.Manifest!;
        var component = manifest.Components.FirstOrDefault(c => c.Id == ComponentId)
            ?? throw new InvalidDataException("В манифесте нет русского языкового пакета.");
        var entry = manifest.Files.FirstOrDefault(f => string.Equals(f.Path, Path.GetFileName(archive), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Архив не указан в манифесте.");
        if (new FileInfo(archive).Length != entry.Size || !string.Equals(ManifestSigning.Sha256(archive), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма архива не совпадает с манифестом.");

        var staging = target + ".staging-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            Extract(archive, staging);
            var pack = LanguagePack.TryLoad(staging, out var problem) ?? throw new InvalidDataException("Пакет не прошёл проверку: " + problem);
            if (pack.Manifest.TreeVersion != treeVersion)
                throw new InvalidDataException($"Пакет собран для дерева {pack.Manifest.TreeVersion}, а программа использует {treeVersion}.");
            if (component.Version != pack.Manifest.ContentVersion)
                throw new InvalidDataException("Версия содержимого не совпадает с манифестом.");
            if (requireCleared && PackDistribution.TryRead(staging) is not { IsCleared: true })
                throw new InvalidDataException("Права на распространение этого пакета не подтверждены.");
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            PackInstaller.Replace(staging, target);
            return pack.Manifest;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppPaths.Log("language pack staging cleanup: " + ex.Message); }
        }
    }

    private static void Extract(string archive, string staging)
    {
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count is 0 or > MaxEntries) throw new InvalidDataException("Недопустимое число файлов в пакете.");
        long total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            var name = RuntimeBundle.SafeName(entry.FullName.Replace('\\', '/'));
            if (name.Contains('/') || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !seen.Add(name) ||
                (entry.ExternalAttributes & 0x400) != 0)
                throw new InvalidDataException("Недопустимый файл в пакете: " + name);
            if (entry.Length < 0 || entry.Length > MaxExtracted - total) throw new InvalidDataException("Превышен лимит распаковки.");
            total += entry.Length;
            var path = Path.GetFullPath(Path.Combine(staging, name));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Путь вне каталога.");
            using var source = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[128 * 1024];
            long length = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                length += read;
                if (length > entry.Length) throw new InvalidDataException("Размер файла в архиве изменился.");
                output.Write(buffer, 0, read);
            }
            if (length != entry.Length) throw new InvalidDataException("Файл в архиве обрезан.");
        }
    }
}
