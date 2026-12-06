namespace ExileCore.Core.SmartPrice;

public enum PriceCategoryKind
{
    Unknown, AttackWeapon, CasterWeapon, Body, Helmet, Gloves, Boots, Shield, Focus, Quiver, Ring, Amulet, Belt, Jewel, Flask, Charm,
    Waystone, Tablet, Gem, Currency
}

public sealed record PriceCategory(PriceCategoryKind Kind, string Label, string? TradeCategory)
{
    public bool IsWeapon => Kind is PriceCategoryKind.AttackWeapon or PriceCategoryKind.CasterWeapon;
    public bool IsArmour => Kind is PriceCategoryKind.Body or PriceCategoryKind.Helmet or PriceCategoryKind.Gloves or PriceCategoryKind.Boots
        or PriceCategoryKind.Shield or PriceCategoryKind.Focus;
    public bool IsJewellery => Kind is PriceCategoryKind.Ring or PriceCategoryKind.Amulet or PriceCategoryKind.Belt;
}

/// <summary>Maps the item class line (English or Russian client) to a price category and the trade site's category option.</summary>
public static class ItemCategories
{
    // (English class, Russian stem, kind, trade category option from the trade filters catalogue)
    private static readonly (string En, string Ru, PriceCategoryKind Kind, string Label, string? Trade)[] Table =
    [
        ("Body Armours", "нательн", PriceCategoryKind.Body, "Нательный доспех", "armour.chest"),
        ("Helmets", "шлем", PriceCategoryKind.Helmet, "Шлем", "armour.helmet"),
        ("Gloves", "перчат", PriceCategoryKind.Gloves, "Перчатки", "armour.gloves"),
        ("Boots", "обув", PriceCategoryKind.Boots, "Обувь", "armour.boots"),
        ("Boots", "сапог", PriceCategoryKind.Boots, "Обувь", "armour.boots"),
        ("Shields", "щит", PriceCategoryKind.Shield, "Щит", "armour.shield"),
        ("Bucklers", "баклер", PriceCategoryKind.Shield, "Баклер", "armour.buckler"),
        ("Foci", "фокус", PriceCategoryKind.Focus, "Фокус", "armour.focus"),
        ("Quivers", "колчан", PriceCategoryKind.Quiver, "Колчан", "armour.quiver"),
        ("Rings", "кольц", PriceCategoryKind.Ring, "Кольцо", "accessory.ring"),
        ("Amulets", "амулет", PriceCategoryKind.Amulet, "Амулет", "accessory.amulet"),
        ("Belts", "пояс", PriceCategoryKind.Belt, "Пояс", "accessory.belt"),
        ("Jewels", "самоцвет", PriceCategoryKind.Jewel, "Самоцвет", "jewel"),
        ("Charms", "талисман", PriceCategoryKind.Charm, "Амулет-оберег", "flask.charm"),
        ("Life Flasks", "флакон", PriceCategoryKind.Flask, "Флакон", "flask.life"),
        ("Mana Flasks", "флакон маны", PriceCategoryKind.Flask, "Флакон", "flask.mana"),
        ("Waystones", "путев", PriceCategoryKind.Waystone, "Путевой камень", "map.waystone"),
        ("Tablet", "табличк", PriceCategoryKind.Tablet, "Табличка", "map.tablet"),
        ("Wands", "жезл", PriceCategoryKind.CasterWeapon, "Жезл", "weapon.wand"),
        ("Staves", "посох", PriceCategoryKind.CasterWeapon, "Посох", "weapon.staff"),
        ("Sceptres", "скипетр", PriceCategoryKind.CasterWeapon, "Скипетр", "weapon.sceptre"),
        ("Quarterstaves", "боев", PriceCategoryKind.AttackWeapon, "Боевой посох", "weapon.warstaff"),
        ("Bows", "лук", PriceCategoryKind.AttackWeapon, "Лук", "weapon.bow"),
        ("Crossbows", "арбалет", PriceCategoryKind.AttackWeapon, "Арбалет", "weapon.crossbow"),
        ("Spears", "копь", PriceCategoryKind.AttackWeapon, "Копьё", "weapon.spear"),
        ("Flails", "цеп", PriceCategoryKind.AttackWeapon, "Цеп", "weapon.flail"),
        ("Talismans", "талисм", PriceCategoryKind.AttackWeapon, "Талисман", "weapon.talisman"),
        ("One Hand Maces", "одноручн", PriceCategoryKind.AttackWeapon, "Одноручная булава", "weapon.onemace"),
        ("Two Hand Maces", "двуручн", PriceCategoryKind.AttackWeapon, "Двуручная булава", "weapon.twomace"),
        ("Claws", "когт", PriceCategoryKind.AttackWeapon, "Когти", "weapon.claw"),
        ("Daggers", "кинжал", PriceCategoryKind.AttackWeapon, "Кинжал", "weapon.dagger"),
        ("One Hand Swords", "меч", PriceCategoryKind.AttackWeapon, "Меч", "weapon.onesword"),
        ("Two Hand Swords", "меч", PriceCategoryKind.AttackWeapon, "Двуручный меч", "weapon.twosword"),
        ("One Hand Axes", "топор", PriceCategoryKind.AttackWeapon, "Топор", "weapon.oneaxe"),
        ("Two Hand Axes", "топор", PriceCategoryKind.AttackWeapon, "Двуручный топор", "weapon.twoaxe"),
        ("Skill Gems", "камни умени", PriceCategoryKind.Gem, "Камень умения", null),
        ("Support Gems", "камни поддерж", PriceCategoryKind.Gem, "Камень поддержки", null),
        ("Stackable Currency", "валют", PriceCategoryKind.Currency, "Валюта", null)
    ];

    public static PriceCategory Unknown { get; } = new(PriceCategoryKind.Unknown, "Предмет", null);

    public static PriceCategory Of(PriceItem item) => Of(item.ItemClass, item.Rarity, item.Weapon is not null);

    public static PriceCategory Of(string itemClass, ItemRarity rarity = ItemRarity.Other, bool hasWeaponStats = false)
    {
        var cls = itemClass.Trim();
        if (cls.Length > 0)
        {
            var exact = Table.FirstOrDefault(t => t.En.Equals(cls, StringComparison.OrdinalIgnoreCase));
            if (exact.En is not null) return new PriceCategory(exact.Kind, exact.Label, exact.Trade);
            var lower = cls.ToLowerInvariant();
            // Russian classes: match the more specific stems first ("двуручный меч" before "меч").
            foreach (var row in Table.Where(t => lower.Contains(t.Ru)).OrderByDescending(t => t.Ru.Length))
            {
                if (row.Ru == "меч" && lower.Contains("двуручн")) return new PriceCategory(PriceCategoryKind.AttackWeapon, "Двуручный меч", "weapon.twosword");
                if (row.Ru == "топор" && lower.Contains("двуручн")) return new PriceCategory(PriceCategoryKind.AttackWeapon, "Двуручный топор", "weapon.twoaxe");
                if (row.Ru is "одноручн" or "двуручн" && !lower.Contains("булав")) continue;
                return new PriceCategory(row.Kind, row.Label, row.Trade);
            }
        }
        if (rarity == ItemRarity.Gem) return new PriceCategory(PriceCategoryKind.Gem, "Камень", null);
        if (rarity == ItemRarity.Currency) return new PriceCategory(PriceCategoryKind.Currency, "Валюта", null);
        if (hasWeaponStats) return new PriceCategory(PriceCategoryKind.AttackWeapon, "Оружие", null);
        return Unknown;
    }
}
