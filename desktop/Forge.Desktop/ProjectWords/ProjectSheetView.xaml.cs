using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Forge.Desktop;

// Shows the facts of one sheet to read, select and copy. The window owns the actions, the focus and the announcements.
internal sealed partial class ProjectSheetView : UserControl {
    private readonly List<UIElement> _details = new();
    private bool _showDetails;

    public ProjectSheetView() {
        InitializeComponent();
    }

    // Shows or hides the details in place, so the reading position and the selection stay.
    public bool ShowDetails {
        get => _showDetails;
        set {
            _showDetails = value;
            foreach (UIElement row in _details) row.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void Show(ProjectSheet sheet) {
        Clear();
        TitleText.Text = sheet.Title;
        LeadText.Text = sheet.Lead;
        foreach (ProjectFact fact in sheet.Facts) {
            UIElement row = Row(fact);
            Rows.Children.Add(row);
            if (fact.IsDetail) _details.Add(row);
        }
        foreach (string note in sheet.Notes) NoteRows.Children.Add(Words(note, "Note", new Thickness(0, 8, 0, 0)));
        ShowDetails = _showDetails;
    }

    public void Clear() {
        TitleText.Text = LeadText.Text = "";
        Rows.Children.Clear();
        NoteRows.Children.Clear();
        _details.Clear();
        Page.ScrollToTop();
    }

    // The window gives its page keys to the sheet that is open.
    public void ScrollPage(bool down) {
        if (down) Page.PageDown();
        else Page.PageUp();
    }

    private StackPanel Row(ProjectFact fact) {
        TextBlock label = Words(fact.Label, "Body", new Thickness(0, 0, 0, 6));
        label.FontSize = 14;
        label.FontWeight = FontWeights.SemiBold;
        TextBox value = new() { Style = (Style)Resources["Value"], Text = fact.Value };
        AutomationProperties.SetName(value, fact.Label);
        StackPanel row = new() { Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(label);
        row.Children.Add(value);
        return row;
    }

    private static TextBlock Words(string text, string style, Thickness margin) {
        TextBlock words = new() { Text = text, Margin = margin };
        words.SetResourceReference(StyleProperty, style);
        return words;
    }
}
