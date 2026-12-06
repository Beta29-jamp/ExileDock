namespace ExileCore.App;

/// <summary>
/// Sections taken out of the interface for now. Their pages, data providers, help texts and lessons stay in the app;
/// the tab is not shown, not opened and its lessons are not offered. Remove a target from the list to bring it back.
/// </summary>
internal static class HiddenSections
{
    internal static readonly HashSet<string> Targets = new(StringComparer.Ordinal)
    {
        // Trade → «Экономика». The poe.ninja prices it showed are still used everywhere else.
        "tool:economy"
    };

    internal static bool Contains(string target) => Targets.Contains(target);
}
