using ExileCore.App.Help;

// Read-only state probes for the help system. Each one reads a field the view already keeps; none calculates or loads.

namespace ExileCore.App.Hub
{
    public partial class HubView
    {
        internal HubCraftView? CraftView => _craft;
    }

    public partial class HubBuildView
    {
        internal HubBuild? CurrentBuild => _current;
        internal bool HasCalculation => _offence is not null || _current?.Stats.Count > 0;

        /// <summary>Registers the build-related help conditions (weakly: the view can still be collected).</summary>
        internal void RegisterHelpConditions()
        {
            HelpConditions.Register("build.loaded", this, v => v._current is not null);
            HelpConditions.Register("build.calculated", this, v => v.HasCalculation);
            HelpConditions.Register("build.hasItems", this, v => v._current?.Gear.Any(g => !g.IsEmpty) == true);
            HelpConditions.Register("build.hasSkills", this, v => v._current?.Skills.Count > 0);
            HelpConditions.Register("build.hasPassives", this, v => v._current?.PassiveNodes.Count > 0);
            HelpConditions.Register("build.multipleItemSets", this, v => v._current is { } b && HubPob.ItemSets(b).Count() > 1);
            HelpConditions.Register("tree.ready", this, v => v.TreeView.IsReady);
            HelpConditions.Register("tree.gpu", this, v => v.TreeView.GpuHost is not null);
            HelpConditions.Register("trade.hasQueue", this, v => v.SmartTradePanel.QueueCount > 0);
            HelpConditions.Register("trade.hasResults", this, v => v.SmartTradePanel.HasResults);
            HelpConditions.Register("gear.hasCandidates", this, v => v.GearOptimizerPanel.CandidateCount > 0);
            HelpConditions.Register("gear.hasPlans", this, v => v.GearOptimizerPanel.HasPlans);
            HelpConditions.Register("optimizer.hasResults", this, v => v.OptimizerPanel.HasResults);
            HelpConditions.Register("advisor.hasRecord", this, v => v.AdvisorPanel.Record is not null);
        }
    }

    public partial class SmartTradeView
    {
        internal int QueueCount => _queue.Count;
        internal bool HasResults => _evaluated.Count > 0;
    }

    public partial class GearOptimizerView
    {
        internal int CandidateCount => _candidates.Count;
        internal bool HasPlans => _result is not null || Plans.Items.Count > 0;
    }

    public partial class OptimizerView
    {
        internal bool HasResults => _results.Count > 0;
    }

    public partial class HubCraftView
    {
        internal bool DataReady => _data is not null;
    }
}

namespace ExileCore.App.Controls
{
    public partial class UpdatesView
    {
        internal bool CatalogChecked => _latest is not null;
    }

    public partial class DiagnosticsView
    {
        internal bool RunLoaded => _run.ValueKind == System.Text.Json.JsonValueKind.Object;
    }
}
