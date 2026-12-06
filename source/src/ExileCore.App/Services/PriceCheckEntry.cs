namespace ExileCore.App.Services;

/// <summary>Opens the Price Checker for an item from another page (Equipment, Smart Trade, Craft). Game or Path of Building text.</summary>
public static class PriceCheckEntry
{
    public static void Open(string? itemText)
    {
        if (string.IsNullOrWhiteSpace(itemText) || App.Instance.ShellWindow is not { } window) return;
        _ = window.OpenPriceCheckAsync(itemText);
    }
}
