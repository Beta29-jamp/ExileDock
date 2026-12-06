using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ExileCore.App.Services;

public static class GameLocator
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public static IntPtr ForegroundWindow => GetForegroundWindow();

    /// <summary>Main window of the running game, or zero. Disposes every process object it enumerates.</summary>
    public static IntPtr FindGameWindow()
    {
        var window = IntPtr.Zero;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (window != IntPtr.Zero) continue;
                try
                {
                    if (IsGameProcessName(process.ProcessName)) window = process.MainWindowHandle;
                }
                catch
                {
                    // access denied on a dying process
                }
            }
        }
        return window;
    }

    internal static bool IsGameProcessName(string name) =>
        name.Contains("PathOfExile", StringComparison.OrdinalIgnoreCase);

    private static (IntPtr Window, uint Process, bool Result) _context;

    /// <summary>The price hotkey must not take the key combination away from other programs.</summary>
    public static bool IsPriceHotkeyContext()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        // Polled several times a second: the process name is looked up only when the window changes.
        if (_context.Window == hwnd && _context.Process == pid) return _context.Result;
        var result = pid == Environment.ProcessId || IsGameForeground();
        _context = (hwnd, pid, result);
        return result;
    }

    /// <summary>True for a window of this process (main window, overlay and their popups).</summary>
    public static bool IsOwnWindow(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        return pid == Environment.ProcessId;
    }

    /// <summary>The game's top window when the cursor is over it, otherwise zero.</summary>
    public static IntPtr GameUnderCursor()
    {
        if (!GetCursorPos(out var point)) return IntPtr.Zero;
        var window = GetAncestor(WindowFromPoint(point), 2);
        if (window == IntPtr.Zero) return IntPtr.Zero;
        GetWindowThreadProcessId(window, out var pid);
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return IsGameProcessName(process.ProcessName) ? window : IntPtr.Zero;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(CursorPoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    public static bool IsGameForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return IsGameProcessName(process.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    public static string? FindLogPath()
    {
        var candidates = new List<string>();
        void Add(params string[] parts)
        {
            try
            {
                candidates.Add(Path.Combine(parts));
            }
            catch
            {
                // invalid path
            }
        }

        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
                 })
        {
            if (!string.IsNullOrWhiteSpace(root))
            {
                Add(root, "Grinding Gear Games", "Path of Exile 2", "logs", "Client.txt");
                Add(root, "Steam", "steamapps", "common", "Path of Exile 2", "logs", "Client.txt");
            }
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steam = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(steam))
                Add(steam, "steamapps", "common", "Path of Exile 2", "logs", "Client.txt");
            var libraryFile = steam is null ? null : Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (libraryFile is not null && File.Exists(libraryFile))
            {
                foreach (var line in File.ReadLines(libraryFile))
                {
                    var idx = line.IndexOf("\"path\"", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0) continue;
                    var parts = line.Split('"', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;
                    var path = parts[^1].Replace(@"\\", @"\");
                    Add(path, "steamapps", "common", "Path of Exile 2", "logs", "Client.txt");
                }
            }
        }
        catch
        {
            // registry is optional
        }

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrWhiteSpace(docs))
            Add(docs, "My Games", "Path of Exile 2", "logs", "Client.txt");

        return candidates.FirstOrDefault(File.Exists);
    }

    public static string DescribeForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return "нет активного окна";
        GetWindowThreadProcessId(hwnd, out var pid);
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return "неизвестно";
        }
    }
}

