using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Forge.Desktop;

// Finds a tool by its words. Typing only filters. The person then chooses, and one opening gives one outcome.
internal sealed partial class ToolFinder : UserControl {
    private readonly (Button Row, HomeTarget Place, ToolWords Words)[] _tools;
    private bool _isDone;

    public ToolFinder() {
        InitializeComponent();
        _tools = new[] {
            (HomeResult, HomeTarget.Home, new ToolWords("Home", "Go to the start page.")),
            (ProjectResult, HomeTarget.Project, new ToolWords("Project", "Ask about a file and check the answer.")),
            (PlanResult, HomeTarget.Calculator, new ToolWords("Plan a download", "Calculator for the space that the file needs.")),
            (CaseResult, HomeTarget.OpenCase, new ToolWords("Open a case", "Read the facts of a reviewed case."))
        };
        foreach ((Button row, HomeTarget place, ToolWords words) in _tools) {
            row.Content = words;
            AutomationProperties.SetName(row, words.Name);
            AutomationProperties.SetHelpText(row, words.About);
            row.Click += (_, _) => Choose(place);
        }
        WholePaste.Attach(SearchBox);
        SearchBox.TextChanged += (_, _) => Filter();
        Reset();
    }

    internal event Action<HomeTarget>? Chosen;

    internal event Action? Dismissed;

    // Where the window puts the focus.
    internal FrameworkElement EntryPoint => SearchBox;

    // The shortcuts of a wide window say the same as the list.
    internal ToolWords WordsOf(HomeTarget place) => _tools.First(tool => tool.Place == place).Words;

    private string[] Query => SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // The window calls this before each opening.
    internal void Reset() {
        _isDone = false;
        SearchBox.Clear();
        Filter();
    }

    // The keys of the list, before the field takes them. A held Enter or Escape key belongs to what the person did before.
    protected override void OnPreviewKeyDown(KeyEventArgs e) {
        base.OnPreviewKeyDown(e);
        (Button Row, HomeTarget Place, ToolWords Words)[] shown = _tools.Where(tool => tool.Row.Visibility == Visibility.Visible).ToArray();
        int at = Array.FindIndex(shown, tool => tool.Row == e.OriginalSource);
        switch (e.Key) {
            case Key.Enter or Key.Escape when e.IsRepeat:
                break;
            case Key.Escape:
                Dismiss();
                break;
            case Key.Enter when at < 0:
                if (Query.Length > 0 && shown.Length == 1) Choose(shown[0].Place);
                break;
            case Key.Down:
                if (at + 1 < shown.Length) GoTo(shown[at + 1].Row);
                break;
            case Key.Up when at >= 0:
                GoTo(at == 0 ? SearchBox : shown[at - 1].Row);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // Each word must be a part of what the row says.
    private void Filter() {
        string[] query = Query;
        int count = 0;
        foreach ((Button row, _, ToolWords words) in _tools) {
            bool isMatch = query.All(word => $"{words.Name} {words.About}".Contains(word, StringComparison.OrdinalIgnoreCase));
            row.Visibility = isMatch ? Visibility.Visible : Visibility.Collapsed;
            if (isMatch) count++;
        }
        SearchNote.Text = query.Length == 0 ? "Type a name, or press Down to choose." : count switch {
            0 => $"No tool matches \"{SearchBox.Text.Trim()}\". Try home, project, calculator or case.",
            1 => "1 tool found. Press Enter to open it.",
            _ => $"{count} tools found. Press Down to choose."
        };
        AutomationProperties.SetHelpText(SearchBox, SearchNote.Text);
    }

    private void Choose(HomeTarget place) {
        if (_isDone) return;
        _isDone = true;
        Chosen?.Invoke(place);
    }

    private void Dismiss() {
        if (_isDone) return;
        _isDone = true;
        Dismissed?.Invoke();
    }

    private void GoTo(Control target) {
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(this), target);
        target.Focus();
    }
}

// What a row of the finder says.
internal sealed record ToolWords(string Name, string About);
