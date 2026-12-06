using System.Windows;

namespace ExileCore.App.Hub;

internal sealed record EquipmentSlotLayout(string Slot, string Label, Rect Bounds, string? SwapSlot = null);

internal static class EquipmentLayout
{
    internal const double Width = 820;
    internal const double Height = 640;
    internal const double ItemPadding = 7;
    internal static readonly Rect Background = new(6, 6, 808, 628);
    internal static readonly (int Set, Rect Bounds)[] WeaponTabs =
    [
        (1, new(83, 16, 32, 23)), (2, new(119, 16, 32, 23)),
        (1, new(673, 16, 32, 23)), (2, new(709, 16, 32, 23))
    ];

    internal static readonly EquipmentSlotLayout[] Slots =
    [
        new("Оружие", "Основная рука", new(83, 41, 140, 270), "Оружие II"),
        new("Щит / фокус", "Вторая рука", new(605, 41, 140, 270), "Щит / фокус II"),
        new("Шлем", "Шлем", new(345, 27, 140, 140)),
        new("Нагрудник", "Нагрудник", new(345, 176, 140, 207)),
        new("Кольцо 1", "Кольцо 1", new(249, 241, 70, 70)),
        new("Амулет", "Амулет", new(510, 160, 70, 70)),
        new("Кольцо 2", "Кольцо 2", new(510, 241, 70, 70)),
        new("Перчатки", "Перчатки", new(182, 325, 140, 140)),
        new("Сапоги", "Сапоги", new(510, 325, 140, 140)),
        new("Пояс", "Пояс", new(345, 393, 140, 70)),
        new("Флакон жизни", "Флакон жизни", new(210, 478, 70, 140)),
        new("Флакон маны", "Флакон маны", new(550, 478, 70, 140)),
        new("Чарм 1", "Оберег 1", new(310, 510, 70, 70)),
        new("Чарм 2", "Оберег 2", new(380, 510, 70, 70)),
        new("Чарм 3", "Оберег 3", new(450, 510, 70, 70))
    ];
}
