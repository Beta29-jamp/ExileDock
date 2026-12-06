using System.IO;
using System.Text.Json;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public sealed class FarmMechanicView
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string TopName { get; init; } = "";
    public double TopValue { get; init; }
    public double Top5Value { get; init; }
    public int Count { get; init; }
    public List<CurrencyRateRow> Rows { get; init; } = new();

    public string TopLabel => TopValue > 0 ? $"{Services.GameDisplay.Number(TopValue)} {Services.GameDisplay.Unit("divine")}" : "—";
    public string Top5Label => Top5Value > 0 ? $"{Services.GameDisplay.Number(Top5Value)} {Services.GameDisplay.Unit("divine")}" : "—";
}

public sealed class FarmStrategy
{
    public string Mechanic { get; set; } = "";
    public double Minutes { get; set; } = 30;
    public double Cost { get; set; }
    public double Loot { get; set; }

    public double ProfitPerHour =>
        Minutes <= 0 ? 0 : (Loot - Cost) / (Minutes / 60.0);
    public string ProfitLabel => ProfitPerHour == 0 ? "—" : $"{Services.GameDisplay.Number(ProfitPerHour)} {Services.GameDisplay.Unit("divine")}/ч";
}

public static class FarmStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public static string FilePath => Path.Combine(AppPaths.DataDir, "hub-farm-strategies.json");

    public static List<FarmStrategy> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<FarmStrategy>>(File.ReadAllText(FilePath), Options) ?? CreateDefault();
        }
        catch (Exception ex)
        {
            AppPaths.Log("farm strategies load: " + ex);
            AppPaths.PreserveUnreadable(FilePath);
        }
        return CreateDefault();
    }

    public static void Save(List<FarmStrategy> strategies)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            AppPaths.WriteJsonFile(FilePath, JsonSerializer.Serialize(strategies, Options));
        }
        catch (Exception ex)
        {
            AppPaths.Log("farm strategies save: " + ex);
        }
    }

    public static List<FarmStrategy> CreateDefault() => new()
    {
        new() { Mechanic = "Бездна" },
        new() { Mechanic = "Ритуал" },
        new() { Mechanic = "Экспедиция" },
        new() { Mechanic = "Разлом" },
        new() { Mechanic = "Делириум" },
        new() { Mechanic = "Ядра душ" }
    };
}
