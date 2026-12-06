using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using Control = System.Windows.Controls.Control;
using Brush = System.Windows.Media.Brush;
using Binding = System.Windows.Data.Binding;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Label = System.Windows.Controls.Label;
using Cursors = System.Windows.Input.Cursors;
using System.Windows;
using ExileCore.App.Help;

namespace ExileCore.App.Controls;

/// <summary>The built-in glossary with Russian and English search.</summary>
public partial class GlossaryView : System.Windows.Controls.UserControl, ExileCore.App.Services.ILanguageAware
{
    public sealed record TermRow(GlossaryTerm Term)
    {
        public string Display => string.IsNullOrEmpty(Term.En) || Term.En == Term.Ru ? Term.Ru
            : ExileCore.Core.Localization.UiLanguage.IsEnglish ? Term.En : $"{Term.Ru} · {Term.En}";
    }

    public GlossaryView()
    {
        InitializeComponent();
        Filter();
    }

    public void OnLanguageChanged() => Filter();

    /// <summary>Selects the first term matching the query (used by tests and by help cards).</summary>
    internal void Search(string query) => SearchBox.Text = query;

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => Filter();

    private void Filter()
    {
        var rows = HelpContent.Instance.SearchGlossary(SearchBox.Text).Select(t => new TermRow(t)).ToList();
        Terms.ItemsSource = rows;
        CountText.Text = rows.Count == 0 ? "Ничего не найдено. Попробуй другое слово или английское название." : $"Терминов: {rows.Count}";
        if (rows.Count > 0) Terms.SelectedIndex = 0;
        else Show(null);
    }

    private void Terms_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        Show((Terms.SelectedItem as TermRow)?.Term);

    private void Show(GlossaryTerm? term)
    {
        var english = ExileCore.Core.Localization.UiLanguage.IsEnglish;
        TermTitle.Text = term is null ? "Выбери термин в списке" : english && !string.IsNullOrWhiteSpace(term.En) ? term.En : term.Ru;
        TermEnglish.Text = term is null ? "" : string.Join(" · ", new[] { english ? term.Ru : term.En }.Concat(term.Aliases).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        TermText.Text = term?.Text ?? "";
        TermEmpty.Visibility = term is null ? Visibility.Visible : Visibility.Collapsed;
    }
}
