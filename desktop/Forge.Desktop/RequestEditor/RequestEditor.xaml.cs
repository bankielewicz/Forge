using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Forge.Core;

namespace Forge.Desktop;

// The part of a project before a send: the file, the server and the question, one of them open at a time. It holds what the person typed
// and tells the window what they changed and what they ask for. It reads no file and asks no server. The focus follows its own buttons and arrows, and after a step the window moves it.
internal sealed partial class RequestEditor : UserControl {
    private readonly Func<string?, string> _wslStart;
    private readonly TextBox[] _boxes;
    private ProjectState? _state;
    private WorkspaceLayout _layout = WorkspaceLayout.Normal;
    private RequestPart _open;

    // What an edit or a new try made old. The project can still give it, but only another one counts.
    private SourceSnapshot? _oldSource;
    private ServerFacts? _oldServer;

    // The editor itself changes a field now, so this is no edit of the person.
    private bool _isQuiet;

    // The words for a WSL file come from the window. Without a name the distribution is not known yet.
    public RequestEditor(Func<string?, string> wslStart) {
        _wslStart = wslStart;
        InitializeComponent();
        _boxes = new[] { WindowsPathBox, DistributionBox, WslPathBox, PortBox, QuestionBox };
        foreach (TextBox box in _boxes) {
            box.IsReadOnlyCaretVisible = true;
            box.TextChanged += (_, _) => Tell(box == PortBox ? RequestPart.Server : box == QuestionBox ? RequestPart.Question : RequestPart.File);
            if (box != QuestionBox) WholePaste.Attach(box);
        }
        DataObject.AddPastingHandler(QuestionBox, (_, e) => PasteWithTabs(e));
        Watch(PlaceGroup, WindowsOption, WslOption, RequestPart.File);
        Watch(ProfileGroup, ConciseOption, ExplainOption, RequestPart.Profile);
        Ask(BrowseButton, RequestIntent.Browse);
        Ask(UseFileButton, RequestIntent.UseFile);
        Ask(ReadWithWslButton, RequestIntent.ReadWithWsl);
        Ask(CheckServerButton, RequestIntent.CheckServer);
        Ask(ReviewButton, RequestIntent.Review);
        OpenBy(OpenFileButton, RequestPart.File);
        OpenBy(OpenServerButton, RequestPart.Server);
        OpenBy(OpenQuestionButton, RequestPart.Question);
        Redraw();
    }

    public event Action<RequestPart>? Edited;
    public event Action<RequestIntent>? Asked;

    // Review was pressed while this part is missing.
    public event Action<RequestPart>? Needed;

    public FileChoice File => IsWsl ? new(DistributionBox.Text, WslPathBox.Text) : new(null, WindowsPathBox.Text);

