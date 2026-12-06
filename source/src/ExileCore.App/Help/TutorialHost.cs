using System.Windows.Documents;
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
using Size = System.Windows.Size;
using Point = System.Windows.Point;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ExileCore.App.Help;

/// <summary>What the tutorial engine needs from the main window. Opening a section never changes a build.</summary>
public interface ITutorialShell
{
    /// <summary>The navigation target on screen (build:smart-trade, tool:craft, page:updates…).</summary>
    string CurrentTarget { get; }
    string TargetTitle(string target);
    void Open(string target);
    /// <summary>A transparent, non hit-testable canvas over the whole window for the spotlight.</summary>
    Canvas OverlayLayer { get; }
    Window Window { get; }
}

/// <summary>
/// TutorialSessionService + TutorialNavigationService + TutorialOverlayService. Shows welcome slides and guided tours,
/// highlights real elements by their help anchor and waits for the user's own action. It never clicks, types,
/// applies, buys, installs or calculates anything itself.
/// </summary>
public sealed class TutorialHost
{
    public const string AppTarget = "app";
    public const string OnboardingWelcome = "onboarding.welcome";

    private readonly ITutorialShell _shell;
    private readonly LearningService _learning;
    private readonly Popup _popup;
    private readonly Border _card;
    private readonly Path _dim;
    private readonly Border _frame;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly HashSet<string> _postponed = new(StringComparer.Ordinal);
    private Tutorial? _tutorial;
    private int _index;
    private FrameworkElement? _target;
    private Rect _targetRect = Rect.Empty;
    private bool _navigating;
    private bool _actionDone;
    private bool _requirementShown;
    private bool _hiddenByDeactivation;
    private IInputElement? _restoreFocus;
    private Action? _detach;

