using System.Globalization;
using ExileCore.App.Theme;
using System.Xml.Linq;
using ExileCore.Core;

namespace ExileCore.App.Hub;

internal sealed record SmartTradeEvaluation(SmartTradeListing Listing, OptimizerComparison Comparison,
    SmartTradeValue? Value, IReadOnlyList<string> Reasons)
{
    internal double? Before(string key) => OptimizerMetric.Get(Comparison.A.Outputs, key);
    internal double? After(string key) => OptimizerMetric.Get(Comparison.B.Outputs, key);
    internal double? Delta(string key) => After(key) - Before(key);
    internal double? Percent(string key) => Before(key) is double old && old != 0 ? Delta(key) / Math.Abs(old) * 100 : null;
    internal double? PerDivine(string key) => Value?.Divine is decimal cost && cost > 0 ? Delta(key) / (double)cost : null;
    internal bool Eligible => Comparison.CanApply && Reasons.Count == 0;
    public string Name => Listing.Name;
    public string BaseType => Listing.BaseType;
    public System.Windows.Media.Imaging.BitmapSource? Icon => EquipmentView.ResolveThumbnail(
        new HubGearItem { Name = Listing.Name, BaseType = Listing.BaseType });
    public string Price => Listing.Price is not { } price ? "Цена неизвестна"
        : Services.GameDisplay.Active ? Services.GameDisplay.Price((double)price.Amount, price.Currency) : $"{price.Amount:G} {price.Currency}";
    public string DamageChange => "DPS " + Signed(Percent("CombinedDPS"));
    public string DefenceChange => "EHP " + Signed(Percent("TotalEHP"));
    public string DamageColor => ColorFor(Delta("CombinedDPS"));
    public string DefenceColor => ColorFor(Delta("TotalEHP"));
    private static string ColorFor(double? delta) => delta is > 0 ? Palette.Success : delta is < 0 ? Palette.Danger : Palette.TextSecondary;
    public string Efficiency => PerDivine("CombinedDPS") is double d ? $"{d:+0.##;-0.##;0} DPS за 1 бож. сф." : "DPS за 1 бож. сф. —";
    public string Status => Eligible ? "" : string.Join(" · ", Reasons.Concat(Comparison.Violations).Distinct());
    internal static string Signed(double? value) => value is double v ? $"{v:+0.##;-0.##;0}%" : "—";
}

internal sealed class SmartTradeAnalysis(BuildComparisonService comparison)
{
    internal async Task<SmartTradeEvaluation> EvaluateAsync(ImmutableBuild build, SmartTradeRequest query,
        SmartTradeListing item, IEnumerable<SmartTradeRate> rates, CancellationToken token)
    {
        var result = await comparison.CompareAsync(build, build, new("", "item", Slot: query.Slot, Item: item.Raw),
            item.Name, new OptimizationProfile(Target: query.Objective), true, true, token).ConfigureAwait(false);
        return Constrain(query, item, result, rates);
    }

    internal static SmartTradeEvaluation Constrain(SmartTradeRequest query, SmartTradeListing item,
        OptimizerComparison comparison, IEnumerable<SmartTradeRate> rates)
    {
        var value = item.Price is { } price ? SmartTradeCurrency.Normalize(price, query.League, rates, DateTimeOffset.UtcNow) : null;
        var reasons = new List<string>();
        if (!comparison.CanApply) reasons.Add("PoB2 отклонил применение");
        if (query.Slot.StartsWith("Weapon ", StringComparison.Ordinal) &&
            (query.Slot.EndsWith(" Swap", StringComparison.Ordinal) ? 2 : 1) != comparison.A.Weapon)
            reasons.Add("Переключите активный комплект оружия для оценки этого слота");
        if (query.MaxDivine is decimal maximum && (value?.Divine is not decimal cost || cost > maximum))
            reasons.Add(value?.Divine is null ? "Бюджет не проверен: нет цены в божественных сферах" : "Дороже бюджета");
        if (!string.IsNullOrWhiteSpace(query.BaseType) &&
            !string.Equals(query.BaseType, item.BaseType, StringComparison.OrdinalIgnoreCase))
            reasons.Add("Другая база");
        var parsed = ItemParser.Parse(item.Raw);
        if (!string.IsNullOrWhiteSpace(query.Rarity) && !string.Equals(query.Rarity, parsed.Rarity.ToString(), StringComparison.OrdinalIgnoreCase))
            reasons.Add("Другая редкость");
        if (query.ItemLevel is int requiredLevel && (parsed.ItemLevel is not int actualLevel || actualLevel < requiredLevel))
            reasons.Add("Уровень предмета не подтверждён");
        var evaluation = new SmartTradeEvaluation(item, comparison, value, reasons);
        if (query.KeepEhp && !(evaluation.Delta("TotalEHP") >= 0)) reasons.Add("EHP снижается или недоступен");
        if (query.MinResistance is double floor && new[] { "FireResist", "ColdResist", "LightningResist" }
                .Any(stat => !(evaluation.After(stat) >= floor)))
            reasons.Add($"Сопротивление стихиям ниже {floor}% или неизвестно");
        if (query.Limits is { } limits)
        {
            foreach (var (key, min, label) in new[] { ("TotalEHP", limits.Ehp, "EHP"),
                ("Life", limits.Life, "здоровье"), ("EnergyShield", limits.EnergyShield, "энергетический щит"),
                ("ChaosResist", limits.ChaosResist, "сопротивление хаосу") })
                if (min is double target && !(evaluation.After(key) >= target))
                    reasons.Add($"{label}: минимум {target} не достигнут");
        }
        if (query.Mode == TradeSearchMode.Upgrade && !(evaluation.Delta(query.Objective) > 0))
            reasons.Add("Целевой показатель не вырос");
        return evaluation;
    }