    // The typed port, or 0 when the text is none.
    public int Port => int.TryParse(PortBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= 65535 ? port : 0;

    public string Question => QuestionBox.Text;
    public AnswerProfile Profile => ExplainOption.IsChecked == true ? AnswerProfile.Explain : AnswerProfile.Concise;

    // Text for a file that is not in use.
    public bool HasFileDraft => !FileIsCurrent && new[] { WindowsPathBox, DistributionBox, WslPathBox }.Any(box => !string.IsNullOrWhiteSpace(box.Text));
    public bool FileIsCurrent => _state?.Source is { } source && source != _oldSource;
    public bool ServerIsCurrent => _state?.Server is { } server && server != _oldServer && server.Port == Port;

    public RequestPart? Missing => !FileIsCurrent ? RequestPart.File : !ServerIsCurrent ? RequestPart.Server : QuestionNeed is not null ? RequestPart.Question : null;

    public string MissingText {
        get {
            var needs = new List<string>();
            if (!FileIsCurrent) needs.Add("choose a file");
            if (!ServerIsCurrent) needs.Add("check the server");
            if (QuestionNeed is { } need) needs.Add(need);
            return needs.Count == 0 ? "" : $"Before the review: {string.Join(", ", needs)}.";
        }
    }

    public FrameworkElement EntryPoint => EntryOf(_open);

    private bool IsWsl => WslOption.IsChecked == true;
    private bool IsBusy => _state is { Work: not ProjectWork.None };

    private string? QuestionNeed => string.IsNullOrWhiteSpace(Question) ? "type a question"
        : Question.Length > ProjectLimits.QuestionCharacters ? $"shorten the question by {Count(Question.Length - ProjectLimits.QuestionCharacters, "character")}" : null;

    public FrameworkElement EntryOf(RequestPart part) => part switch {
        RequestPart.File => IsWsl ? DistributionBox : WindowsPathBox,
        RequestPart.Server => PortBox,
        RequestPart.Question => QuestionBox,
        _ => Chosen(ProfileGroup)
    };

    // A new project or an opened case. A path of a case stays out of the fields, and what the state already has must be asked for again.
    public void Start(ProjectState state) {
        Quietly(() => {
            foreach (TextBox box in _boxes) box.Clear();
            Check(WindowsOption);
            Check(OptionOf(state.Profile));
            PortBox.Text = state.Port.ToString(CultureInfo.InvariantCulture);
            QuestionBox.Text = state.Question;
            // Undo must not bring back a text of the project before.
            foreach (TextBox box in _boxes) {
                box.IsUndoEnabled = false;
                box.IsUndoEnabled = true;
            }
        });
        (_state, _oldSource, _oldServer, _open) = (state, state.Source, state.Server, RequestPart.File);
        Redraw();
    }

    // Shows the project and never writes into a text field. It gives true when the open part got what it asked for and the next one is open.
    public bool Show(ProjectState state, WorkspaceLayout layout) {
        bool hadFile = FileIsCurrent, hadServer = ServerIsCurrent;
        (_state, _layout) = (state, layout);
        Quietly(() => Check(OptionOf(state.Profile)));
        bool isDone = _open == RequestPart.File && !hadFile && FileIsCurrent || _open == RequestPart.Server && !hadServer && ServerIsCurrent;
        if (isDone) _open = Missing ?? RequestPart.Question;
        Redraw();
        return isDone;
    }

    // The path that the person picked in the window for files. It is one edit, and it reads nothing.
    public void Stage(string path) {
        Quietly(() => {
            Check(WindowsOption);
            WindowsPathBox.Text = path;
        });
        Tell(RequestPart.File);
    }

    public void Open(RequestPart part) {
        _open = part == RequestPart.Profile ? RequestPart.Question : part;
        Redraw();
    }

    // Two options of one choice. While a step runs, the choice goes back.
    private void Watch(Panel group, RadioButton one, RadioButton other, RequestPart part) {
        one.Checked += (_, _) => OnChosen(other);
        other.Checked += (_, _) => OnChosen(one);
        OptionKeys.Attach(group, _ => GiveFocus(Chosen(group)));

        void OnChosen(RadioButton before) {
            if (_isQuiet) return;
            if (IsBusy) Quietly(() => Check(before));
            else Tell(part);
        }
    }

    private void Ask(Button button, RequestIntent intent) => button.Click += (_, _) => {
        if (IsBusy) return;
        if (intent == RequestIntent.Review && Missing is { } part) {
            Needed?.Invoke(part);
            return;
        }
        // A new try ends what the last one gave, so a failure cannot bring it back.
        if (intent == RequestIntent.UseFile) MakeOld(RequestPart.File);
        if (intent == RequestIntent.CheckServer) MakeOld(RequestPart.Server);
        Redraw();
        Asked?.Invoke(intent);
    };

    // The pressed button goes away with its line, so the focus goes on to the first field of the part.
    private void OpenBy(Button button, RequestPart part) => button.Click += (_, _) => {
        if (IsBusy) return;
        Open(part);
        GiveFocus(EntryPoint);
    };

    private void GiveFocus(FrameworkElement part) {
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(this), part);
        part.Focus();
    }

    // WPF makes a blank of each pasted tab in a field that leaves the Tab key alone. The model must get the text as it was,
    // so the editor puts such a text in itself, as one edit and one step of Undo.
    private void PasteWithTabs(DataObjectPastingEventArgs e) {
        string? text = null;
        try {
            text = e.SourceDataObject.GetData(e.FormatToApply, true) as string;
        } catch (Exception error) when (error is ExternalException or OutOfMemoryException) {
            // Another program can promise a text and then fail to give it. Then there is nothing to paste.
        }
        if (text?.Contains('\t') == false) return;
        e.CancelCommand();
        if (text is null) return;
        using (QuestionBox.DeclareChangeBlock()) {
            QuestionBox.SelectedText = text;
            // A dropped text stays selected, and after a paste the person writes on behind it.
            if (!e.IsDragDrop) QuestionBox.Select(QuestionBox.SelectionStart + QuestionBox.SelectionLength, 0);
        }
    }

    private void Tell(RequestPart part) {
        if (_isQuiet) return;
        MakeOld(part);
        Redraw();
        Edited?.Invoke(part);
    }

    private void MakeOld(RequestPart part) {
        if (part == RequestPart.File) _oldSource = _state?.Source ?? _oldSource;
        if (part == RequestPart.Server) _oldServer = _state?.Server ?? _oldServer;
    }

    private void Quietly(Action change) {
        bool before = _isQuiet;
        _isQuiet = true;
        change();
        _isQuiet = before;
    }

