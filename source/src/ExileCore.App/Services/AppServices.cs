using System.Windows;
using ExileCore.Core;
using ExileCore.Core.Localization;

namespace ExileCore.App.Services;

public sealed class AppServices : IDisposable
{
    public SettingsStore Store { get; } = new();
    public AppSettings Settings => Store.Settings;
    public TradeClient Trade { get; private set; }
    public NinjaClient Ninja { get; private set; }
    public PriceChecker Checker { get; private set; }
    public PriceSchemaProvider PriceSchema { get; }
    public Core.SmartPrice.SmartPriceService SmartPrice { get; internal set; }
    /// <summary>The price check shared by the price page and the overlay.</summary>
    public PriceSession Session { get; }
    private Core.SmartPrice.ITierResolver? _tiers;

    /// <summary>Tier lookup over the Smart Craft database; null when that data is not available.</summary>
    public async Task<Core.SmartPrice.ITierResolver?> GetTierResolverAsync()
    {
        if (_tiers is not null) return _tiers;
        var data = await Hub.CraftEngine.LoadAsync();
        return _tiers = data is null ? null : new CraftTierResolver(data);
    }
    public LogWatcher Log { get; } = new();
    public TrayService Tray { get; } = new();
    public HotkeyManager Hotkeys { get; } = new();
    public List<TradeLeague> Leagues { get; private set; } = new();
    public CurrencySnapshot? Currency { get; private set; }
    public TradeWhisper? LastWhisper { get; private set; }
    public string? StartupError { get; private set; }
    public bool IsReady { get; private set; }

    public event Action? CurrencyUpdated;
    public event Action? LeaguesUpdated;
    public event Action<TradeWhisper>? WhisperReceived;

    /// <summary>The interface language: the saved choice; otherwise Russian for an existing installation and the Windows
    /// language (English when unsupported) for a new one. The decision is saved so it never changes by itself.</summary>
    /// <summary>The saved choice; without one an existing installation stays Russian and a new one takes the Windows language
    /// when it is supported (otherwise English).</summary>
    internal static string ResolveLanguage(string? saved, bool newInstallation, System.Globalization.CultureInfo? windows = null) =>
        UiLanguage.Normalize(saved) ?? (newInstallation ? UiLanguage.ForNewInstallation(windows) : UiLanguage.Russian);

    private void ChooseLanguage()
    {
        // Tests and diagnostics may force a language for one run (nothing is saved).
        if (UiLanguage.Normalize(Environment.GetEnvironmentVariable("EXILECORE_UI_LANGUAGE")) is { } forced)
        {
            UiLanguage.Initialize(forced);
            return;
        }
        var saved = UiLanguage.Normalize(Settings.ApplicationLanguage);
        if (saved is null)
        {
            saved = ResolveLanguage(null, Store.IsNew);
            Settings.ApplicationLanguage = saved;
            Store.Save();
        }
        UiLanguage.Initialize(saved);
    }

    public AppServices()
    {
        Store.Load();
        ChooseLanguage();
        GameLocalization.Initialize(UiLanguage.IsEnglish ? GameLocalization.English : GameLocalization.Russian);
        // A public build does not send listing searches to the trade API until Grinding Gear Games confirm that this use is allowed
        // (see ReleasePolicy); prices are then checked through the official trade site in the browser and imported listings.
        Trade = new TradeClient(live: ReleasePolicy.Current.LiveTradeApi);
        Ninja = new NinjaClient();
        Checker = new PriceChecker(Trade, Ninja);
        PriceSchema = new PriceSchemaProvider(Trade);
        SmartPrice = new Core.SmartPrice.SmartPriceService(new Core.SmartPrice.OfficialTradeProvider(Trade),
            (league, ct) => Ninja.GetCurrencyAsync(league, false, ct))
        {
            FetchLimit = Math.Clamp(Settings.PriceFetchLimit, 10, 40)
        };
        Session = new PriceSession(this);
        PublishLeagues();
        Log.Whisper += w =>
        {
            LastWhisper = w;
            WhisperReceived?.Invoke(w);
        };
    }

    public async Task InitializeAsync(IProgress<string>? progress = null)
    {
        progress?.Report("Загружаю лиги…");
        try
        {
            Leagues = await LoadLeaguesAsync();
            var known = Leagues.Any(l => l.Id == Settings.League || l.Text == Settings.League);
            if (Leagues.Count > 0 && (!known || Store.IsNew))
            {
                Settings.League = LeagueCatalog.CurrentSoftcore(Leagues)
                    ?? Leagues.FirstOrDefault(l => l.Text == "Standard")?.Text ?? Leagues[0].Text;
                // A league the user never chose is not stored, so a newer one is picked up on a later start.
                if (!Store.IsNew) Store.Save();
            }
            LeaguesUpdated?.Invoke();
            PublishLeagues();
        }
        catch (Exception ex)
        {
            StartupError = "Не удалось получить список лиг. Проверьте интернет.";
            AppPaths.Log("leagues: " + ex);
        }

        progress?.Report("Загружаю курсы валют…");
        await RefreshCurrencyAsync();

        progress?.Report("Подключаю Client.txt…");
        StartLogWatcher(autoDetect: true);
        IsReady = true;
    }

    public async Task<List<TradeLeague>> LoadLeaguesAsync() =>
        LeagueCatalog.Merge(await Ninja.GetLeaguesAsync(), await Trade.GetLeaguesAsync());

    /// <summary>Tells every league selector what to offer and which league is chosen.</summary>
    public void PublishLeagues() => LeagueOptions.Update(Leagues.Select(l => l.Text), LeagueOrDefault());

    public void StartLogWatcher(bool autoDetect)
    {
        if (autoDetect && string.IsNullOrWhiteSpace(Settings.LogPath))
        {
            var found = GameLocator.FindLogPath();
            if (found is not null) Settings.LogPath = found;
        }
        Log.Start(Settings.LogPath);
    }

    public async Task RefreshCurrencyAsync(bool force = false)
    {
        var league = LeagueOrDefault();
        try
        {
            var snapshot = await Checker.GetCurrencyAsync(league, force);
            if (!string.Equals(league, LeagueOrDefault(), StringComparison.OrdinalIgnoreCase)) return;
            Currency = snapshot;
            CurrencyUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            AppPaths.Log("currency refresh: " + ex);
        }
    }

    public void SaveSettings()
    {
        Store.Save();
        PublishLeagues();
    }

    public string LeagueOrDefault() =>
        string.IsNullOrWhiteSpace(Settings.League) ? "Standard" : Settings.League;

    public void Dispose()
    {
        Log.Dispose();
        Hotkeys.Dispose();
        Tray.Dispose();
        Checker.Dispose();
        Trade.Dispose();
        Ninja.Dispose();
    }
}
