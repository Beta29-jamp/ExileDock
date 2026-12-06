using System.Text.Json;
using ExileCore.App.Services;

namespace ExileCore.App.Hub;

/// <summary>
/// Russian captions of the Path of Building configuration options (application translation). Option keys, choice values
/// and everything sent to the calculation stay as they are; an untranslated option keeps its original caption.
/// </summary>
internal static class ConfigText
{
    private sealed record Labels(Dictionary<string, string> Options, Dictionary<string, string> Choices, Dictionary<string, string> Sections);

    private static readonly Lazy<Labels> All = new(() =>
    {
        using var stream = typeof(ConfigText).Assembly.GetManifestResourceStream("ExileCore.Localization.config-labels.ru.json")!;
        using var document = JsonDocument.Parse(stream);
        Dictionary<string, string> Read(string name) => document.RootElement.GetProperty(name).EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        return new Labels(Read("options"), Read("choices"), Read("sections"));
    });

    private static bool Russian => GameLocalization.Language == GameLocalization.Russian;

    public static string Option(string key, string original) =>
        Russian && All.Value.Options.TryGetValue(key, out var label) ? label : original;

    public static string Choice(string original) => Russian && All.Value.Choices.TryGetValue(original, out var label) ? label : original;

    public static int Count => All.Value.Options.Count;
    public static bool Translated(string key) => All.Value.Options.ContainsKey(key);
}
