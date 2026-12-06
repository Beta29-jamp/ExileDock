using ExileCore.Core;
using ExileCore.Core.SmartPrice;

namespace ExileCore.App.Services;

/// <summary>What changed in the price session; a view redraws only that part.</summary>
public enum SessionChange
{
    /// <summary>Another item (or none) is being priced.</summary>
    Item,
    /// <summary>The modifier table was rebuilt or its choice and ranges changed.</summary>
    Rows,
    /// <summary>Only the search conditions or a typed bound changed.</summary>
    Query,
    /// <summary>Loading, searching or an error.</summary>
    Status,
    /// <summary>A new answer, or the user excluded a listing.</summary>
    Result
}

/// <summary>
/// The one price check in progress, shared by the price page and the Evaluate overlay: item, chosen filters and answer
/// live here, so the two windows cannot drift apart. All calls come from the UI thread; answers of searches that a newer
/// item or search replaced are dropped.
/// </summary>
public sealed class PriceSession(AppServices services)
{
    private CancellationTokenSource? _search;
    private readonly StaleGuard _items = new();
    private readonly StaleGuard _searches = new();
    private readonly Debouncer _debounce = new(TimeSpan.FromMilliseconds(700));

    public PriceItem? Item { get; private set; }
    public ParsedItem? Legacy { get; private set; }
    public TradeSchema? Schema { get; private set; }
    public string SchemaSource { get; private set; } = "";
    public PriceQueryState? State { get; private set; }
    public SmartPriceResult? Result { get; private set; }
    /// <summary>Currency is priced by exchange rate, not by listings.</summary>
    public PriceResult? CurrencyResult { get; private set; }
    public List<SensitivityRow>? Sensitivity { get; set; }
    public bool IsLoading { get; private set; }
    public bool IsSearching { get; private set; }
    public string StatusText { get; private set; } = "ОЖИДАНИЕ";
    /// <summary>"Success", "Warning" or "Danger": a brush key of the theme.</summary>
    public string StatusKind { get; private set; } = "Warning";
    public string? Error { get; private set; }
    /// <summary>The league the current result and the next search use.</summary>
    public string League => services.LeagueOrDefault();
    public AppSettings Settings => services.Settings;

    /// <summary>The change and the view that caused it (null for the session itself).</summary>
    public event Action<SessionChange, object?>? Changed;

    public TradeQuery? CurrentQuery => Item is null || State is null ? null : TradeQueryBuilder.Build(Item, State, Schema);

    /// <summary>The shown answer belongs to other filters than the ones chosen now.</summary>
    public bool IsStale => Result is { Status: not PriceRunStatus.Manual } result && State is not null &&
                           (CurrentQuery?.Hash != result.Query.Hash || !string.Equals(result.League, League, StringComparison.Ordinal));

    /// <summary>Starts a price check of an item text. False when the text is not an item; the current session then stays.</summary>
    public async Task<bool> LoadAsync(string text, bool? autoSearch = null)
    {
        var item = PriceItemParser.Parse(text);
        if (!item.HasItem || item.RarityText.Length == 0) return false;
        // A new item replaces the unfinished search of the previous one.
        _search?.Cancel();
        _searches.Next();
        var version = _items.Next();
        Item = item;
        Legacy = item.ToParsedItem();
        State = null;
        Result = null;
        CurrencyResult = null;
        Sensitivity = null;
        Error = null;
        IsSearching = false;
        IsLoading = true;
        SetStatus(item.IsCurrency ? "КУРС" : "КАТАЛОГ", "Warning");
        Raise(SessionChange.Item);
        try
        {
            if (item.IsCurrency)
            {
                // The rate is found by the English name; a Russian currency is looked up under the client's pair of it.
                var lookup = Legacy;
                if (item.Language == "ru" && GameLocalization.ItemNames?.BaseTypes(item.BaseType) is { Count: 1 } english)
                {
                    var translated = PriceItemParser.Parse(text);
                    (translated.Name, translated.BaseType) = (english[0], english[0]);
                    lookup = translated.ToParsedItem();
                }
                var rate = await services.Checker.CheckAsync(lookup, League);
                if (!_items.IsCurrent(version)) return true;
                CurrencyResult = rate;
                IsLoading = false;
                SetStatus(rate.MedianDivine is null ? "НЕТ КУРСА" : "КУРС", rate.MedianDivine is null ? "Danger" : "Success");
                Raise(SessionChange.Result);
                return true;
            }
            var schema = await services.PriceSchema.GetAsync(CancellationToken.None);
            var tiers = await services.GetTierResolverAsync();
            if (!_items.IsCurrent(version)) return true;
            Schema = schema;
            SchemaSource = services.PriceSchema.Source;
            var state = NewState(item, PriceRowBuilder.Build(item, schema, tiers, out _));
            State = state;
            IsLoading = false;
            SetStatus("ГОТОВ К ПОИСКУ", "Warning");
            Raise(SessionChange.Rows);
            if (autoSearch ?? Settings.PriceAutoSearch) await SearchAsync();
        }
        catch (Exception ex)
        {
            AppPaths.Log("price session: " + ex);
            if (!_items.IsCurrent(version)) return true;
            IsLoading = false;
            Error = ex.Message;
            SetStatus("ОШИБКА", "Danger");
        }
        return true;
    }

