using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ExileCore.App.Services;
using ExileCore.Core;
using Brush = System.Windows.Media.Brush;

namespace ExileCore.App.Controls;

/// <summary>
/// Settings → Diagnostics. Shows the state of this installation and the result file of a real regression run.
/// It never starts the suite itself (the suite needs the test build and a closed application) and never invents results.
/// </summary>
public partial class DiagnosticsView : System.Windows.Controls.UserControl
{
    internal sealed record CheckRow(string Category, string Status, string Duration, string Reason, string? Log, Brush Brush, Geometry Icon);
    private string? _folder;
    private JsonElement _run;

    private static string LastFile => Path.Combine(AppPaths.DataDir, "last-validation-run.txt");

    public DiagnosticsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ShowState();
            try
            {
                if (File.Exists(LastFile) && File.ReadAllText(LastFile).Trim() is { Length: > 0 } last && File.Exists(last)) Load(last);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
    }

    private void ShowState()
    {
        var assembly = typeof(DiagnosticsView).Assembly;
        var commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GitCommit")?.Value;
        var active = RuntimeUpdates.Current;
        var log = new FileInfo(AppPaths.LogFile);
        StateRows.ItemsSource = new[]
        {
            new KeyValuePair<string, string>("Версия", assembly.GetName().Version?.ToString(3) ?? "—"),
            new("Коммит", commit is { Length: >= 12 } ? commit[..12] : "не записан в этой сборке"),
            new("PoB2", $"{RuntimeUpdates.Compatibility.Runtime} · {(active.Id == ExileCore.Core.Updates.RuntimeStore.Bundled ? "комплект из дистрибутива" : active.Id[..Math.Min(12, active.Id.Length)])}"),
            new(".NET", Environment.Version.ToString()),
            new("Данные", AppPaths.DataDir),
            new("Журнал", log.Exists ? $"{log.Length / 1024.0:0} КБ" : "не создан")
        };
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = ExileCore.App.Services.Dialogs.Text("Результаты проверки (validation-run.json)|validation-run.json|JSON (*.json)|*.json") };
        if (dialog.ShowDialog() != true) return;
        Load(dialog.FileName);
        try { File.WriteAllText(LastFile, dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Load(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            _run = document.RootElement.Clone();
            _folder = Path.GetDirectoryName(path);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            RunText.Text = "Файл не прочитан: " + ex.Message;
            return;
        }
        var rows = _run.TryGetProperty("Checks", out var checks) && checks.ValueKind == JsonValueKind.Array
            ? checks.EnumerateArray().Select(Row).ToList() : [];
        Checks.ItemsSource = rows;
        var pass = rows.Count(r => r.Status == "PASS");
        var fail = rows.Count(r => r.Status == "FAIL");
        TotalText.Text = rows.Count.ToString(CultureInfo.CurrentCulture);
        PassText.Text = pass.ToString(CultureInfo.CurrentCulture);
        FailText.Text = fail.ToString(CultureInfo.CurrentCulture);
        BlockedText.Text = (rows.Count - pass - fail).ToString(CultureInfo.CurrentCulture);
        PassBar.Value = rows.Count == 0 ? 0 : (double)pass / rows.Count;
        string Text(string key) => _run.TryGetProperty(key, out var value) ? value.ToString() : "—";
        var minutes = _run.TryGetProperty("DurationMs", out var duration) && duration.TryGetDouble(out var ms) ? ms / 60000 : 0;
        RunText.Text = $"Прогон {Text("RunId")} · ExileDock {Text("AppVersion")} · коммит {Text("Commit")[..Math.Min(12, Text("Commit").Length)]} · " +
            $"PoB2 {Text("Runtime")} · {minutes:0.#} мин · {path}";
        ExportButton.IsEnabled = rows.Count > 0;
    }

    private CheckRow Row(JsonElement check)
    {
        string Text(string key) => check.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        var status = Text("Status");
        var ms = check.TryGetProperty("DurationMs", out var d) && d.TryGetDouble(out var v) ? v : 0;
        var (brush, icon) = status switch
        {
            "PASS" => ("Success", "IconCheck"),
            "FAIL" => ("Danger", "IconError"),
            _ => ("Warning", "IconWarning")
        };
        return new(Text("Category"), status, ms > 0 ? $"{ms / 1000:0.0} с" : "—", Text("Reason"),
            Text("Log") is { Length: > 0 } log ? log : null, (Brush)FindResource(brush), (Geometry)FindResource(icon));
    }

    private void Checks_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Checks.SelectedItem is not CheckRow row)
        {
            DetailText.Text = "Выберите категорию в списке.";
            OpenLogButton.IsEnabled = false;
            return;
        }
        DetailText.Text = $"{row.Category}: {row.Status}, {row.Duration}." + (row.Reason.Length > 0 ? "\n" + row.Reason : "");
        OpenLogButton.IsEnabled = row.Log is not null && _folder is not null && File.Exists(Path.Combine(_folder, row.Log));
    }

    private void OpenCheckLog_Click(object sender, RoutedEventArgs e)
    {
        if (Checks.SelectedItem is CheckRow { Log: { } log } && _folder is not null && Path.Combine(_folder, log) is var path && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Checks.ItemsSource is not IEnumerable<CheckRow> rows) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "HTML (*.html)|*.html", FileName = "ExileDock-validation.html" };
        if (dialog.ShowDialog() != true) return;
        var html = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><title>ExileDock validation</title>")
            .Append("<style>body{background:#141414;color:#e5e5e5;font:14px Segoe UI}td{padding:4px 12px}.PASS{color:#91c89c}.FAIL{color:#df8a7f}</style>")
            .Append("<h3>").Append(WebUtility.HtmlEncode(RunText.Text)).Append("</h3><table>");
        foreach (var row in rows)
            html.Append("<tr><td>").Append(WebUtility.HtmlEncode(row.Category)).Append("</td><td class=\"").Append(row.Status).Append("\">")
                .Append(row.Status).Append("</td><td>").Append(row.Duration).Append("</td><td>").Append(WebUtility.HtmlEncode(row.Reason)).Append("</td></tr>");
        File.WriteAllText(dialog.FileName, html.Append("</table>").ToString());
    }
}
