using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.SmartPrice;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;

namespace ExileCore.App.Controls;

/// <summary>Texts and brushes shared by the price page and the Evaluate overlay.</summary>
internal static class PriceText
{
    public static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    /// <summary>A price in Divine Orbs shown in the chosen currency; "auto" picks divine from half an orb up, exalted below.</summary>
    public static string Money(double divine, SmartPriceResult r, string display = "auto")
    {
        var currency = CurrencyFor(divine, r, display);
        return $"{Number(In(divine, r, currency))} {Unit(currency)}";
    }

    /// <summary>Splits «162,3 бож. сф.» into the number and the currency; a text that starts with a letter stays whole.</summary>
    public static (string Number, string Unit) Split(string money)
    {
        var at = money.IndexOf(money.FirstOrDefault(char.IsLetter));
        if (at <= 0 || !money.Take(at).Any(char.IsDigit)) return (money, "");
        return (money[..at].Trim(), money[at..].Trim());
    }

    /// <summary>The currency a price is shown in: "divine", "exalted" or "chaos".</summary>
    public static string CurrencyFor(double divine, SmartPriceResult r, string display) => display switch
    {
        "divine" => "divine",
        "exalted" when r.ExaltedPerDivine > 0 => "exalted",
        "chaos" when r.ChaosPerDivine > 0 => "chaos",
        _ => divine >= 0.5 || r.ExaltedPerDivine <= 0 ? "divine" : "exalted"
    };

    public static double In(double divine, SmartPriceResult r, string currency) =>
        currency == "exalted" ? divine * r.ExaltedPerDivine : currency == "chaos" ? divine * r.ChaosPerDivine : divine;

    public static string Unit(string currency) => GameDisplay.Unit(currency is "exalted" or "chaos" ? currency : "divine");

    /// <summary>The item the currency's icon is taken from, and the name its tooltip shows.</summary>
    public static (string Item, string Name) Currency(string currency)
    {
        var item = GameDisplay.CurrencyItem(currency is "exalted" or "chaos" ? currency : "divine");
        // The full official name with the original beneath; without a pack the client's names as before.
        var name = GameDisplay.Active ? $"{GameNames.Currency(item)}\n{item}" : item switch
        {
            "Exalted Orb" => "Exalted Orb — сфера возвышения", "Chaos Orb" => "Chaos Orb — сфера хаоса",
            _ => "Divine Orb — божественная сфера"
        };
        return (item, name);
    }

    public static string ReliabilityBrush(Reliability reliability) => reliability switch
    {
        Reliability.High => "Success", Reliability.Medium => "AccentGold", Reliability.Low => "Caution", _ => "TextMuted"
    };

    /// <summary>
    /// How the shown price was made, for the «?» of the estimate. It only reads the answer already received: opening the
    /// card never starts a search.
    /// </summary>
    public static string EstimateDetails(PriceSession session, string display)
    {
        if (session.CurrencyResult is { } rate)
            return $"Это курс обмена валюты по данным poe.ninja, а не цены объявлений.\n{rate.Notice ?? rate.Error}";
        if (session.Result is not { } r)
            return session.IsSearching ? "Поиск ещё идёт." : session.Error is { Length: > 0 } error ? "Поиск не выполнен: " + error : "Поиск ещё не выполнялся.";
        var e = r.Estimate;
        var sb = new StringBuilder();
        if (session.IsStale) sb.AppendLine("Фильтры изменены после этого поиска — данные относятся к прежнему запросу.");
        if (r.Status is not (PriceRunStatus.Ok or PriceRunStatus.Manual))
            sb.AppendLine($"Состояние: {PriceSession.Describe(r).Text.ToLowerInvariant()}. {r.Message}");
        if (r.Status == PriceRunStatus.Manual) sb.AppendLine($"Цены введены вручную: {r.Listings.Count}.");
        else sb.AppendLine($"Найдено предметов: {e.Found}\nЗагружено: {e.Fetched}\nУчтено предметов: {e.Used}");
        if (e.Used > 0 && e.Market is { } market)
        {
            var currency = CurrencyFor(market, r, display);
            string Price(double? d) => d is { } value ? $"{Number(In(value, r, currency))} {Unit(currency)}" : "—";
            sb.AppendLine();
            sb.AppendLine($"Минимальная цена: {Price(e.Min)}\nМаксимальная цена: {Price(e.Max)}\nМедиана: {Price(e.Median)}");
            sb.AppendLine($"Рыночная оценка: {Price(market)} — взвешенная медиана (вес: сходство и свежесть лота).");
            sb.AppendLine(e.Used >= 4
                ? $"Диапазон: нижний и верхний квартили, {Price(e.QuickSale)} — {Price(e.NoRush)}."
                : e.Used > 1 ? "Диапазон: самая низкая и самая высокая цена (лотов меньше четырёх)." : "Лот один: диапазон не строится.");
            sb.AppendLine($"\nНадёжность: {e.ReliabilityLabel.ToLowerInvariant()}");
            foreach (var reason in e.Reasons) sb.AppendLine("• " + reason);
        }
        var excluded = r.Listings.Where(l => l.Excluded).ToList();
        if (excluded.Count > 0)
        {
            sb.AppendLine($"\nНе учтены ({excluded.Count}):");
            foreach (var listing in excluded.Take(5)) sb.AppendLine($"• {GameDisplay.Price(listing.Amount, listing.Currency)} — {listing.ExclusionReason}");
            if (excluded.Count > 5) sb.AppendLine($"• и ещё {excluded.Count - 5}");
        }
        if (r.ExaltedPerDivine > 0)
            sb.AppendLine($"\nКурс (poe.ninja): 1 {Unit("divine")} = {Number(r.ExaltedPerDivine)} {Unit("exalted")} = {(r.ChaosPerDivine > 0 ? Number(r.ChaosPerDivine) : "—")} {Unit("chaos")}" +
                          (r.RatesFallback ? " — из резервного кэша" : ""));
        sb.AppendLine($"Источник: {r.Provider}\nПолучено: {r.At.ToLocalTime():dd.MM HH:mm:ss}{(r.FromCache ? " (из кэша)" : "")}");
        sb.Append(r.Status == PriceRunStatus.Manual
            ? "\nОценка построена по введённым тобой ценам."
            : "\nОценка основана на выставленных объявлениях, а не на завершённых продажах.");
        return sb.ToString();
    }