    private PriceQueryState NewState(PriceItem item, List<FilterRow> rows)
    {
        var state = new PriceQueryState
        {
            Rows = rows,
            Listing = Enum.TryParse<ListingMode>(Settings.PriceListing, true, out var listing) ? listing : ListingMode.InstantBuyout,
            ListedWithin = TradeOptions.ListedWithin.Any(o => o.Id == Settings.PriceListedWithin) ? Settings.PriceListedWithin : null,
            PriceCurrency = TradeOptions.PriceCurrency.Any(o => o.Id == Settings.PriceCurrency) ? Settings.PriceCurrency : null
        };
        var profile = DefaultProfile(item);
        PriceRowBuilder.ApplyProfile(state, item, profile, Settings.PriceMaxMods);
        return state;
    }

    /// <summary>The profile for a new item: the one remembered for its category, or the chosen default. Custom starts as Quick.</summary>
    public PriceProfile DefaultProfile(PriceItem item)
    {
        var name = Settings.PriceRememberByCategory && Settings.PriceProfileByCategory.TryGetValue(ItemCategories.Of(item).Kind.ToString(), out var kept)
            ? kept
            : Settings.PriceProfile;
        return Enum.TryParse<PriceProfile>(name, true, out var profile) && profile != PriceProfile.Custom ? profile : PriceProfile.Quick;
    }

    public async Task SearchAsync(bool bypassCache = false)
    {
        if (Item is null || State is null) return;
        _search?.Cancel();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        _search = cts;
        var version = _searches.Next();
        var item = Item;
        var state = State.Clone();
        IsSearching = true;
        Error = null;
        SetStatus("ПОИСК", "Warning");
        try
        {
            var result = await services.SmartPrice.CheckAsync(item, state, Schema, League, cts.Token, bypassCache);
            if (!_searches.IsCurrent(version)) return;
            Result = result;
            Sensitivity = null;
            IsSearching = false;
            var (text, kind) = Describe(result);
            SetStatus(text, kind);
            Raise(SessionChange.Result);
        }
        catch (OperationCanceledException)
        {
            if (!_searches.IsCurrent(version)) return;
            IsSearching = false;
            Error = "Поиск занял слишком много времени. Повтори позже.";
            SetStatus("ТАЙМАУТ", "Danger");
        }
        catch (Exception ex)
        {
            AppPaths.Log("price search: " + ex);
            if (!_searches.IsCurrent(version)) return;
            IsSearching = false;
            Error = ex.Message;
            SetStatus("ОШИБКА", "Danger");
        }
    }

    /// <summary>Stops a search whose answer nobody waits for any more.</summary>
    public void CancelSearch()
    {
        if (!IsSearching) return;
        _searches.Next();
        _search?.Cancel();
        IsSearching = false;
        SetStatus("ОТМЕНЕНО", "Warning");
    }

    /// <summary>Short name of every way a search can end.</summary>
    public static (string Text, string Kind) Describe(SmartPriceResult r) => r.Status switch
    {
        PriceRunStatus.Ok => (r.FromCache ? "ИЗ КЭША" : "НАЙДЕНО", "Success"),
        PriceRunStatus.Manual => ("ВРУЧНУЮ", "Success"),
        PriceRunStatus.NoListings => ("НЕТ АНАЛОГОВ", "Warning"),
        PriceRunStatus.AllRejected => ("ВСЕ ОТСЕЯНЫ", "Warning"),
        PriceRunStatus.RateLimited => ("ЛИМИТ ЗАПРОСОВ", "Danger"),
        PriceRunStatus.AuthRequired => ("НУЖЕН ВХОД", "Danger"),
        PriceRunStatus.InvalidQuery => ("ЗАПРОС ОТКЛОНЁН", "Danger"),
        PriceRunStatus.FetchFailed => ("НЕ ЗАГРУЖЕНО", "Danger"),
        PriceRunStatus.ParseFailed => ("ОТВЕТ НЕ РАЗОБРАН", "Danger"),
        PriceRunStatus.ProviderUnavailable => ("API НЕДОСТУПЕН", "Danger"),
        PriceRunStatus.Cancelled => ("ОТМЕНЕНО", "Warning"),
        PriceRunStatus.UnknownItem => ("ПРЕДМЕТ НЕ ОПРЕДЕЛЁН", "Warning"),
        _ => ("ОШИБКА", "Danger")
    };

    // ---------- changes made in either window ----------

    public void SetEnabled(FilterRow row, bool enabled, object? origin)
    {
        if (State is null || row.Enabled == enabled) return;
        PriceRowBuilder.SetEnabled(State, row, enabled);
        Raise(SessionChange.Rows, origin);
    }

    public void SetBounds(FilterRow row, double? min, double? max, object? origin)
    {
        if (State is null || row.Min == min && row.Max == max) return;
        PriceRowBuilder.SetBounds(State, row, min, max);
        // Typing a bound for a row that was off means the user wants to search it.
        if (!row.Enabled && (min is not null || max is not null)) PriceRowBuilder.SetEnabled(State, row, true);
        Raise(SessionChange.Query, origin);
    }

