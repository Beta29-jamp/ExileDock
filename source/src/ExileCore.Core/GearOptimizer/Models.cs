using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace ExileCore.Core.Gear;

/// <summary>What the optimizer may do with an equipment slot. Keeping the current item is allowed unless noted.</summary>
public enum SlotMode
{
    Optimize,
    Locked,
    /// <summary>The final combination must replace the current item.</summary>
    RequiredReplacement,
    OwnedOnly,
    TradeOnly
}

public enum Ownership { ForSale, Owned, Unavailable, Reserved }

/// <summary>
/// One physical item. <see cref="Id"/> identifies the copy: two identical items owned twice need two ids.
/// <see cref="Cost"/> is the confirmed purchase price in Divine, or null when it is unknown.
/// </summary>
public sealed record GearCandidate(string Id, string Name, string Raw, ImmutableArray<string> Slots, decimal? Cost,
    Ownership Ownership, string Source, SmartTradePrice? Price = null, DateTimeOffset? Observed = null,
    bool Unique = false, CraftEstimate? Craft = null)
{
    public decimal? PurchaseCost => Ownership == Ownership.Owned ? 0m : Cost;

    /// <summary>Game identity of the item. Price, source and ownership do not change calculations.</summary>
    public string ItemKey { get; } = Key(Raw);

    public static string Key(string raw) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join("\n", raw.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("Note:", StringComparison.OrdinalIgnoreCase))))));
}

/// <summary>
/// Reserved for the craft planner (stage 14). A crafted candidate is not a listing: its expected cost and
/// probability are never a guaranteed purchase price, so the current optimizer keeps it out of budget plans.
/// </summary>
public sealed record CraftEstimate(decimal? ExpectedCostDivine, double? SuccessProbability, string? RequiredBase,
    string? PlanReference);

/// <summary>Replacements relative to the baseline. Slots that are not listed keep their current item.</summary>
public sealed class GearCombination
{
    public static readonly GearCombination Baseline = new(ImmutableSortedDictionary.Create<string, GearCandidate>(StringComparer.Ordinal));

    private GearCombination(ImmutableSortedDictionary<string, GearCandidate> items)
    {
        Items = items;
        GameKey = string.Join("|", items.Select(pair => pair.Key + "=" + pair.Value.ItemKey));
        // The physical key separates two copies or two listings of the same game item.
        Identity = string.Join("|", items.Select(pair => pair.Key + "=" + pair.Value.Id));
        Cost = items.Values.All(item => item.PurchaseCost.HasValue)
            ? items.Values.Sum(item => item.PurchaseCost!.Value) : null;
    }

    public ImmutableSortedDictionary<string, GearCandidate> Items { get; }
    public string GameKey { get; }
    public string Identity { get; }
    public decimal? Cost { get; }
    public int Replacements => Items.Count;

    public GearCombination With(string slot, GearCandidate item) => new(Items.SetItem(slot, item));
    public GearCombination Without(string slot) => Items.ContainsKey(slot) ? new(Items.Remove(slot)) : this;

    /// <summary>False when one physical item would be worn twice.</summary>
    public bool CanAdd(string slot, GearCandidate item) =>
        !Items.Any(pair => pair.Key != slot && pair.Value.Id == item.Id);
}

public sealed record GearBudget(decimal Total, decimal Reserve = 0,
    IReadOnlyDictionary<string, decimal>? SlotCaps = null)
{
    public decimal Available => Total - Reserve;

    public void Validate()
    {
        if (Total < 0 || Reserve < 0 || Reserve > Total)
            throw new ArgumentException("Бюджет и резерв должны быть неотрицательными, резерв — не больше бюджета.");
        if (SlotCaps?.Values.Any(cap => cap < 0) == true)
            throw new ArgumentException("Лимит слота не может быть отрицательным.");
    }

    public bool Allows(string slot, GearCandidate item) =>
        item.PurchaseCost is decimal cost && cost >= 0 && cost <= Available &&
        (SlotCaps is null || !SlotCaps.TryGetValue(slot, out var cap) || cost <= cap);

    public bool Allows(GearCombination combination) =>
        combination.Cost is decimal total && total <= Available &&
        combination.Items.All(pair => Allows(pair.Key, pair.Value));
}

/// <summary>Result of one full recalculation of a combination. Missing metrics stay absent.</summary>
public sealed record GearEvaluation(IReadOnlyDictionary<string, double> Metrics, IReadOnlyList<string> Blocking,
    string? SkillId, string? Error = null, IReadOnlyList<string>? ClearedSlots = null, bool Permanent = false)
{
    /// <summary>The engine rejected the pairing. The answer will not change, so it can be cached.</summary>
    public static GearEvaluation Incompatible(string reason) =>
        new(ImmutableDictionary<string, double>.Empty, [], null, "Несовместимая экипировка: " + reason, Permanent: true);

    public double? Metric(string key) => Metrics.TryGetValue(key, out var value) && double.IsFinite(value) ? value : null;

    public static GearEvaluation Failed(string error) =>
        new(ImmutableDictionary<string, double>.Empty, [], null, error);
}

/// <summary>Calculates a complete combination. Implementations must not derive it from single item deltas.</summary>
public interface IGearEvaluator
{
    Task<GearEvaluation> EvaluateAsync(GearCombination combination, CancellationToken token);
}
