using System.IO;
using System.Text.RegularExpressions;
using ExileCore.Core;
using ExileCore.Core.Localization;
using Microsoft.Win32;

namespace ExileCore.App.Services;

/// <summary>Where the game and the extraction tools are on this computer, for rebuilding the language pack.</summary>
internal static partial class LocalizationEnvironment
{
    private const string GameName = "Path of Exile 2";

    [GeneratedRegex("\"path\"\\s+\"(?<p>[^\"]+)\"")]
    private static partial Regex LibraryPath();

    /// <summary>The folder chosen by the user, a Steam library's copy, or the standalone client's install folder.</summary>
    public static string? GameFolder(string? chosen)
    {
        if (LanguagePackUpdater.IsGameFolder(chosen)) return chosen;
        try
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
            {
                var libraries = new List<string> { steam };
                var list = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(list))
                    libraries.AddRange(LibraryPath().Matches(File.ReadAllText(list)).Select(m => m.Groups["p"].Value.Replace(@"\\", @"\")));
                foreach (var library in libraries)
                {
                    var folder = Path.GetFullPath(Path.Combine(library, "steamapps", "common", GameName));
                    if (LanguagePackUpdater.IsGameFolder(folder)) return folder;
                }
            }
            foreach (var key in new[]
                     {
                         @"HKEY_CURRENT_USER\Software\GrindingGearGames\Path of Exile 2",
                         @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\GrindingGearGames\Path of Exile 2"
                     })
                if (Registry.GetValue(key, "InstallLocation", null) is string installed && LanguagePackUpdater.IsGameFolder(installed))
                    return installed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppPaths.Log("game folder search: " + ex.Message);
        }
        return null;
    }

    public static string Script => Path.Combine(AppContext.BaseDirectory, "localization-tools", "extract_game_files.py");

    public static string DefaultToolsFolder => Path.Combine(AppPaths.DataDir, "localization", "tools");

    public static LocalizationTools? Tools(string? chosen, out List<string> missing) => LanguagePackUpdater.FindTools(
        [Environment.GetEnvironmentVariable("EXILECORE_LOCALIZATION_TOOLS"), chosen, DefaultToolsFolder], Script, null, out missing);
}