    public TutorialHost(ITutorialShell shell, LearningService learning)
    {
        _shell = shell;
        _learning = learning;
        _card = new Border { Focusable = false };
        _card.SetResourceReference(FrameworkElement.StyleProperty, "TutorialCard");
        // A popup is its own root: give it the application font explicitly.
        _card.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
        TextElement.SetFontWeight(_card, FontWeights.Normal);
        TextElement.SetFontStyle(_card, FontStyles.Normal);
        _card.PreviewKeyDown += CardKey;
        AutomationProperties.SetAutomationId(_card, "TutorialCard");
        _popup = new Popup
        {
            Child = _card, AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.None,
            Placement = PlacementMode.Custom, CustomPopupPlacementCallback = Place
        };
        _dim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x5C, 0, 0, 0)), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _frame = new Border
        {
            BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), IsHitTestVisible = false,
            Visibility = Visibility.Collapsed, SnapsToDevicePixels = true
        };
        _frame.SetResourceReference(Border.BorderBrushProperty, "AccentGold");
        shell.OverlayLayer.Children.Add(_dim);
        shell.OverlayLayer.Children.Add(_frame);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            if (_actionDone) Next();
        };
        learning.EnabledChanged += OnLearningChanged;
        var window = shell.Window;
        window.SizeChanged += (_, _) => Reposition();
        window.LocationChanged += (_, _) => Reposition();
        window.Deactivated += (_, _) =>
        {
            if (!_popup.IsOpen) return;
            _hiddenByDeactivation = true;
            _popup.IsOpen = false;
        };
        window.Activated += (_, _) =>
        {
            if (!_hiddenByDeactivation) return;
            _hiddenByDeactivation = false;
            _popup.IsOpen = true;
            Reposition();
        };
    }

    // ---- State for tests, screenshots and diagnostics -----------------------------------------------------

    public Tutorial? Active => _tutorial;
    public int StepIndex => _index;
    public bool IsShowing => _popup.IsOpen || _hiddenByDeactivation;
    public FrameworkElement Card => _card;
    /// <summary>The highlighted element of the current step, or null.</summary>
    public FrameworkElement? Highlighted => _frame.Visibility == Visibility.Visible ? _target : null;
    /// <summary>Kind of card on screen: step, slide, requirement, resume, completion, onboarding, notice.</summary>
    public string? CardKind { get; private set; }
    public event Action<string, int>? StepShown;

    // ---- Entry points ---------------------------------------------------------------------------------------

    /// <summary>Starts (or restarts) a tutorial on the user's request; turns learning mode on if it was off.</summary>
    public void Start(string id, bool resume = false)
    {
        if (HelpContent.Instance.Tutorial(id) is not { } tutorial || HiddenSections.Contains(tutorial.Target)) return;
        if (!_learning.Enabled) _learning.Enabled = true;
        Hide();
        _restoreFocus ??= Keyboard.FocusedElement;
        _tutorial = tutorial;
        _index = resume ? Math.Clamp(_learning.SavedStep(id), 0, tutorial.Steps.Count - 1) : 0;
        _requirementShown = resume;
        _learning.SetProgress(tutorial, TutorialStatus.InProgress, _index);
        ShowCurrent();
    }

    /// <summary>The tour (or welcome) of the section on screen: F1 and «Повторить обучение текущего раздела».</summary>
    public void StartForCurrentSection(bool preferTour = true)
    {
        var tutorials = HelpContent.Instance.ForTarget(_shell.CurrentTarget).ToList();
        var pick = preferTour ? tutorials.FirstOrDefault(t => t.Kind == TutorialKind.Tour) ?? tutorials.FirstOrDefault()
            : tutorials.FirstOrDefault();
        if (pick is not null) Start(pick.Id);
    }

    /// <summary>Called by the shell after a section was shown (by the user or by a tutorial).</summary>
    public void OnTargetShown(string target)
    {
        if (_navigating) return;
        if (_tutorial is { } active && StepTarget(active, _index) is { } expected && expected != AppTarget && expected != target)
            Pause();
        if (!_learning.Enabled || _tutorial is not null || CardKind is "onboarding" or "notice") return;
        _shell.Window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => OfferFor(target));
    }

    private void OfferFor(string target)
    {
        if (!_learning.Enabled || _tutorial is not null || IsShowing || _shell.CurrentTarget != target) return;
        var content = HelpContent.Instance;
        var unfinished = content.ForTarget(target).FirstOrDefault(t => _learning.Status(t.Id) == TutorialStatus.InProgress);
        if (unfinished is not null && !_postponed.Contains(unfinished.Id))
        {
            ShowResume(unfinished);
            return;
        }
        if (!_learning.ShowWelcome || _learning.WelcomeDisabled(target)) return;
        if (content.Welcome(target) is { } welcome && _learning.Status(welcome.Id) == TutorialStatus.NotStarted && !_postponed.Contains(welcome.Id))
            Start(welcome.Id);
    }

    /// <summary>First launch: the welcome offer with «Начать обучение», «Пропустить», «Не показывать снова».</summary>
    public void ShowOnboarding()
    {
        if (HelpContent.Instance.Tutorial(OnboardingWelcome) is not { Steps.Count: > 0 } welcome) return;
        Hide();
        _restoreFocus ??= Keyboard.FocusedElement;
        var slide = welcome.Steps[0];
        CardKind = "onboarding";
        Render(new CardSpec
        {
            Overline = "ОБУЧЕНИЕ", Icon = "IconLearn", Title = slide.Title, Text = slide.Text, Tip = slide.Tip,
            Skip = ("Не показывать снова", () =>
            {
                _learning.Onboarding = OnboardingStatus.Dismissed;
                Hide();
            }),
            SkipId = "OnboardingNever",
            Buttons =
            [
                new("Пропустить", "OnboardingSkip", false, Hide),
                new("Начать обучение", "OnboardingStart", true, () =>
                {
                    _learning.Onboarding = OnboardingStatus.Completed;
                    Start(OnboardingWelcome);
                    if (_tutorial is not null && _tutorial.Steps.Count > 1) { _index = 1; ShowCurrent(); }
                })
            ]
        }, null);
    }

    /// <summary>One-time notice for users who updated: short, anchored to the learning switch, never blocking.</summary>
    public void ShowUpdateNotice(FrameworkElement toggle)
    {
        Hide();
        CardKind = "notice";
        var topic = HelpContent.Instance.Topic("App.LearningNotice");
        Render(new CardSpec
        {
            Overline = "НОВОЕ", Title = topic?.Title ?? "", Text = topic?.What ?? "", Tip = topic?.Do,
            Buttons =
            [
                new("Понятно", "NoticeClose", false, () => { _learning.UpdateNoticeShown = true; Hide(); }),
                new("Включить обучение", "NoticeEnable", true, () =>
                {
                    _learning.UpdateNoticeShown = true;
                    Hide();
                    _learning.Enabled = true;
                })
            ]
        }, toggle, highlight: false);
    }

    /// <summary>Hides the card and spotlight; an unfinished tutorial keeps its step and can be resumed.</summary>
    /// <summary>The language changed: the open step is shown again from the content of the new language, at the same
    /// tutorial and the same step. Progress and the position of the card do not change.</summary>
    public void OnLanguageChanged()
    {
        if (_tutorial is not { } current || HelpContent.Instance.Tutorial(current.Id) is not { } same) return;
        _tutorial = same;
        _index = Math.Clamp(_index, 0, Math.Max(0, same.Steps.Count - 1));
        if (!_popup.IsOpen && !_hiddenByDeactivation) return;
        var hidden = _hiddenByDeactivation;
        ShowResolved();
        // A card that was hidden because the window lost the focus stays hidden: it comes back with the window.
        if (hidden && !_shell.Window.IsActive) _popup.IsOpen = false;
    }

    public void Pause()
    {
        if (_tutorial is { } tutorial && CardKind is "step" or "slide" or "requirement")
            _learning.SetProgress(tutorial, TutorialStatus.InProgress, _index);
        _tutorial = null;
        Hide();
    }

    // ---- Navigation between steps ----------------------------------------------------------------------------

    public void Next()
    {
        if (_tutorial is not { } tutorial) return;
        _timer.Stop();
        if (_index >= tutorial.Steps.Count - 1)
        {
            Complete(tutorial);
            return;
        }
        _index++;
        _learning.SetProgress(tutorial, TutorialStatus.InProgress, _index);
        ShowCurrent();
    }

    public void Back()
    {
        if (_tutorial is not { } tutorial || _index == 0) return;
        _timer.Stop();
        _index--;
        _learning.SetProgress(tutorial, TutorialStatus.InProgress, _index);
        ShowCurrent();
    }

    /// <summary>«Пропустить»: the tutorial is marked skipped and is not offered automatically again.</summary>
    public void Skip()
    {
        if (_tutorial is { } tutorial) _learning.SetProgress(tutorial, TutorialStatus.Skipped);
        _tutorial = null;
        Hide();
    }

    private void Complete(Tutorial tutorial)
    {
        _learning.SetProgress(tutorial, TutorialStatus.Completed);
        _tutorial = null;
        Detach();
        HideSpotlight();
        CardKind = "completion";
        var next = HelpContent.Instance.Tutorial(tutorial.Next);
        var buttons = new List<CardButton>
        {
            new("Повторить", "TutorialReplay", false, () => Start(tutorial.Id))
        };
        if (next is not null)
        {
            buttons.Add(new("Позже", "TutorialLater", false, Hide));
            buttons.Add(new(next.Kind == TutorialKind.Tour ? "Показать на экране" : "Продолжить", "TutorialContinue", true, () => Start(next.Id)));
        }
        else buttons.Add(new("Закрыть", "TutorialDone", true, Hide));
        Render(new CardSpec
        {
            Overline = "ОБУЧЕНИЕ ЗАВЕРШЕНО", Icon = "IconCheck", Title = tutorial.Title,
            Text = next is null
                ? "Готово. Это обучение больше не будет открываться само. Повторить его можно в «Настройки → Обучение» или кнопкой «?» рядом с разделом."
                : $"Готово. Дальше можно посмотреть «{next.Title}» прямо на рабочем экране: подсветка покажет, куда нажимать.",
            Buttons = buttons
        }, null);
    }

    private void ShowResume(Tutorial tutorial)
    {
        Hide();
        CardKind = "resume";
        var step = _learning.SavedStep(tutorial.Id);
        Render(new CardSpec
        {
            Overline = "ОБУЧЕНИЕ", Icon = "IconLearn", Title = "Продолжить обучение?",
            Text = $"«{tutorial.Title}» осталось незаконченным: ты остановился на шаге {step + 1} из {tutorial.Steps.Count}.",
            Buttons =
            [
                new("Позже", "ResumeLater", false, () => { _postponed.Add(tutorial.Id); Hide(); }),
                new("Начать заново", "ResumeRestart", false, () => Start(tutorial.Id)),
                new("Продолжить", "ResumeContinue", true, () => Start(tutorial.Id, resume: true))
            ]
        }, null);
    }

    private void OnLearningChanged(bool enabled)
    {
        if (!enabled)
        {
            // Learning off: every tutorial panel, highlight and handler goes away at once; progress stays saved.
            if (_tutorial is not null) Pause();
            else Hide();
            _postponed.Clear();
            return;
        }
        var current = _learning.State.Current is { } id ? HelpContent.Instance.Tutorial(id) : null;
        if (current is not null && !HiddenSections.Contains(current.Target) && _learning.Status(current.Id) == TutorialStatus.InProgress)
        {
            _shell.Window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { if (!IsShowing) ShowResume(current); });
            return;
        }
        OnTargetShown(_shell.CurrentTarget);
    }

    // ---- Showing a step ----------------------------------------------------------------------------------------

    private static string? StepTarget(Tutorial tutorial, int index) =>
        tutorial.Steps.ElementAtOrDefault(index)?.Target ?? (tutorial.Target.Length == 0 ? null : tutorial.Target);

    private void ShowCurrent()
    {
        if (_tutorial is not { } tutorial) return;
        Detach();
        var target = StepTarget(tutorial, _index);
        if (target is not null && target != AppTarget && target != _shell.CurrentTarget)
        {
            _navigating = true;
            try { _shell.Open(target); }
            finally { _navigating = false; }
            HideSpotlight();
            _popup.IsOpen = false;
            // Let the section build its layout before looking for the element.
            _shell.Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShowResolved);
            return;
        }
        ShowResolved();
    }

    private void ShowResolved()
    {
        if (_tutorial is not { } tutorial) return;
        var step = tutorial.Steps[_index];
        var total = tutorial.Steps.Count;
        if (!_requirementShown && _index == 0 && tutorial.Requires is { } requires && HelpConditions.Evaluate(requires) == false)
        {
            _requirementShown = true;
            CardKind = "requirement";
            Render(new CardSpec
            {
                Overline = "ОБУЧЕНИЕ · " + Section(tutorial), Icon = "IconInfo", Title = "Сначала нужно подготовиться",
                Text = tutorial.RequiresText ?? "",
                Buttons =
                [
                    new("Закрыть", "TutorialClose", false, Pause),
                    new("Всё равно показать", "TutorialAnyway", true, ShowResolved)
                ]
            }, null);
            return;
        }
        _requirementShown = true;
        _actionDone = false;
        var text = step.When is not null && HelpConditions.Evaluate(step.When) == false && step.Otherwise is { } other ? other : step.Text;
        var buttons = new List<CardButton>();
        if (_index > 0) buttons.Add(new("Назад", "TutorialBack", false, Back));

        if (tutorial.Kind == TutorialKind.Welcome)
        {
            CardKind = "slide";
            buttons.Add(new(_index == total - 1 ? "Завершить" : "Далее", "TutorialNext", true, Next));
            Render(new CardSpec
            {
                Overline = "ОБУЧЕНИЕ · " + Section(tutorial), Counter = $"{_index + 1} из {total}", Progress = (_index + 1.0) / total,
                Icon = step.Icon ?? "IconLearn", Title = step.Title, Text = text, Example = step.Example, Tip = step.Tip,
                Dots = (_index, total), Skip = ("Пропустить", Skip), Buttons = buttons,
                Footnote = tutorial.Target == AppTarget ? null : ("Больше не показывать для раздела", () =>
                {
                    _learning.DisableWelcome(tutorial.Target);
                    Skip();
                })
            }, null);
            StepShown?.Invoke(tutorial.Id, _index);
            return;
        }

        CardKind = "step";
        var element = HelpAnchors.Resolve(step.Anchor);
        string? note = null;
        CardButton? reveal = null;
        if (step.Anchor is not null)
        {
            if (element is null)
                note = "Этот элемент сейчас недоступен в интерфейсе. Пропусти шаг — обучение продолжится.";
            else if (!element.IsVisible)
            {
                if (HelpAnchors.CollapsedExpander(element) is { } expander)
                {
                    note = $"Элемент спрятан в свёрнутой секции «{expander.Header}».";
                    reveal = new("Открыть секцию", "TutorialReveal", false, () =>
                    {
                        expander.IsExpanded = true;
                        _shell.Window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ShowResolved);
                    });
                    element = expander;
                }
                else
                {
                    note = "Элемент сейчас скрыт (например, панель свёрнута или раздел ещё загружается). Пропусти шаг — обучение продолжится.";
                    element = null;
                }
            }
        }
        if (reveal is not null) buttons.Add(reveal);
        var interactive = step.Type is StepType.Click or StepType.Input or StepType.Select or StepType.Wait;
        var waiting = interactive && element is not null && reveal is null;
        buttons.Add(new(_index == total - 1 ? "Завершить" : waiting || note is not null ? "Пропустить шаг" : "Далее", "TutorialNext",
            !waiting && note is null, Next));
        var spec = new CardSpec
        {
            Overline = "ОБУЧЕНИЕ · " + Section(tutorial), Counter = $"Шаг {_index + 1} из {total}", Progress = (_index + 1.0) / total,
            Title = step.Title, Text = text, Example = step.Example, Result = step.Result, Note = note,
            Status = waiting ? WaitingText(step.Type) : null,
            Skip = ("Пропустить обучение", Skip), Buttons = buttons
        };
        if (element is not null && element.IsVisible)
        {
            element.BringIntoView();
            Render(spec, element);
            if (waiting) Await(element, step.Type);
        }
        else Render(spec, null);
        StepShown?.Invoke(tutorial.Id, _index);
    }

    private static string WaitingText(StepType type) => type switch
    {
        StepType.Input => "Жду, когда ты введёшь значение в подсвеченное поле…",
        StepType.Select => "Жду, когда ты сделаешь выбор в подсвеченном списке…",
        StepType.Click => "Жду, когда ты нажмёшь на подсвеченный элемент…",
        _ => "Жду твоего действия…"
    };

    private string Section(Tutorial tutorial) =>
        tutorial.Target == AppTarget ? "EXILEDOCK" : _shell.TargetTitle(tutorial.Target).ToUpperInvariant();

    /// <summary>Listens for the user's own action on the highlighted element; the tutorial itself never performs it.</summary>
    private void Await(FrameworkElement element, StepType type)
    {
        RoutedEventHandler done = (_, _) => ActionObserved();
        TextChangedEventHandler typed = (_, _) => ActionObserved();
        SelectionChangedEventHandler selected = (_, _) => ActionObserved();
        MouseButtonEventHandler clicked = (_, _) => ActionObserved();
        if (type is StepType.Click or StepType.Wait) element.AddHandler(ButtonBase.ClickEvent, done, true);
        if (type is StepType.Click or StepType.Wait) element.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, clicked, true);
        if (type is StepType.Input or StepType.Wait) element.AddHandler(TextBoxBase.TextChangedEvent, typed, true);
        if (type is StepType.Select or StepType.Wait)
        {
            element.AddHandler(Selector.SelectionChangedEvent, selected, true);
            element.AddHandler(ToggleButton.CheckedEvent, done, true);
            element.AddHandler(ToggleButton.UncheckedEvent, done, true);
            element.AddHandler(Expander.ExpandedEvent, done, true);
        }
        if (type is StepType.Select) element.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, clicked, true);
        var previous = _detach;
        _detach = () =>
        {
            previous?.Invoke();
            element.RemoveHandler(ButtonBase.ClickEvent, done);
            element.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, clicked);
            element.RemoveHandler(TextBoxBase.TextChangedEvent, typed);
            element.RemoveHandler(Selector.SelectionChangedEvent, selected);
            element.RemoveHandler(ToggleButton.CheckedEvent, done);
            element.RemoveHandler(ToggleButton.UncheckedEvent, done);
            element.RemoveHandler(Expander.ExpandedEvent, done);
        };
    }

    private void ActionObserved()
    {
        if (_actionDone || _tutorial is null) return;
        _actionDone = true;
        if (_card.Child is FrameworkElement root && root.FindName("StatusLine") is TextBlock status)
        {
            status.Text = "Готово! Переходим к следующему шагу…";
            status.SetResourceReference(TextBlock.ForegroundProperty, "Success");
        }
        _timer.Start();
    }

    // ---- Card, spotlight and placement --------------------------------------------------------------------------

    private sealed record CardButton(string Label, string Id, bool Primary, Action Click);

    private sealed class CardSpec
    {
        public string Overline = "";
        public string? Counter;
        public double? Progress;
        public string? Icon;
        public string Title = "";
        public string Text = "";
        public string? Example;
        public string? Result;
        public string? Tip;
        public string? Note;
        public string? Status;
        public (int Index, int Total)? Dots;
        public (string Label, Action Click)? Skip;
        public string SkipId = "TutorialSkip";
        public (string Label, Action Click)? Footnote;
        public List<CardButton> Buttons = [];
    }

    private void Render(CardSpec spec, FrameworkElement? target, bool highlight = true)
    {
        var root = new StackPanel();
        NameScope.SetNameScope(root, new NameScope());

        var header = new DockPanel { LastChildFill = false };
        var close = new Button { Content = "✕", ToolTip = "Закрыть (Esc)", Width = 24, Height = 24, Padding = new Thickness(0) };
        close.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        AutomationProperties.SetAutomationId(close, "TutorialClose");
        AutomationProperties.SetName(close, "Закрыть обучение");
        close.Click += (_, _) => { if (CardKind is "onboarding") Hide(); else if (CardKind is "notice") { _learning.UpdateNoticeShown = true; Hide(); } else Pause(); };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        if (spec.Counter is { } counter)
        {
            var count = Block(counter, "HelpLabel");
            count.Margin = new Thickness(0, 4, 10, 0);
            DockPanel.SetDock(count, Dock.Right);
            header.Children.Add(count);
        }
        var overline = Block(spec.Overline, "HelpLabel");
        overline.Margin = new Thickness(0, 4, 0, 0);
        overline.SetResourceReference(TextBlock.ForegroundProperty, "AccentGold");
        header.Children.Add(overline);
        root.Children.Add(header);

        if (spec.Progress is { } progress)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = progress, IsTabStop = false };
            bar.SetResourceReference(FrameworkElement.StyleProperty, "TutorialProgress");
            AutomationProperties.SetName(bar, spec.Counter ?? "");
            root.Children.Add(bar);
        }
        else root.Children.Add(new Border { Height = 10 });

        if (spec.Icon is { } icon && TryFind(icon) is Geometry geometry)
        {
            var badge = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10),
                Child = new Path { Data = geometry, StrokeThickness = 1.3, Width = 22, Height = 22, Stretch = Stretch.Uniform }
            };
            badge.SetResourceReference(Border.BackgroundProperty, "SelectedBackground");
            ((Path)badge.Child).SetResourceReference(Shape.StrokeProperty, "AccentGold");
            root.Children.Add(badge);
        }
        var title = Block(spec.Title, "HelpTitle");
        title.FontSize = 16;
        if (spec.Icon is not null) title.TextAlignment = TextAlignment.Center;
        AutomationProperties.SetAutomationId(title, "TutorialTitle");
        root.Children.Add(title);
        var text = Block(spec.Text, "HelpText");
        text.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetAutomationId(text, "TutorialText");
        root.Children.Add(text);
        if (spec.Note is { } note) root.Children.Add(Box("Важно: " + note, "HelpWarning"));
        if (spec.Example is { } example) root.Children.Add(Box("Пример: " + example, "HelpExample"));
        if (spec.Result is { } result)
        {
            root.Children.Add(Block("Что произойдёт", "HelpLabel"));
            root.Children.Add(Block(result, "HelpText"));
        }
        if (spec.Tip is { } tip) root.Children.Add(Box("💡 " + tip, "HelpExample"));
        if (spec.Status is { } status)
        {
            var line = Block(status, "HelpLabel");
            line.SetResourceReference(TextBlock.ForegroundProperty, "Information");
            line.Margin = new Thickness(0, 10, 0, 0);
            AutomationProperties.SetAutomationId(line, "TutorialStatus");
            root.Children.Add(line);
            root.RegisterName("StatusLine", line);
        }
        if (spec.Dots is { } dots)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            for (var i = 0; i < dots.Total; i++)
            {
                var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(3, 0, 3, 0) };
                dot.SetResourceReference(Shape.FillProperty, i == dots.Index ? "AccentGold" : "BorderDefault");
                row.Children.Add(dot);
            }
            root.Children.Add(row);
        }

        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        Button? primary = null;
        foreach (var definition in Enumerable.Reverse(spec.Buttons))
        {
            var button = new Button { Content = definition.Label, Margin = new Thickness(6, 0, 0, 0), MinWidth = 74 };
            button.SetResourceReference(FrameworkElement.StyleProperty, definition.Primary ? "PrimaryButton" : "SecondaryButton");
            AutomationProperties.SetAutomationId(button, definition.Id);
            button.Click += (_, _) => definition.Click();
            DockPanel.SetDock(button, Dock.Right);
            footer.Children.Add(button);
            if (definition.Primary) primary = button;
        }
        if (spec.Skip is { } skip)
        {
            var link = new Button { Content = skip.Label, VerticalAlignment = VerticalAlignment.Center };
            link.SetResourceReference(FrameworkElement.StyleProperty, "LinkButton");
            AutomationProperties.SetAutomationId(link, spec.SkipId);
            link.Click += (_, _) => skip.Click();
            footer.Children.Add(link);
        }
        root.Children.Add(footer);
        if (spec.Footnote is { } footnote)
        {
            var link = new Button { Content = footnote.Label, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            link.SetResourceReference(FrameworkElement.StyleProperty, "LinkButton");
            link.SetResourceReference(Control.ForegroundProperty, "TextSecondary");
            AutomationProperties.SetAutomationId(link, "TutorialNeverForSection");
            link.Click += (_, _) => footnote.Click();
            root.Children.Add(link);
        }

        _card.Child = root;
        _target = target;
        _popup.PlacementTarget = target ?? (UIElement)_shell.OverlayLayer;
        _popup.Placement = target is null ? PlacementMode.Center : PlacementMode.Custom;
        if (target is not null && highlight) ShowSpotlight(target);
        else if (target is null && CardKind is "slide" or "onboarding" or "requirement" or "resume" or "completion") ShowDim();
        else HideSpotlight();
        // A popup is a topmost window: show it only while ExileDock is the active window, otherwise wait for activation.
        var active = _shell.Window.IsActive;
        _popup.IsOpen = active;
        _hiddenByDeactivation = !active;
        Reposition();
        // Information cards take the keyboard so Enter/Esc work; action steps leave the focus where the user types.
        if (CardKind is not "step" || spec.Status is null)
            _card.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => primary?.Focus());
    }

    private object? TryFind(string key) => _shell.Window.TryFindResource(key);

    private static TextBlock Block(string text, string style)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(FrameworkElement.StyleProperty, style);
        return block;
    }

    private static Border Box(string text, string style)
    {
        var border = new Border { Child = Block(text, "HelpText") };
        border.SetResourceReference(FrameworkElement.StyleProperty, style);
        return border;
    }

    private void CardKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (CardKind is "onboarding" or "notice") Hide();
            else Pause();
            e.Handled = true;
        }
        else if (CardKind == "slide" && e.Key == Key.Right) { Next(); e.Handled = true; }
        else if (CardKind == "slide" && e.Key == Key.Left) { Back(); e.Handled = true; }
    }

    private void ShowSpotlight(FrameworkElement target)
    {
        _frame.Visibility = Visibility.Visible;
        _dim.Visibility = Visibility.Visible;
        target.LayoutUpdated += TargetLayoutUpdated;
        var previous = _detach;
        _detach = () =>
        {
            previous?.Invoke();
            target.LayoutUpdated -= TargetLayoutUpdated;
        };
        UpdateSpotlight();
    }

    private void ShowDim()
    {
        _frame.Visibility = Visibility.Collapsed;
        var layer = _shell.OverlayLayer;
        _dim.Data = new RectangleGeometry(new Rect(0, 0, layer.ActualWidth, layer.ActualHeight));
        _dim.Visibility = Visibility.Visible;
    }

    private void HideSpotlight()
    {
        _frame.Visibility = Visibility.Collapsed;
        _dim.Visibility = Visibility.Collapsed;
        _targetRect = Rect.Empty;
    }

    // LayoutUpdated fires once per layout pass, only while a step is highlighted; nothing polls in the background.
    private void TargetLayoutUpdated(object? sender, EventArgs e)
    {
        if (UpdateSpotlight()) Reposition();
    }

    /// <summary>Moves the frame to the element's current bounds; true when they changed (resize, scroll, splitter, DPI).</summary>
    private bool UpdateSpotlight()
    {
        if (_target is not { } target || _frame.Visibility != Visibility.Visible) return false;
        var layer = _shell.OverlayLayer;
        Rect rect;
        try
        {
            // The layer is a sibling of the page, not an ancestor: transform through the common window root.
            if (!target.IsVisible || layer.FindCommonVisualAncestor(target) is null) rect = Rect.Empty;
            else rect = target.TransformToVisual(layer).TransformBounds(new Rect(target.RenderSize));
        }
        catch (InvalidOperationException) { rect = Rect.Empty; }
        if (rect == _targetRect) return false;
        _targetRect = rect;
        if (rect.IsEmpty)
        {
            // Scrolled away or hidden for a moment: keep listening, draw nothing.
            _frame.Width = _frame.Height = 0;
            _dim.Visibility = Visibility.Collapsed;
            return true;
        }
        rect.Inflate(4, 4);
        Canvas.SetLeft(_frame, rect.X);
        Canvas.SetTop(_frame, rect.Y);
        _frame.Width = rect.Width;
        _frame.Height = rect.Height;
        var whole = new RectangleGeometry(new Rect(0, 0, layer.ActualWidth, layer.ActualHeight));
        _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, whole, new RectangleGeometry(rect, 6, 6));
        _dim.Visibility = Visibility.Visible;
        return true;
    }

    private void Reposition()
    {
        if (!_popup.IsOpen) return;
        if (_dim.Visibility == Visibility.Visible && _frame.Visibility != Visibility.Visible)
        {
            var layer = _shell.OverlayLayer;
            _dim.Data = new RectangleGeometry(new Rect(0, 0, layer.ActualWidth, layer.ActualHeight));
        }
        // Nudging the offset makes WPF place the popup again against the current target position.
        var offset = _popup.HorizontalOffset;
        _popup.HorizontalOffset = offset + 0.01;
        _popup.HorizontalOffset = offset;
    }

    /// <summary>
    /// Beside the element, preferring a side where the card stays inside the window (right, left, below, above).
    /// WPF still keeps the card inside the monitor work area if no side fits.
    /// </summary>
    private CustomPopupPlacement[] Place(Size popup, Size target, Point offset) => PopupFit.Order(_target, popup, target,
    [
        new(new Point(target.Width + 14, 0), PopupPrimaryAxis.Vertical),
        new(new Point(-popup.Width - 14, 0), PopupPrimaryAxis.Vertical),
        new(new Point(0, target.Height + 12), PopupPrimaryAxis.Horizontal),
        new(new Point(0, -popup.Height - 12), PopupPrimaryAxis.Horizontal)
    ]);

    private void Detach()
    {
        _timer.Stop();
        var detach = _detach;
        _detach = null;
        detach?.Invoke();
    }

    private void Hide()
    {
        Detach();
        HideSpotlight();
        _popup.IsOpen = false;
        _hiddenByDeactivation = false;
        _card.Child = null;
        _target = null;
        CardKind = null;
        if (_tutorial is null && _restoreFocus is UIElement { IsVisible: true } focus)
            focus.Focus();
        if (_tutorial is null) _restoreFocus = null;
    }
}
