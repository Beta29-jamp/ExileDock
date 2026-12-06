using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ExileCore.Core;

namespace ExileCore.App.Controls;

/// <summary>The list of components with their licences (Settings → About). The data is the same file the bill of materials is built from.</summary>
public partial class LicensesWindow : Window
{
    private sealed record Component(string Name, string Version, string Author, string License, string Source, string File, string Note);

    private readonly List<Component> _items = [];

    public LicensesWindow()
    {
        InitializeComponent();
        _items.Add(new("SkiaSharp", "4.158.0", "Microsoft Corporation, Xamarin Inc.", "MIT (Skia: BSD-3-Clause)", "https://github.com/mono/SkiaSharp",
            "SkiaSharp-LICENSE.txt", ""));
        try
        {
            using var stream = typeof(LicensesWindow).Assembly.GetManifestResourceStream("ExileCore.Legal.components.json");
            if (stream is not null)
            {
                using var document = JsonDocument.Parse(stream);
                foreach (var item in document.RootElement.GetProperty("components").EnumerateArray())
                {
                    string Text(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                    var file = Text("licenseFile");
                    _items.Add(new(Text("name"), Text("version"), Text("copyright").Length > 0 ? Text("copyright") : Text("supplier"), Text("license"),
                        Text("source"), file.StartsWith("docs/licenses/", StringComparison.Ordinal) ? file[14..] : file, Text("note")));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or KeyNotFoundException)
        {
            AppPaths.Log("licenses list: " + ex.Message);
        }
        // the program's own documents, in the language of the interface, from the files beside the program
        var language = ExileCore.Core.Localization.UiLanguage.IsEnglish ? "EN" : "RU";
        _items.Add(new(Privacy, "", "", "", "", $"{DocumentMark}PRIVACY-POLICY-{language}.md", ""));
        _items.Add(new(Terms, "", "", "", "", $"{DocumentMark}TERMS-OF-USE-{language}.md", ""));
        Components.ItemsSource = _items.Select(c => c.Name).ToList();
        Components.SelectedIndex = 0;
    }

    internal const string Privacy = "Политика конфиденциальности";
    internal const string Terms = "Условия использования";
    private const string DocumentMark = "@";

    /// <summary>Selects one of the program's documents (<see cref="Privacy"/> or <see cref="Terms"/>).</summary>
    internal void Open(string document) => Components.SelectedIndex = Math.Max(0, _items.FindIndex(c => c.Name == document));

    /// <summary>The shown text, for tests.</summary>
    internal string Body => LicenseBody.Text;

    private Component? Selected => Components.SelectedIndex >= 0 && Components.SelectedIndex < _items.Count ? _items[Components.SelectedIndex] : null;

    private void Components_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Selected is not { } c) return;
        NameText.Text = c.Name;
        var document = c.File.StartsWith(DocumentMark, StringComparison.Ordinal);
        BodyHeading.Text = document ? "Текст документа" : "Текст лицензии";
        VersionText.Visibility = AuthorText.Visibility = LicenseText.Visibility = document ? Visibility.Collapsed : Visibility.Visible;
        if (document)
        {
            SourceText.Text = NoteText.Text = "";
            OpenSource.Visibility = Visibility.Collapsed;
            var file = Path.Combine(AppContext.BaseDirectory, c.File[DocumentMark.Length..]);
            LicenseBody.Text = File.Exists(file) ? File.ReadAllText(file) : "Документ не найден рядом с программой.";
            return;
        }
        VersionText.Text = "Версия: " + (c.Version.Length > 0 ? c.Version : "—");
        AuthorText.Text = "Автор: " + (c.Author.Length > 0 ? c.Author : "—");
        LicenseText.Text = "Лицензия: " + (c.License.Length > 0 ? c.License : "—");
        SourceText.Text = c.Source.Length > 0 ? "Источник: " + c.Source : "";
        OpenSource.Visibility = c.Source.StartsWith("http", StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
        NoteText.Text = c.Note;
        var path = c.File.Length > 0 ? Path.Combine(AppContext.BaseDirectory, "docs", "licenses", c.File) : "";
        LicenseBody.Text = path.Length > 0 && File.Exists(path)
            ? File.ReadAllText(path)
            : "Текст лицензии этого компонента лежит в заголовке его файлов или в THIRD-PARTY-NOTICES.md рядом с программой.";
    }

    private void OpenSource_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } c && ExternalLinks.TryNormalize(c.Source, out var safe))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(safe) { UseShellExecute = true });
    }
}
