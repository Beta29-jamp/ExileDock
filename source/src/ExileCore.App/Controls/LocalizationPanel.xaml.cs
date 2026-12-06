using System.IO;
using System.Windows;
using ExileCore.App.Hub;
using ExileCore.App.Help;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Localization;
using Forms = System.Windows.Forms;

namespace ExileCore.App.Controls;

public partial class LocalizationPanel : System.Windows.Controls.UserControl
{
    private bool _busy;

    public LocalizationPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
    }

    private static AppSettings Settings => App.Instance.Services.Settings;

    internal void Refresh()
    {
        var installed = LanguagePack.TryLoad(GameLocalization.UserFolder, out _);
        var game = LocalizationEnvironment.GameFolder(Settings.GameFolder);
        var build = game is null ? null : LanguagePackUpdater.InstalledBuild(game);
        PackText.Text = GameLocalization.Status;
        var notes = new List<string>();
        var shown = installed?.Manifest ?? GameLocalization.Text.Pack?.Manifest;
        if (installed is not null && installed.Manifest.ContentVersion != GameLocalization.Text.Pack?.Manifest.ContentVersion && GameLocalization.Language == GameLocalization.Russian)
            notes.Add("Новый пакет установлен — перезапусти ExileDock, чтобы увидеть его.");
        if (shown is not null)
        {
            if (build is not null && shown.GameVersion != build)
                notes.Add($"Игра обновилась ({build.Replace("steam:", "сборка ")}), пакет собран для другой версии ({shown.GameVersion.Replace("steam:", "сборка ")}) — обнови его.");
            else if (build is not null) notes.Add("Пакет соответствует установленной версии игры.");
            if (shown.TreeVersion != PassiveAttributes.TreeVersion)
                notes.Add($"Пакет проверен для дерева {shown.TreeVersion}, а ExileDock использует {PassiveAttributes.TreeVersion}: несовпавшие узлы останутся на английском.");
        }
        // The English texts are part of the program: nothing to build or update, and they work without the network.
        notes.Add($"Английский интерфейс встроен в программу: {ExileCore.Core.Localization.UiText.Shared.Count} текстов, " +
                  $"{HelpContent.For(HelpContent.EnglishCulture).Topics.Count} подсказок справки.");
        CompatibilityText.Text = string.Join("\n", notes);
        // Extracting a language pack from an installed game is a developer's step (Python, pyooz, dat-schema): an ordinary
        // build neither shows these controls nor carries the script. Users receive the ready pack.
        var developer = ReleasePolicy.Current.LanguagePackBuilder;
        UpdateButton.Visibility = GameButton.Visibility = ToolsButton.Visibility = SourcesText.Visibility =
            developer ? Visibility.Visible : Visibility.Collapsed;
        if (developer)
        {
            var tools = LocalizationEnvironment.Tools(Settings.LocalizationToolsFolder, out var missing);
            SourcesText.Text = $"Игра: {game ?? "не найдена"}\nИнструменты: " +
                (tools is null ? "не найдены — " + string.Join(", ", missing) : Path.GetDirectoryName(Path.GetDirectoryName(tools.Schema)));
            UpdateButton.IsEnabled = !_busy && game is not null && tools is not null;
        }
        InstallButton.IsEnabled = !_busy;
        RollbackButton.IsEnabled = !_busy && Directory.Exists(GameLocalization.UserFolder + PackInstaller.Previous);
    }

    /// <summary>Installs a language pack delivered as a signed archive (.zip with .manifest.json and .manifest.sig beside it).</summary>
    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = ExileCore.App.Services.Dialogs.Text("Языковой пакет (*.zip)|*.zip") };
        if (dialog.ShowDialog() != true) return;
        if (RuntimeUpdates.PublisherKey() is not { } key)
        {
            ResultText.Text = "В этой сборке нет ключа издателя: подпись пакета проверить нельзя, пакет не установлен.";
            return;
        }
        _busy = true;
        Refresh();
        try
        {
            var manifest = await LanguagePackBundle.InstallAsync(dialog.FileName, GameLocalization.UserFolder, key, PassiveAttributes.TreeVersion,
                DateTimeOffset.UtcNow, ["stable"], ReleasePolicy.Current.RequiresClearedLanguagePack);
            ResultText.Text = $"Пакет установлен: версия {manifest.ContentVersion}. Перезапусти ExileDock, чтобы показать новые тексты.";
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            AppPaths.Log("language pack install: " + ex.Message);
            ResultText.Text = "Пакет не установлен: " + ex.Message;
        }
        finally
        {
            _busy = false;
            Refresh();
        }
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || LocalizationEnvironment.GameFolder(Settings.GameFolder) is not { } game ||
            LocalizationEnvironment.Tools(Settings.LocalizationToolsFolder, out _) is not { } tools) return;
        _busy = true;
        Refresh();
        try
        {
            var report = await LanguagePackUpdater.UpdateAsync(game, tools, Path.Combine(AppPaths.DataDir, "localization", "work"),
                GameLocalization.UserFolder, PassiveAttributes.TreeVersion, new Progress<string>(text => ResultText.Text = text));
            ResultText.Text = $"Пакет собран: {report.Manifest.GameVersion.Replace("steam:", "сборка ")}, версия {report.Manifest.ContentVersion}. " +
                              "Перезапусти ExileDock, чтобы показать новые тексты.";
        }
        catch (Exception ex)
        {
            AppPaths.Log("language pack update: " + ex);
            ResultText.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            Refresh();
        }
    }

    private void Rollback_Click(object sender, RoutedEventArgs e)
    {
        ResultText.Text = PackInstaller.Rollback(GameLocalization.UserFolder)
            ? "Предыдущий пакет возвращён. Перезапусти ExileDock."
            : "Предыдущего пакета нет или он повреждён.";
        Refresh();
    }

    private void Game_Click(object sender, RoutedEventArgs e)
    {
        if (Pick("Папка Path of Exile 2 (в ней лежит Bundles2)") is not { } folder) return;
        if (!LanguagePackUpdater.IsGameFolder(folder)) { ResultText.Text = "В этой папке нет данных игры (Bundles2\\_.index.bin)."; return; }
        Settings.GameFolder = folder;
        App.Instance.Services.SaveSettings();
        Refresh();
    }

    private void Tools_Click(object sender, RoutedEventArgs e)
    {
        if (Pick("Папка инструментов: внутри pyooz и dat-schema") is not { } folder) return;
        Settings.LocalizationToolsFolder = folder;
        App.Instance.Services.SaveSettings();
        Refresh();
    }

    private static string? Pick(string title)
    {
        using var dialog = new Forms.FolderBrowserDialog { Description = ExileCore.App.Services.Dialogs.Text(title), UseDescriptionForTitle = true };
        return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null;
    }
}
