using ExileCore.App.Services;
using System.Windows;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public partial class HubBuildView
{
    private BuildComparisonService? _optimizer;
    private CancellationTokenSource? _nodePreview;
    private string? _previewedHash;
    private int _previewedNode;

    private void WireOptimizer()
    {
        _optimizer = new BuildComparisonService(_pobRuntime);
        OptimizerPanel.Setup(_optimizer);
        SmartTradePanel.Setup(_optimizer);
        GearOptimizerPanel.Setup(_optimizer);
        GearOptimizerPanel.TradeCandidates = () => SmartTradePanel.Queued;
        GearOptimizerPanel.Rates = () => SmartTradePanel.Rates;
        GearOptimizerPanel.SaveRate = SmartTradePanel.SetRate;
        GearOptimizerPanel.Commit = CommitGear;
        AdvisorPanel.Setup(_optimizer);
        AdvisorPanel.TradeCandidates = () => SmartTradePanel.Queued;
        AdvisorPanel.Rates = () => SmartTradePanel.Rates;
        AdvisorPanel.League = () => SmartTradePanel.LeagueName;
        AdvisorPanel.Tree = () => _treeData;
        AdvisorPanel.Commit = CommitAdvisor;
        AdvisorPanel.SaveVariant = SaveOptimizerVariant;
        AdvisorPanel.ShowTree = ShowOptimizerPath;
        AdvisorPanel.OpenTab = OpenAdvisorTarget;
        SmartTradePanel.Equip += ApplyOptimizer;
        OptimizerPanel.Apply += ApplyOptimizer;
        OptimizerPanel.SaveVariant += SaveOptimizerVariant;
        OptimizerPanel.ShowTree += ShowOptimizerPath;
        GearPanel.CompareRequested += () =>
        {
            var raw = _readEquipmentClipboard();
            OptimizerTab.IsChecked = true;
            OptimizerPanel.OpenItem(raw);
        };
        TreeView.OptimizerRequested += (id, mode) => _ = PreviewOptimizerNode(id, mode);
        TreeView.OptimizerHoverChanged += () =>
        {
            _nodePreview?.Cancel();
            _previewedHash = null;
        };
    }

    private (CalculationTrace? Trace, string? Name, ImmutableBuild? Basis) _basisCache;
    private (string? Key, List<ImmutableBuild>? Builds) _othersCache;

    /// <summary>
    /// The immutable snapshot of the last calculation. Parsing the PoB2 XML is not free, so one calculation is parsed
    /// once and the same snapshot is handed to every tool until the build is recalculated or renamed.
    /// </summary>
    private ImmutableBuild? CurrentOptimizerBasis()
    {
        if (_current is not { } build || _lastTrace is not { Error: null, Parsed: not null } trace) return null;
        if (ReferenceEquals(_basisCache.Trace, trace) && _basisCache.Name == build.Name) return _basisCache.Basis;
        var basis = ImmutableBuild.FromXml(build.Id, build.Name, trace.Xml);
        _basisCache = (trace, build.Name, basis);
        return basis;
    }

    /// <summary>Snapshots of the other saved builds, rebuilt only when one of them changed.</summary>
    private List<ImmutableBuild> OtherBuilds(HubBuild current)
    {
        var others = _store.Builds.Where(b => b.Id != current.Id && !string.IsNullOrWhiteSpace(b.ClassName)).ToList();
        var key = string.Join("|", others.Select(b => $"{b.Id}:{b.Name}:{_store.LastChanged(b).Ticks}")) + "#" + (_treeData is null ? 0 : 1);
        if (_othersCache.Key == key && _othersCache.Builds is { } cached) return cached;
        var captured = others.Select(b => ImmutableBuild.Capture(b, _treeData)).ToList();
        _othersCache = (key, captured);
        return captured;
    }

    private void RefreshOptimizer()
    {
        if (_current is null) return;
        if (SmartTradeTab.IsChecked == true)
        {
            var current = _lastTrace?.Parsed;
            SmartTradePanel.SetBaseline(CurrentOptimizerBasis(), current is null ? null :
                $"{GameNames.Skill(current.SkillName)} · комплект {current.WeaponSet} · MAIN");
        }
        if (AdvisorTab.IsChecked == true)
        {
            var state = _lastTrace?.Parsed;
            AdvisorPanel.SetBaseline(CurrentOptimizerBasis(), state is null ? null :
                $"{GameNames.Skill(state.SkillName)} · комплект {state.WeaponSet} · MAIN");
        }
        if (GearOptimizerTab.IsChecked == true)
        {
            var calculated = _lastTrace?.Parsed;
            GearOptimizerPanel.SetBaseline(CurrentOptimizerBasis(), calculated is null ? null :
                $"{GameNames.Skill(calculated.SkillName)} · комплект {calculated.WeaponSet} · MAIN");
        }
        if (OptimizerTab.IsChecked != true) return;
        var basis = CurrentOptimizerBasis();
        var others = OtherBuilds(_current);
        var focus = _lastTrace?.Parsed;
        OptimizerPanel.SetBaseline(basis, others, focus is null ? null : $"{GameNames.Skill(focus.SkillName)} · комплект {focus.WeaponSet} · MAIN");
    }

    private void InvalidateOptimizer()
    {
        _nodePreview?.Cancel();
        _previewedHash = null;
        OptimizerPanel.Invalidate();
        SmartTradePanel.SetBaseline(null);
        GearOptimizerPanel.SetBaseline(null);
        AdvisorPanel.SetBaseline(null);
    }

    private void OpenAdvisorTarget(string target)
    {
        if (target == "smart-trade") SmartTradeTab.IsChecked = true;
        else if (target == "gear-optimizer") GearOptimizerTab.IsChecked = true;
        else OpenCraft?.Invoke();
    }

    /// <summary>Set by the hub, which owns the crafting page.</summary>
    internal Action? OpenCraft { get; set; }

    /// <summary>
    /// Applies an advisor change after confirmation. The stored state is rebuilt and recalculated first, so what is
    /// saved calculates exactly like the preview. Returns why nothing was changed, or null.
    /// </summary>
    private async Task<string?> CommitAdvisor(AdvisorCommit commit)
    {
        if (_current is not { } selected || _optimizer is not { } optimizer || commit.Basis.BuildId != selected.Id)
            return "выбран другой билд.";
        bool Unchanged() => ReferenceEquals(_current, selected) &&
            ImmutableBuild.Capture(selected, _treeData).Hash == commit.Basis.Hash;
        if (!Unchanged()) return "билд изменился. Выполните анализ заново.";
        if (!commit.Preview.CanApply) return "изменение нарушает ограничения.";
        ImmutableBuild state;
        try
        {
            state = AdvisorApply.State(commit.Basis, commit.Preview, commit.Equipment, commit.Title);
            var different = await AdvisorApply.MismatchesAsync(optimizer, state, commit.Preview.B, _treeData,
                CancellationToken.None);
            if (different.Count > 0)
                return "сохранённый билд рассчитывается не так, как предпросмотр (" + string.Join(", ", different.Take(4)) + ").";
        }
        catch (Exception ex) { return ex.Message; }
        if (!ConfirmAdvisor($"Применить «{commit.Title}»?\n{commit.Preview.Points}\n" +
                (commit.Equipment ? "Новые предметы попадут в новый набор, прежний сохранится.\n" : "") +
                (commit.KeepCopy ? "Копия билда до изменения будет сохранена." : "Копия билда не сохраняется.")))
            return "отменено.";
        // The confirmation dialog pumps messages, so the build is checked again before writing.
        if (!Unchanged()) return "билд изменился во время подтверждения.";
        if (commit.KeepCopy)
        {
            var copy = HubBuildStore.NewBuild();
            commit.Basis.ApplyTo(copy);
            copy.Name = selected.Name + " · до советника";
            _store.Builds.Add(copy);
        }
        state.ApplyTo(selected);
        ClearCalculation();
        _store.Save();
        FillBuildPicker();
        LoadCurrent();
        return null;
    }

    internal Func<string, bool> ConfirmAdvisor { get; set; } = text =>
        ExileCore.App.Services.Dialogs.Show(text, "ExileDock", MessageBoxButton.YesNo, MessageBoxImage.Question) ==
        MessageBoxResult.Yes;

    /// <summary>Adds the optimized equipment as a new item set, optionally making it active, as one change.</summary>
    private string? CommitGear(GearCommit commit)
    {
        if (_current is not { } selected || commit.SearchBasis.BuildId != selected.Id) return null;
        var current = ImmutableBuild.Capture(selected, _treeData);
        if (current.Hash != commit.ExpectedHash) return null;
        if (commit.Activate && ExileCore.App.Services.Dialogs.Show(
                $"Применить «{commit.Title}»?\nБудет создан и выбран новый набор предметов. Прежний набор сохранится.",
                "ExileDock", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return null;
        // The confirmation dialog pumps messages, so the build is checked again before writing.
        if (!ReferenceEquals(_current, selected) || ImmutableBuild.Capture(selected, _treeData).Hash != current.Hash) return null;
        var (state, _) = GearItemSets.Add(current, commit.CandidateXml, commit.Title, commit.Activate);
        state.ApplyTo(selected);
        ClearCalculation();
        _store.Save();
        var hash = ImmutableBuild.Capture(selected, _treeData).Hash;
        LoadCurrent();
        return hash;
    }

    private async Task PreviewOptimizerNode(int id, int mode)
    {
        if (_optimizer is not { } optimizer || CurrentOptimizerBasis() is not { } basis || _current is not { } build) return;
        if (_previewedHash == basis.Hash && _previewedNode == id && _nodePreview is not null) return;
        _nodePreview?.Cancel();
        using var request = new CancellationTokenSource();
        _nodePreview = request;
        _previewedHash = basis.Hash;
        _previewedNode = id;
        var remove = build.PassiveNodes.Contains(id);
        TreeView.UpdateOptimizerHover(id, "PoB2 рассчитывает предпросмотр…");
        try
        {
            var model = await optimizer.CompareAsync(basis, basis, new("", "passives", Nodes: [id], Mode: mode, Remove: remove),
                id.ToString(), new(Points: 65), false, true, request.Token);
            if (!request.IsCancellationRequested && CurrentOptimizerBasis()?.Hash == basis.Hash)
                TreeView.UpdateOptimizerHover(id, $"DPS {model.Dps} · Full {model.Full} · EHP {model.Defence}\n" +
                    $"{model.Points} · DPS/очко {model.Efficiency}" +
                    (model.Violations.Count == 0 ? "" : "\n" + model.Violations[0]));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) TreeView.UpdateOptimizerHover(id, ex.Message);
        }
        finally { if (ReferenceEquals(_nodePreview, request)) _nodePreview = null; }
    }

    private void ApplyOptimizer(OptimizerComparison result)
    {
        if (!result.CanApply || _current is not { } selected) return;
        if (!StillCurrent())
        {
            ExileCore.App.Services.Dialogs.Show("Билд изменился. Выполните сравнение заново.", "ExileDock");
            RefreshOptimizer();
            return;
        }
        if (ExileCore.App.Services.Dialogs.Show($"Применить «{result.Label}»?\n{result.Points}\n" +
            string.Join("\n", result.Context.Concat(result.Violations)),
            "ExileDock", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes || !StillCurrent()) return;
        try
        {
            result.Candidate.ApplyTo(selected);
            ClearCalculation();
            _store.Save();
            LoadCurrent();
        }
        catch (Exception ex) { ExileCore.App.Services.Dialogs.Show(ex.Message, "ExileDock"); }

        bool StillCurrent() => ReferenceEquals(_current, selected) && result.Baseline.BuildId == selected.Id &&
            ImmutableBuild.Capture(selected, _treeData).Hash == result.Baseline.Hash;
    }

    private void SaveOptimizerVariant(OptimizerComparison result)
    {
        try
        {
            var build = HubBuildStore.NewBuild();
            result.Candidate.ApplyTo(build);
            build.Name = result.Baseline.Name + " · " + result.Label;
            _store.Builds.Add(build);
            _store.Save();
            FillBuildPicker();
            RefreshOptimizer();
        }
        catch (Exception ex) { ExileCore.App.Services.Dialogs.Show(ex.Message, "ExileDock"); }
    }

    private void ShowOptimizerPath(OptimizerComparison result)
    {
        var ids = result.Added.Concat(result.Removed).Concat(result.Targets).Distinct().ToArray();
        if (ids.Length == 0 || _current?.CurrentPassiveSpec.TreeVersion != PassiveAttributes.TreeVersion) return;
        PassivesTab.IsChecked = true;
        TreeView.NavigateOptimizer(ids, result.Targets.LastOrDefault(ids[^1]));
    }
}
