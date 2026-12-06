using System.Globalization;
using System.Xml.Linq;

namespace ExileCore.App.Hub;

internal static class PobOffence
{
    internal static void Load(XElement root, HubBuild build)
    {
        build.CombatConfigXml = root.Element("Config")?.ToString(SaveOptions.DisableFormatting);
        var skills = root.Element("Skills");
        if (skills is null) return;
        var sets = skills.Elements("SkillSet").ToList();
        if (sets.Count == 0) sets.Add(skills);
        foreach (var element in sets)
        {
            var set = new HubSkillSet { Id = Number(element, "id", 1), Title = (string?)element.Attribute("title") };
            foreach (var group in element.Elements("Skill"))
                set.Groups.Add(new HubSkillGroup
                {
                    Label = (string?)group.Attribute("label") ?? "",
                    Gems = string.Join(", ", group.Elements("Gem").Select(GemName)),
                    SourceXml = group.ToString(SaveOptions.DisableFormatting)
                });
            build.SkillSets.Add(set);
        }
        var active = build.SkillSets.Find(s => s.Id == Number(skills, "activeSkillSet", 1)) ?? build.SkillSets[0];
        var header = root.Element("Build");
        var groupIndex = Number(header, "mainSkillIndex", Number(header, "mainSocketGroup", 1));
        active.MainGroupId = active.Groups.ElementAtOrDefault(groupIndex - 1)?.Id;
        build.ActiveSkillSet = active.Id;
        build.Skills = active.Groups;
    }

    internal static HubSkillSet Current(HubBuild build)
    {
        if (build.SkillSets.Find(s => s.Id == build.ActiveSkillSet) is { } active) return active;
        active = new HubSkillSet { Id = build.ActiveSkillSet };
        build.SkillSets.Add(active);
        return active;
    }

    internal static void Switch(HubBuild build, int id)
    {
        if (id == build.ActiveSkillSet || build.SkillSets.Find(s => s.Id == id) is not { } target) return;
        Current(build).Groups = build.Skills;
        build.ActiveSkillSet = id;
        build.Skills = target.Groups;
    }

    internal static XElement Group(HubSkillGroup group)
    {
        var element = group.SourceXml is { } xml ? XElement.Parse(xml) : new XElement("Skill", new XAttribute("enabled", true));
        var previous = element.Elements("Gem").ToList();
        var names = group.Gems.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!string.Equals(group.Gems, string.Join(", ", previous.Select(GemName)), StringComparison.Ordinal))
        {
            element.Elements("Gem").Remove();
            foreach (var name in names)
            {
                var match = previous.FindIndex(g => GemName(g) == name);
                if (match >= 0)
                {
                    element.Add(previous[match]);
                    previous.RemoveAt(match);
                }
                else element.Add(new XElement("Gem", new XAttribute("nameSpec", name), new XAttribute("enabled", true),
                    new XAttribute("level", 1), new XAttribute("quality", 0)));
            }
        }
        if (!string.IsNullOrWhiteSpace(group.Label) || element.Attribute("label") is not null)
            element.SetAttributeValue("label", group.Label);
        return element;
    }

    internal static string GemName(XElement gem) =>
        (string?)gem.Attribute("nameSpec") ?? (string?)gem.Attribute("gemId") ?? (string?)gem.Attribute("skillId") ?? "";

    internal static void UpdateGroup(HubSkillGroup group, XElement xml)
    {
        group.SourceXml = xml.ToString(SaveOptions.DisableFormatting);
        group.Gems = string.Join(", ", xml.Elements("Gem").Select(GemName));
    }

    internal static int Number(XElement? element, string key, int fallback)
        => int.TryParse((string?)element?.Attribute(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : fallback;

    internal static void Write(XElement root, HubBuild build)
    {
        if (build.CombatConfigXml is { } config)
        {
            var replacement = PobXml.Parse(config);
            if (root.Element("Config") is { } existing) existing.ReplaceWith(replacement);
            else root.Add(replacement);
        }
        var skills = root.Element("Skills") ?? new XElement("Skills");
        if (skills.Parent is null) root.Add(skills);
        skills.Elements("Skill").Remove();
        var active = build.SkillSets.Find(set => set.Id == build.ActiveSkillSet);
        var header = root.Element("Build")!;
        header.Attribute("mainSkillIndex")?.Remove();
        foreach (var set in build.SkillSets.Count == 0 ? [new HubSkillSet { Id = build.ActiveSkillSet }] : build.SkillSets)
        {
            var target = skills.Elements("SkillSet").FirstOrDefault(s => Number(s, "id", -1) == set.Id)
                ?? new XElement("SkillSet", new XAttribute("id", set.Id));
            if (target.Parent is null) skills.Add(target);
            if (set.Title is not null) target.SetAttributeValue("title", set.Title);
            target.Elements("Skill").Remove();
            var groups = (set.Id == build.ActiveSkillSet ? build.Skills : set.Groups)
                .Where(g => g.SourceXml is not null || !string.IsNullOrWhiteSpace(g.Gems)).ToList();
            target.Add(groups.Select(Group));
            if (set.Id != build.ActiveSkillSet) continue;
            var index = groups.FindIndex(g => g.Id == active?.MainGroupId);
            if (index < 0)
                index = groups.Select(Group).ToList().FindIndex(g =>
                    (string?)g.Attribute("enabled") == "true" || (string?)g.Attribute("active") == "true");
            header.SetAttributeValue("mainSocketGroup", Math.Max(index + 1, 1));
        }
        skills.SetAttributeValue("activeSkillSet", build.ActiveSkillSet);
    }
}