    public void SetProfile(PriceProfile profile, object? origin)
    {
        Settings.PriceProfile = profile.ToString();
        if (Item is not null && Settings.PriceRememberByCategory)
            Settings.PriceProfileByCategory[ItemCategories.Of(Item).Kind.ToString()] = profile.ToString();
        services.Store.Save();
        if (State is null || Item is null || State.Profile == profile) return;
        PriceRowBuilder.ApplyProfile(State, Item, profile, Settings.PriceMaxMods);
        Raise(SessionChange.Rows, origin);
    }

    public void RestoreAuto(object? origin)
    {
        if (State is null || Item is null) return;
        PriceRowBuilder.RestoreAuto(State, Item);
        Raise(SessionChange.Rows, origin);
    }

    /// <summary>A header condition typed or switched by the user. False when the bounds cannot be searched.</summary>
    public bool SetItemFilter(ItemFilterKind kind, bool enabled, int? min, int? max, object? origin)
    {
        if (State is null) return false;
        var filter = ItemFilters.Of(State, kind);
        if (filter.Enabled == enabled && filter.Min == min && filter.Max == max) return true;
        if (!ItemFilters.Set(State, kind, enabled, min, max)) return false;
        Raise(SessionChange.Query, origin);
        return true;
    }

    public void SetRarity(bool enabled, string option, object? origin)
    {
        if (State is null || State.Rarity.Enabled == enabled && State.Rarity.Option == option) return;
        ItemFilters.SetRarity(State, enabled, option);
        Raise(SessionChange.Query, origin);
    }

    /// <summary>Changes the search conditions (listing type, age, currency, price …).</summary>
    public void Update(Action<PriceQueryState> change, object? origin, bool rows = false)
    {
        if (State is null) return;
        change(State);
        Settings.PriceListing = State.Listing.ToString();
        Settings.PriceListedWithin = State.ListedWithin ?? "";
        Settings.PriceCurrency = State.PriceCurrency ?? "";
        services.Store.Save();
        Raise(rows ? SessionChange.Rows : SessionChange.Query, origin);
    }

    /// <summary>Applies a suggestion the user pressed and searches with it.</summary>
    public Task ApplyAsync(RefinementSuggestion suggestion)
    {
        if (State is null) return Task.CompletedTask;
        State = suggestion.Apply(State);
        Raise(SessionChange.Rows);
        return SearchAsync();
    }

    /// <summary>Searches again after a quiet period (the price page searches on change; the overlay waits for «Искать»).</summary>
    public async void SearchSoon()
    {
        if (State is null) return;
        SetStatus("ИЗМЕНЕНО", "Warning");
        var version = _items.Next();
        if (await _debounce.WaitAsync() && _items.IsCurrent(version)) await SearchAsync();
    }

    public void SetIncluded(MarketListing listing, bool included, object? origin)
    {
        if (Result is null || listing.ExcludedByUser == !included) return;
        listing.ExcludedByUser = !included;
        SmartPriceService.Reestimate(Result);
        Raise(SessionChange.Result, origin);
    }

    public void Manual(string text, CurrencySnapshot? rates)
    {
        if (Item is null || State is null) return;
        _search?.Cancel();
        _searches.Next();
        IsSearching = false;
        Result = services.SmartPrice.FromManual(Item, State, Schema, League, text, rates);
        SetStatus("ВРУЧНУЮ", "Success");
        Raise(SessionChange.Result);
    }

    /// <summary>The official search page with exactly the filters chosen now.</summary>
    public string? TradeUrl()
    {
        if (CurrentQuery is not { } query) return CurrencyResult?.TradeUrl;
        return Result is { TradeUrl.Length: > 0 } done && !IsStale && done.Query.Hash == query.Hash
            ? done.TradeUrl
            : services.Trade.SearchUrl(League, query.Body);
    }

    public string Diagnostics()
    {
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
        if (Item is null || State is null || CurrentQuery is not { } query)
            return $"ExileDock {version}: предмет не проверялся или это валюта. {Error}";
        var text = QueryTrace.Build(Item, State, query, League, Result, version, $"{SchemaSource}, статов {Schema?.Count}");
        if (Error is { Length: > 0 }) text += "\nОшибка: " + Error;
        if (Sensitivity is not null)
            text += "\nАнализ влияния (рыночная цена без фильтра):\n" + string.Join("\n", Sensitivity.Select(s =>
                $"  без «{s.Label}»: {s.MedianWithout?.ToString("0.###") ?? "—"} бож. сф. ({(s.Delta is { } d ? d.ToString("+0.###;-0.###") : "—")}), найдено {s.Found}"));
        return text;
    }

    private void SetStatus(string text, string kind)
    {
        StatusText = text;
        StatusKind = kind;
        Raise(SessionChange.Status);
    }

    private void Raise(SessionChange change, object? origin = null) => Changed?.Invoke(change, origin);
}
