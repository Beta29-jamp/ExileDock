using ExileCore.Core;
using ExileCore.Core.Gear;

namespace ExileCore.App.Hub;

internal sealed record CraftBuildContext(ImmutableBuild Build, string Slot, string Metric);

public partial class HubBuildView
{
    internal CraftBuildContext CraftContext(string slot, string metric)
    {
        var basis = CurrentOptimizerBasis() ?? throw new InvalidOperationException(
            "Откройте билд и дождитесь первого расчёта PoB2.");
        if (slot.StartsWith("Weapon ", StringComparison.Ordinal) &&
            (slot.EndsWith(" Swap", StringComparison.Ordinal) ? 2 : 1) != _lastTrace?.Parsed?.WeaponSet)
            throw new InvalidOperationException("Выберите соответствующий активный комплект оружия в билде.");
        return new(basis, slot, metric);
    }

    internal async Task<OptimizerComparison> PreviewCraftAsync(CraftBuildContext context, string raw, string label,
        CancellationToken token)
    {
        var optimizer = _optimizer ?? throw new InvalidOperationException("Расчётный движок недоступен.");
        var basis = context.Build;
        var result = await optimizer.CompareAsync(basis, basis, new("", "item", Slot: context.Slot, Item: raw),
            label, new(Target: context.Metric), true, true, token);
        var current = CurrentOptimizerBasis();
        if (current is null || current.BuildId != basis.BuildId || current.Hash != basis.Hash)
            throw new InvalidOperationException("Активный билд изменился. Запустите примерку снова.");
        return result;
    }

    internal void SaveCraftToLibrary(string raw) => SmartTradePanel.SaveCraftLibrary(raw);

    internal void QueueCraftOffer(string raw) => GearOptimizerPanel.AddOffers(
        [GearOptimizerSources.FromText(raw, "виртуальный крафт", Ownership.ForSale, null)]);

    internal IReadOnlyList<(SmartTradeListing Listing, decimal Cost)> CraftTradeOffers(string baseType) =>
        SmartTradePanel.CraftTradeOffers(baseType);
}

public partial class SmartTradeView
{
    internal void SaveCraftLibrary(string raw)
    {
        var file = Data("library");
        SmartTradeJournal.Write(file, SmartTradeJournal.Read<string>(file).Prepend(raw).Distinct());
        UpdateLibrary();
    }

    internal IReadOnlyList<(SmartTradeListing Listing, decimal Cost)> CraftTradeOffers(string baseType)
    {
        var league = League.Text.Trim();
        var now = DateTimeOffset.UtcNow;
        return Queued.Where(x => SameLeague(x.League, league) && x.Listing.OfficialLink is not null &&
                x.Listing.BaseType.Equals(baseType, StringComparison.OrdinalIgnoreCase) && x.Listing.Price is not null)
            .Select(x => (x.Listing, Cost: SmartTradeCurrency.Normalize(x.Listing.Price!, league, Rates, now).Divine))
            .Where(x => x.Cost is > 0).OrderBy(x => x.Cost).Select(x => (x.Listing, x.Cost!.Value)).ToArray();
    }
}