    private void Redraw() {
        SetShown(FileOpen, _open == RequestPart.File);
        SetShown(FileClosed, _open != RequestPart.File);
        SetShown(ServerOpen, _open == RequestPart.Server);
        SetShown(ServerClosed, _open != RequestPart.Server);
        SetShown(QuestionOpen, _open == RequestPart.Question);
        SetShown(QuestionClosed, _open != RequestPart.Question);
        SetShown(WindowsFields, !IsWsl);
        SetShown(WslFields, IsWsl);
        SetShown(ReadWithWslButton, IsWsl ? !string.IsNullOrWhiteSpace(DistributionBox.Text) && !string.IsNullOrWhiteSpace(WslPathBox.Text) : File.IsWsl);
        PlaceWaitNote(_open == RequestPart.File ? FileAction : _open == RequestPart.Server ? ServerAction : QuestionAction);

        FileLine.Text = FileWords();
        ServerLine.Text = ServerWords();
        QuestionLine.Text = string.IsNullOrWhiteSpace(Question) ? "No question yet" : Question;
        QuestionCount.Text = $"{Number(Question.Length)} of {Count(ProjectLimits.QuestionCharacters, "character")}";
        FileNote.Text = $"One .txt or .md file, up to {ProjectLimits.SourceBytes / 1024} KiB and {ProjectLimits.SourceLines} lines. "
            + (IsWsl ? "The path starts with / and keeps its capital and small letters." : "The path starts with a drive letter and has no quotation marks.");

        string wsl = IsWsl ? _wslStart(string.IsNullOrWhiteSpace(DistributionBox.Text) ? null : DistributionBox.Text)
            : File.IsWsl ? _wslStart(null) : "";
        string wait = !IsBusy ? "" : _state?.Work == ProjectWork.Saving ? "Wait for this step to end." : "Wait for this step to end, or choose Stop.";
        Say(WslNote, wsl);
        Say(WaitNote, wait);
        Say(MissingNote, IsBusy ? "" : MissingText);
        Help(UseFileButton, $"Reads only this one file. {wsl}");
        Help(ReadWithWslButton, "Asks first. Then a small C# reader in WSL reads only this one file.");
        Help(CheckServerButton, "Asks which model the server has. It sends no file and no question.");
        Help(ReviewButton, MissingText.Length > 0 ? MissingText : "Shows what the model would get. It sends nothing yet.");
        foreach (TextBox box in _boxes) box.IsReadOnly = IsBusy;

        void Help(Button button, string words) => AutomationProperties.SetHelpText(button, wait.Length > 0 ? wait : words.Trim());
    }

    // The reason to wait stands beside the main button of the open part, so no long line can push the two apart.
    private void PlaceWaitNote(Panel row) {
        if (WaitNote.Parent == row) return;
        ((Panel)WaitNote.Parent).Children.Remove(WaitNote);
        row.Children.Add(WaitNote);
    }

    private string FileWords() {
        if (!FileIsCurrent || _state?.Source is not { } file) return "No file in use";
        if (_layout == WorkspaceLayout.Simple) return file.Name;
        string place = file.Reference.Distribution is { } name ? $"{file.Reference.Folder} of WSL {name}" : file.Reference.Folder;
        string words = $"{file.Name} in {place}, {Count(file.Lines.Length, "line")}";
        return _layout == WorkspaceLayout.Developer ? $"{words}, {Count(file.Bytes, "byte")}, SHA-256 {file.Sha256}" : words;
    }

    private string ServerWords() {
        if (!ServerIsCurrent || _state?.Server is not { } server) return Port == 0 ? "Not checked" : $"127.0.0.1:{Port}, not checked";
        if (_layout == WorkspaceLayout.Simple) return server.Model;
        string words = $"{server.Model} at 127.0.0.1:{server.Port}";
        return _layout == WorkspaceLayout.Developer ? $"{words}, build {server.Build}, context of {Count(server.ContextTokens, "token")}" : words;
    }

    private RadioButton OptionOf(AnswerProfile profile) => profile == AnswerProfile.Explain ? ExplainOption : ConciseOption;

    private static RadioButton Chosen(Panel group) => group.Children.OfType<RadioButton>().First(option => option.IsChecked == true);

    private static void Check(RadioButton option) => option.SetCurrentValue(ToggleButton.IsCheckedProperty, true);

    private static string Number(int number) => number.ToString("N0", CultureInfo.CurrentCulture);

    private static string Count(int number, string what) => $"{Number(number)} {what}{(number == 1 ? "" : "s")}";

    private static void Say(TextBlock note, string words) {
        note.Text = words;
        SetShown(note, words.Length > 0);
    }

    private static void SetShown(UIElement part, bool isShown) => part.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
}
