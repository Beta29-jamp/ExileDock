namespace ExileCore.App.Services;

/// <summary>What league selectors offer, and the league chosen in the application settings.</summary>
internal static class LeagueOptions
{
    private static string[] _names = [];

    internal static string Current { get; private set; } = "Standard";
    internal static event Action? Changed;

    internal static void Update(IEnumerable<string> names, string current)
    {
        _names = names.ToArray();
        Current = current;
        Changed?.Invoke();
    }

    /// <summary>Catalog order first, then the chosen league, the permanent ones and any extra names.</summary>
    internal static string[] With(IEnumerable<string> extra) => _names.Append(Current).Append("Standard").Append("Hardcore")
        .Concat(extra).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
