using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using ExileCore.Core;

namespace ExileCore.App.Services;

public sealed class TrayService : IDisposable
{
    private NotifyIcon? _icon;
    private Window? _main;

    public event Action? OpenRequested;
    public event Action? PriceCheckRequested;
    public event Action? OverlayRequested;
    public event Action? ExitRequested;

    public void Attach(Window main)
    {
        _main = main;
        var icon = LoadIcon();
        _icon = new NotifyIcon
        {
            Icon = icon,
            Visible = true,
            Text = "ExileDock — Path of Exile 2"
        };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();

        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            Font = new Font("Segoe UI", 9f),
            BackColor = Color.FromArgb(18, 23, 31),
            ForeColor = Color.FromArgb(233, 228, 216)
        };
        menu.Items.Add(MenuItem("Открыть ExileDock", () => OpenRequested?.Invoke()));
        menu.Items.Add(MenuItem("Прайс-чек из буфера", () => PriceCheckRequested?.Invoke()));
        menu.Items.Add(MenuItem("Показать оверлей", () => OverlayRequested?.Invoke()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(MenuItem("Выход", () => ExitRequested?.Invoke()));
        _icon.ContextMenuStrip = menu;
    }

    private static ToolStripMenuItem MenuItem(string text, Action action)
    {
        // The Russian source text stays in the Tag; the shown text follows the interface language.
        var item = new ToolStripMenuItem(Dialogs.Text(text)) { Tag = text };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>The menu in the language that was just chosen.</summary>
    public void Retranslate()
    {
        if (_icon?.ContextMenuStrip is not { } menu) return;
        foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
            if (item.Tag is string source) item.Text = Dialogs.Text(source);
    }

    public void ShowBalloon(string title, string text)
    {
        try
        {
            _icon?.ShowBalloonTip(3500, Dialogs.Text(title), Dialogs.Text(text), ToolTipIcon.Info);
        }
        catch
        {
            // balloons can be disabled by the OS
        }
    }

    private static Icon LoadIcon()
    {
        try
        {
            var stream = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))?.Stream;
            if (stream is not null) return new Icon(stream);
        }
        catch (Exception ex)
        {
            AppPaths.Log("tray icon: " + ex);
        }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_icon is not null)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }
        _main = null;
    }
}
