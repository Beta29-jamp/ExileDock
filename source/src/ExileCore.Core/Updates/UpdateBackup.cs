using System.Security.Cryptography;
using System.Text.Json;

namespace ExileCore.Core.Updates;

public sealed record BackupManifest(DateTimeOffset Created, string Application, string ActiveRuntime, BundleFile[] Files,
    string? BuildsAudit = null);

internal static class UpdateBackup
{
    private const string Manifest = "backup-manifest.json";
    private const long MaxFile = 64 * 1024 * 1024;

    internal static async Task<string> CreateAsync(string backups, string profile, string runtime, string app,
        CancellationToken token)
    {
        RuntimeBundle.NoLink(profile);
        var id = Guid.NewGuid().ToString("N");
        var target = Path.Combine(backups, id + ".partial");
        Directory.CreateDirectory(target);
        var files = new List<BundleFile>();
        foreach (var source in Directory.EnumerateFiles(profile, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(source);
            if (!IsProfileFile(name)) continue;
            RuntimeBundle.NoLink(source);
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (input.Length > MaxFile) throw new InvalidDataException($"Файл профиля слишком большой: {name}");
                await using var output = new FileStream(Path.Combine(target, name), FileMode.CreateNew);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            files.Add(await DescribeAsync(Path.Combine(target, name), token).ConfigureAwait(false));
        }

        var audit = await ReadBuildInventoryAsync(Path.Combine(target, "hub-builds.json"), token).ConfigureAwait(false);
        var manifest = new BackupManifest(DateTimeOffset.Now, app, runtime, files.ToArray(), audit);
        AppPaths.WriteJsonFile(Path.Combine(target, Manifest), JsonSerializer.Serialize(manifest));
        Directory.Move(target, Path.Combine(backups, id));
        return id;
    }

    internal static async Task<string> RestoreAsync(string backup, string directory, CancellationToken token)
    {
        RuntimeBundle.NoLink(Path.GetDirectoryName(backup)!);
        RuntimeBundle.NoLink(backup);
        var descriptor = Path.Combine(backup, Manifest);
        RuntimeBundle.NoLink(descriptor);
        if (new FileInfo(descriptor).Length > 128 * 1024) throw new InvalidDataException("Размер манифеста копии превышен.");
        var model = JsonSerializer.Deserialize<BackupManifest>(
            await File.ReadAllTextAsync(descriptor, token).ConfigureAwait(false));
        if (model?.Files is not { Length: <= 100 } files || files.Any(file => file?.Path is null) ||
            files.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new InvalidDataException("Некорректный манифест резервной копии.");
        foreach (var file in files)
        {
            if (!IsProfileFile(file.Path) ||
                await DescribeAsync(Path.Combine(backup, file.Path), token).ConfigureAwait(false) != file)
                throw new InvalidDataException("Резервная копия повреждена.");
        }
        RuntimeBundle.NoLink(directory);
        var target = Path.Combine(directory, "ExileDock-recovered-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var destination = Path.Combine(target, file.Path);
            File.Copy(Path.Combine(backup, file.Path), destination);
            if (await DescribeAsync(destination, token).ConfigureAwait(false) != file)
                throw new InvalidDataException("Ошибка проверки восстановленного файла.");
        }
        File.Copy(descriptor, Path.Combine(target, Manifest));
        return target;
    }

    private static async Task<string> ReadBuildInventoryAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return "Сохранённых билдов нет.";
        try
        {
            await using var input = File.OpenRead(path);
            using var json = await JsonDocument.ParseAsync(input, cancellationToken: token).ConfigureAwait(false);
            if (json.RootElement.ValueKind != JsonValueKind.Array)
                return "Профиль сохранён побайтно. Формат списка билдов требует ручной проверки.";
            var rows = json.RootElement.EnumerateArray();
            var count = 0;
            var imported = 0;
            foreach (var build in rows)
            {
                count++;
                if (build.ValueKind == JsonValueKind.Object && build.TryGetProperty("PobSourceXml", out var xml) &&
                    xml.ValueKind == JsonValueKind.String) imported++;
            }
            return $"Сохранено билдов: {count}, с PoB2 XML: {imported}. Формат профиля не изменён.";
        }
        catch (JsonException) { return "Профиль сохранён побайтно. JSON списка билдов требует ручной проверки."; }
    }

    private static bool IsProfileFile(string name) =>
        name is "hub-builds.json" or "settings.json" or "advisor-history.json" or "gear-optimizer-history.json" or
            "craft-session-v1.json" or "hub-farm-strategies.json" ||
        name.StartsWith("smart-trade-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal) &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    private static async Task<BundleFile> DescribeAsync(string path, CancellationToken token)
    {
        RuntimeBundle.NoLink(path);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaxFile) throw new InvalidDataException("Файл копии превышает лимит.");
        return new(Path.GetFileName(path), input.Length, Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)));
    }
}
