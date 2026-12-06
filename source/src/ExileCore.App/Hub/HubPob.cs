using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ExileCore.App.Services;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public sealed class HubPobImportResult
{
    public HubBuild? Build { get; init; }
    public string? Error { get; init; }
    public bool Ok => Build is not null;
}

public static class HubPob
{
    private const int MaxXmlBytes = 8 * 1024 * 1024;
    // Internal class IDs from the pinned PoB2 tree export (0_5).
    private static readonly Dictionary<string, int> ClassIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Witch"] = 1, ["Ranger"] = 2, ["Warrior"] = 6, ["Sorceress"] = 7,
        ["Huntress"] = 8, ["Mercenary"] = 9, ["Monk"] = 10, ["Druid"] = 11
    };
    private static readonly string[] PobSlots =
        ["Weapon 1", "Weapon 2", "Helmet", "Body Armour", "Gloves", "Boots", "Amulet", "Ring 1", "Ring 2",
         "Belt", "Flask 1", "Flask 2", "Charm 1", "Charm 2", "Charm 3", "Weapon 1 Swap", "Weapon 2 Swap"];

    public static HubPobImportResult Import(string text)
    {
        try
        {
            var root = Decode(text);
            if (root is null) return new HubPobImportResult { Error = "Пустой PoB2-код." };
            if (root.Name.LocalName is not ("PathOfBuilding2" or "PathOfBuilding"))
                return new HubPobImportResult { Error = "Это не XML Path of Building." };

            var buildNode = root.Element("Build");
            var build = new HubBuild
            {
                Name = Attr(buildNode, "name") ?? "Импортированный билд",
                ClassName = Attr(buildNode, "className") ?? "",
                Ascendancy = Attr(buildNode, "ascendClassName") ?? "",
                Level = ParseInt(Attr(buildNode, "level")) ?? 1,
                Notes = root.Element("Notes")?.Value?.Trim() ?? "",
                GearVersion = 1
            };
            HubBuildStore.Normalize(build);

            build.PobSourceXml = PobXml.Write(root);
            ReadStats(buildNode, build);
            ReadItems(root, build);
            PobOffence.Load(root, build);
            ReadTree(root, build);
            HubBuildStore.Normalize(build);
            return new HubPobImportResult { Build = build };
        }
        catch (Exception ex)
        {
            return new HubPobImportResult { Error = "Не удалось прочитать PoB2: " + ex.Message };
        }
    }

    private static XElement? Decode(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return null;

        byte[] xml;
        if (text.StartsWith("<", StringComparison.Ordinal))
        {
            xml = Encoding.UTF8.GetBytes(text);
        }
        else
        {
            var packedText = Regex.Replace(text, @"\s+", "");
            if (!Regex.IsMatch(packedText, @"^[A-Za-z0-9_\-+/=]+$"))
                throw new InvalidDataException("Ожидается PoB2-код или XML.");
            packedText = packedText.Replace('-', '+').Replace('_', '/');
            var pad = (4 - packedText.Length % 4) % 4;
            packedText = packedText.PadRight(packedText.Length + pad, '=');
            var packed = Convert.FromBase64String(packedText);
            using var input = new MemoryStream(packed);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length > MaxXmlBytes) throw new InvalidDataException("PoB2-код слишком большой.");
            }
            xml = output.ToArray();
        }

        if (xml.Length > MaxXmlBytes) throw new InvalidDataException("XML слишком большой.");
        using var stream = new MemoryStream(xml);
        return PobXml.Read(stream).Root;
    }

    private static void ReadStats(XElement? buildNode, HubBuild build)
    {
        if (buildNode is null) return;
        foreach (var stat in buildNode.Elements("PlayerStat").Concat(buildNode.Elements("MinionStat")).Take(80))
        {
            var name = Attr(stat, "stat") ?? Attr(stat, "name");
            var value = Attr(stat, "value");
            if (!string.IsNullOrWhiteSpace(name)) build.Stats.Add(new HubStat { Name = name, Value = value ?? "" });
        }
    }

    private static void ReadItems(XElement root, HubBuild build)
    {
        var itemsRoot = root.Element("Items");
        if (itemsRoot is null) return;
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in itemsRoot.Elements("Item"))
        {
            var id = Attr(item, "id");
            if (!string.IsNullOrWhiteSpace(id)) raw[id] = (item.Value ?? "").Trim();
        }

        var sets = itemsRoot.Elements("ItemSet").ToList();
        var active = Attr(itemsRoot, "activeItemSet") ?? "1";
        var set = sets.FirstOrDefault(x => Attr(x, "id") == active) ?? sets.FirstOrDefault();
        if (set is null) return;
        build.ActiveItemSet = Attr(set, "id");

        foreach (var slot in set.Elements("Slot"))
        {
            var itemId = Attr(slot, "itemId") ?? Attr(slot, "item") ?? "";
            if (!raw.TryGetValue(itemId, out var text) || string.IsNullOrWhiteSpace(text)) continue;
            var key = MapSlot(Attr(slot, "name") ?? "");
            if (build.Gear.FirstOrDefault(g => g.Slot == key) is not { } target) continue;
            ReadGearItem(text, target);
        }
        build.ActiveGearSet = string.Equals(Attr(set, "useSecondWeaponSet") ?? Attr(itemsRoot, "useSecondWeaponSet"),
            "true", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
    }

    private static void ReadGearItem(string text, HubGearItem target)
    {
        var lines = text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        var rarityPos = lines.FindIndex(x => x.StartsWith("Rarity:", StringComparison.OrdinalIgnoreCase));
        var rarity = rarityPos >= 0 ? lines[rarityPos].Split(':', 2).Last().Trim().ToUpperInvariant() : "";
        var name = rarityPos >= 0 && rarityPos + 1 < lines.Count ? lines[rarityPos + 1] : (lines.FirstOrDefault() ?? "");
        var baseLine = rarityPos >= 0 && rarity is "RARE" or "UNIQUE" && rarityPos + 2 < lines.Count
            ? lines[rarityPos + 2] : name;
        target.Name = name;
        target.BaseType = baseLine.Contains(':') || baseLine.StartsWith("---", StringComparison.Ordinal) ? "" : baseLine;
        target.Rarity = rarity;
        target.RawText = NormalizeItemText(text);
        target.OriginalText = null;
        target.ItemLevel = ParseItemLevel(lines);
    }

    internal static void UpgradeOffence(HubBuild build)
    {
        if (build.PobSourceXml is not { Length: > 0 } source) return;
        try
        {
            if (Decode(source) is not { } root) return;
            var previous = build.Skills;
            PobOffence.Load(root, build);
            if (build.SkillSets.Count == 0 || previous.Count == 0) return;
            var restored = build.Skills.Where(g => !string.IsNullOrWhiteSpace(g.Gems)).ToList();
            var edits = previous.Where(g => !string.IsNullOrWhiteSpace(g.Gems)).ToList();
            // Legacy saves flattened the active set. Preserve recognizable groups and their metadata.
            for (var index = 0; index < Math.Min(restored.Count, edits.Count); index++)
            {
                restored[index].Label = edits[index].Label == "Группа умений" ? restored[index].Label : edits[index].Label;
                restored[index].Gems = edits[index].Gems;
            }
            build.Skills.AddRange(edits.Skip(restored.Count));
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException)
        { AppPaths.Log("pob2 skill migration: " + ex.Message); }
    }

    internal static IReadOnlyList<(string Id, string Title)> ItemSets(HubBuild build)
    {
        var items = build.PobSourceXml is { } xml ? Decode(xml)?.Element("Items") : null;
        return items?.Elements("ItemSet").Select(e => (Id: Attr(e, "id") ?? "1", Title: Attr(e, "title") ?? "Набор " + Attr(e, "id"))).ToList()
            ?? [("1", "Набор 1")];
    }

    internal static void SwitchItemSet(HubBuild build, string id)
    {
        if (build.ActiveItemSet == id || !ItemSets(build).Any(set => set.Id == id)) return;
        var root = PobXml.Parse(Export(build));
        root.Element("Items")?.SetAttributeValue("activeItemSet", id);
        build.PobSourceXml = PobXml.Write(root);
        build.Gear = GearSlots.All.Select(slot => new HubGearItem { Slot = slot }).ToList();
        ReadItems(root, build);
    }

    internal static void UpgradeGear(HubBuild build)
    {
        build.GearVersion = 1;
        XElement? root = null;
        if (!string.IsNullOrWhiteSpace(build.PobSourceXml))
            try { root = Decode(build.PobSourceXml); }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException)
            {
                AppPaths.Log("equipment migration: " + ex.Message);
            }
        if (root is not null)
        {
            var source = new HubBuild { GearVersion = 1 };
            HubBuildStore.Normalize(source);
            ReadItems(root, source);
            foreach (var item in source.Gear.Where(item => !item.IsEmpty))
                if (!build.Gear.Any(g => g.Slot == item.Slot)) build.Gear.Add(item);
            build.ActiveGearSet = source.ActiveGearSet;
        }
        if (build.PassiveWeaponSet is 1 or 2) build.ActiveGearSet = build.PassiveWeaponSet;
        var legacy = build.Gear.FirstOrDefault(g => g.Slot == "Флакон / чарм");
        if (legacy is null) return;
        if (legacy.IsEmpty || build.Gear.Any(g => g.Slot != legacy.Slot &&
                g.RawText.Length > 0 && g.RawText.Trim() == legacy.RawText.Trim()))
        {
            build.Gear.Remove(legacy);
            return;
        }
        var parsed = ItemParser.Parse(legacy.RawText);
        var slot = EquipmentConsumableSlot(parsed.ItemClass, legacy.BaseType);
        if (slot is null && legacy.Rarity.Equals("MAGIC", StringComparison.OrdinalIgnoreCase) &&
            ItemIconAtlas.Instance.MatchMagicEquipmentBase(legacy.Name) is { } recognisedBase)
        {
            slot = EquipmentConsumableSlot(parsed.ItemClass, recognisedBase);
            if (slot is not null) legacy.BaseType = recognisedBase;
        }
        if (slot is null) return;
        if (build.Gear.FirstOrDefault(g => g.Slot == slot) is { } existing)
        {
            if (!existing.IsEmpty) return;
            build.Gear.Remove(existing);
        }
        legacy.Slot = slot;
    }

    internal static string? EquipmentConsumableSlot(string itemClass, string baseType)
    {
        var category = itemClass + " " + baseType;
        if (category.Contains("Life Flask", StringComparison.OrdinalIgnoreCase)) return "Флакон жизни";
        if (category.Contains("Mana Flask", StringComparison.OrdinalIgnoreCase)) return "Флакон маны";
        if (category.Contains("Charm", StringComparison.OrdinalIgnoreCase)) return "Чарм 1";
        return null;
    }

    private static void ReadTree(XElement root, HubBuild build)
    {
        LoadPassiveSpecs(root.Element("Tree"), build);
        build.PassiveNodes = [.. build.CurrentPassiveSpec.Nodes];
        build.PassiveWeaponSets = new(build.CurrentPassiveSpec.WeaponSets);
        var items = root.Element("Items");
        var activeSet = items?.Elements("ItemSet").FirstOrDefault(s => Attr(s, "id") == Attr(items, "activeItemSet"));
        if ((Attr(activeSet, "useSecondWeaponSet") ?? Attr(items, "useSecondWeaponSet")) == "true")
            build.PassiveWeaponSet = 2;
    }

    internal static void UpgradePassiveSpecs(HubBuild build)
    {
        XElement? tree = null;
        if (build.PobSourceXml is { Length: > 0 } xml)
            try { tree = Decode(xml)?.Element("Tree"); }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException)
            { AppPaths.Log("passive spec migration: " + ex.Message); }
        LoadPassiveSpecs(tree, build);
        build.CapturePassiveSpec();
    }

    private static void LoadPassiveSpecs(XElement? tree, HubBuild build)
    {
        var elements = tree?.Elements("Spec").ToList() ?? [];
        var active = ActiveSpec(tree);
        build.ActivePassiveSpec = active is null ? 0 : elements.IndexOf(active);
        build.PassiveSpecs = [];
        foreach (var element in elements)
        {
            var spec = new HubPassiveSpec
            {
                TreeVersion = Attr(element, "treeVersion") ?? PassiveAttributes.TreeVersion,
                Title = Attr(element, "title"),
                ClassName = ClassIds.FirstOrDefault(pair => pair.Value == ParseInt(Attr(element, "classInternalId"))).Key,
                Ascendancy = Attr(element, "ascendancyInternalId")
            };
            if (element == active)
            {
                spec.ClassName = build.ClassName;
                spec.Ascendancy = build.Ascendancy;
            }
            spec.Nodes = ReadIds(Attr(element, "nodes")).Distinct().ToList();
            for (var mode = 1; mode <= 2; mode++)
                foreach (var id in ReadIds(Attr(element.Element("WeaponSet" + mode), "nodes")))
                    if (spec.Nodes.Contains(id)) spec.WeaponSets[id] = mode;
            var rejected = 0;
            foreach (var item in element.Elements("Overrides").Elements("AttributeOverride"))
                foreach (var (choice, name, _) in PassiveAttributes.Options)
                    foreach (var id in ReadIds(Attr(item, name)))
                        if (PassiveAttributes.For(spec.TreeVersion, id) is not null) spec.Attributes[id] = choice;
                        else rejected++;
            if (rejected != 0) AppPaths.Log($"passive attributes: ignored {rejected} incompatible IDs for {spec.TreeVersion}");
            build.PassiveSpecs.Add(spec);
        }
        if (build.PassiveSpecs.Count == 0) build.PassiveSpecs.Add(new HubPassiveSpec());
    }

    private static IEnumerable<int> ReadIds(string? csv)
    {
        foreach (var value in Regex.Split(csv ?? "", @"[,;\s]+").Take(6000))
            if (int.TryParse(value, out var id) && id > 0) yield return id;
    }

    private static XElement? ActiveSpec(XElement? tree)
    {
        var specs = tree?.Elements("Spec").ToList() ?? [];
        var active = Attr(tree, "activeSpec") ?? "1";
        return specs.FirstOrDefault(x => Attr(x, "id") == active) ??
            (int.TryParse(active, out var index) && index > 0 && index <= specs.Count ? specs[index - 1] : specs.FirstOrDefault());
    }

    public static string Export(HubBuild build)
        => Export(build, null);

    internal static string Export(HubBuild build, HubTreeData? treeData)
    {
        var original = string.IsNullOrWhiteSpace(build.PobSourceXml) ? null : Decode(build.PobSourceXml);
        if (original is not null)
        {
            var header = original.Element("Build") ?? new XElement("Build");
            if (header.Parent is null) original.AddFirst(header);
            var classChanged = Attr(header, "className") != build.ClassName ||
                (Attr(header, "ascendClassName") ?? "") != build.Ascendancy;
            header.SetAttributeValue("name", build.Name);
            header.SetAttributeValue("className", build.ClassName);
            header.SetAttributeValue("ascendClassName", build.Ascendancy);
            header.SetAttributeValue("level", build.Level);
            original.SetElementValue("Notes", build.Notes ?? "");
            WriteGearChanges(original, build);
            PobOffence.Write(original, build);
            WritePassiveSpec(original, build, treeData, classChanged);
            WriteWeaponSelection(original, build.ActiveGearSet);
            return PobXml.Write(original);
        }

        var root = new XElement("PathOfBuilding2",
            new XElement("Build",
                new XAttribute("name", build.Name),
                new XAttribute("targetVersion", "0_1"),
                new XAttribute("className", build.ClassName),
                new XAttribute("ascendClassName", build.Ascendancy),
                new XAttribute("level", build.Level),
                build.Stats.Select(s => new XElement("PlayerStat",
                    new XAttribute("stat", s.Name), new XAttribute("value", s.Value)))),
            new XElement("Notes", build.Notes ?? ""));

        var items = new XElement("Items", new XAttribute("activeItemSet", "1"));
        var set = new XElement("ItemSet", new XAttribute("id", "1"));
        var index = 1;
        foreach (var gear in build.Gear.Where(g => !g.IsEmpty))
        {
            var id = (index++).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var text = string.IsNullOrWhiteSpace(gear.RawText)
                ? $"Rarity: {gear.Rarity}\n{gear.Name}\n{gear.BaseType}"
                : gear.RawText;
            items.Add(new XElement("Item", new XAttribute("id", id), text));
            var slot = Array.IndexOf(GearSlots.All, gear.Slot);
            if (slot >= 0 && slot < PobSlots.Length)
                set.Add(new XElement("Slot", new XAttribute("name", PobSlots[slot]), new XAttribute("itemId", id)));
        }
        items.Add(set);
        root.Add(items);

        PobOffence.Write(root, build);

        WritePassiveSpec(root, build, treeData, true);
        WriteWeaponSelection(root, build.ActiveGearSet);

        return PobXml.Write(root, indent: true);
    }

    private static void WriteGearChanges(XElement root, HubBuild build)
    {
        var items = root.Element("Items");
        if (items is null)
        {
            if (build.Gear.All(g => g.IsEmpty)) return;
            items = new XElement("Items", new XAttribute("activeItemSet", "1"));
            root.Add(items);
        }
        if (build.ActiveItemSet is not null) items.SetAttributeValue("activeItemSet", build.ActiveItemSet);
        var set = items.Elements("ItemSet").FirstOrDefault(e => Attr(e, "id") == Attr(items, "activeItemSet"))
            ?? items.Elements("ItemSet").FirstOrDefault();
        if (set is null)
        {
            set = new XElement("ItemSet", new XAttribute("id", "1"));
            items.Add(set);
        }
        var nextId = items.Elements("Item").Select(e => ParseInt(Attr(e, "id")) ?? 0).DefaultIfEmpty().Max() + 1;
        foreach (var gear in build.Gear)
        {
            var index = Array.IndexOf(GearSlots.All, gear.Slot);
            if (index < 0 || index >= PobSlots.Length) continue;
            var slot = set.Elements("Slot").LastOrDefault(e => MapSlot(Attr(e, "name") ?? "") == gear.Slot);
            var oldId = Attr(slot, "itemId") ?? Attr(slot, "item");
            var old = NormalizeItemText(items.Elements("Item").FirstOrDefault(e => Attr(e, "id") == oldId)?.Value);
            var desired = gear.IsEmpty ? "" : NormalizeItemText(GearText(gear));
            if (string.Equals(old, desired, StringComparison.Ordinal)) continue;
            if (desired.Length == 0)
            {
                slot?.SetAttributeValue("itemId", "0");
                continue;
            }
            slot ??= set.Elements("Slot").FirstOrDefault(e => Attr(e, "name") == PobSlots[index]);
            if (slot is null)
            {
                slot = new XElement("Slot", new XAttribute("name", PobSlots[index]));
                set.Add(slot);
            }
            var id = Attr(items.Elements("Item").FirstOrDefault(e => NormalizeItemText(e.Value) == desired), "id");
            if (id is null)
            {
                id = (nextId++).ToString(System.Globalization.CultureInfo.InvariantCulture);
                items.AddFirst(new XElement("Item", new XAttribute("id", id), desired));
            }
            slot.SetAttributeValue("itemId", id);
        }
    }

    private static void WritePassiveSpec(XElement root, HubBuild build, HubTreeData? treeData, bool classChanged)
    {
        var tree = root.Element("Tree");
        if (tree is null)
        {
            tree = new XElement("Tree", new XAttribute("activeSpec", "1"));
            root.Add(tree);
        }
        var specs = tree.Elements("Spec").ToList();
        XElement? spec = specs.ElementAtOrDefault(build.ActivePassiveSpec);
        if (spec is null)
        {
            spec = new XElement("Spec", new XAttribute("id", "1"), new XAttribute("treeVersion", "0_5"),
                new XAttribute("classId", "0"), new XAttribute("ascendClassId", "0"));
            tree.Add(spec);
            specs.Add(spec);
        }
        tree.SetAttributeValue("activeSpec", specs.IndexOf(spec) + 1);
        if (spec.Attribute("classInternalId") is null && spec.Attribute("classId") is null &&
            ClassIds.TryGetValue(build.ClassName, out var fallbackClassId))
            spec.SetAttributeValue("classInternalId", fallbackClassId);
        if (spec.Attribute("ascendancyInternalId") is null && spec.Attribute("ascendClassId") is null &&
            string.IsNullOrWhiteSpace(build.Ascendancy))
            spec.SetAttributeValue("ascendancyInternalId", "");
        for (var i = 0; i < specs.Count; i++)
        {
            var item = specs[i];
            var state = build.PassiveSpecs.ElementAtOrDefault(i);
            if (state is null && item != spec) continue;
            state ??= new HubPassiveSpec();
            var nodes = item == spec ? build.PassiveNodes : state.Nodes;
            var weapons = item == spec ? build.PassiveWeaponSets : state.WeaponSets;
            if (item.Attribute("nodes") is not null || nodes.Count > 0)
                item.SetAttributeValue("nodes", string.Join(",", nodes));
            item.Elements().Where(e => e.Name.LocalName is "WeaponSet1" or "WeaponSet2").Remove();
            foreach (var set in nodes.Where(weapons.ContainsKey).GroupBy(id => weapons[id]).Where(g => g.Key is 1 or 2))
                item.Add(new XElement("WeaponSet" + set.Key, new XAttribute("nodes", string.Join(",", set))));
            WriteAttributes(item, state);
        }
        if (classChanged && treeData?.Classes.FirstOrDefault(c => string.Equals(c.Name, build.ClassName,
                StringComparison.OrdinalIgnoreCase)) is { } selected)
        {
            var specialization = selected.Ascendancies.FirstOrDefault(a =>
                string.Equals(a.Name, build.Ascendancy, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.Id, build.Ascendancy, StringComparison.OrdinalIgnoreCase));
            if (ClassIds.TryGetValue(selected.Name, out var classId))
                spec.SetAttributeValue("classInternalId", classId);
            spec.SetAttributeValue("ascendancyInternalId", specialization?.Id ?? "");
            spec.SetAttributeValue("ascendClassId", "0");
        }
    }

    private static void WriteAttributes(XElement spec, HubPassiveSpec state)
    {
        if (!PassiveAttributes.SupportsVersion(state.TreeVersion)) return;
        var overrides = spec.Elements("Overrides").FirstOrDefault();
        var attributes = spec.Elements("Overrides").Elements("AttributeOverride").ToArray();
        if (attributes.Length == 0 && state.Attributes.Count == 0) return;
        if (overrides is null)
        {
            overrides = new XElement("Overrides");
            spec.Add(overrides);
        }
        var element = attributes.FirstOrDefault() ?? new XElement("AttributeOverride");
        foreach (var extra in attributes.Skip(1)) extra.Remove();
        if (element.Parent is null) overrides.Add(element);
        foreach (var (choice, name, _) in PassiveAttributes.Options)
            element.SetAttributeValue(name, string.Join(",", state.Attributes
                .Where(pair => pair.Value == choice && PassiveAttributes.For(state.TreeVersion, pair.Key) is not null)
                .Select(pair => pair.Key).Order()));
    }

    private static void WriteWeaponSelection(XElement root, int mode)
    {
        if (mode == 0 || root.Element("Items") is not { } items) return;
        var enabled = mode == 2 ? "true" : "false";
        items.SetAttributeValue("useSecondWeaponSet", enabled);
        items.Elements("ItemSet").FirstOrDefault(s => Attr(s, "id") == Attr(items, "activeItemSet"))
            ?.SetAttributeValue("useSecondWeaponSet", enabled);
    }

    private static int? ParseItemLevel(IEnumerable<string> lines)
    {
        var line = lines.FirstOrDefault(x => x.StartsWith("Item Level:", StringComparison.OrdinalIgnoreCase));
        return line is null ? null : ParseInt(line.Split(':', 2).LastOrDefault());
    }

    internal static string MapSlot(string slot)
    {
        var s = slot.Trim().ToLowerInvariant();
        var index = Array.FindIndex(PobSlots, name => string.Equals(name, s, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) return GearSlots.All[index];
        if (s.Contains("swap") || s.StartsWith("ring") || s.StartsWith("flask") || s.StartsWith("charm")) return "";
        if (s.Trim() == "weapon 2") return "Щит / фокус";
        if (s is "weapon" or "mainhand" or "main hand") return "Оружие";
        if (s.Contains("offhand") || s.Contains("shield") || s.Contains("focus") || s.Contains("quiver")) return "Щит / фокус";
        if (s.Contains("helmet") || s.Contains("helm")) return "Шлем";
        if (s.Contains("body") || s.Contains("chest")) return "Нагрудник";
        if (s.Contains("glove")) return "Перчатки";
        if (s.Contains("boot")) return "Сапоги";
        if (s.Contains("amulet")) return "Амулет";
        if (s.Contains("belt")) return "Пояс";
        return GearSlots.All.Contains(slot) ? slot : "";
    }

    private static string? Attr(XElement? element, string name) =>
        element?.Attribute(name)?.Value;

    private static int? ParseInt(string? value) =>
        int.TryParse(value, out var number) ? number : null;

    private static string NormalizeItemText(string? text) => text?.ReplaceLineEndings("\n").Trim() ?? "";

    private static string GearText(HubGearItem gear) => !string.IsNullOrWhiteSpace(gear.RawText)
        ? gear.RawText : $"Rarity: {gear.Rarity}\n{gear.Name}\n{gear.BaseType}";
}
