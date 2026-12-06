using System.Windows;
using System.Windows.Controls;
using ExileCore.App.Controls;
using ExileCore.Core;
using UserControl = System.Windows.Controls.UserControl;

namespace ExileCore.App.Hub;

public partial class HubEconomyView : UserControl
{
    private bool _loaded;

    public HubEconomyView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            LoadLeagues();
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

    private async void Load_Click(object sender, RoutedEventArgs e)
    {
        var league = LeaguePicker.SelectedEntry?.Name ?? App.Instance.Services.LeagueOrDefault();
        StatusText.Text = "Загрузка…";
        try
        {
            var snapshot = await App.Instance.Services.Ninja.GetCurrencyAsync(league);
            DivineText.Text = "1";
            DivineSub.Text = snapshot.ChaosPerDivine is { } perDivine ? $"1 divine = {perDivine:0.##} chaos" : "—";
            ChaosText.Text = snapshot.ChaosPerDivine?.ToString("0.##") ?? "—";
            ChaosSub.Text = "chaos за 1 divine";
            ExaltedText.Text = snapshot.ExaltedPerDivine?.ToString("0.#") ?? "—";
            ExaltedSub.Text = "exalted за 1 divine";
            CategoriesText.Text = snapshot.Categories.Count.ToString();
            UpdatedText.Text = snapshot.Updated.LocalDateTime.ToString("dd.MM HH:mm");

            var rows = snapshot.Categories.FirstOrDefault(c => c.Id == "Currency")?.Rows
                       ?? snapshot.Categories.SelectMany(c => c.Rows).ToList();
            TopList.ItemsSource = rows.Take(14).ToList();
            CategoryList.ItemsSource = snapshot.Categories.ToList();
            StatusText.Text = snapshot.StatusLine(DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            StatusText.Text = "ошибка";
            AppPaths.Log("hub economy: " + ex);
        }
    }
}
