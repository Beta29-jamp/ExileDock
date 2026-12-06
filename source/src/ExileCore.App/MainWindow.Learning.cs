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
using Brush = System.Windows.Media.Brush;
using Binding = System.Windows.Data.Binding;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Label = System.Windows.Controls.Label;
using Cursors = System.Windows.Input.Cursors;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExileCore.App.Controls;
using ExileCore.App.Help;
using ExileCore.Core;

namespace ExileCore.App;

/// <summary>
/// The help system in the shell: the «Обучение» switch, the tutorial host, the section «?», first-launch onboarding
/// and the learning pages in Settings.
/// </summary>
public partial class MainWindow
{
    private TutorialHost? _tutorials;
    private bool _existingProfile;

    /// <summary>The tutorial engine (tests, screenshots).</summary>
    internal TutorialHost? Tutorials => _tutorials;

    /// <summary>Navigation target on screen.</summary>
    internal string CurrentTarget => _shell.Segments.TryGetValue(_section, out var target) ? target : "build:overview";

    private sealed class ShellAdapter(MainWindow owner) : ITutorialShell
    {
        public string CurrentTarget => owner.CurrentTarget;
        public string TargetTitle(string target) => owner.TargetTitle(target);
        public void Open(string target) => owner.OpenTarget(target);
        public Canvas OverlayLayer => owner.TutorialLayer;
        public Window Window => owner;
    }

    /// <summary>Runs before the first navigation, so a profile from an older version is still recognisable.</summary>
    private void InitializeLearning()
    {
        _existingProfile = File.Exists(AppPaths.SettingsFile) || File.Exists(Path.Combine(AppPaths.DataDir, "hub-builds.json")) ||
                           File.Exists(ShellFile);
        var learning = LearningService.Instance;
        _tutorials = new TutorialHost(new ShellAdapter(this), learning);
        ContextHelp.StartTutorial = id => _tutorials.Start(id);
        LearningToggle.IsChecked = learning.Enabled;
        learning.EnabledChanged += enabled =>
        {
            if (LearningToggle.IsChecked != enabled) LearningToggle.IsChecked = enabled;
        };
        HubPageView.Builds.RegisterHelpConditions();
        HelpConditions.Register("craft.ready", this, w => w.HubPageView.CraftView?.DataReady == true);
        HelpConditions.Register("updates.checked", this, w => (w.UpdatesPage.Content as UpdatesView)?.CatalogChecked == true);
        HelpConditions.Register("diagnostics.loaded", this, w => (w.DiagnosticsPage.Content as DiagnosticsView)?.RunLoaded == true);
        HelpConditions.Register("price.hasItem", this, w => w.SmartPrice.Item is not null);
        HelpConditions.Register("log.found", this, w => Services.UiLocalizer.SourceOf(w.LogDotText, System.Windows.Controls.TextBlock.TextProperty) != "не найден");
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, OfferOnboarding);
    }

    /// <summary>First launch gets the welcome offer; a profile from an older version gets one short notice instead.</summary>
    private void OfferOnboarding()
    {
        if (_tutorials is null || Environment.GetEnvironmentVariable("EXILECORE_NO_ONBOARDING") == "1") return;
        var learning = LearningService.Instance;
        if (learning.IsNewFile && _existingProfile)
        {
            if (learning.UpdateNoticeShown) return;
            learning.Onboarding = OnboardingStatus.Skipped;
            _tutorials.ShowUpdateNotice(LearningToggle);
            return;
        }
        if (learning.Onboarding == OnboardingStatus.NotStarted)
        {
            // Remember that the offer was made; «Пропустить» brings it back on the next launch.
            learning.UpdateNoticeShown = true;
            _tutorials.ShowOnboarding();
        }
        else if (learning.Enabled && learning.State.Current is { } current && learning.Status(current) == TutorialStatus.InProgress)
            _tutorials.OnTargetShown(CurrentTarget);
    }

    private void LearningToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_tutorials is null) return;
        LearningService.Instance.Enabled = LearningToggle.IsChecked == true;
    }

    private void ReplaySection_Click(object sender, RoutedEventArgs e) => _tutorials?.StartForCurrentSection();

    /// <summary>After every navigation: the section «?» follows the page and learning mode may offer the welcome slides.</summary>
    private void TargetShown(string target)
    {
        if (SectionHelpIcon is not null) SectionHelpIcon.Topic = "Section." + target;
        RememberWorkTarget(target);
        _tutorials?.OnTargetShown(target);
    }

    internal string TargetTitle(string target)
    {
        if (target == TutorialHost.AppTarget) return "ExileDock";
        foreach (var (_, section) in Sections)
            if (section.Segments.FirstOrDefault(s => s.Target == target) is { } segment)
                return segment.Label.Length == 0 || segment.Label == section.Title ? section.Title : $"{section.Title} · {segment.Label}";
        return target;
    }

    /// <summary>Opens a section from a tutorial: navigation only, nothing in the build changes.</summary>
    internal void OpenTarget(string target)
    {
        var section = Sections.FirstOrDefault(s => s.Value.Segments.Any(x => x.Target == target)).Key;
        if (section is null) return;
        _syncingNavigation = true;
        try
        {
            if (NavItems().FirstOrDefault(r => r.Uid == section) is { } item) item.IsChecked = true;
        }
        finally { _syncingNavigation = false; }
        Navigate(section, target);
    }

    private LearningView CreateLearningView()
    {
        var view = new LearningView();
        view.StartTutorial = id => _tutorials?.Start(id);
        view.StartOnboarding = () => _tutorials?.ShowOnboarding();
        view.ReplayCurrent = () =>
        {
            var previous = _shell.Segments.Where(s => s.Key != "settings").Select(s => s.Value).FirstOrDefault();
            var target = _lastWorkTarget ?? previous ?? "build:overview";
            var tutorial = HelpContent.Instance.ForTarget(target).FirstOrDefault(t => t.Kind == TutorialKind.Tour)
                           ?? HelpContent.Instance.ForTarget(target).FirstOrDefault();
            if (tutorial is not null) _tutorials?.Start(tutorial.Id);
        };
        view.LastSectionTitle = () => TargetTitle(_lastWorkTarget ?? "build:overview");
        return view;
    }

    /// <summary>The last section outside Settings, so «Повторить обучение текущего раздела» knows what the user worked on.</summary>
    private string? _lastWorkTarget;

    private void RememberWorkTarget(string target)
    {
        if (!target.StartsWith("page:learning", StringComparison.Ordinal) && !target.StartsWith("page:glossary", StringComparison.Ordinal) &&
            target != "page:settings" && target != "page:diagnostics")
            _lastWorkTarget = target;
    }
}
