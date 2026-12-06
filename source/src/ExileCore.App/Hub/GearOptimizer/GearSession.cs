using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using ExileCore.Core;
using ExileCore.Core.Gear;

namespace ExileCore.App.Hub;

/// <summary>Calculates complete combinations with the original PoB2 runtime through the shared scheduler.</summary>
internal sealed class PobGearEvaluator(BuildComparisonService service, ImmutableBuild baseline) : IGearEvaluator
{
    internal const string Runtime = "PoB2 0.23.1 · 7d6f530cbdab20389ff8bc6ba97a37ac27f74e41";

    internal static readonly string[] Metrics =
    [
        "CombinedDPS", "TotalDPS", "FullDPS", "AverageHit", "TotalDotDPS", "CritChance", "CritMultiplier", "Speed",
        "HitChance", "TotalEHP", "Life", "Mana", "EnergyShield", "Armour", "Evasion", "Spirit", "Str", "Dex", "Int",
        "PhysicalMaximumHitTaken", "FireMaximumHitTaken", "ColdMaximumHitTaken", "LightningMaximumHitTaken",
        "ChaosMaximumHitTaken", "FireResist", "ColdResist", "LightningResist", "ChaosResist", "FireResistOverCap",
        "ColdResistOverCap", "LightningResistOverCap", "ChaosResistOverCap", "ManaCost", "LifeCost", "ESCost",
        "ManaUnreserved", "LifeUnreserved", "SpiritUnreserved", "EffectiveMovementSpeedMod", "BlockChance",
        "SpellBlockChance", "Minion.CombinedDPS", "Minion.TotalDPS", "Minion.Life"
    ];

    /// <summary>Calculations depend on the build state and the engine, never on prices.</summary>
    internal string ContextKey => baseline.Hash + ":" + Runtime;

    internal OptimizerRequest Request(GearCombination combination) => combination.Replacements == 0
        ? new(baseline.Xml)
        : new(baseline.Xml, "equipment",
            Equipment: combination.Items.Select(pair => new GearChange(pair.Key, pair.Value.Raw)).ToArray());

    internal async Task<OptimizerOutput> OutputAsync(GearCombination combination, bool background, CancellationToken token) =>
        (await service.RunAsync(Request(combination), background, token).ConfigureAwait(false)).Result;

    public async Task<GearEvaluation> EvaluateAsync(GearCombination combination, CancellationToken token) =>
        ToEvaluation(await OutputAsync(combination, true, token).ConfigureAwait(false));

    internal static GearEvaluation ToEvaluation(OptimizerOutput output)
    {
        if (output.Incompatible is { } reason) return GearEvaluation.Incompatible(reason);
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var key in Metrics)
            if (OptimizerMetric.Get(output.Outputs, key) is double value) values[key] = value;
        // Lua encodes empty tables as arrays here, so a missing list means nothing was reported.
        return new(values, output.Blocking ?? [], output.SkillId, ClearedSlots: output.ClearedSlots ?? []);
    }

    /// <summary>Valid slots for pasted items, decided by PoB2 in a single process.</summary>
    internal async Task<IReadOnlyList<InspectedItem>> InspectAsync(IReadOnlyList<string> items, CancellationToken token)
    {
        if (items.Count == 0) return [];
        var output = (await service.RunAsync(new(baseline.Xml, "inspect", Items: items.ToArray()), true, token)
            .ConfigureAwait(false)).Result;
        return output.Inspected ?? throw new InvalidOperationException("PoB2 не вернул сведения о предметах.");
    }
}

/// <summary>A known item before slots and a Divine price are resolved.</summary>
internal sealed record GearOffer(string Id, string Raw, string Source, Ownership Ownership, SmartTradePrice? Price,
    string? League = null, DateTimeOffset? Observed = null);

internal static class GearOptimizerSources
{
    internal static string OfferId(string source, string raw, SmartTradePrice? price) =>
        GearCandidate.Key(raw + "|" + source + "|" + price?.Amount.ToString(CultureInfo.InvariantCulture) + price?.Currency);

