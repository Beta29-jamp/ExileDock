using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using Control = System.Windows.Controls.Control;
using Binding = System.Windows.Data.Binding;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Label = System.Windows.Controls.Label;
using Cursors = System.Windows.Input.Cursors;
using Brush = System.Windows.Media.Brush;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ExileCore.App.Help;
using ExileCore.App.Theme;

namespace ExileCore.App.Controls;

/// <summary>Settings → Обучение: switches, replay, reset and every tutorial with its status.</summary>
public partial class LearningView : System.Windows.Controls.UserControl, ExileCore.App.Services.ILanguageAware
{
    public sealed record Row(string Id, string Group, string Title, string Detail, string StatusText, string Action, Geometry? Icon,
        Brush IconBrush, string AutomationId);

    internal Action<string>? StartTutorial;
    internal Action? StartOnboarding;
    internal Action? ReplayCurrent;
    internal Func<string>? LastSectionTitle;

    public LearningView()
    {
        InitializeComponent();
        var learning = LearningService.Instance;
        // Weak subscriptions: the page can be collected even though the service lives for the whole session.
        WeakEventManager<LearningService, EventArgs>.AddHandler(learning, nameof(LearningService.ProgressChanged), (_, _) => Refresh());
        PropertyChangedEventManager.AddHandler(learning, (_, _) => RefreshMode(), "");
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Refresh();
    }

    public void OnLanguageChanged() => Refresh();

    private void RefreshMode()
    {
        var learning = LearningService.Instance;
        ModeText.Text = learning.Enabled
            ? "Обучение включено. При первом открытии раздела появятся приветственные слайды, а кнопка «Обучение раздела» вверху страницы покажет пошаговое руководство."
            : "Обучение выключено. Знаки «?» рядом с полями всё равно работают: наведи на них курсор.";
        CurrentSectionText.Text = LastSectionTitle is null ? "" : "Раздел: " + LastSectionTitle();
    }

    private void Refresh()
    {
        RefreshMode();
        var content = HelpContent.Instance;
        var learning = LearningService.Instance;
        var (done, total) = learning.Completion(content);
        PercentText.Text = total == 0 ? "0%" : $"{done * 100 / total}%";
        ProgressBar.Value = total == 0 ? 0 : (double)done / total;
        CountText.Text = $"{done} из {total} сценариев пройдено";
        var query = SearchBox.Text.Trim();
        var rows = content.Tutorials.Values
            .Where(t => !HiddenSections.Contains(t.Target))
            .Where(t => query.Length == 0 || t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                        t.Group.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(t => GroupOrder(t.Group)).ThenBy(t => t.Kind).ThenBy(t => t.Title, StringComparer.CurrentCulture)
            .Select(t => ToRow(t, learning))
            .ToList();
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Group)));
        TutorialList.ItemsSource = view;
    }

    private static readonly string[] Groups = ["Первые шаги", "Персонаж", "Улучшения", "Торговля", "Крафт", "Советник", "Система"];

    private static readonly string[] GroupsEnglish = ["First steps", "Character", "Improvements", "Trade", "Crafting", "Advisor", "System"];

    private static int GroupOrder(string group) => Array.IndexOf(Groups, group) is var i and >= 0 ? i
        : Array.IndexOf(GroupsEnglish, group) is var j and >= 0 ? j : Groups.Length;

    private Row ToRow(Tutorial tutorial, LearningService learning)
    {
        var status = learning.Status(tutorial.Id);
        var outdated = learning.IsOutdated(tutorial);
        var kind = tutorial.Kind == TutorialKind.Welcome ? $"{tutorial.Steps.Count} слайд(ов)" : $"{tutorial.Steps.Count} шаг(ов) на экране";
        var (text, action, icon, brush) = status switch
        {
            TutorialStatus.Completed => (outdated ? "Обновлено" : "Пройдено", "Повторить", "IconCheck", outdated ? "Warning" : "Success"),
            TutorialStatus.InProgress => ($"Шаг {learning.SavedStep(tutorial.Id) + 1} из {tutorial.Steps.Count}", "Продолжить", "IconInfo", "AccentGold"),
            TutorialStatus.Skipped => ("Пропущено", "Начать", "IconInfo", "TextSecondary"),
            _ => ("Не начато", "Начать", "IconInfo", "TextMuted")
        };
        return new Row(tutorial.Id, string.IsNullOrEmpty(tutorial.Group) ? "Прочее" : tutorial.Group, tutorial.Title, kind, text, action,
            TryFindResource(icon) as Geometry, (Brush)FindResource(brush), "Tutorial-" + tutorial.Id);
    }

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => Refresh();

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id }) return;
        var resume = LearningService.Instance.Status(id) == TutorialStatus.InProgress;
        if (resume) LearningService.Instance.Enabled = true;
        if (StartTutorial is { } start)
        {
            // Resuming keeps the saved step; everything else starts from the first one.
            if (resume) Application.Current?.Dispatcher.BeginInvoke(() => start(id));
            else start(id);
        }
    }

    private void Onboarding_Click(object sender, RoutedEventArgs e)
    {
        LearningService.Instance.Onboarding = OnboardingStatus.NotStarted;
        StartOnboarding?.Invoke();
    }

    private void ReplayCurrent_Click(object sender, RoutedEventArgs e) => ReplayCurrent?.Invoke();

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var answer = ExileCore.App.Services.Dialogs.Show(Window.GetWindow(this),
            "Сбросить прогресс обучения? Пройденные сценарии снова будут предлагаться при открытии разделов.\n\nБилды, настройки расчёта и игровые данные не изменятся.",
            "ExileDock", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        LearningService.Instance.ResetProgress();
        ResetText.Text = "Прогресс обучения сброшен.";
        Refresh();
    }
}
