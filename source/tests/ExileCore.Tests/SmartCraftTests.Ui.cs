using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ExileCore.App.Hub;

internal static partial class SmartCraftTests
{
    private static void CaptureUi(string output, Action<bool, string> check)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                var application = new ExileCore.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                application.InitializeComponent();
                Window? window = null;
                try
                {
                    var view = new HubCraftView();
                    window = new Window { Width = 1210, Height = 935, Content = view, ShowInTaskbar = false };
                    window.Show();
                    for (var i = 0; i < 100 && !Get<TextBlock>("DatasetText").Text.Contains("0.5.5.10"); i++)
                        await Task.Delay(25);
                    check(Get<TextBlock>("DatasetText").Text.Contains("0.5.5.10"), "WPF loads the versioned exhibit");
                    var mods = Get<ListBox>("TargetPoolList");
                    mods.SelectedItem = mods.Items.OfType<CraftMod>().First(x => x.Stats.Any(s => s.Id == "base_maximum_life"));
                    Click("Добавить цель");
                    check(Get<ListBox>("TargetList").Items.Count == 1, "WPF adds timed simulation target");
                    Click("Шанс следующего шага");
                    check(Get<TextBlock>("ActionStatus").Text.Contains("по весам"), "WPF displays the exact model-ratio result: " + Get<TextBlock>("ActionStatus").Text);
                    Click("Применить");
                    check(Get<ListBox>("AffixList").Items.Count == 1, "WPF simulator applies Transmutation");
                    Click("Отменить");
                    check(Get<ListBox>("AffixList").Items.Count == 0, "WPF undo restores prior state");
                    Click("Повторить");
                    check(Get<ListBox>("AffixList").Items.Count == 1, "WPF redo restores crafted state");
                    Click("Сохранить");
                    check(Get<TextBlock>("ActionStatus").Text == "Сессия сохранена.", "WPF writes the craft session");
                    Click("Новый предмет");
                    Click("Восстановить");
                    check(Get<ListBox>("AffixList").Items.Count == 1 && Get<ListBox>("TargetList").Items.Count == 1,
                        "WPF session reopens with modifiers and targets");
                    Get<TextBox>("TrialsBox").Text = "100";
                    Click("Рассчитать");
                    for (var i = 0; i < 200 && !Get<TextBlock>("McResultText").Text.Contains("ДИ"); i++)
                        await Task.Delay(25);
                    check(Get<TextBlock>("McResultText").Text.Contains("ДИ"), "WPF asynchronously reports Monte Carlo result");
                    var scroll = Visuals<ScrollViewer>(view).First();
                    scroll.ScrollToTop();
                    await dispatcher.InvokeAsync(view.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Capture(view, "craft-workshop.png");
                    scroll.ScrollToEnd();
                    await dispatcher.InvokeAsync(view.UpdateLayout, DispatcherPriority.ApplicationIdle);
                    Capture(view, "craft-results.png");

                    T Get<T>(string name) where T : class => (T)view.FindName(name);
                    void Click(string title) => Visuals<System.Windows.Controls.Button>(view)
                        .First(b => Equals(b.Content, title)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }
                catch (Exception ex) { error = ex; }
                finally
                {
                    window?.Close();
                    application.Shutdown();
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("Smart Craft WPF flow failed.", error);

        void Capture(FrameworkElement element, string file)
        {
            var dpi = VisualTreeHelper.GetDpi(element);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
                (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, file));
            png.Save(stream);
        }
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T self) yield return self;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var item in Visuals<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
    }
}
