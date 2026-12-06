using System.IO;
using System.Text.Json;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public sealed class HubBuildCatalog
{
    public string AsOf { get; set; } = "";
    public List<HubBuildSummary> Builds { get; set; } = new();
}

public sealed class HubBuildSummary
{
    public int Rank { get; set; }
    public string Title { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Ascendancy { get; set; } = "";
    public int Favorites { get; set; }
    public string Author { get; set; } = "";
    public string Url { get; set; } = "";

    public string ClassRu => ExileCore.App.Services.GameNames.Class(ClassName);
    public string AscendancyRu => ExileCore.App.Services.GameNames.Ascendancy(Ascendancy);

    public string FavoritesText => Favorites.ToString("N0");
}

public static class HubData
{
    public static string SiteRoot => Path.Combine(AppContext.BaseDirectory, "hub", "site");

    public static HubBuildCatalog LoadBuildCatalog()
    {
        var path = Path.Combine(SiteRoot, "build-catalog.json");
        try
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("build-catalog.json not found", path);
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<HubBuildCatalog>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new HubBuildCatalog();
        }
        catch (Exception ex)
        {
            AppPaths.Log("hub catalog: " + ex);
            return new HubBuildCatalog();
        }
    }

    public static T? LoadJson<T>(string fileName)
    {
        var path = Path.Combine(SiteRoot, fileName);
        try
        {
            if (!File.Exists(path)) return default;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (Exception ex)
        {
            AppPaths.Log("hub data " + fileName + ": " + ex);
            return default;
        }
    }
}