    internal static string? EquippedBase(ImmutableBuild build, string slot)
    {
        var items = PobXml.Parse(build.Xml).Element("Items");
        var active = (string?)items?.Attribute("activeItemSet");
        var set = items?.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == active)
            ?? items?.Element("ItemSet");
        var itemId = (string?)set?.Elements("Slot").FirstOrDefault(s => (string?)s.Attribute("name") == slot)?.Attribute("itemId");
        var raw = items?.Elements("Item").FirstOrDefault(i => (string?)i.Attribute("id") == itemId)?.Value;
        return raw is null ? null : ClipboardSmartTradeProvider.ParseItem(raw).BaseType;
    }

    internal async Task<IReadOnlyList<TradeFilterHint>> SuggestAsync(ImmutableBuild basis, SmartTradeRequest search, CancellationToken ct)
    {
        var original = (await comparison.RunAsync(new(basis.Xml), true, ct).ConfigureAwait(false)).Result;
        var initial = OptimizerMetric.Get(original.Outputs, search.Objective);
        if (initial is null) return [];
        var probes = search.Slot.StartsWith("Ring", StringComparison.Ordinal) || search.Slot is "Amulet" or "Belt"
            ? new[] { "+30 to maximum Life", "+20% to Fire Resistance", "+20% to Cold Resistance",
                "+20% to Lightning Resistance", "+20% to Chaos Resistance", "+15 to Strength", "+15 to Dexterity", "+15 to Intelligence", "10% increased Cast Speed", "10% increased Attack Speed", "Adds 5 to 10 Lightning Damage to Attacks" }
            : new[] { "+30 to maximum Life", "+20% to Fire Resistance", "+20% to Cold Resistance", "+20% to Lightning Resistance" };
        var results = new List<(string Mod, double Value)>();
        foreach (var probe in probes)
        {
            ct.ThrowIfCancellationRequested();
            var test = WithProbe(basis, probe);
            var native = (await comparison.RunAsync(new(test), true, ct).ConfigureAwait(false)).Result;
            if (OptimizerMetric.Get(native.Outputs, search.Objective) is double candidate && double.IsFinite(candidate))
                results.Add((probe, candidate - initial.Value));
        }
        return results.Where(x => x.Value > 0).OrderByDescending(x => x.Value).Take(4)
            .Select(x => new TradeFilterHint(x.Mod, null,
                string.Format(CultureInfo.CurrentCulture, "PoB2: +{0:0.####} {1}; выбрать фильтр вручную", x.Value, search.Objective)))
            .ToArray();
    }

    private static string WithProbe(ImmutableBuild basis, string modifier)
    {
        var root = PobXml.Parse(basis.Xml);
        var config = root.Element("Config");
        if (config is null) { config = new XElement("Config"); root.Add(config); }
        var active = (string?)config.Attribute("activeConfigSet");
        var target = config.Elements("ConfigSet").FirstOrDefault(s => (string?)s.Attribute("id") == active)
            ?? config.Element("ConfigSet") ?? config;
        var input = target.Elements("Input").LastOrDefault(i => (string?)i.Attribute("name") == "customMods");
        if (input is null) { input = new XElement("Input", new XAttribute("name", "customMods")); target.Add(input); }
        var current = (string?)input.Attribute("string");
        input.SetAttributeValue("string", string.IsNullOrWhiteSpace(current) ? modifier : current + "\n" + modifier);
        return PobXml.Write(root);
    }
}
