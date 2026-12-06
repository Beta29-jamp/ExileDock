using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Controls;

internal static partial class RuntimeUpdateTests
{
    private static void CaptureUpdateCenter(string output, Action<bool, string> check)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                var app = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
                Window? window = null;
                try
                {
                    var panel = new UpdatesView();
                    window = new Window { Width = 850, Height = 620, ShowInTaskbar = false, Content = panel,
                        Background = (Brush)app.FindResource("Bg0") };
                    window.Show();
                    await dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    check(((TextBlock)panel.FindName("CurrentText")).Text.Contains("0.23.1"), "Update Center shows the actual integration version");
                    check(((ListBox)panel.FindName("Versions")).Items.Count > 0, "Update Center shows the bundled runtime");
                    var dpi = VisualTreeHelper.GetDpi(panel);
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth * dpi.DpiScaleX),
                        (int)Math.Ceiling(panel.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                    bitmap.Render(panel);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(output, "update-center.png"));
                    png.Save(file);
                }
                catch (Exception ex) { error = ex; }
                finally
                {
                    window?.Close();
                    app.Shutdown();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        // A background thread: a window that does not shut down must fail this check, not keep the whole test process alive.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(35))) throw new TimeoutException("Update Center test timed out.");
        if (error is not null) throw error;
    }
}
