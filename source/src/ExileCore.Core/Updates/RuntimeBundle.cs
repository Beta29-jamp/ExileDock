using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ExileCore.Core.Updates;

public sealed record BundleFile(string Path, long Bytes, string Sha256);
public sealed record RuntimeManifest(int Schema, string Runtime, string Source, string SourceCommit,
    string LuaJit, string Platform, string Adapter, string Tree, string CraftData, int CraftSchema,
    string Channel, string[] Licenses, BundleFile[] Files);
public sealed record VerifiedRuntime(string Id, RuntimeManifest Manifest, string Path);

public sealed class RuntimeBundlePolicy(string? pinnedHash, string? publicKeyPem, RuntimeManifest compatibility)
{
    public RuntimeManifest Compatibility { get; } = compatibility;

    internal string Authenticate(byte[] manifest, byte[]? signature)
    {
        var id = Convert.ToHexString(SHA256.HashData(manifest));
        if (string.Equals(id, pinnedHash, StringComparison.OrdinalIgnoreCase)) return id;
        if (signature is not null && publicKeyPem is not null)
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(publicKeyPem);
            if (key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return id;
        }
        throw new InvalidDataException("Манифест не подтверждён встроенным отпечатком или подписью издателя.");
    }

    internal RuntimeManifest Check(byte[] manifest)
    {
        var value = JsonSerializer.Deserialize<RuntimeManifest>(manifest) ??
            throw new InvalidDataException("Манифест пуст.");
        var current = Compatibility;
        if (value.Schema != current.Schema || value.Source != current.Source ||
            value.Platform != current.Platform || value.Adapter != current.Adapter || value.Tree != current.Tree ||
            value.CraftData != current.CraftData || value.CraftSchema != current.CraftSchema ||
            value.SourceCommit != current.SourceCommit || value.Runtime != current.Runtime ||
            value.LuaJit != current.LuaJit || value.Channel != "Stable")
            throw new InvalidDataException("Набор зависимостей отсутствует в матрице совместимости этой сборки.");
        if (value.Licenses is not { Length: > 0 }) throw new InvalidDataException("В манифесте отсутствуют сведения о лицензиях.");
        return value;
    }
}

public static class RuntimeBundle
{
    private const long MaxArchive = 256 * 1024 * 1024;
    private const long MaxTotal = 512 * 1024 * 1024;
    private const long MaxEntry = 80 * 1024 * 1024;
    private const int MaxFiles = 5000;
    private const string ManifestName = "runtime-manifest.json";
    private const string SignatureName = "runtime-manifest.sig";
    private static readonly HashSet<string> Libraries = new(StringComparer.Ordinal) {
        "runtime/lua51.dll", "runtime/lua-utf8.dll", "runtime/msvcp140.dll", "runtime/msvcr100.dll",
        "runtime/socket.dll", "runtime/vcruntime140.dll", "runtime/vcruntime140_1.dll"
    };
    private static readonly string[] Required = ["PoB2-COMMIT.txt", "PoB2-LICENSE.md", "LuaJIT-COPYRIGHT.txt",
        "runtime/luajit.exe", "runtime/lua51.dll", "src/HeadlessWrapper.lua", "src/Modules/Calcs.lua",
        "driver.lua", "calcs.lua", "optimizer.lua"];

