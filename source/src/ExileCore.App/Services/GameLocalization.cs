using System.IO;
using ExileCore.Core;
using ExileCore.Core.Localization;

namespace ExileCore.App.Services;

/// <summary>
/// The game texts the interface shows: the Russian language pack made from the installed client, or the original
/// English. Chosen once at start (a change applies after a restart). Only display goes through it: calculation data,
/// ids and trade queries stay as they are.
/// </summary>
public static class GameLocalization
{
    public const string Russian = "ru";
    public const string English = "en";

    private static bool _applied;

    public static GameText Text { get; private set; } = GameText.Original;
    /// <summary>The pack as a dictionary of Russian item names. A search from the Russian client needs it even when the
    /// interface shows the original English names.</summary>
    public static GameText? ItemNames { get; private set; }
    /// <summary>The setting in effect for this run.</summary>
    public static string Language { get; private set; } = Russian;
    /// <summary>Where the pack came from, or why game names stay English — shown in Settings.</summary>
    public static string Status { get; private set; } = "";

    /// <summary>The pack the user builds from their own client.</summary>
    public static string UserFolder => Path.Combine(AppPaths.DataDir, "localization", "ru-RU");
    /// <summary>A pack placed next to the program (the release does not ship one).</summary>
    public static string BundledFolder => Path.Combine(AppContext.BaseDirectory, "localization", "ru-RU");

    private static string _packProblem = "";
    private static bool _packLoaded;

    /// <summary>Loads the pack and applies the language; later calls in the same run only change the language.</summary>
    public static void Initialize(string? language)
    {
        if (_applied)
        {
            SetLanguage(language);
            return;
        }
        _applied = true;
        var chosen = Environment.GetEnvironmentVariable("EXILECORE_LANGUAGE_PACK");
        string[] candidates = string.IsNullOrWhiteSpace(chosen) ? [UserFolder, BundledFolder] : [chosen];
        var problems = new List<string>();
        foreach (var folder in candidates.Where(Directory.Exists))
        {
            if (LanguagePack.TryLoad(folder, out var problem) is not { } pack)
            {
                problems.Add($"{folder}: {problem}");
                AppPaths.Log("language pack rejected: " + folder + ": " + problem);
                continue;
            }
            // The pack is also the dictionary of Russian item names, so it is kept loaded in either language.
            ItemNames = new GameText(pack);
            _packLoaded = true;
            WarmUp(ItemNames);
            break;
        }
        _packProblem = problems.Count > 0 ? problems[0] : "";
        SetLanguage(language);
    }

    /// <summary>Switches the language of the game texts at run time: the texts of the pack or the original English.</summary>
    public static void SetLanguage(string? language)
    {
        Language = language is English or "en-US" ? English : Russian;
        if (Language == English || ItemNames is null)
        {
            Text = GameText.Original;
            Status = Language == English
                ? "Названия, свойства и описания игры показываются на английском (оригинал)."
                : _packProblem.Length > 0
                    ? "Русский языковой пакет не подключён: " + _packProblem
                    : ReleasePolicy.Current.RequiresClearedLanguagePack
                        ? "Русские названия игры в эту сборку не входят: разрешения на тексты игры нет. Названия показываются на английском."
                        : "Русский языковой пакет не установлен — названия игры показываются на английском.";
            return;
        }
        Text = ItemNames;
        var manifest = ItemNames.Pack!.Manifest;
        Status = $"Русский языковой пакет: игра {manifest.GameVersion.Replace("steam:", "Steam, сборка ")}, " +
                 $"дерево {manifest.TreeVersion.Replace('_', '.')}, создан {manifest.GeneratedAt.ToLocalTime():dd.MM.yyyy HH:mm}, версия {manifest.ContentVersion}.";
    }

    /// <summary>True when a Russian pack is loaded (the language of the game texts can then be Russian).</summary>
    public static bool PackLoaded => _packLoaded;

    // The description templates take a moment to prepare; do it before the first tooltip needs them.
    private static void WarmUp(GameText text) => Task.Run(() =>
    {
        try
        {
            text.Line("+1 to maximum Life");
            text.Line("+1 to maximum Life", StatContext.Passive);
            text.Find(GameKind.Item, "Gold Ring");
        }
        catch (Exception ex)
        {
            AppPaths.Log("language pack warm-up: " + ex);
        }
    });

    /// <summary>Tests only: forget the choice of this process.</summary>
    internal static void Reset(GameText? text = null)
    {
        _applied = text is not null;
        Text = text ?? GameText.Original;
        ItemNames = text;
        Status = "";
        Language = Russian;
        _packLoaded = text is not null;
        _packProblem = "";
    }
}