    /// <summary>The trade note of a price ("~b/o 15 divine"), in the currency the price is shown in.</summary>
    public static string Note(double divine, SmartPriceResult r, string display = "auto")
    {
        var (amount, currency) = display switch
        {
            "exalted" when r.ExaltedPerDivine > 0 => (divine * r.ExaltedPerDivine, "exalted"),
            "chaos" when r.ChaosPerDivine > 0 => (divine * r.ChaosPerDivine, "chaos"),
            "auto" when divine < 0.5 && r.ExaltedPerDivine > 0 => (divine * r.ExaltedPerDivine, "exalted"),
            _ => (divine, "divine")
        };
        var rounded = amount >= 20 ? Math.Round(amount) : Math.Round(amount, 1);
        return $"~b/o {rounded.ToString("0.##", CultureInfo.InvariantCulture)} {currency}";
    }

    public static string Number(double value) => GameDisplay.Number(value);

    public static string Age(DateTimeOffset at)
    {
        var span = DateTimeOffset.UtcNow - at;
        return span.TotalHours < 1 ? "меньше часа" : span.TotalDays < 1 ? $"{span.TotalHours:0} ч назад" : $"{span.TotalDays:0} дн назад";
    }

    public static bool TryNumber(string? text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text.Trim().Replace(',', '.').Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || !double.IsFinite(n))
            return false;
        value = n;
        return true;
    }

    /// <summary>Everything known about a row: why it matters, values before and after quality, tier, range and filter.</summary>
    public static string RowDetails(FilterRow row)
    {
        var sb = new StringBuilder();
        if (row.TextEn.Length > 0) sb.AppendLine(GameDisplay.Mod(row.Label));
        // The original wording stays at hand for search on other sites.
        if (GameDisplay.Active && row.ShownText.Length > 0 && GameDisplay.Mod(row.ShownText) != row.ShownText) sb.AppendLine("Оригинал: " + row.ShownText);
        if (row.Reason.Length > 0) sb.AppendLine("Почему: " + row.Reason);
        if (row.QualityApplied != 0 && row.BaseValue is { } b && row.Value is { } v)
        {
            sb.AppendLine($"Исходное значение: {TradeQueryBuilder.Format(b)}");
            sb.AppendLine($"Качество катализатора: {(row.QualityApplied > 0 ? "+" : "")}{TradeQueryBuilder.Format(row.QualityApplied)}%");
            sb.AppendLine($"Итоговое значение: {TradeQueryBuilder.Format(v)} (округлено вниз)");
        }
        else if (row.Value is { } value) sb.AppendLine("Значение: " + TradeQueryBuilder.Format(value));
        if (row.Tier is { } t) sb.AppendLine($"Тир {t.Label}: {TradeQueryBuilder.Format(t.Min)}–{TradeQueryBuilder.Format(t.Max)}, ур. {t.MinLevel} ({t.Source})");
        else if (row.GameTier is { } g) sb.AppendLine($"Тир из описания: {g}");
        if (row.RollRange is { } r) sb.AppendLine($"Диапазон ролла: {TradeQueryBuilder.Format(r.Min)}–{TradeQueryBuilder.Format(r.Max)}" +
                                                  (row.RollQuality is { } q ? $" · ролл {Math.Round(q * 100)}% ({RollQuality.Describe(q)})" : ""));
        sb.AppendLine("Тип: " + row.SourceLabel);
        if (row.ValueNote is { Length: > 0 }) sb.AppendLine(row.ValueNote);
        if (row.Problem is { Length: > 0 }) sb.AppendLine(row.Problem);
        sb.Append(row.InfoOnly ? "Фильтра на площадке нет — только информация."
            : row.Resolved ? $"Фильтр: {row.TradeId}" + (row.Min is { } min ? $" · от {TradeQueryBuilder.Format(min)}" : "") +
                             (row.Max is { } max ? $" · до {TradeQueryBuilder.Format(max)}" : "")
            : "Торговый фильтр не найден.");
        if (row.Alternatives.Count > 0) sb.Append("\nЕсть другие фильтры с тем же текстом: " + string.Join(", ", row.Alternatives));
        return sb.ToString();
    }
}