    /// <summary>Items saved from Smart Trade. A price is known only when the item text carries a trade note.</summary>
    internal static IReadOnlyList<GearOffer> Library(string file) =>
        SmartTradeJournal.Read<string>(file).Select(raw => FromText(raw, "библиотека", Ownership.ForSale, null)).ToArray();

    internal static GearOffer FromText(string raw, string source, Ownership ownership, SmartTradePrice? price)
    {
        // The clipboard provider validates the item and extracts "Note: ~price" exactly like Smart Trade does.
        var listing = new ClipboardSmartTradeProvider().Import(raw, price, null);
        return new(OfferId(source, listing.Raw, listing.Price), listing.Raw, source, ownership, listing.Price);
    }

    /// <summary>Items of other item sets of the same build. Ownership still needs the user's confirmation.</summary>
    internal static IReadOnlyList<GearOffer> ItemSets(ImmutableBuild build)
    {
        var items = PobXml.Parse(build.Xml).Element("Items");
        if (items is null) return [];
        var active = (string?)items.Attribute("activeItemSet") ?? "1";
        var worn = Worn(items, active).Values.Select(text => GearCandidate.Key(text)).ToHashSet();
        var result = new Dictionary<string, GearOffer>(StringComparer.Ordinal);
        foreach (var set in items.Elements("ItemSet").Where(s => (string?)s.Attribute("id") != active))
        foreach (var text in Worn(items, (string?)set.Attribute("id") ?? "").Values)
        {
            var key = GearCandidate.Key(text);
            if (!worn.Contains(key))
                result.TryAdd(key, new(OfferId("набор", text, null), text, "набор предметов", Ownership.ForSale, null));
        }
        return result.Values.ToArray();
    }

    /// <summary>Slot name to item text for one item set.</summary>
    internal static Dictionary<string, string> Worn(XElement items, string setId)
    {
        var texts = items.Elements("Item").Where(e => e.Attribute("id") is not null)
            .GroupBy(e => (string)e.Attribute("id")!).ToDictionary(g => g.Key, g => g.Last().Value.Trim());
        var set = items.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == setId)
            ?? items.Elements("ItemSet").FirstOrDefault();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var slot in set?.Elements("Slot") ?? [])
            if ((string?)slot.Attribute("name") is { } name && (string?)slot.Attribute("itemId") is { } id &&
                texts.TryGetValue(id, out var text)) result[name] = text;
        return result;
    }

    /// <summary>Resolves prices for one league and asks PoB2 which slots each item fits.</summary>
    internal static async Task<(IReadOnlyList<GearCandidate> Candidates, IReadOnlyList<string> Problems)> ResolveAsync(
        PobGearEvaluator evaluator, IReadOnlyList<GearOffer> offers, IReadOnlyList<SmartTradeRate> rates, string league,
        int activeWeaponSet, DateTimeOffset now, CancellationToken token)
    {
        var inspected = await evaluator.InspectAsync(offers.Select(o => o.Raw).ToArray(), token).ConfigureAwait(false);
        var candidates = new List<GearCandidate>();
        var problems = new List<string>();
        foreach (var (offer, item) in offers.Zip(inspected))
        {
            var name = item.Name ?? offer.Raw.Split('\n').Skip(1).FirstOrDefault() ?? "предмет";
            if (item.Error is not null) { problems.Add($"{name}: PoB2 не распознал предмет."); continue; }
            if (offer.League is not null && !string.Equals(offer.League, league, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name}: предложение из другой лиги ({offer.League}).");
                continue;
            }
            // Only the active weapon set changes the current calculation.
            var slots = item.Slots.Where(slot => !slot.StartsWith("Weapon", StringComparison.Ordinal) ||
                slot.EndsWith(" Swap", StringComparison.Ordinal) == (activeWeaponSet == 2)).ToArray();
            decimal? cost = null;
            if (offer.Price is { } price)
            {
                var value = SmartTradeCurrency.Normalize(price, league, rates, now);
                cost = value.Divine;
                if (cost is null && offer.Ownership != Ownership.Owned) problems.Add($"{name}: {value.Availability}.");
            }
            else if (offer.Ownership != Ownership.Owned) problems.Add($"{name}: цена не указана.");
            candidates.Add(new(offer.Id, name, offer.Raw, [.. slots], cost, offer.Ownership, offer.Source, offer.Price,
                offer.Observed, string.Equals(item.Rarity, "UNIQUE", StringComparison.OrdinalIgnoreCase)));
        }
        return (candidates, problems);
    }
}

