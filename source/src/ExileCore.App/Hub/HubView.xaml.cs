using System.Windows;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

/// <summary>
/// Hosts the build workspace and the hub tools. The workspace is created with the window because every character
/// section uses it; Craft, Farm, Economy and the build catalogue are created the first time they are opened and then
/// kept, so their state and scroll positions survive switching sections.
/// </summary>
public partial class HubView : UserControl
{
    private HubCraftView? _craft;
    private HubFarmView? _farm;
    private HubEconomyView? _economy;
    private HubCatalogView? _catalog;

    public HubView()
    {
        InitializeComponent();
        BuildsHost.OpenCraft = () => ShowTool("craft");
    }

    internal HubBuildView Builds => BuildsHost;

    /// <summary>Raised when a tool asks to open another section, for example the craft planner from equipment.</summary>
    internal event Action<string>? ToolRequested;

    internal Task ShutdownAsync() => BuildsHost.ShutdownAsync();

    /// <summary>Shows the build workspace with one of its sections.</summary>
    internal void ShowBuild(string section)
    {
        Visibility = Visibility.Visible;
        SetVisible(BuildsHost);
        BuildsHost.ShowSection(section);
    }

    /// <summary>Shows one of the hub tools: craft, farm, economy or catalog.</summary>
    internal void ShowTool(string tool)
    {
        Visibility = Visibility.Visible;
        FrameworkElement view = tool switch
        {
            "craft" => _craft ??= Add(new HubCraftView { Builds = BuildsHost }),
            "farm" => _farm ??= Add(new HubFarmView()),
            "economy" => _economy ??= Add(new HubEconomyView()),
            "catalog" => _catalog ??= Add(new HubCatalogView()),
            _ => BuildsHost
        };
        SetVisible(view);
        if (tool == "craft") ToolRequested?.Invoke(tool);
    }

    private T Add<T>(T view) where T : FrameworkElement
    {
        view.Visibility = Visibility.Collapsed;
        Host.Children.Add(view);
        return view;
    }

    private void SetVisible(FrameworkElement shown)
    {
        foreach (FrameworkElement child in Host.Children)
            child.Visibility = ReferenceEquals(child, shown) ? Visibility.Visible : Visibility.Collapsed;
    }
}