    public static async Task<VerifiedRuntime> ExtractAsync(string archive, string destination, RuntimeBundlePolicy policy,
        IProgress<int>? progress, CancellationToken token)
    {
        using var input = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaxArchive) throw new InvalidDataException("Размер ZIP превышает предел.");
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxFiles + 2) throw new InvalidDataException("Архив содержит слишком много файлов.");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            var mode = (entry.ExternalAttributes >> 16) & 0xf000;
            if (mode is not (0 or 0x8000) || (entry.ExternalAttributes & 0x410) != 0 ||
                !entries.TryAdd(SafeName(entry.FullName), entry))
                throw new InvalidDataException("В архиве обнаружен повторяющийся путь, ссылка или специальный файл.");
        }

        if (!entries.Remove(ManifestName, out var descriptor))
            throw new InvalidDataException("В архиве нет манифеста.");
        var metadata = await ReadSmallAsync(descriptor, 2 * 1024 * 1024, token).ConfigureAwait(false);
        var signature = entries.Remove(SignatureName, out var detached)
            ? await ReadSmallAsync(detached, 512, token).ConfigureAwait(false) : null;
        var id = policy.Authenticate(metadata, signature);
        var manifest = policy.Check(metadata);
        var files = Catalogue(manifest);
        if (files.Count != entries.Count || files.Any(x => !entries.TryGetValue(x.Key, out var entry) || x.Value.Bytes != entry.Length))
            throw new InvalidDataException("Содержимое ZIP отличается от списка файлов в манифесте.");

        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destination))!);
        if (drive.AvailableFreeSpace < files.Values.Sum(x => x.Bytes) + 32 * 1024 * 1024)
            throw new IOException("Недостаточно места для отдельной копии runtime.");
        if (Directory.Exists(destination)) throw new IOException("Каталог распаковки уже существует.");
        Directory.CreateDirectory(destination);
        var index = 0;
        foreach (var file in files.Values)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(destination, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using var source = entries[file.Path].Open();
            await MatchAsync(source, file, output, token).ConfigureAwait(false);
            progress?.Report(++index * 100 / files.Count);
        }

        await File.WriteAllBytesAsync(Path.Combine(destination, ManifestName), metadata, token).ConfigureAwait(false);
        if (signature is not null)
            await File.WriteAllBytesAsync(Path.Combine(destination, SignatureName), signature, token).ConfigureAwait(false);
        return new(id, manifest, destination);
    }

    public static async Task<VerifiedRuntime> VerifyInstalledAsync(string root, string expectedId,
        RuntimeBundlePolicy policy, CancellationToken token)
    {
        NoLink(root);
        var manifest = Path.Combine(root, ManifestName);
        NoLink(manifest);
        var signed = Path.Combine(root, SignatureName);
        var metadata = await LocalMetadataAsync(manifest, 2 * 1024 * 1024, token).ConfigureAwait(false);
        var signature = File.Exists(signed) ? await LocalMetadataAsync(signed, 512, token).ConfigureAwait(false) : null;
        var id = policy.Authenticate(metadata, signature);
        if (id != expectedId) throw new InvalidDataException("Отпечаток установленного набора изменился.");
        var model = policy.Check(metadata);
        var files = Catalogue(model);
        var directories = new Stack<string>();
        directories.Push(root);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (directories.TryPop(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var flags = NoLink(entry);
                if (flags.HasFlag(FileAttributes.Directory)) { directories.Push(entry); continue; }
                var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                if (relative == ManifestName || relative == SignatureName) continue;
                if (!files.TryGetValue(relative, out var file) || !found.Add(relative))
                    throw new InvalidDataException("В каталоге runtime появился лишний файл.");
                await using var stream = new FileStream(entry, FileMode.Open, FileAccess.Read, FileShare.Read);
                await MatchAsync(stream, file, null, token).ConfigureAwait(false);
            }
        }
        if (found.Count != files.Count) throw new InvalidDataException("Часть файлов runtime отсутствует.");
        return new(id, model, root);
    }

    internal static FileAttributes NoLink(string file)
    {
        var attributes = File.GetAttributes(file);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Обнаружена ссылка или точка повторной обработки Windows.");
        return attributes;
    }

    private static async Task<byte[]> LocalMetadataAsync(string file, int limit, CancellationToken token)
    {
        NoLink(file);
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await ReadSmallAsync(input, input.Length, limit, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadSmallAsync(ZipArchiveEntry entry, int limit, CancellationToken token)
    {
        await using var input = entry.Open();
        return await ReadSmallAsync(input, entry.Length, limit, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadSmallAsync(Stream input, long size, int limit, CancellationToken token)
    {
        if (size is < 1 || size > limit) throw new InvalidDataException("Недопустимый размер метаданных.");
        var bytes = new byte[(int)size];
        await input.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (input.ReadByte() != -1) throw new InvalidDataException("Размер метаданных изменился.");
        return bytes;
    }

    private static Dictionary<string, BundleFile> Catalogue(RuntimeManifest manifest)
    {
        if (manifest.Files is not { Length: > 0 and <= MaxFiles }) throw new InvalidDataException("Неверное число файлов.");
        var files = new Dictionary<string, BundleFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (file is null || file.Bytes is < 0 or > MaxEntry || !IsHash(file.Sha256) ||
                !files.TryAdd(SafeName(file.Path), file) || !AllowedFile(file.Path) || file.Path.Equals(ManifestName, StringComparison.OrdinalIgnoreCase) ||
                file.Path.Equals(SignatureName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Некорректная запись в списке файлов.");
        }
        if (files.Values.Sum(x => x.Bytes) > MaxTotal || Required.Any(path => !files.ContainsKey(path)))
            throw new InvalidDataException("Превышен размер набора или отсутствует обязательный компонент.");
        return files;
    }

    private static bool AllowedFile(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".exe" => path == "runtime/luajit.exe",
            ".dll" => Libraries.Contains(path),
            ".lua" or ".json" or ".txt" or ".md" => true,
            _ => false
        };
    }

    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    internal static string SafeName(string? name)
    {
        if (name is not { Length: > 0 and <= 220 } || !name.IsNormalized(NormalizationForm.FormC) ||
            name.Any(c => c < 32 || "\\:<>\"|?*".Contains(c)))
            throw new InvalidDataException("Недопустимый путь файла.");
        foreach (var part in name.Split('/'))
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' '))
                throw new InvalidDataException("Недопустимая часть пути.");
            var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                    stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]))
                throw new InvalidDataException("Зарезервированное имя Windows.");
        }
        return name;
    }

    private static async Task MatchAsync(Stream source, BundleFile file, Stream? destination, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        while (await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var read && read > 0)
        {
            total += read;
            if (total > file.Bytes) throw new InvalidDataException($"Размер файла изменился: {file.Path}");
            hash.AppendData(buffer, 0, read);
            if (destination is not null) await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
        if (total != file.Bytes || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Контрольная сумма файла отличается: {file.Path}");
    }
}
