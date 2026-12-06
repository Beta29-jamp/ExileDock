using System.Windows.Input;

namespace ExileCore.App.Services;

public sealed class HotkeyBinding
{
    public ModifierKeys Modifiers { get; }
    public Key Key { get; }

    public HotkeyBinding(ModifierKeys modifiers, Key key)
    {
        Modifiers = modifiers;
        Key = key;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(KeyName(Key));
        return string.Join("+", parts);
    }

    public static bool TryCreate(ModifierKeys modifiers, Key key, out HotkeyBinding binding)
    {
        modifiers &= ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;
        binding = new HotkeyBinding(modifiers, key);
        return modifiers != ModifierKeys.None && IsBindableKey(key);
    }

    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = new HotkeyBinding(ModifierKeys.None, Key.None);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;
        var modifiers = ModifierKeys.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                default: return false;
            }
        }
        if (!TryParseKey(parts[^1], out var key)) return false;
        return TryCreate(modifiers, key, out binding);
    }

    public static bool IsBindableKey(Key key) => key is not (Key.None or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
        or Key.System or Key.ImeProcessed or Key.DeadCharProcessed or Key.Escape);

    private static bool TryParseKey(string value, out Key key)
    {
        value = value.Trim();
        var normalized = value.ToLowerInvariant() switch
        {
            "enter" or "return" => "Return",
            "esc" or "escape" => "Escape",
            "space" => "Space",
            "pgup" or "pageup" => "PageUp",
            "pgdn" or "pagedown" => "PageDown",
            "ins" or "insert" => "Insert",
            "del" or "delete" => "Delete",
            "backspace" or "back" => "Back",
            "up" => "Up",
            "down" => "Down",
            "left" => "Left",
            "right" => "Right",
            "plus" => "OemPlus",
            "minus" => "OemMinus",
            _ => value
        };
        return Enum.TryParse(normalized, true, out key);
    }

    private static string KeyName(Key key) => key switch
    {
        Key.D0 => "0",
        Key.D1 => "1",
        Key.D2 => "2",
        Key.D3 => "3",
        Key.D4 => "4",
        Key.D5 => "5",
        Key.D6 => "6",
        Key.D7 => "7",
        Key.D8 => "8",
        Key.D9 => "9",
        Key.Return => "Enter",
        Key.Back => "Backspace",
        Key.OemPlus => "Plus",
        Key.OemMinus => "Minus",
        _ => key.ToString()
    };
}
