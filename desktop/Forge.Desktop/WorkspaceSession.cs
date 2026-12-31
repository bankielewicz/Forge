using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Forge.Core;

namespace Forge.Desktop;

internal enum WorkspaceLayout { Simple, Normal, Developer }

// What a command did. The window answers with focus, place and spoken words.
internal enum Step { Estimated, Refused, Editing, Cleared, ColorsOpened, ColorsRefused, ColorsClosed }

// The one model of this window: the draft, its answer, the layout and the colors. Every layout shows this same state.
internal sealed class WorkspaceSession : Notifier, INotifyDataErrorInfo {
    private static readonly (SpaceField Field, string Property)[] Boxes = {
        (SpaceField.FileSize, nameof(FileSizeText)), (SpaceField.AlreadyPresent, nameof(AlreadyHereText)), (SpaceField.FreeSpace, nameof(FreeSpaceText))
    };

    private readonly Dictionary<SpaceField, string> _draft = Boxes.ToDictionary(box => box.Field, _ => "");
    private readonly Dictionary<SpaceField, string> _reasons = new();
    private WorkspaceLayout _layout = WorkspaceLayout.Normal;
    private string _modelLabel = "";
    private bool _isEditing, _hasPlanned, _isCleared;

    public WorkspaceSession(CultureInfo culture) : this(culture, new WindowsTools()) { }

    public WorkspaceSession(CultureInfo culture, IProjectTools tools) {
        Culture = culture;
        Project = new ProjectFlow(tools, culture);
        Colors = new ColorSession(step => Stepped?.Invoke(step));
        EstimateCommand = new ActionCommand(_ => Estimate());
        EditCommand = new ActionCommand(_ => {
            _isEditing = true;
            Tell();
            Stepped?.Invoke(Step.Editing);
        });
        ClearCommand = new ActionCommand(_ => Clear());
    }

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
    public event Action<Step>? Stepped;

    public CultureInfo Culture { get; }
    public ColorSession Colors { get; }
    public ProjectFlow Project { get; }
    public ICommand EstimateCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand ClearCommand { get; }

    // The draft
    public string FileSizeText { get => _draft[SpaceField.FileSize]; set => Edit(SpaceField.FileSize, value); }
    public string AlreadyHereText { get => _draft[SpaceField.AlreadyPresent]; set => Edit(SpaceField.AlreadyPresent, value); }
    public string FreeSpaceText { get => _draft[SpaceField.FreeSpace]; set => Edit(SpaceField.FreeSpace, value); }

    public string ModelLabel {
        get => _modelLabel;
        set {
            _modelLabel = value;
            Tell();
        }
    }

    // The layout
    public WorkspaceLayout Layout {
        get => _layout;
        set {
            _layout = value;
            Tell();
        }
    }

    public bool IsSimple { get => Layout == WorkspaceLayout.Simple; set => Choose(WorkspaceLayout.Simple, value); }
    public bool IsNormal { get => Layout == WorkspaceLayout.Normal; set => Choose(WorkspaceLayout.Normal, value); }
    public bool IsDeveloper { get => Layout == WorkspaceLayout.Developer; set => Choose(WorkspaceLayout.Developer, value); }

    // The answer
    public PlanWords Words { get; private set; } = PlanWords.None;
    public bool HasResult => Words != PlanWords.None;
    public bool ShowsResult => HasResult && !(IsSimple && _isEditing);
    public bool ShowsForm => !(IsSimple && ShowsResult);
    public SpaceField? FirstWrong => Boxes.Where(box => _reasons.ContainsKey(box.Field)).Select(box => (SpaceField?)box.Field).FirstOrDefault();

    // The words around the draft
    public string Title => ModelLabel.Trim() is { Length: > 0 } label ? label : "Plan a download";
    public string ActionText => _hasPlanned ? "Update estimate" : "Estimate space";
    public string FileNote => Note(SpaceField.FileSize, Words.FileCount);
    public string HereNote => Note(SpaceField.AlreadyPresent, Words.HereCount);
    public string FreeNote => Note(SpaceField.FreeSpace, Words.FreeCount);
    public string Rules => FieldWords.Rules(Culture);
    public string DetailsNote => HasResult ? Words.Reason : $"No numbers yet. Choose {ActionText} to see the exact bytes.";
    public PlanState State => HasErrors ? PlanState.Stops : Words.State;
    public string StatusTitle => Status.Title;
    public string StatusDetail => Status.Detail;

    // The same status for a screen reader, with the number or the reason that belongs to it.
    public string StatusSentence => FirstWrong is { } wrong ? $"{Status.Title}. {FieldWords.Name(wrong)}: {_reasons[wrong]}"
        : HasResult ? Words.Sentence : $"{Status.Title}. {Status.Detail}";

    private (string Title, string Detail) Status => _reasons.Count switch {
        1 => ("Check 1 field", "The reason is below the field."),
        > 1 => ($"Check {_reasons.Count} fields", "The reason is below each field."),
        _ when HasResult => (Words.Title, Words.Detail),
        _ when _hasPlanned => ("The sizes changed", "Choose Update estimate to see the new result."),
        _ when _isCleared => ("The plan is empty", "Layout and colors stay as they are."),
        _ => ("No estimate yet", "Type three sizes, then choose Estimate space.")
    };

    public bool HasErrors => _reasons.Count > 0;

    public IEnumerable GetErrors(string? propertyName) =>
        Boxes.Where(box => box.Property == propertyName && _reasons.ContainsKey(box.Field)).Select(box => _reasons[box.Field]);

    private string Note(SpaceField field, string count) => _reasons.GetValueOrDefault(field) ?? (count.Length > 0 ? count : FieldWords.Hint(field));

    private void Choose(WorkspaceLayout layout, bool isChosen) {
        if (isChosen) Layout = layout;
    }

    private void Estimate() {
        SpaceAnswer answer = SpaceForm.Answer(FileSizeText, AlreadyHereText, FreeSpaceText, Culture.NumberFormat);
        _reasons.Clear();
        TakeBack();
        if (answer is SpaceAnswer.Estimated done) {
            Words = PlanWords.For(done.Estimate, Culture);
            _hasPlanned = true;
        } else if (answer is SpaceAnswer.Rejected refused) {
            foreach (SpaceError error in refused.Errors) _reasons[error.Field] = FieldWords.Reason(error, Culture);
        }
        TellAll();
        Stepped?.Invoke(HasResult ? Step.Estimated : Step.Refused);
    }

    // An edit takes the answer back at once: the old result goes, and so does the reason at this field.
    private void Edit(SpaceField field, string text) {
        if (_draft[field] == text) return;
        _draft[field] = text;
        _reasons.Remove(field);
        TakeBack();
        TellAll();
    }

    private void Clear() {
        foreach ((SpaceField field, _) in Boxes) _draft[field] = "";
        _modelLabel = "";
        _reasons.Clear();
        TakeBack();
        _hasPlanned = false;
        _isCleared = true;
        TellAll();
        Stepped?.Invoke(Step.Cleared);
    }

    private void TakeBack() {
        Words = PlanWords.None;
        _isEditing = _isCleared = false;
    }

    private void TellAll() {
        Tell();
        foreach ((_, string property) in Boxes) ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(property));
    }
}
