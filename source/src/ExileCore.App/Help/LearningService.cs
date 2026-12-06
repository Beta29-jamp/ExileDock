using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using ExileCore.Core;

namespace ExileCore.App.Help;

public enum TutorialStatus { NotStarted, InProgress, Completed, Skipped }

public enum OnboardingStatus { NotStarted, Completed, Skipped, Dismissed }

public sealed class TutorialProgress
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TutorialStatus Status { get; set; }
    public int Step { get; set; }
    public int Version { get; set; }
    public DateTime Updated { get; set; }
}

/// <summary>Everything the learning system remembers. Not tied to a build; lives in learning-state.json of the profile.</summary>
public sealed class LearningState
{
    public int Schema { get; set; } = 1;
    public bool Enabled { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public OnboardingStatus Onboarding { get; set; }
    /// <summary>The one-time notice for users who updated from a version without the help system.</summary>
    public bool UpdateNoticeShown { get; set; }
    public bool ShowWelcome { get; set; } = true;
    public bool ShowHints { get; set; } = true;
    public string? Current { get; set; }
    public int CurrentStep { get; set; }
    public Dictionary<string, TutorialProgress> Tutorials { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Targets whose welcome slides the user switched off with «Больше не показывать».</summary>
    public HashSet<string> DisabledWelcome { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// LearningModeService + TutorialProgressService + TutorialStateStore: the single place that knows whether learning
/// mode is on and how far each tutorial got. Contextual «?» help does not depend on it.
/// </summary>
public sealed class LearningService : INotifyPropertyChanged
{
    private static LearningService? _instance;
    private readonly string _file;
    private LearningState _state;

    public static LearningService Instance => _instance ??= new LearningService(Path.Combine(AppPaths.DataDir, FileName));
    public const string FileName = "learning-state.json";

    /// <summary>True when the state file did not exist before this run.</summary>
    public bool IsNewFile { get; }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised after learning mode is switched on or off.</summary>
    public event Action<bool>? EnabledChanged;
    /// <summary>Raised after any tutorial progress change.</summary>
    public event EventHandler<EventArgs>? ProgressChanged;

    internal LearningService(string file)
    {
        _file = file;
        IsNewFile = !File.Exists(file);
        _state = Read(file);
    }

    /// <summary>Replaces the shared instance (tests and benchmarks use an isolated file).</summary>
    internal static void Reset(LearningService? service) => _instance = service;

    public LearningState State => _state;

    public bool Enabled
    {
        get => _state.Enabled;
        set
        {
            if (_state.Enabled == value) return;
            _state.Enabled = value;
            Save();
            Raise(nameof(Enabled));
            Raise(nameof(HintsVisibility));
            EnabledChanged?.Invoke(value);
        }
    }

    public bool ShowWelcome
    {
        get => _state.ShowWelcome;
        set { if (_state.ShowWelcome == value) return; _state.ShowWelcome = value; Save(); Raise(nameof(ShowWelcome)); }
    }

    public bool ShowHints
    {
        get => _state.ShowHints;
        set
        {
            if (_state.ShowHints == value) return;
            _state.ShowHints = value;
            Save();
            Raise(nameof(ShowHints));
            Raise(nameof(HintsVisibility));
        }
    }

    /// <summary>Visibility of inline learning hints: learning mode on and extra explanations allowed.</summary>
    public Visibility HintsVisibility => _state.Enabled && _state.ShowHints ? Visibility.Visible : Visibility.Collapsed;

    public OnboardingStatus Onboarding
    {
        get => _state.Onboarding;
        set { if (_state.Onboarding == value) return; _state.Onboarding = value; Save(); ProgressChanged?.Invoke(this, EventArgs.Empty); }
    }

    public bool UpdateNoticeShown
    {
        get => _state.UpdateNoticeShown;
        set { if (_state.UpdateNoticeShown == value) return; _state.UpdateNoticeShown = value; Save(); }
    }

    public TutorialStatus Status(string id) => _state.Tutorials.TryGetValue(id, out var p) ? p.Status : TutorialStatus.NotStarted;

    public int SavedStep(string id) => _state.Tutorials.TryGetValue(id, out var p) && p.Status == TutorialStatus.InProgress ? p.Step : 0;

    /// <summary>True when a finished tutorial was written for an older content version.</summary>
    public bool IsOutdated(Tutorial tutorial) =>
        _state.Tutorials.TryGetValue(tutorial.Id, out var p) && p.Status is TutorialStatus.Completed && p.Version < tutorial.Version;

    public bool WelcomeDisabled(string target) => _state.DisabledWelcome.Contains(target);

    public void DisableWelcome(string target)
    {
        if (_state.DisabledWelcome.Add(target)) Save();
    }

    public void SetProgress(Tutorial tutorial, TutorialStatus status, int step = 0)
    {
        _state.Tutorials[tutorial.Id] = new TutorialProgress
        {
            Status = status, Step = status == TutorialStatus.InProgress ? step : 0, Version = tutorial.Version, Updated = DateTime.UtcNow
        };
        if (status == TutorialStatus.InProgress)
        {
            _state.Current = tutorial.Id;
            _state.CurrentStep = step;
        }
        else if (_state.Current == tutorial.Id)
        {
            _state.Current = null;
            _state.CurrentStep = 0;
        }
        Save();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets tutorial progress and the onboarding answer. Builds, settings and game data are not touched.</summary>
    public void ResetProgress()
    {
        _state.Tutorials.Clear();
        _state.DisabledWelcome.Clear();
        _state.Current = null;
        _state.CurrentStep = 0;
        _state.Onboarding = OnboardingStatus.NotStarted;
        Save();
        ProgressChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Completed tutorials out of all tutorials the interface offers (for the learning-centre progress bar). Lessons of
    /// hidden sections keep their saved progress but are not counted.
    /// </summary>
    public (int Done, int Total) Completion(HelpContent content)
    {
        var offered = content.Tutorials.Values.Where(t => !HiddenSections.Contains(t.Target)).ToList();
        return (offered.Count(t => Status(t.Id) == TutorialStatus.Completed), offered.Count);
    }

    private static LearningState Read(string file)
    {
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<LearningState>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppPaths.Log("learning state: " + ex.Message);
            AppPaths.PreserveUnreadable(file);
        }
        return new LearningState();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            AppPaths.WriteJsonFile(_file, JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppPaths.Log("learning state save: " + ex.Message);
        }
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
