using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ExileCore.Core.Localization;

/// <summary>What the local update needs besides the game: Python, the separately installed pyooz module, the table
/// schema and the extraction script.</summary>
public sealed record LocalizationTools(string Python, string Ooz, string Schema, string Script);

/// <summary>
/// Rebuilds the language pack from the installed client: extract, build, check against the pack in use, then swap it
/// in and keep the previous one. Nothing is downloaded and the game folder is only read.
/// </summary>
public static partial class LanguagePackUpdater
{
    [GeneratedRegex("\"buildid\"\\s+\"(\\d+)\"")]
    private static partial Regex BuildId();

    public static bool IsGameFolder(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, "Bundles2", "_.index.bin"));

    /// <summary>"steam:26744644" for a Steam install, null when the build cannot be read.</summary>
    public static string? InstalledBuild(string gameFolder)
    {
        try
        {
            var manifest = Path.GetFullPath(Path.Combine(gameFolder, "..", "..", "appmanifest_2694490.acf"));
            return File.Exists(manifest) && BuildId().Match(File.ReadAllText(manifest)) is { Success: true } match ? "steam:" + match.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The tools from the first folder that has them: "pyooz" (the unpacked module) and "dat-schema\schema.min.json".
    /// Returns null and says what is missing otherwise.
    /// </summary>
    public static LocalizationTools? FindTools(IEnumerable<string?> folders, string script, string? python, out List<string> missing)
    {
        missing = [];
        string? ooz = null, schema = null;
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Cast<string>())
        {
            var module = Path.Combine(folder, "pyooz");
            var table = Path.Combine(folder, "dat-schema", "schema.min.json");
            ooz ??= Directory.Exists(module) && Directory.EnumerateFiles(module, "ooz*.pyd").Any() ? module : null;
            schema ??= File.Exists(table) ? table : null;
        }
        python ??= FindPython();
        if (python is null) missing.Add("Python 3 (py.exe)");
        if (ooz is null) missing.Add("модуль pyooz (папка pyooz)");
        if (schema is null) missing.Add("описание таблиц (dat-schema\\schema.min.json)");
        if (!File.Exists(script)) missing.Add("сценарий извлечения extract_game_files.py");
        return missing.Count == 0 ? new LocalizationTools(python!, ooz!, schema!, script) : null;
    }

    public static string? FindPython()
    {
        var launcher = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Launcher", "py.exe");
        if (File.Exists(launcher)) return launcher;
        var windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
        if (File.Exists(windows)) return windows;
        // The Store alias in WindowsApps only opens the Store when Python is not installed.
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => new[] { Path.Combine(p.Trim(), "py.exe"), Path.Combine(p.Trim(), "python.exe") })
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Reasons not to replace the pack in use with a newly built one.</summary>
    public static IReadOnlyList<string> Regressions(PackManifest candidate, PackManifest? current)
    {
        var problems = new List<string>();
        string[] required =
        [
            GameCategory.Bases, GameCategory.Currencies, GameCategory.Uniques, GameCategory.Passives, GameCategory.Ascendancies,
            GameCategory.Skills, GameCategory.Gems, "stat-descriptions"
        ];
        foreach (var category in required)
        {
            if (!candidate.Coverage.TryGetValue(category, out var now) || now.Total == 0 || now.Percent < 80)
            {
                problems.Add($"{category}: переведено только {(now?.Percent ?? 0):0.#}% — вероятно, формат данных изменился");
                continue;
            }
            if (current?.Coverage.GetValueOrDefault(category) is { Official: > 0 } before && now.Official < before.Official * 0.9)
                problems.Add($"{category}: переводов стало заметно меньше ({before.Official} → {now.Official})");
        }
        return problems;
    }

    public static async Task<PackBuildReport> UpdateAsync(string gameFolder, LocalizationTools tools, string workFolder, string target,
        string treeVersion, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!IsGameFolder(gameFolder)) throw new InvalidOperationException("Это не папка Path of Exile 2: нет Bundles2\\_.index.bin.");
        var work = Path.Combine(workFolder, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var request = Path.Combine(work, "request.json");
            await File.WriteAllTextAsync(request, LanguagePackBuilder.ExtractionRequest(), ct).ConfigureAwait(false);
            var extraction = Path.Combine(work, "extraction");
            progress?.Report("Читаю данные клиента игры…");
            await RunAsync(tools.Python,
                ["-I", tools.Script, "--game", gameFolder, "--ooz", tools.Ooz, "--request", request, "--out", extraction], ct).ConfigureAwait(false);
            progress?.Report("Собираю и проверяю языковой пакет…");
            var candidate = Path.Combine(work, "ru-RU");
            var report = await Task.Run(() => LanguagePackBuilder.Build(extraction, tools.Schema, candidate, treeVersion), ct).ConfigureAwait(false);
            var current = LanguagePack.TryLoad(target, out _)?.Manifest;
            if (Regressions(report.Manifest, current) is { Count: > 0 } problems)
                throw new InvalidOperationException("Новый пакет не установлен, прежний сохранён: " + string.Join("; ", problems));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            PackInstaller.Replace(candidate, target);
            return report with { Folder = target };
        }
        finally
        {
            // The extracted game files are only a step; they are not kept.
            try { Directory.Delete(work, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppPaths.Log("localization work cleanup: " + ex.Message); }
        }
    }

    private static async Task RunAsync(string program, string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить " + program);
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            throw;
        }
        var text = (await error.ConfigureAwait(false)).Trim();
        await output.ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Извлечение завершилось с ошибкой ({process.ExitCode}): {(text.Length > 400 ? text[^400..] : text)}");
    }
}
