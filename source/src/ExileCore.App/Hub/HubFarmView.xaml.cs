using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ExileCore.App.Controls;
using ExileCore.Core;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class HubFarmView : UserControl
{
    private static readonly (string Id, string Name)[] Mechanics =
    {
        ("Abyss", "Бездна"),
        ("Ritual", "Ритуал"),
        ("Expedition", "Экспедиция"),
        ("Breach", "Разлом"),
        ("Delirium", "Делириум"),
        ("SoulCores", "Ядра душ")
    };

    private readonly ObservableCollection<FarmStrategy> _strategies = new();
    private List<FarmMechanicView> _mechanics = new();
    private CurrencySnapshot? _snapshot;
    private bool _loaded;

    public HubFarmView()
    {
        InitializeComponent();
        LeaguePicker.SelectionChanged += _ => { };
        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            LoadLeagues();
            LoadStrategies();
        };
    }

    private void LoadLeagues()
    {
        var services = App.Instance.Services;
        var leagues = services.Leagues.Count > 0
            ? services.Leagues
            : new List<TradeLeague> { new() { Id = services.LeagueOrDefault(), Text = services.LeagueOrDefault() } };
        LeaguePicker.ItemsSource = leagues.Select(l => new PickerEntry { Name = l.Text }).ToList();
        LeaguePicker.RefreshCategories();
        LeaguePicker.SelectByName(services.LeagueOrDefault());
    }

    private void LoadStrategies()
    {
        _strategies.Clear();
        foreach (var strategy in FarmStore.Load()) _strategies.Add(strategy);
        StrategyList.ItemsSource = _strategies;
    }

    private async void LoadPrices_Click(object sender, RoutedEventArgs e)
    {
        var league = LeaguePicker.SelectedEntry?.Name ?? App.Instance.Services.LeagueOrDefault();
        StatusText.Text = "Загрузка…";
        try
        {
            _snapshot = await App.Instance.Services.Ninja.GetCurrencyAsync(league);
            BuildMechanics();
            var state = _snapshot.StatusLine(DateTimeOffset.Now);
            StatusText.Text = $"{state} · {_snapshot.Categories.Sum(c => c.Rows.Count)} позиций";
        }
        catch (Exception ex)
        {
            StatusText.Text = "ошибка загрузки";
            ExileCore.Core.AppPaths.Log("hub farm: " + ex);
        }
    }

    private void BuildMechanics()
    {
        if (_snapshot is null) return;
        var rows = new List<FarmMechanicView>();
        foreach (var definition in Mechanics)
        {
            var category = _snapshot.Categories.FirstOrDefault(c => c.Id == definition.Id);
            var top = category?.Rows.Take(5).ToList() ?? new List<CurrencyRateRow>();
            rows.Add(new FarmMechanicView
            {
                Id = definition.Id,
                Name = definition.Name,
                TopName = top.FirstOrDefault() is { } best ? Services.GameNames.Currency(best.Name) : "нет данных",
                TopValue = top.FirstOrDefault()?.DivineValue ?? 0,
                Top5Value = top.Sum(r => r.DivineValue),
                Count = category?.Rows.Count ?? 0,
                Rows = category?.Rows ?? new List<CurrencyRateRow>()
            });
        }

        _mechanics = rows.OrderByDescending(r => r.Top5Value).ToList();
        MechanicsList.ItemsSource = _mechanics;
        if (_mechanics.Count > 0) SelectMechanic(_mechanics[0]);
    }

    private void Mechanic_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FarmMechanicView mechanic)
            SelectMechanic(mechanic);
    }

    private void SelectMechanic(FarmMechanicView mechanic)
    {
        RewardsHeader.Text = mechanic.Name;
        RewardsList.ItemsSource = mechanic.Rows.Take(30).ToList();
    }

    private void RecalcStrategies_Click(object sender, RoutedEventArgs e)
    {
        StrategyList.ItemsSource = null;
        StrategyList.ItemsSource = _strategies;
        FarmStore.Save(_strategies.ToList());
        StatusText.Text = "сценарии сохранены";
    }
}
