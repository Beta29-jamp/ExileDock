using System.IO;
using System.Threading;
using System.Windows;
using ExileCore.App.Services;
using ExileCore.Core;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace ExileCore.App;

public partial class App : Application
{
    private Mutex? _mutex;

    // The display hooks of the interface language must be in place before the first control is created.
    static App() => UiLocalizer.Install();

    public static App Instance => (App)Current;
    private AppServices? _services;
    /// <summary>Created by the startup of ExileDock.exe; a host that only uses the views (tests) gets one on first use.</summary>
    public AppServices Services
    {
        get => _services ??= new AppServices();
        private set => _services = value;
    }
    public MainWindow? ShellWindow { get; private set; }
    public EvaluateOverlay? Overlay { get; private set; }

    /// <summary>True when ExileDock.exe itself is running, not a host that constructs App for its resources.</summary>
    internal static bool IsApplicationHost => System.Reflection.Assembly.GetEntryAssembly() == typeof(App).Assembly;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // WPF raises Startup even when App is only constructed for its resources (the test runner does that).
        // Only the ExileDock executable may open the shell, the tray icon and the overlay, and take the single-instance lock.
        if (!IsApplicationHost) return;
        DispatcherUnhandledException += (_, args) =>
        {
            AppPaths.Log("unhandled: " + args.Exception);
            ExileCore.App.Services.Dialogs.Show("ExileDock столкнулся с ошибкой:\n" + args.Exception.Message,
                "ExileDock", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => AppPaths.Log("domain: " + args.ExceptionObject);

        _mutex = new Mutex(true, "ExileDock.SingleInstance", out var created);
        if (!created)
        {
            ExileCore.App.Services.Dialogs.Show("ExileDock уже запущен. Нажмите на иконку в трее.", "ExileDock",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // The program had other names before: a running old copy would fight for the same global hotkeys.
        foreach (var former in UserDataMigration.LegacyFolderNames)
        {
            if (!Mutex.TryOpenExisting(former + ".SingleInstance", out var formerInstance)) continue;
            formerInstance.Dispose();
            ExileCore.App.Services.Dialogs.Show($"Запущена прежняя версия программы ({former}). Закройте её и запустите ExileDock снова: " +
                "обе копии используют одни и те же горячие клавиши.", "ExileDock", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        await RuntimeUpdates.SelectOnStartupAsync();

        ItemParser.MagicBaseResolver = name => ItemIconAtlas.Instance.MatchMagicEquipmentBase(name);
        Services = new AppServices();
        ShellWindow = new MainWindow(Services);
        MainWindow = ShellWindow;
        Overlay = new EvaluateOverlay(Services);
        Services.Tray.Attach(ShellWindow);
        Services.Tray.OpenRequested += () => ShellWindow.ShowFromTray();
        Services.Tray.PriceCheckRequested += () => _ = ShellWindow.PriceCheckClipboardAsync(fromHotkey: false);
        Services.Tray.OverlayRequested += () => ShellWindow.ShowOverlayDemo();
        Services.Tray.ExitRequested += () => ShellWindow.ExitApplication();

        var args = e.Args;
        if (args.Contains("--demo"))
        {
            ShellWindow.Show();
            ShellWindow.ShowOverlayDemo();
            _ = ShellWindow.InitializeAsync();
            return;
        }

        if (args.Contains("--minimized") || Services.Settings.StartMinimized)
            new System.Windows.Interop.WindowInteropHelper(ShellWindow).EnsureHandle();
        else
            ShellWindow.Show();

        _ = ShellWindow.InitializeAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Services?.Dispose();
        }
        catch
        {
            // ignore shutdown errors
        }
        try
        {
            _mutex?.ReleaseMutex();
        }
        catch
        {
            // mutex may not be owned
        }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

