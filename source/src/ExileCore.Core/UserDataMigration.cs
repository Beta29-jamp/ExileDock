using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ExileCore.Core;

/// <summary>One file or folder looked at by the migration.</summary>
public sealed record MigrationEntry(string Path, string Action, string? Detail = null);

/// <summary>What the migration from one former data folder did.</summary>
public sealed class MigrationReport
{
    public int Version { get; init; } = 1;
    public string Source { get; init; } = "";
    public string Target { get; init; } = "";
    public DateTimeOffset CompletedAt { get; init; }
    public List<MigrationEntry> Entries { get; init; } = [];
    public int Copied => Entries.Count(e => e.Action == "copied");
    public int Identical => Entries.Count(e => e.Action == "identical");
    public int Conflicts => Entries.Count(e => e.Action == "conflict-kept-both");
    public int Failed => Entries.Count(e => e.Action == "failed");
}

/// <summary>
/// One-time, repeatable-without-effect copy of the user's data from the folders of the former program names
/// (%LOCALAPPDATA%\PoE2HUB, %LOCALAPPDATA%\ExileCore, %LOCALAPPDATA%\ExileLens) to %LOCALAPPDATA%\ExileDock. Copies only what the user created (the *.json
/// files of the data folder, the installed language pack and the installed runtime updates); caches, logs and downloads are
/// rebuilt. A former folder is never changed or deleted, so going back to an old version stays possible. A file that already
/// exists in the new folder is never overwritten: when it differs, the former copy is kept beside it.
/// </summary>
public static class UserDataMigration
{
    /// <summary>
    /// The names of the data folder before the renames, newest first. Kept as technical values for the migration only.
    /// </summary>
    public static readonly IReadOnlyList<string> LegacyFolderNames = ["PoE2" + "HUB", "Exile" + "Core", "Exile" + "Lens"];
    private const string MarkerPrefix = "migration-from-";

    public static string MarkerFile(string legacyDir) => MarkerPrefix + Name(legacyDir) + ".json";
    public static string ReportFile(string legacyDir) => "migration-report-" + Name(legacyDir) + ".md";
    public static string ConflictFolder(string legacyDir) => "migrated-from-" + Name(legacyDir);

    private static string Name(string legacyDir) => System.IO.Path.GetFileName(legacyDir.TrimEnd('\\', '/')).ToLowerInvariant();

    private static readonly string[] SkippedFolders = ["cache", "work", "downloads"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>
    /// Migrates every former folder that is present, the newest first so that its files win. A former folder whose data an
    /// already migrated newer folder had taken over itself is not read again (files the user removed since would return).
    /// </summary>
    public static IReadOnlyList<MigrationReport> RunAll(string localAppData, string targetDir)
    {
        var reports = new List<MigrationReport>();
        var folders = LegacyFolderNames.Select(n => System.IO.Path.Combine(localAppData, n)).ToArray();
        for (var i = 0; i < folders.Length; i++)
        {
            var legacy = folders[i];
            if (folders.Take(i).Any(newer => File.Exists(System.IO.Path.Combine(newer, MarkerFile(legacy))))) continue;
            if (Run(legacy, targetDir) is { } report) reports.Add(report);
        }
        return reports;
    }

    /// <summary>Returns null when there was nothing to do (no former folder, or already migrated).</summary>
    public static MigrationReport? Run(string legacyDir, string targetDir)
    {
        if (!Directory.Exists(legacyDir)) return null;
        if (string.Equals(Path.GetFullPath(legacyDir).TrimEnd('\\', '/'), Path.GetFullPath(targetDir).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase)) return null;
        Directory.CreateDirectory(targetDir);
        if (File.Exists(Path.Combine(targetDir, MarkerFile(legacyDir)))) return null;

        var entries = new List<MigrationEntry>();
        foreach (var source in Candidates(legacyDir))
        {
            var relative = Path.GetRelativePath(legacyDir, source);
            var destination = Path.Combine(targetDir, relative);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (!File.Exists(destination))
                {
                    CopyAtomic(source, destination);
                    entries.Add(new(relative, "copied"));
                }
                else if (Hash(source) == Hash(destination))
                {
                    entries.Add(new(relative, "identical"));
                }
                else
                {
                    // what is already in the new folder wins in place; the former version stays available beside it
                    var kept = Path.Combine(targetDir, ConflictFolder(legacyDir), relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
                    if (!File.Exists(kept)) CopyAtomic(source, kept);
                    entries.Add(new(relative, "conflict-kept-both", Path.Combine(ConflictFolder(legacyDir), relative)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                entries.Add(new(relative, "failed", ex.Message));
            }
        }

        var report = new MigrationReport
        {
            Source = legacyDir, Target = targetDir, CompletedAt = DateTimeOffset.Now, Entries = entries
        };
        if (report.Failed == 0)
        {
            // the marker is written last: after a crash the next start runs the same (idempotent) steps again
            AppPaths.WriteJsonFile(Path.Combine(targetDir, MarkerFile(legacyDir)), JsonSerializer.Serialize(report, Json));
        }
        try { File.WriteAllText(Path.Combine(targetDir, ReportFile(legacyDir)), Markdown(report), new UTF8Encoding(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the report is informational */ }
        return report;
    }

    private static IEnumerable<string> Candidates(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly))
            if (!IsTransient(file)) yield return file;
        foreach (var folder in new[] { "localization", "updates" })
        {
            var directory = Path.Combine(root, folder);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var parts = Path.GetRelativePath(directory, file).Split(Path.DirectorySeparatorChar);
                if (parts.Any(p => SkippedFolders.Contains(p, StringComparer.OrdinalIgnoreCase))) continue;
                if (new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!IsTransient(file)) yield return file;
            }
        }
    }

    private static bool IsTransient(string file)
    {
        var name = Path.GetFileName(file);
        // a former folder's own migration markers are not user data
        return name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || name.Contains(".corrupt-", StringComparison.Ordinal) ||
               name.StartsWith(MarkerPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyAtomic(string source, string destination)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temporary, overwrite: false);
            File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(source));
            File.Move(temporary, destination);
        }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Markdown(MigrationReport report)
    {
        var text = new StringBuilder();
        text.AppendLine("# Перенос данных в ExileDock / Data migration");
        text.AppendLine();
        text.AppendLine($"* Из / from: `{report.Source}`");
        text.AppendLine($"* В / to: `{report.Target}`");
        text.AppendLine($"* Время / time: {report.CompletedAt:yyyy-MM-dd HH:mm:ss zzz}");
        text.AppendLine($"* Скопировано / copied: {report.Copied}; уже совпадало / identical: {report.Identical}; " +
                        $"конфликтов / conflicts: {report.Conflicts}; ошибок / failed: {report.Failed}");
        text.AppendLine("* Прежняя папка не изменялась и не удалялась / the former folder was not changed or deleted.");
        if (report.Conflicts > 0)
            text.AppendLine($"* Файлы, которые уже были в ExileDock, оставлены без изменений; прежние версии лежат в `{ConflictFolder(report.Source)}`. " +
                            "/ Files that already existed in ExileDock were kept; the former versions are in that folder.");
        text.AppendLine();
        foreach (var entry in report.Entries)
            text.AppendLine($"* {entry.Action}: `{entry.Path}`{(entry.Detail is null ? "" : " — " + entry.Detail)}");
        return text.ToString();
    }
}
