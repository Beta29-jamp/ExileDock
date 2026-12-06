using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExileCore.Core;

namespace ExileCore.App.Services;

public sealed class AppSettings
{
    public string League { get; set; } = "Runes of Aldur";
    public string LogPath { get; set; } = "";
    public int OverlayOpacityPercent { get; set; } = 97;
    public int AutoHideSeconds { get; set; } = 22;
    public bool UseValueFilters { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool TradeSound { get; set; } = true;
    public bool FirstRun { get; set; } = true;
    public string PriceHotkey { get; set; } = "Ctrl+D";
    public string OverlayHotkey { get; set; } = "Ctrl+Shift+O";
    public string ClickThroughHotkey { get; set; } = "Ctrl+Shift+X";
    public double OverlayLeft { get; set; } = double.NaN;
    public double OverlayTop { get; set; } = double.NaN;
    public bool OverlayPinned { get; set; }
    public string DataDirectory { get; set; } = AppPaths.DataDir;
    /// <summary>Price check profile used for a new item: Quick, Exact, CraftingBase or Custom.</summary>
    public string PriceProfile { get; set; } = "Quick";
    /// <summary>How many modifiers the Quick profile selects automatically (1–8).</summary>
    public int PriceMaxMods { get; set; } = 4;
    /// <summary>How many listings are loaded for the estimate (10–40).</summary>
    public int PriceFetchLimit { get; set; } = 20;
    /// <summary>Listing type of a price search (a ListingMode name).</summary>
    public string PriceListing { get; set; } = "InstantBuyout";
    /// <summary>Listing age option of the trade site; empty is any time.</summary>
    public string PriceListedWithin { get; set; } = "";
    /// <summary>Currency restriction of the search; empty is any currency.</summary>
    public string PriceCurrency { get; set; } = "";
    /// <summary>Currency prices are shown in: "auto", "divine", "exalted" or "chaos". It does not restrict the search.</summary>
    public string PriceDisplayCurrency { get; set; } = "auto";
    /// <summary>Search at once when an item is checked.</summary>
    public bool PriceAutoSearch { get; set; } = true;
    public bool PriceRememberByCategory { get; set; }
    public Dictionary<string, string> PriceProfileByCategory { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Evaluate overlay: position and size in screen pixels (NaN: placed next to the cursor).</summary>
    public double EvaluateLeft { get; set; } = double.NaN;
    public double EvaluateTop { get; set; } = double.NaN;
    public double EvaluateWidth { get; set; } = 460;
    public double EvaluateHeight { get; set; } = double.NaN;
    /// <summary>The overlay takes the keyboard when it opens, so Esc closes it at once.</summary>
    public bool OverlayTakesFocus { get; set; } = true;
    /// <summary>Hide the overlay when another program than the game or ExileDock comes to the front.</summary>
    public bool OverlayHideOnSwitch { get; set; } = true;
    /// <summary>Hide an untouched overlay after <see cref="AutoHideSeconds"/>.</summary>
    public bool OverlayAutoHide { get; set; }
    /// <summary>The short overlay lesson was closed.</summary>
    public bool OverlayLessonDone { get; set; }
    /// <summary>Language of game names, modifiers and descriptions: "ru" (client pack) or "en" (original). Since 2.19 it follows
    /// <see cref="ApplicationLanguage"/>; the value is kept for older settings files.</summary>
    public string GameLanguage { get; set; } = "ru";
    /// <summary>Language of the whole interface and of the game texts it shows: "ru-RU" or "en-US". Empty until chosen
    /// (an existing installation then stays Russian, a new one takes the language of Windows when supported).</summary>
    public string? ApplicationLanguage { get; set; }
    /// <summary>The game folder chosen by the user; empty is found automatically.</summary>
    public string GameFolder { get; set; } = "";
    /// <summary>Folder with the extraction tools (pyooz, dat-schema); empty is the data folder's localization\tools.</summary>
    public string LocalizationToolsFolder { get; set; } = "";
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public AppSettings Settings { get; private set; } = new();

    /// <summary>True when no settings file existed, so the league was never chosen by the user.</summary>
    public bool IsNew { get; private set; }

    public void Load()
    {
        var obsoleteSecret = false;
        IsNew = !File.Exists(AppPaths.SettingsFile);
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                Settings = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
                obsoleteSecret = json.Contains("\"PoeSessId\"", StringComparison.Ordinal);
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log("settings load: " + ex);
            AppPaths.PreserveUnreadable(AppPaths.SettingsFile);
            Settings = new AppSettings();
        }
        Settings.DataDirectory = AppPaths.DataDir;
        if (string.IsNullOrWhiteSpace(Settings.League)) Settings.League = "Runes of Aldur";
        // Rewriting the file drops the POESESSID that older versions stored in plain text.
        if (obsoleteSecret) Save();
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(Settings, Options);
            Directory.CreateDirectory(AppPaths.DataDir);
            AppPaths.WriteJsonFile(AppPaths.SettingsFile, json);
        }
        catch (Exception ex)
        {
            AppPaths.Log("settings save: " + ex);
        }
    }
}

