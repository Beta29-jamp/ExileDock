using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace ExileCore.App.Hub;

internal sealed record CalcsResult(string? Error, string Runtime, string Commit, string Lua, string Mode, int Group, int SkillSet,
    int WeaponSet, int ConfigSet, int EnemyLevel, int? StatSet, int? Part, int? Stage, Dictionary<string, JsonElement> Config,
    List<string> Warnings, List<PobGroup> Groups, List<CalcsActor> Actors, List<CalcsSkillSet> SkillSets,
    List<string> MinionSkills, int? MinionSkill, JsonElement FullDps, JsonElement FullDotDps,
    List<Dictionary<string, JsonElement>> FullDpsSkills, double ProjectionMs);
internal sealed record CalcsSkillSet(int Id, string? Name);
internal sealed record CalcsActor(string Actor, string? Skill, Dictionary<string, JsonElement> Outputs,
    List<CalcsSection> Sections, Dictionary<string, List<CalcsDetail>> Details, string? Trigger, string? Warning);
internal sealed record CalcsSection(string Id, string Title, int Group, int Applicable, int Defined, List<CalcsSubsection> Subsections);
internal sealed record CalcsSubsection(string Id, string Title, string? Extra, List<CalcsRow> Rows);
internal sealed record CalcsRow(string? Label, List<CalcsCell> Cells);
internal sealed record CalcsCell(string Id, int Column, string? Caption, List<string> OutputPaths,
    Dictionary<string, JsonElement> Raw, string Text, string Format, bool Missing, bool HasBreakdown, string? Flag);
internal sealed record CalcsDetail(string Kind, string? Label, string? Footer, List<string> Lines,
    List<CalcsColumn> Columns, List<CalcsDetailRow> Rows);
internal sealed record CalcsColumn(string Key, string Label);
internal sealed record CalcsDetailRow(Dictionary<string, JsonElement> Values, string? SourceId, int? NodeId, int? ItemId,
    string? Slot, string? ModName, string? ModType,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    JsonElement Value, long? Flags, long? KeywordFlags, string? Query);

internal sealed record CalcsContext(bool FollowOverview = false, int? Group = null, int? Variant = null, string? Mode = null,
    int? Weapon = null, int? Gem = null, string? Effect = null, int? Part = null, int? Stage = null, int? StatSet = null,
    int? SkillSet = null, int? MinionSkill = null)
{
    internal string Apply(string source)
    {
        if (this == new CalcsContext()) return source;
        var root = PobXml.Parse(source, LoadOptions.PreserveWhitespace);
        var settings = root.Element("Calcs") ?? new XElement("Calcs");
        if (settings.Parent is null) root.Add(settings);
        var groupIndex = Group;
        if (FollowOverview)
            groupIndex = PobOffence.Number(root.Element("Build"), "mainSocketGroup", 1);
        if (groupIndex is int index) SetInput(settings, "skill_number", "number", index);
        if (Mode is not null) SetInput(settings, "misc_buffMode", "string", Mode);
        else if (FollowOverview) SetInput(settings, "misc_buffMode", "string", "EFFECTIVE");

        var skills = root.Element("Skills");
        if (SkillSet is int selection) skills?.SetAttributeValue("activeSkillSet", selection);
        var setId = PobOffence.Number(skills, "activeSkillSet", 1);
        var set = skills?.Elements("SkillSet").FirstOrDefault(s => PobOffence.Number(s, "id", 1) == setId) ?? skills;
        var group = set?.Elements("Skill").ElementAtOrDefault((groupIndex ?? 1) - 1);
        if (group is not null)
        {
            if (FollowOverview)
            {
                group.SetAttributeValue("mainActiveSkillCalcs", PobOffence.Number(group, "mainActiveSkill", 1));
                foreach (var gem in group.Elements("Gem"))
                {
                    foreach (var key in new[] { "skillPart", "skillStageCount", "skillMineCount", "skillMinion", "skillMinionItemSet", "skillMinionSkill", "statSetIndex" })
                        gem.SetAttributeValue(key + "Calcs", (string?)gem.Attribute(key));
                    gem.Elements("StatSetCalcsIndex").Remove();
                    foreach (var stat in gem.Elements("StatSetIndex").ToArray())
                        gem.Add(new XElement("StatSetCalcsIndex", stat.Attributes()));
                }
            }
            if (Variant is int variant) group.SetAttributeValue("mainActiveSkillCalcs", variant);
            if (Gem is int gemIndex && group.Elements("Gem").ElementAtOrDefault(gemIndex - 1) is { } target)
            {
                if (Part is int part) target.SetAttributeValue("skillPartCalcs", part);
                if (Stage is int stage) target.SetAttributeValue("skillStageCountCalcs", stage);
                if (MinionSkill is int minionSkill) target.SetAttributeValue("skillMinionSkillCalcs", minionSkill);
                if (StatSet is int statSet && Effect is not null)
                {
                    target.Elements("StatSetCalcsIndex").Where(e => (string?)e.Attribute("grantedEffect") == Effect).Remove();
                    target.Add(new XElement("StatSetCalcsIndex", new XAttribute("grantedEffect", Effect), new XAttribute("index", statSet)));
                }
            }
        }
        if (Weapon is int weapon && root.Element("Items") is { } items)
        {
            var id = (string?)items.Attribute("activeItemSet");
            items.SetAttributeValue("useSecondWeaponSet", weapon == 2);
            (items.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == id) ?? items.Element("ItemSet"))
                ?.SetAttributeValue("useSecondWeaponSet", weapon == 2);
        }
        return PobXml.Write(root);
    }

    private static void SetInput(XElement settings, string name, string type, object value)
    {
        settings.Elements("Input").Where(e => (string?)e.Attribute("name") == name).Remove();
        settings.Add(new XElement("Input", new XAttribute("name", name), new XAttribute(type, value)));
    }
}

internal sealed record CalculationSnapshot(long BuildRevision, string RequestId, string XmlHash, string ConfigurationHash,
    CalcsResult Result, double ElapsedMs, double? SerializationMs, int PayloadBytes, long? PeakWorkingSetBytes, double? CpuMs);

internal static class CalcsDisplay
{
    internal static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => "—",
        JsonValueKind.Number => value.TryGetDouble(out var number) ? number.ToString("G12", CultureInfo.CurrentCulture) : value.GetRawText(),
        JsonValueKind.True => "Да",
        JsonValueKind.False => "Нет",
        JsonValueKind.String => value.GetString() ?? "",
        _ => value.GetRawText()
    };
}
