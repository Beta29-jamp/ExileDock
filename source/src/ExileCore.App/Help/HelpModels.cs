using System.Text.Json.Serialization;

namespace ExileCore.App.Help;

/// <summary>One contextual help card: what the element is, what to do with it, an example and what happens next.</summary>
public sealed class HelpTopic
{
    public string Id { get; set; } = "";
    /// <summary>The section (navigation target such as build:smart-trade) the topic belongs to.</summary>
    public string Section { get; set; } = "";
    /// <summary>The anchor the topic explains; defaults to the topic id.</summary>
    public string? Anchor { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Что это?</summary>
    public string What { get; set; } = "";
    /// <summary>Что нужно сделать?</summary>
    public string? Do { get; set; }
    public string? Example { get; set; }
    public string? Result { get; set; }
    public string? Mistakes { get; set; }
    public string? Warning { get; set; }
    public List<string> Related { get; set; } = [];
    /// <summary>The tutorial that «Подробнее в обучении» opens.</summary>
    public string? Tutorial { get; set; }
    /// <summary>Optional condition (see <see cref="HelpConditions"/>); when it is false <see cref="Otherwise"/> is shown first.</summary>
    public string? When { get; set; }
    public string? Otherwise { get; set; }
    public int Version { get; set; } = 1;
}

public enum TutorialKind { Welcome, Tour }

/// <summary>Information, highlight, click/input/select guidance, waiting for the user, navigation, result explanation, completion.</summary>
public enum StepType { Info, Highlight, Click, Input, Select, Wait, Navigate, Result, Completion }

public sealed class TutorialStep
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public StepType Type { get; set; } = StepType.Info;
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Example { get; set; }
    public string? Result { get; set; }
    /// <summary>Short practical tip shown under the text (welcome slides).</summary>
    public string? Tip { get; set; }
    /// <summary>The element to highlight; null for a step without a target.</summary>
    public string? Anchor { get; set; }
    /// <summary>Navigation target opened before the step (build:..., tool:..., page:...). Opening a section never changes a build.</summary>
    public string? Target { get; set; }
    public string? When { get; set; }
    /// <summary>Shown instead of <see cref="Text"/> when <see cref="When"/> is false.</summary>
    public string? Otherwise { get; set; }
    /// <summary>Path geometry key of an icon resource (welcome slides).</summary>
    public string? Icon { get; set; }
}

public sealed class Tutorial
{
    public string Id { get; set; } = "";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TutorialKind Kind { get; set; } = TutorialKind.Tour;
    public string Title { get; set; } = "";
    /// <summary>Navigation target where the tutorial runs.</summary>
    public string Target { get; set; } = "";
    /// <summary>Learning-centre group, for example «Персонаж».</summary>
    public string Group { get; set; } = "";
    /// <summary>Condition the tutorial needs; when false the first step explains <see cref="RequiresText"/>.</summary>
    public string? Requires { get; set; }
    public string? RequiresText { get; set; }
    /// <summary>The tour offered after a welcome presentation.</summary>
    public string? Next { get; set; }
    public int Version { get; set; } = 1;
    public List<TutorialStep> Steps { get; set; } = [];
}

public sealed class GlossaryTerm
{
    public string Id { get; set; } = "";
    public string Ru { get; set; } = "";
    public string En { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Aliases { get; set; } = [];
    public string? Topic { get; set; }
}

/// <summary>One content file: Help/Content/ru-RU/&lt;name&gt;.json.</summary>
public sealed class HelpFile
{
    public string Section { get; set; } = "";
    public int Version { get; set; } = 1;
    public List<HelpTopic> Topics { get; set; } = [];
    public List<Tutorial> Tutorials { get; set; } = [];
    public List<GlossaryTerm> Terms { get; set; } = [];
}
