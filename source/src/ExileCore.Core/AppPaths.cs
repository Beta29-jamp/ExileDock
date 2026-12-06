namespace ExileCore.Core;

/// <summary>
/// Picks a writable data directory. Normal installs use %LOCALAPPDATA%\ExileDock.
/// Portable / restricted runs fall back next to the executable.
/// </summary>
public static class AppPaths
{
    private static string? _dataDir;

    public static string DataDir => _dataDir ??= ResolveDataDir();
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(DataDir, "exiledock.log");

    /// <summary>
    /// Removes only data that can be downloaded again. stats.json, items.json and leagues.json
    /// stay: they are the offline fallback when the trade site cannot be reached.
    /// </summary>
    public static void ClearDownloadedCache(string cacheDir)
    {
        if (!Directory.Exists(cacheDir)) return;
        foreach (var file in Directory.EnumerateFiles(cacheDir, "ninja-currency-*"))
            File.Delete(file);
        var artwork = Path.Combine(cacheDir, "item-artwork");
        if (Directory.Exists(artwork)) Directory.Delete(artwork, recursive: true);
    }

    /// <summary>Keeps a copy of an unreadable file before defaults overwrite it.</summary>
    public static void PreserveUnreadable(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Copy(path, $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss-fff}", overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log("backup of unreadable file failed: " + ex.Message);
        }
    }

    public static void WriteJsonFile(string path, string json)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(temporaryPath, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Replace(temporaryPath, path, destinationBackupFileName: null);
            }
        }
        finally
        {
            try { File.Delete(temporaryPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static string ResolveDataDir()
    {
        if (Environment.GetEnvironmentVariable("EXILECORE_DATA_HOME") is { Length: > 0 } configured)
        {
            var isolated = Path.GetFullPath(configured);
            Directory.CreateDirectory(Path.Combine(isolated, "cache"));
            return isolated;
        }

        var candidates = new List<string>();
        string? installedDir = null;
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(local)) installedDir = Path.Combine(local, "ExileDock");
        }
        catch
        {
            // ignore
        }
        // Portable mode: a file "portable.txt" beside the program keeps the data in the "data" folder beside it
        // (when that folder is writable; otherwise the profile folder is used).
        var portable = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));
        if (portable) candidates.Add(Path.Combine(AppContext.BaseDirectory, "data"));
        if (installedDir is not null) candidates.Add(installedDir);
        if (!portable) candidates.Add(Path.Combine(AppContext.BaseDirectory, "data"));

        foreach (var dir in candidates)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                Directory.CreateDirectory(Path.Combine(dir, "cache"));
                if (installedDir is not null && string.Equals(dir, installedDir, StringComparison.OrdinalIgnoreCase))
                    MigrateFormerData(dir);
                return dir;
            }
            catch
            {
                // try next candidate
            }
        }

        var fallback = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(fallback);
        Directory.CreateDirectory(Path.Combine(fallback, "cache"));
        return fallback;
    }

    /// <summary>Copies the data of the former folders once (see <see cref="UserDataMigration"/>); never throws.</summary>
    private static void MigrateFormerData(string targetDir)
    {
        try
        {
            var local = Path.GetDirectoryName(targetDir.TrimEnd('\\', '/'))!;
            _dataDir = targetDir; // lets Log() work while the migration runs
            foreach (var report in UserDataMigration.RunAll(local, targetDir))
                Log($"data migration from {report.Source}: copied {report.Copied}, identical {report.Identical}, conflicts {report.Conflicts}, failed {report.Failed}");
        }
        catch (Exception ex)
        {
            Log("data migration failed: " + ex.Message);
        }
    }

    public static void Log(string message)
    {
        try
        {
            File.AppendAllText(LogFile, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
        }
        catch
        {
            // logging must never break the app
        }
    }
}
