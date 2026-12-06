using System.Text;
using System.Text.Json.Nodes;

namespace ExileCore.Core.SmartPrice;

/// <summary>
/// A readable record of one price search: every condition sent, every row left out and what became of the answers.
/// It holds no account data: the search uses no login, cookie or token.
/// </summary>
public static class QueryTrace
{
    public static string Build(PriceItem item, PriceQueryState state, TradeQuery query, string league, SmartPriceResult? result,
        string appVersion = "", string schemaSource = "")
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ExileDock {appVersion} · диагностика поиска цены · {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Лига: {league} · Realm: poe2 · каталог: {schemaSource}");
        sb.AppendLine($"Предмет: {item.DisplayName} · база «{item.BaseType}» · {item.ItemClass} · {item.Rarity} · язык {item.Language}" +
                      $" · расширенное описание: {(item.Advanced ? "да" : "нет")}");
        sb.AppendLine($"Уровень предмета: {item.ItemLevel?.ToString() ?? "—"} · требуемый уровень: {item.RequiredLevel?.ToString() ?? "—"}");
        string Filter(NumberFilter f, string unit = "") => f.IsActive ? f.Describe(unit) : "выключен";
        sb.AppendLine($"Фильтры предмета: редкость — {(state.Rarity.Active is { } r ? ItemFilters.RarityCondition(r) : "любая")}; уровень предмета — {Filter(state.ItemLevel)}; " +
                      $"требуемый уровень — {Filter(state.RequiredLevel)}; качество — {Filter(state.Quality, "%")}");
        sb.AppendLine($"Качество: {(item.Quality is { } q ? q + "%" : "—")} · тип: {item.QualityKind ?? "обычное"} ({item.CatalystKind ?? "—"})");
        sb.AppendLine($"Осквернён: {Yes(item.Corrupted)} · можно модифицировать: {Yes(item.CanBeModified)} · гнёзда: {item.SocketCount}" +
                      " (в поиск идут только выбранные строки)");
        foreach (var note in item.Notes) sb.AppendLine("Замечание: " + note);
        var affixes = item.Affixes();
        sb.AppendLine(affixes is { } a ? $"Аффиксы: префиксы {a.Prefixes}, суффиксы {a.Suffixes}, из них ремесленных {a.Crafted}"
            : "Аффиксы: по этому описанию число занятых мест не определяется.");
        sb.AppendLine();
        sb.AppendLine($"Профиль: {state.Profile} · диапазон {state.RangeMode} {state.RangePercent}% · расширение {state.WidenPercent}%");
        sb.AppendLine("Условия поиска:");
        foreach (var (name, value) in query.Conditions) sb.AppendLine($"  {name}: {value}");
        sb.AppendLine($"  Название редкого предмета: не используется · цена: {(state.PriceMin is null && state.PriceMax is null ? "без ограничений" : $"{state.PriceMin}–{state.PriceMax}")}" +
                      " · сортировка: цена по возрастанию");
        foreach (var note in query.Notes) sb.AppendLine("  ! " + note);
        sb.AppendLine("Выбранные фильтры:");
        foreach (var row in state.Active) sb.AppendLine("  " + Row(row) + $" · группа {row.Group}");
        if (!state.Active.Any()) sb.AppendLine("  (нет)");
        sb.AppendLine("Отключённые строки (в запрос не идут):");
        foreach (var row in state.Rows.Where(r => !(r.Enabled && r.Selectable))) sb.AppendLine("  " + Row(row));
        sb.AppendLine();
        sb.AppendLine($"Запрос ({query.Hash}):");
        sb.AppendLine(query.Json);
        if (result is not null)
        {
            sb.AppendLine();
            sb.AppendLine($"Провайдер: {result.Provider} · статус {result.Status} · {result.Elapsed.TotalMilliseconds:0} мс · из кэша {Yes(result.FromCache)}" +
                          $" · ключ кэша {result.CacheKey} · получено {result.At:yyyy-MM-dd HH:mm:ss}Z");
            if (result.Query.Hash != query.Hash) sb.AppendLine($"ВНИМАНИЕ: результат относится к другому запросу ({result.Query.Hash}) — он устарел.");
            if (result.Message is { Length: > 0 }) sb.AppendLine("Сообщение: " + result.Message);
            foreach (var line in result.Pipeline.Lines()) sb.AppendLine("  " + line);
            foreach (var listing in result.Listings)
                sb.AppendLine($"  {listing.PriceText,-16} сходство {listing.Similarity,3:0}% ilvl {listing.ItemLevel} качество {listing.Quality?.ToString() ?? "—"} " +
                              $"{listing.Indexed:yyyy-MM-dd} {(listing.Excluded ? "не учтено: " + listing.ExclusionReason : "учтено")}");
            if (result.TradeUrl.Length > 0) sb.AppendLine("Trade: " + result.TradeUrl);
        }
        return sb.ToString();
    }

    private static string Yes(bool value) => value ? "да" : "нет";

    private static string Row(FilterRow row)
    {
        var value = row.Value is { } v ? TradeQueryBuilder.Format(v) : "—";
        if (row.BaseValue is { } b && row.Value is { } e && Math.Abs(b - e) > 1e-9)
            value = $"{TradeQueryBuilder.Format(e)} (в тексте {TradeQueryBuilder.Format(b)}, качество +{TradeQueryBuilder.Format(row.QualityApplied)}%)";
        var bounds = $"min {(row.Min is { } min ? TradeQueryBuilder.Format(min) : "—")} max {(row.Max is { } max ? TradeQueryBuilder.Format(max) : "—")}";
        var id = row.InfoOnly ? "(только информация)" : row.Resolved ? row.TradeId : "(нет фильтра)";
        return $"{id} [{row.Kind}/{row.Source}] «{(row.ShownText.Length > 0 ? row.ShownText : row.ItemText)}» значение {value}, {bounds}{(row.IsManual ? " вручную" : "")}";
    }
}
