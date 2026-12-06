using System.Runtime.InteropServices;

namespace ExileCore.App.Services;

public static class NativeInput
{
    private const int InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;
    private const uint KeyEventScanCode = 0x0008;
    private const ushort VkControl = 0x11;
    private const ushort VkReturn = 0x0D;
    private const ushort VkC = 0x43;
    private const ushort VkEscape = 0x1B;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    // The union must be large enough for MOUSEINPUT. If only KEYBDINPUT is
    // declared, Marshal.SizeOf<INPUT>() is 32 instead of 40 on x64 and
    // SendInput rejects every call with ERROR_INVALID_PARAMETER.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    public static uint ClipboardSequence => GetClipboardSequenceNumber();

    public static bool CopyToClipboard(bool scancode = true, bool includeModifier = true)
    {
        var inputs = new List<INPUT>();
        if (includeModifier) inputs.Add(Key(VkControl, false, scancode));
        inputs.Add(Key(VkC, false, scancode));
        inputs.Add(Key(VkC, true, scancode));
        if (includeModifier) inputs.Add(Key(VkControl, true, scancode));
        return Send(inputs);
    }

    public static bool FocusGame(IntPtr gameWindow)
    {
        if (gameWindow == IntPtr.Zero) return false;
        if (IsIconic(gameWindow)) ShowWindow(gameWindow, 9);
        return SetForegroundWindow(gameWindow);
    }

    /// <summary>Types the command only while the game window stays in the foreground.</summary>
    public static bool SendChatCommand(IntPtr gameWindow, string command)
    {
        Thread.Sleep(70);
        if (!IsForeground(gameWindow)) return false;
        SendKey(VkReturn);
        Thread.Sleep(60);
        if (!IsForeground(gameWindow)) return false;
        SendUnicode(command);
        Thread.Sleep(40);
        if (!IsForeground(gameWindow)) return false;
        SendKey(VkReturn);
        return true;
    }

    public static void SendEscape()
    {
        SendKey(VkEscape);
    }

    public static void SendUnicode(string text)
    {
        var inputs = new List<INPUT>();
        foreach (var ch in text)
        {
            inputs.Add(new INPUT
            {
                type = InputKeyboard,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KeyEventUnicode, time = 0 }
                }
            });
            inputs.Add(new INPUT
            {
                type = InputKeyboard,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = ch, dwFlags = KeyEventUnicode | KeyEventKeyUp, time = 0 }
                }
            });
        }
        Send(inputs);
    }

    public static void SendKey(ushort virtualKey)
    {
        Send(new[] { Key(virtualKey, false, true), Key(virtualKey, true, true) });
    }

    private static INPUT Key(ushort vk, bool up, bool scancode)
    {
        var scan = (ushort)MapVirtualKey(vk, 0);
        return new INPUT
        {
            type = InputKeyboard,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = scancode ? (ushort)0 : vk,
                    wScan = scan,
                    dwFlags = (scancode ? KeyEventScanCode : 0) | (up ? KeyEventKeyUp : 0),
                    time = 0
                }
            }
        };
    }

    private static bool Send(IReadOnlyList<INPUT> inputs)
    {
        if (inputs.Count == 0) return false;
        var array = inputs.ToArray();
        var sent = SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
        if (sent == 0)
            ExileCore.Core.AppPaths.Log($"SendInput failed: {Marshal.GetLastWin32Error()} size={Marshal.SizeOf<INPUT>()}");
        return sent == array.Length;
    }

    public static bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;
}