/// <summary>A row of the overlay's modifier list.</summary>
internal sealed class OverlayRow : INotifyPropertyChanged
{
    private readonly PriceSession _session;
    private readonly object _owner;
    private FilterRow _row;
    private string? _invalid;

    public OverlayRow(PriceSession session, FilterRow row, object owner)
    {
        _session = session;
        _row = row;
        _owner = owner;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public FilterRow Row => _row;
    public string Key => _row.Key;

    /// <summary>Takes the row of the current state (suggestions and other windows replace it) and redraws.</summary>
    public void Refresh(FilterRow row)
    {
        _row = row;
        if (_invalid is null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            return;
        }
        // Redraw everything except the boxes: the user's unfinished text must not be replaced silently.
        foreach (var name in new[] { nameof(Enabled), nameof(Text), nameof(TextBrush), nameof(Background), nameof(BoundsOpacity), nameof(Tags),
                     nameof(HasTags), nameof(Tooltip), nameof(Name) })
            Notify(name);
    }

    /// <summary>Drops an unfinished entry and shows the state's values again.</summary>
    public void Discard()
    {
        _invalid = null;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public string Tier => _row.Kind == FilterKind.Pseudo ? "Σ" : _row.Kind == FilterKind.Property ? "◆" : _row.Source switch
    {
        ModSource.Implicit => "I", ModSource.Rune => "R", ModSource.Enchant => "E", ModSource.Corruption => "C",
        _ => _row.Affix switch
        {
            AffixKind.Prefix => "P" + (_row.GameTier ?? _row.Tier?.Tier),
            AffixKind.Suffix => "S" + (_row.GameTier ?? _row.Tier?.Tier),
            _ => _row.Tier is { } t ? "T" + t.Tier : _row.GameTier is { } g ? "T" + g : "·"
        }
    };

    public Brush TierBrush => PriceText.Brush(_row.Kind != FilterKind.Stat ? "AccentGold" : _row.Source == ModSource.Implicit ? "TextSecondary"
        : _row.Affix switch { AffixKind.Prefix => "Danger", AffixKind.Suffix => "Intelligence", _ => "TextSecondary" });

    public string Text => (_row.Resolved || _row.InfoOnly ? "" : "⚠ ") +
        GameDisplay.Mod(_row.ShownText.Length > 0 ? _row.ShownText : _row.ItemText, GameDisplay.PrefersLocal(_session.Item));

    public string Tags
    {
        get
        {
            var tags = new List<string>();
            if (_row.Source is ModSource.Crafted) tags.Add("ремесл.");
            if (_row.Source is ModSource.Fractured) tags.Add("расколот.");
            if (_row.Source is ModSource.Desecrated) tags.Add("очерн.");
            if (_row.QualityApplied != 0 && _row.BaseValue is { } b) tags.Add($"в тексте {TradeQueryBuilder.Format(b)}, с качеством");
            if (_row.InfoOnly) tags.Add("только информация");
            if (!_row.Resolved) tags.Add("нет торгового фильтра");
            return string.Join(" · ", tags);
        }
    }

    public bool HasTags => Tags.Length > 0;
    public string Score => _row.Selectable ? _row.Score.ToString("0.#", CultureInfo.InvariantCulture) : "";
    public string Tooltip => PriceText.RowDetails(_row);
    public bool CanUse => _row.Selectable;
    public bool InfoOnly => _row.InfoOnly;
    public Brush TextBrush => PriceText.Brush(!_row.Resolved && !_row.InfoOnly ? "Warning" : _row.Enabled ? "TextPrimary" : "TextSecondary");
    public Brush Background => _row.Enabled && _row.Selectable ? PriceText.Brush("SelectedBackground") : System.Windows.Media.Brushes.Transparent;
    public double BoundsOpacity => _row.Enabled ? 1 : 0.55;
    public string Name => $"{Text}. {(_row.Enabled ? "Выбрано" : "Не выбрано")}";

    public bool Enabled
    {
        get => _row.Enabled;
        set => _session.SetEnabled(_row, value, _owner);
    }

    public string? Invalid => _invalid;
    public bool IsInvalid => _invalid is not null;

    public string MinText
    {
        get => _row.Min is { } m ? TradeQueryBuilder.Format(m) : "";
        set => Set(value, lower: true);
    }

    public string MaxText
    {
        get => _row.Max is { } m ? TradeQueryBuilder.Format(m) : "";
        set => Set(value, lower: false);
    }

    private void Set(string text, bool lower)
    {
        if (!PriceText.TryNumber(text, out var number))
        {
            Fail($"«{text}» — не число.");
            return;
        }
        var min = lower ? number : _row.Min;
        var max = lower ? _row.Max : number;
        if (min is { } low && max is { } high && low > high)
        {
            Fail("Минимум больше максимума.");
            return;
        }
        _invalid = null;
        Notify(nameof(Invalid));
        Notify(nameof(IsInvalid));
        // An unchanged box (focus left without typing) must not turn the bound into a manual one.
        if (min == _row.Min && max == _row.Max) return;
        _session.SetBounds(_row, min, max, _owner);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    private void Fail(string message)
    {
        _invalid = message;
        Notify(nameof(Invalid));
        Notify(nameof(IsInvalid));
    }

    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One numeric condition of the item header (item level, required level, quality). The label keeps the item's own value;
/// the boxes and the check box are the search condition.
/// </summary>
internal sealed class HeaderFilterRow(PriceSession session, ItemFilterKind kind, object owner, Action validity) : INotifyPropertyChanged
{
    private string? _minText;
    private string? _maxText;
    private string? _invalid;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ItemFilterKind Kind => kind;
    private NumberFilter? Filter => session.State is { } state ? ItemFilters.Of(state, kind) : null;

    public string Label => ItemFilters.Name(kind);
    public string Original => session.Item is { } item && ItemFilters.Original(item, kind) is { } value
        ? kind == ItemFilterKind.Quality ? $"+{value}%" : value.ToString(CultureInfo.InvariantCulture)
        : "—";
    public string Topic => kind switch
    {
        ItemFilterKind.ItemLevel => "Overlay.ItemLevel", ItemFilterKind.RequiredLevel => "Overlay.RequiredLevel", _ => "Overlay.Quality"
    };
    public string CheckName => "Учитывать: " + Label.ToLowerInvariant();
    public string MinName => Label + ": минимум";
    public string MaxName => Label + ": максимум";
    public double BoundsOpacity => Filter?.Enabled == true ? 1 : 0.55;
    public string? Invalid => _invalid;
    public bool IsInvalid => _invalid is not null;

    public bool Enabled
    {
        get => Filter?.Enabled == true;
        set
        {
            if (Filter is not { } filter || filter.Enabled == value) return;
            session.SetItemFilter(kind, value, filter.Min, filter.Max, owner);
            Refresh();
        }
    }

    public string MinText
    {
        get => _minText ?? Show(Filter?.Min);
        set => Type(value, lower: true);
    }

    public string MaxText
    {
        get => _maxText ?? Show(Filter?.Max);
        set => Type(value, lower: false);
    }

    private static string Show(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private void Type(string text, bool lower)
    {
        // The binding calls this only after the box was edited: leaving an untouched box changes nothing.
        if (Filter is not { } filter) return;
        if (lower) _minText = text;
        else _maxText = text;
        if (!TryWhole(MinText, out var min) || !TryWhole(MaxText, out var max))
        {
            Fail($"{Label}: нужно целое число или пустое поле.");
            return;
        }
        if (ItemFilters.Problem(kind, min, max) is { } problem)
        {
            Fail(problem);
            return;
        }
        _minText = _maxText = _invalid = null;
        // Typing a bound, even the item's own value, means the user wants the search limited by it.
        session.SetItemFilter(kind, filter.Enabled || min is not null || max is not null, min, max, owner);
        Refresh();
        validity();
    }

    private static bool TryWhole(string text, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!int.TryParse(text.Trim().TrimStart('+').TrimEnd('%'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return false;
        value = n;
        return true;
    }

    private void Fail(string message)
    {
        _invalid = message;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Invalid)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInvalid)));
        validity();
    }

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    /// <summary>Drops an unfinished entry and shows the state's values again.</summary>
    public void Discard()
    {
        _minText = _maxText = _invalid = null;
        Refresh();
    }
}

/// <summary>A listing in the overlay's result table, with the preview card of the offered item.</summary>
internal sealed class OverlayListing(MarketListing listing, SmartPriceResult result, string display)
{
    public MarketListing Listing => listing;
    public string Price => GameDisplay.Price(listing.Amount, listing.Currency);
    /// <summary>The converted price only when it differs from the listing's own currency.</summary>
    public string Converted => listing.Divine is not { } d ? "нет курса" : listing.Currency == "divine" && display is "auto" or "divine"
        ? "" : "≈ " + PriceText.Money(d, result, display);
    public bool HasConverted => Converted.Length > 0;
    public string ItemLevel => listing.ItemLevel?.ToString() ?? "—";
    public string Quality => listing.Quality is { } q ? $"{q}%" : "—";
    public string Listed => listing.Indexed is { } t ? PriceText.Age(t) : "—";
    public string Similarity => $"{listing.Similarity:0}%";
    public string Defence => listing.Stats.TryGetValue("equipment_filters/es", out var es) ? $"{es:0} {(GameDisplay.Active ? "энерг. щит" : "ES")}"
        : listing.Stats.TryGetValue("equipment_filters/ar", out var ar) ? $"{ar:0} {(GameDisplay.Active ? "брони" : "AR")}"
        : listing.Stats.TryGetValue("equipment_filters/ev", out var ev) ? $"{ev:0} {(GameDisplay.Active ? "уклонения" : "EV")}" : "";
    public double RowOpacity => listing.Excluded ? 0.5 : 1;
    public string Note => listing.Excluded && listing.ExclusionReason is { } reason ? "не учтено: " + reason : "";
    public bool HasNote => Note.Length > 0;
    public string Title => listing.Name.Length > 0 ? GameNames.Item(listing.Name) : GameNames.Base(listing.TypeLine);
    public string Base => listing.Name.Length > 0 ? GameNames.Base(listing.TypeLine) : "";
    public string Facts => string.Join(" · ", new[]
    {
        listing.ItemLevel is { } l ? (GameDisplay.Active ? $"ур. предмета {l}" : $"ilvl {l}") : "", listing.RequiredLevel is { } need ? $"треб. ур. {need}" : "", listing.Quality is { } q ? $"{QualityTitle} +{q}%" : "",
        listing.Corrupted ? "осквернён" : ""
    }.Where(s => s.Length > 0));
    private string QualityTitle => !GameDisplay.Active ? (listing.QualityName.Length > 0 ? listing.QualityName : "Quality")
        : CatalystQuality.KindOf(listing.QualityName) is { } kind ? $"качество модификаторов {CatalystQuality.Label(kind)}" : "качество";
    // As on an item: enchantments, runes and implicit lines come before the explicit ones.
    public IEnumerable<PreviewLine> Lines => listing.Details.OrderBy(d => d.Domain switch { "enchant" => 0, "rune" => 1, "implicit" => 2, _ => 3 })
        .Select(d => new PreviewLine(GameDisplay.Mod(d.Text), PriceText.Brush(d.Domain switch
        {
            "implicit" => "TextSecondary", "crafted" => "Intelligence", "desecrated" => "Success", "fractured" => "AccentGold",
            "rune" or "enchant" => "Information", _ => "RarityMagic"
        }), d.Domain switch
        {
            "explicit" => "", "implicit" => "собств.", "crafted" => "ремесл.", "desecrated" => "очерн.", "fractured" => "расколот.",
            "rune" => "руна", "enchant" => "улучшение", _ => d.Domain
        }));
    public string Seller => string.Join(" · ", new[]
    {
        listing.Account, listing.PriceType == "~b/o" ? "выкуп" : listing.PriceType, listing.Indexed is { } t ? "выставлен " + PriceText.Age(t) : ""
    }.Where(s => s.Length > 0));
    public string AccessibleName => $"{Title}, {Price}, ilvl {ItemLevel}, {Listed}";
}

internal sealed record PreviewLine(string Text, Brush Brush, string Domain);