/// <summary>Writes an optimized combination into the build as an additional item set.</summary>
internal static class GearItemSets
{
    /// <param name="candidateXml">PoB2 output of the combination, calculated from <paramref name="basis"/>.</param>
    internal static (ImmutableBuild State, string SetId) Add(ImmutableBuild basis, string candidateXml, string title,
        bool activate)
    {
        var root = PobXml.Parse(basis.Xml);
        var items = root.Element("Items");
        if (items is null)
        {
            // A build that never had equipment keeps an empty first set to return to.
            items = new XElement("Items", new XAttribute("activeItemSet", "1"),
                new XElement("ItemSet", new XAttribute("id", "1")));
            root.Add(items);
        }
        var proposed = PobXml.Parse(candidateXml).Element("Items")
            ?? throw new InvalidOperationException("PoB2 не вернул экипировку кандидата.");
        var activeId = (string?)proposed.Attribute("activeItemSet") ?? "1";
        var source = proposed.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == activeId)
            ?? throw new InvalidOperationException("PoB2 не вернул активный набор предметов.");

        int NextId(IEnumerable<XElement> elements) =>
            elements.Select(e => int.TryParse((string?)e.Attribute("id"), out var id) ? id : 0).DefaultIfEmpty().Max() + 1;
        var existing = items.Elements("Item").ToDictionary(e => (string?)e.Attribute("id") ?? "", e => e.Value.Trim());
        var newItemId = NextId(items.Elements("Item"));
        var setId = NextId(items.Elements("ItemSet")).ToString(CultureInfo.InvariantCulture);
        var set = new XElement(source);
        set.SetAttributeValue("id", setId);
        set.SetAttributeValue("title", title);
        foreach (var slot in set.Elements("Slot"))
        {
            var id = (string?)slot.Attribute("itemId");
            var item = proposed.Elements("Item").LastOrDefault(e => (string?)e.Attribute("id") == id);
            if (id is null || item is null || existing.TryGetValue(id, out var same) && same == item.Value.Trim()) continue;
            var copy = new XElement(item);
            var assigned = (newItemId++).ToString(CultureInfo.InvariantCulture);
            copy.SetAttributeValue("id", assigned);
            items.AddFirst(copy);
            slot.SetAttributeValue("itemId", assigned);
        }
        items.Add(set);
        // An implicit first set must stay selected once a second one exists.
        if (items.Attribute("activeItemSet") is null) items.SetAttributeValue("activeItemSet", activeId);
        if (activate) items.SetAttributeValue("activeItemSet", setId);
        return (ImmutableBuild.FromXml(basis.BuildId, basis.Name, PobXml.Write(root)), setId);
    }
}

internal static class GearHistory
{
    internal static string File => Path.Combine(AppPaths.DataDir, "gear-optimizer-history.json");

    internal static List<GearSessionRecord> Read(string file) => SmartTradeJournal.Read<GearSessionRecord>(file).ToList();

    /// <summary>Newest first; the journal keeps the latest 30 sessions.</summary>
    internal static void Save(string file, GearSessionRecord record) =>
        SmartTradeJournal.Write(file, Read(file).Where(r => r.Id != record.Id).Prepend(record));

    internal static void Delete(string file, string id) =>
        SmartTradeJournal.Write(file, Read(file).Where(r => r.Id != id));

    internal static SavedPlan Plan(AlternativePlan plan) => new(plan.Title,
        plan.Result.Combination.Items.Select(pair => new SavedPlanItem(pair.Key, pair.Value.Id, pair.Value.Name,
            pair.Value.Raw, pair.Value.PurchaseCost, pair.Value.Ownership, pair.Value.Source, pair.Value.Price)).ToArray(),
        plan.Result.Cost, plan.Result.Evaluation.Metrics);
}
