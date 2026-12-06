using System.IO;
using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using ExileCore.App.Hub;
using ExileCore.App.Services;
using ExileCore.Core;
using ExileCore.Core.Updates;

namespace ExileCore.App.Controls;

public partial class UpdatesView : System.Windows.Controls.UserControl
{
    private CancellationTokenSource? _operation;
    private sealed record Row(string Id, string Label);
    private sealed record AssetRow(OfficialAsset Asset, string Label);
    /// <summary>One component line of the update centre. State and colour come from the verified runtime state.</summary>
    internal sealed record ComponentRow(string Name, string Version, string State, System.Windows.Media.Brush Brush,
        System.Windows.Media.Geometry Icon, string Detail);
    private OfficialRelease? _latest;

    public UpdatesView() => InitializeComponent();

    private void Visibility_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && CurrentText is not null) Refresh();
    }

    internal void Refresh()
    {
        var expected = RuntimeUpdates.Compatibility;
        var active = RuntimeUpdates.Current;
        var customPath = Environment.GetEnvironmentVariable("EXILECORE_POB2_HOME");
        CurrentText.Text = $"ExileDock {RuntimeUpdates.Version} · Windows x64 · Stable / ручной импорт\n" +
            (customPath is { Length: > 0 } ? $"Путь runtime задан окружением: {customPath}\n" :
                $"PoB2 {expected.Runtime} · {expected.LuaJit} · {NameOf(active.Id)}\n") +
            $"Дерево {expected.Tree} · крафт {expected.CraftData} / схема {expected.CraftSchema} · адаптер {expected.Adapter}.";
        try
        {
            var store = RuntimeUpdates.Store;
            var state = store.Read();
            if (state.Pending is { } pending) CurrentText.Text += $"\nНа следующий запуск: {NameOf(pending)}.";
            if (active.Notice is { } notice) CurrentText.Text += "\n" + notice;
            var selected = (Versions.SelectedItem as Row)?.Id;
            var versions = store.Installed().Select(id => new Row(id,
                $"{NameOf(id)}{(id == active.Id ? " · используется" : id == state.Previous ? " · предыдущий" : "")}")).ToArray();
            Versions.ItemsSource = versions;
            Versions.SelectedItem = versions.FirstOrDefault(row => row.Id == selected) ?? versions.FirstOrDefault();
            var directory = store.BackupDirectory;
            Backups.ItemsSource = Directory.Exists(directory)
                ? Directory.EnumerateDirectories(directory).Select(path => new DirectoryInfo(path))
                    .Where(d => Guid.TryParseExact(d.Name, "N", out _) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .OrderByDescending(d => d.CreationTime).Take(50)
                    .Select(d => new Row(d.Name, $"{d.CreationTime:g} · {d.Name[..12]}")).ToArray()
                : [];
            if (Backups.Items.Count > 0) Backups.SelectedIndex = 0;
            History.ItemsSource = (state.Events ?? []).Take(8)
                .Select(row => $"{row.At:g} · {row.Status} · {row.Detail}").ToArray();
            ShowComponents(expected, active, state.Pending);
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }

    private Brush Token(string key) => (Brush)FindResource(key);
    private Geometry Icon(string key) => (Geometry)FindResource(key);

    /// <summary>The reference layout of the update centre, filled only from the pinned manifest and the update state.</summary>
    private void ShowComponents(RuntimeManifest expected, RuntimeSelection active, string? pending)
    {
        CurrentVersion.Text = expected.Runtime;
        (CurrentState.Text, CurrentState.Foreground) = active.Notice is not null ? ("Есть замечание: " + active.Notice, Token("Warning")) :
            pending is not null ? ("Проверенная версия · переключение запланировано", Token("Warning")) :
            ("Проверенная версия", Token("Success"));
        var newer = _latest is { } release && !release.Tag.TrimStart('v').Equals(expected.Runtime, StringComparison.Ordinal);
        if (_latest is { } latest)
        {
            UpstreamVersion.Text = latest.Tag.TrimStart('v');
            UpstreamState.Text = newer ? "Требует проверки: совместимость с ExileDock не подтверждена" : "Совпадает с текущей версией";
            UpstreamState.Foreground = newer ? Token("Warning") : Token("Success");
        }
        ChannelLabel.Text = PreviewChannel.IsChecked == true ? "PREVIEW" : "STABLE";
        ComponentRow Ok(string name, string version, string state, string detail) =>
            new(name, version, state, Token("Success"), Icon("IconCheck"), detail);
        Components.ItemsSource = new[]
        {
            newer ? new ComponentRow("PoB2 Runtime", expected.Runtime, "Доступен " + _latest!.Tag, Token("Warning"), Icon("IconDownload"),
                    "Новый релиз PoB2 найден в официальном каталоге. Его совместимость с адаптерами ExileDock не проверена.")
                : Ok("PoB2 Runtime", expected.Runtime, pending is null ? "Проверено" : "Запланировано переключение", $"Коммит {expected.SourceCommit[..12]}"),
            Ok("LuaJIT", expected.LuaJit.Replace("LuaJIT ", ""), "Без изменений", "Интерпретатор из проверенного комплекта"),
            Ok("Passive Tree", expected.Tree, "Без изменений", "Данные дерева сборки ExileDock"),
            Ok("Crafting Rules", $"{expected.CraftData} · схема {expected.CraftSchema}", "Без изменений", "Архивный срез, защищённый контрольной суммой"),
            Ok("Адаптер расчётов и настроек боя", expected.Adapter, "Проверено с " + expected.Runtime, "driver.lua, calcs.lua и optimizer.lua"),
            LanguagePackRow(),
            new ComponentRow("Английские ресурсы", $"{ExileCore.Core.Localization.UiText.Shared.Count}", "Встроены в программу", Token("Success"), Icon("IconCheck"),
                "Английский интерфейс и справка, работают без интернета"),
            new ComponentRow("Direct3D 11 Renderer", "", "Входит в приложение", Token("TextSecondary"), Icon("IconInfo"),
                "Рендерер дерева не обновляется через этот центр")
        };
    }

    /// <summary>The Russian game language pack: installed version, integrity (checked when the pack is opened) and compatibility.</summary>
    private ComponentRow LanguagePackRow()
    {
        var pack = GameLocalization.Text.Pack;
        if (pack is null)
            return new ComponentRow("Русский языковой пакет", "", "Не установлен", Token("Warning"), Icon("IconInfo"),
                ReleasePolicy.Current.RequiresClearedLanguagePack
                    ? "В эту сборку не входит: разрешения на тексты игры нет, подписанного файла пакета для неё тоже нет."
                    : "Пакет поставляется с приложением или устанавливается из подписанного файла. Собирать его самостоятельно не нужно.");
        var compatible = pack.Manifest.TreeVersion == PassiveAttributes.TreeVersion;
        return new ComponentRow("Русский языковой пакет", pack.Manifest.ContentVersion,
            compatible ? "Установлен · целостность проверена" : "Установлен · версия дерева не совпадает",
            compatible ? Token("Success") : Token("Warning"), Icon(compatible ? "IconCheck" : "IconInfo"),
            "Тексты русского клиента игры. Работает без интернета.");
    }

    private void Channel_Changed(object sender, RoutedEventArgs e)
    {
        if (PreviewChannel is null) return;
        PreviewChannel.IsChecked = PreviewChannelOption.IsChecked == true;
        ChannelLabel.Text = PreviewChannel.IsChecked == true ? "PREVIEW" : "STABLE";
    }

    private static string NameOf(string id) => id == RuntimeStore.Bundled ? "Комплект из дистрибутива" :
        "Локальный PoB2 0.23.1 · " + id[..Math.Min(id.Length, 12)];

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        var preview = PreviewChannel.IsChecked == true;
        await Run(async token =>
        {
            var releases = await OfficialReleases.DiscoverAsync(preview, token);
            _latest = releases.FirstOrDefault(r => preview || !r.Prerelease);
            UpstreamFiles.ItemsSource = releases.SelectMany(release => release.Assets.Where(OfficialReleases.CanDownload)
                .Select(asset => new AssetRow(asset, $"{release.Tag} · {asset.Name} · {asset.Bytes / 1048576.0:0.0} МиБ"))).ToArray();
            if (UpstreamFiles.Items.Count > 0) UpstreamFiles.SelectedIndex = 0;
            CatalogText.Text = $"Проверено {DateTime.Now:g} · PoB2 GitHub\n" +
                string.Join("\n", releases.Take(4).Select(r =>
                    $"{r.Tag} · {r.Published:d} · {(r.Prerelease ? "Preview" : "upstream stable")} · файлов {r.Assets.Length}")) +
                "\nСовместимость новых версий подтверждается отдельной сборкой ExileDock.";
            return "Проверка каталога завершена.";
        });
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (UpstreamFiles.SelectedItem is not AssetRow row)
        {
            Status.Text = "Нужен файл с SHA-256 из каталога GitHub.";
            return;
        }

        await Run(async token =>
        {
            Progress.Visibility = Visibility.Visible;
            var progress = new Progress<int>(value => Progress.Value = value);
            var path = await Task.Run(() => OfficialReleases.DownloadAsync(row.Asset,
                Path.Combine(AppPaths.DataDir, "updates", "downloads"), progress, token), token);
            return $"Размер и SHA-256 совпали. Файл сохранён для аудита, статус совместимости неизвестен. {path}";
        });
    }

    private async void Application_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "ExileDock Windows x64 (*.zip)|*.zip" };
        if (picker.ShowDialog() != true) return;
        await Run(async token =>
        {
            Progress.Visibility = Visibility.Visible;
            var progress = new Progress<int>(value => Progress.Value = value);
            var path = await Task.Run(() => RuntimeUpdates.InstallPortableAsync(picker.FileName, progress, token), token);
            return $"Отдельная установка и копия профиля готовы. Закройте текущее приложение и откройте {path}";
        });
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Runtime Bundle (*.zip)|*.zip" };
        if (picker.ShowDialog() != true) return;
        await Run(async token =>
        {
            var progress = new Progress<int>(value =>
            {
                Progress.Value = value;
                if (value == 100) Status.Text = "Целостность подтверждена. Проверка через PoB2…";
            });
            Progress.Visibility = Visibility.Visible;
            var id = await Task.Run(() => RuntimeUpdates.Store.StageAsync(picker.FileName,
                RuntimeUpdates.CheckHealthAsync, progress, token), token);
            Refresh();
            var row = Versions.Items.OfType<Row>().FirstOrDefault(item => item.Id == id);
            if (row is not null) Versions.SelectedItem = row;
            return $"Комплект проверен. Выберите {NameOf(id)} для следующего запуска.";
        });
    }

    private async void Select_Click(object sender, RoutedEventArgs e)
    {
        if (Versions.SelectedItem is Row row) await Schedule(row.Id);
    }

    private async void Rollback_Click(object sender, RoutedEventArgs e) => await Run(async token =>
    {
        var store = RuntimeUpdates.Store;
        var backup = await Task.Run(() => store.ScheduleAsync(store.Read().Previous, token), token);
        return $"Откат запланирован. Резервная копия {backup}. Закройте ExileDock полностью и запустите заново.";
    });

    private Task Schedule(string id) => Run(async token =>
    {
        await Task.Run(() => RuntimeUpdates.Store.ScheduleAsync(id, token), token);
        return "Переключение запланировано. Закройте ExileDock полностью и запустите заново.";
    });

    private async void Backup_Click(object sender, RoutedEventArgs e) => await Run(async token =>
    {
        var id = await Task.Run(() => RuntimeUpdates.Store.CreateBackupAsync(token), token);
        return $"Сохранена резервная копия {id}.";
    });

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || Backups.SelectedItem is not Row row) return;
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Папка для проверенной копии профиля" };
        if (picker.ShowDialog() != true) return;
        await Run(async token =>
        {
            var path = await Task.Run(() => RuntimeUpdates.Store.RestoreCopyAsync(row.Id, picker.FolderName, token), token);
            return $"Проверенная копия сохранена в {path}";
        });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private async Task Run(Func<CancellationToken, Task<string>> action)
    {
        if (_operation is not null) return;
        using var request = new CancellationTokenSource();
        _operation = request;
        Status.Text = "Выполняется…";
        try { Status.Text = await action(request.Token); }
        catch (OperationCanceledException) { Status.Text = request.IsCancellationRequested ? "Операция отменена." : "Истекло время ожидания."; }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            AppPaths.Log("update center: " + ex.Message);
        }
        finally
        {
            _operation = null;
            Progress.Visibility = Visibility.Collapsed;
            Progress.Value = 0;
            Refresh();
        }
    }
}
