using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Clipboard = System.Windows.Clipboard;
using TextDataFormat = System.Windows.TextDataFormat;

namespace ExileCore.App.Services;

public static class ClipboardHelper
{
    public static string? TryGetText(int attempts = 8)
    {
        for (var i = 0; i < attempts; i++)
        {
            try
            {
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                    return Clipboard.GetText(TextDataFormat.UnicodeText);
                if (Clipboard.ContainsText())
                    return Clipboard.GetText();
            }
            catch (COMException)
            {
                Thread.Sleep(35);
            }
            catch (ExternalException)
            {
                Thread.Sleep(35);
            }
            Thread.Sleep(25);
        }
        return null;
    }

    public static bool TrySetText(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(30);
            }
            catch (ExternalException)
            {
                Thread.Sleep(30);
            }
        }
        return false;
    }
}

