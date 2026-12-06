using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ExileCore.Core;
using Application = System.Windows.Application;

namespace ExileCore.App.Services;

public sealed class ItemIconAtlas
{
    private readonly BitmapSource? _atlas;
    private readonly int _cell;
    private readonly int _columns;
    private readonly Dictionary<string, IconInfo> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BitmapSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    // Item parsing runs on background threads too (Smart Trade and gear evaluations).
    private readonly ConcurrentDictionary<string, string?> _equipmentBases = new(StringComparer.OrdinalIgnoreCase);

    public static ItemIconAtlas Instance { get; } = new();

    private ItemIconAtlas()
    {
        try
        {
            using var png = Application.GetResourceStream(new Uri("pack://application:,,,/ExileDock;component/Assets/item-icons.png"))?.Stream;
            if (png is null) return;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = png;
            image.EndInit();
            image.Freeze();
            _atlas = image;

            using var jsonStream = Application.GetResourceStream(new Uri("pack://application:,,,/ExileDock;component/Assets/item-icons.json"))?.Stream;
            if (jsonStream is null) return;
            using var doc = JsonDocument.Parse(jsonStream);
            var root = doc.RootElement;
            _cell = root.GetProperty("cell").GetInt32();
            _columns = root.GetProperty("columns").GetInt32();
            foreach (var prop in root.GetProperty("items").EnumerateObject())
            {
                var item = prop.Value;
                _items[prop.Name] = new IconInfo
                {
                    Index = item.GetProperty("index").GetInt32(),
                    Name = item.GetProperty("name").GetString() ?? prop.Name,
                    Page = item.GetProperty("page").GetString() ?? ""
                };
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log("icon atlas: " + ex);
        }
    }

    public bool IsReady => _atlas is not null && _items.Count > 0;
    public int Count => _items.Count;

    public BitmapSource? Get(string? itemName)
    {
        if (_atlas is null || string.IsNullOrWhiteSpace(itemName)) return null;
        var key = Normalize(itemName);
        if (_cache.TryGetValue(key, out var cached)) return cached;

        BitmapSource? result = null;
        if (_items.TryGetValue(key, out var info))
            result = Crop(info.Index);

        if (result is null)
        {
            foreach (var prefix in new[] { "runeforged ", "expert ", "advanced " })
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (_items.TryGetValue(key[prefix.Length..], out info))
                {
                    result = Crop(info.Index);
                    break;
                }
            }
        }

        _cache[key] = result;
        return result;
    }

    public string? GetPage(string? itemName)
    {
        if (string.IsNullOrWhiteSpace(itemName)) return null;
        return _items.TryGetValue(Normalize(itemName), out var info) ? info.Page : null;
    }

    internal string? MatchMagicEquipmentBase(string itemName)
    {
        return _equipmentBases.GetOrAdd(Normalize(itemName), key =>
        {
            var name = " " + key + " ";
            return _items.Where(pair => EquipmentPages.Contains(pair.Value.Page) &&
                    name.Contains(" " + pair.Key + " ", StringComparison.Ordinal))
                .OrderByDescending(pair => pair.Key.Length).Select(pair => pair.Value.Name).FirstOrDefault();
        });
    }

    private static readonly HashSet<string> EquipmentPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bows", "Claws", "Daggers", "Wands", "One_Hand_Swords", "One_Hand_Axes", "One_Hand_Maces", "Sceptres",
        "Spears", "Flails", "Staves", "Two_Hand_Swords", "Two_Hand_Axes", "Two_Hand_Maces", "Quarterstaves",
        "Crossbows", "Traps", "Talismans", "Quivers", "Shields", "Bucklers", "Foci", "Gloves", "Boots",
        "Body_Armours", "Helmets", "Amulets", "Rings", "Belts", "Life_Flasks", "Mana_Flasks", "Charms"
    };

    private BitmapSource? Crop(int index)
    {
        if (_atlas is null) return null;
        var x = (index % _columns) * _cell;
        var y = (index / _columns) * _cell;
        if (x + _cell > _atlas.PixelWidth || y + _cell > _atlas.PixelHeight) return null;
        var cropped = new CroppedBitmap(_atlas, new Int32Rect(x, y, _cell, _cell));
        cropped.Freeze();
        return cropped;
    }

    private static string Normalize(string name) =>
        name.Trim().Replace('’', '\'').ToLowerInvariant();

    public static string ClassDisplayName(string? page) => page switch
    {
        "Bows" => "Луки",
        "Claws" => "Когти",
        "Daggers" => "Кинжалы",
        "Wands" => "Жезлы",
        "One_Hand_Swords" => "Одноручные мечи",
        "One_Hand_Axes" => "Одноручные топоры",
        "One_Hand_Maces" => "Одноручные булавы",
        "Sceptres" => "Скипетры",
        "Spears" => "Копья",
        "Flails" => "Цепы",
        "Staves" => "Посохи",
        "Two_Hand_Swords" => "Двуручные мечи",
        "Two_Hand_Axes" => "Двуручные топоры",
        "Two_Hand_Maces" => "Двуручные булавы",
        "Quarterstaves" => "Боевые посохи",
        "Crossbows" => "Арбалеты",
        "Traps" => "Ловушки",
        "Talismans" => "Талисманы",
        "Quivers" => "Колчаны",
        "Shields" => "Щиты",
        "Bucklers" => "Баклеры",
        "Foci" => "Фокусы",
        "Gloves" => "Перчатки",
        "Boots" => "Сапоги",
        "Body_Armours" => "Нагрудники",
        "Helmets" => "Шлемы",
        "Amulets" => "Амулеты",
        "Rings" => "Кольца",
        "Belts" => "Пояса",
        "Life_Flasks" => "Фляги жизни",
        "Mana_Flasks" => "Фляги маны",
        "Charms" => "Обереги",
        "Flasks" => "Фляги",
        "Stackable_Currency" => "Валюта",
        "Omen" => "Знамения",
        "Incubators" => "Инкубаторы",
        "Liquid_Emotions" => "Делириум",
        "Essence" => "Сущности",
        "Splinter" => "Осколки",
        "Catalysts" => "Катализаторы",
        "Waystones" => "Камни пути",
        "Map_Fragments" => "Фрагменты",
        "Inscribed_Ultimatum" => "Ультиматумы",
        "Tablet" => "Таблички",
        "Trial_Coins" => "Монеты испытаний",
        "Pinnacle_Keys" => "Ключи пиков",
        "Jewels" => "Самоцветы",
        "Vault_Keys" => "Ключи хранилищ",
        "Relics" => "Реликвии",
        "Runes" => "Руны",
        "Soul_Core" => "Ядра душ",
        "Augment" => "Усиления",
        "Breachstone" => "Разлом",
        "Expedition_Logbook" => "Экспедиция",
        "weapon" => "Оружие",
        "armour" => "Броня",
        "accessory" => "Аксессуары",
        "currency" => "Валюта",
        "flask" => "Фляги",
        "map" => "Карты",
        "jewel" => "Самоцветы",
        "sanctum" => "Санктум",
        "gem" => "Камни",
        "wombgift" => "Wombgift",
        _ => string.IsNullOrWhiteSpace(page) ? "Разное" : page.Replace('_', ' ')
    };

    private sealed class IconInfo
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public string Page { get; init; } = "";
    }
}
