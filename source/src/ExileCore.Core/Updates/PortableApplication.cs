using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ExileCore.Core.Updates;

public sealed record ApplicationManifest(int Schema, string Application, string Commit, string Architecture,
    long ArchiveBytes, string ArchiveSha256);

public static class PortableApplication
{
    private const long MaxArchive = 512 * 1024 * 1024;
    private const long MaxExtracted = 1024 * 1024 * 1024;
    private static readonly string[] Required = ["ExileDock.exe", "wpfgfx_cor3.dll", "D3DCompiler_47_cor3.dll",
        "libSkiaSharp.dll", "vendor/pob2/runtime/luajit.exe", "vendor/pob2/src/HeadlessWrapper.lua",
        "hub/site/craft-rules-v1.json"];

    public static async Task<string> InstallAsync(string archive, string root, ApplicationManifest knownRollback,
        string? publisherPem, IProgress<int>? progress, CancellationToken token,
        Func<string, CancellationToken, Task>? prepare = null, Version? installed = null)
    {
        await using var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > MaxArchive) throw new InvalidDataException("Размер установочного архива недопустим.");
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
        var manifest = string.Equals(hash, knownRollback.ArchiveSha256, StringComparison.OrdinalIgnoreCase)
            ? knownRollback : await VerifySignatureAsync(archive, publisherPem, token).ConfigureAwait(false);
        if (manifest.Schema != 1 || manifest.Architecture != "win-x64" || manifest.ArchiveBytes != input.Length ||
            !string.Equals(hash, manifest.ArchiveSha256, StringComparison.OrdinalIgnoreCase) ||
            manifest.Commit is not { Length: 40 } || !manifest.Commit.All(Uri.IsHexDigit) ||
            !Version.TryParse(manifest.Application, out var version) || version.Build < 0 || version.Revision != -1)
            throw new InvalidDataException("Установочный архив не соответствует доверенному манифесту.");
        // A genuine but older release may still carry a fault that was fixed since: it is not installed over a newer program.
        // The one pinned rollback release is the exception.
        if (installed is not null && manifest != knownRollback && version < new Version(installed.Major, installed.Minor, Math.Max(installed.Build, 0)))
            throw new InvalidDataException($"Это более старая версия ({version}), чем установленная: понижение версии не выполняется.");

        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 6000) throw new InvalidDataException("Слишком много файлов в выпуске.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(ZipArchiveEntry Entry, string Name)>();
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            // Windows PowerShell's Compress-Archive can write Windows separators.
            var relative = entry.FullName.Replace('\\', '/');
            var folder = relative.EndsWith('/');
            var mode = (entry.ExternalAttributes >> 16) & 0xf000;
            var name = RuntimeBundle.SafeName(folder ? relative[..^1] : relative);
            if (!paths.Add(name) || (entry.ExternalAttributes & 0x400) != 0 ||
                (folder ? mode is not (0 or 0x4000) : mode is not (0 or 0x8000)) ||
                (!folder && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    name is not ("ExileDock.exe" or "vendor/pob2/runtime/luajit.exe")))
                throw new InvalidDataException("Недопустимая запись установочного архива.");
            if (folder) continue;
            if (entry.Length < 0 || entry.Length > MaxExtracted - total)
                throw new InvalidDataException("Превышен лимит распаковки приложения.");
            total += entry.Length;
            files.Add((entry, name));
        }
        if (Required.Any(name => !files.Any(file => file.Name == name)))
            throw new InvalidDataException("В выпуске отсутствуют обязательные файлы приложения.");

        var parent = Path.GetFullPath(root);
        Directory.CreateDirectory(parent);
        RuntimeBundle.NoLink(parent);
        if (new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace < total + 32 * 1024 * 1024)
            throw new IOException("Недостаточно места для отдельной установки.");
        var final = Path.Combine(parent, $"ExileDock-{version}-{hash[..12]}");
        if (Directory.Exists(final)) throw new IOException("Комплект уже находится в каталоге: " + final);
        var staged = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".partial");
        Directory.CreateDirectory(staged);
        try
        {
            var index = 0;
            var buffer = new byte[128 * 1024];
            foreach (var (entry, name) in files)
            {
                token.ThrowIfCancellationRequested();
                var file = Path.Combine(staged, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await using var source = entry.Open();
                await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                long length = 0;
                while (await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var read && read > 0)
                {
                    length += read;
                    if (length > entry.Length) throw new InvalidDataException("Размер файла в архиве изменился.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
                if (length != entry.Length) throw new InvalidDataException("Файл в архиве обрезан.");
                if (++index % 8 == 0) progress?.Report(index * 100 / files.Count);
            }

            var product = FileVersionInfo.GetVersionInfo(Path.Combine(staged, "ExileDock.exe")).ProductVersion;
            if (!string.Equals(product, $"{version}+{manifest.Commit}", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Версия EXE отличается от доверенного манифеста.");
            if (prepare is not null) await prepare(staged, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Directory.Move(staged, final);
            progress?.Report(100);
            return Path.Combine(final, "ExileDock.exe");
        }
        finally
        {
            try
            {
                if (Directory.Exists(staged))
                {
                    RuntimeBundle.NoLink(staged);
                    Directory.Delete(staged, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { AppPaths.Log("application staging cleanup: " + ex.Message); }
        }
    }

    private static async Task<ApplicationManifest> VerifySignatureAsync(string archive, string? pem, CancellationToken token)
    {
        var manifestPath = archive + ".manifest.json";
        var sigPath = archive + ".manifest.sig";
        if (pem is null || !File.Exists(manifestPath) || !File.Exists(sigPath))
            throw new InvalidDataException("Для этой сборки приложения требуется подписанный манифест доверенного издателя.");
        RuntimeBundle.NoLink(manifestPath);
        RuntimeBundle.NoLink(sigPath);
        if (new FileInfo(manifestPath).Length is <= 0 or > 16384 || new FileInfo(sigPath).Length != 64)
            throw new InvalidDataException("Размер манифеста приложения или подписи недопустим.");
        var manifest = await File.ReadAllBytesAsync(manifestPath, token).ConfigureAwait(false);
        var sig = await File.ReadAllBytesAsync(sigPath, token).ConfigureAwait(false);
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        if (key.KeySize != 256 || !key.VerifyData(manifest, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Подпись выпуска приложения не прошла проверку.");
        return JsonSerializer.Deserialize<ApplicationManifest>(manifest) ??
            throw new InvalidDataException("Манифест приложения пуст.");
    }
}
