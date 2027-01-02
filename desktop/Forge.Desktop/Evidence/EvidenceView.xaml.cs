using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Forge.Core;

namespace Forge.Desktop;

// What the person wants with the profiles. The window decides what comes of it.
internal enum EvidenceAction { ReviewOther, UseOther, KeepFirst, Restore }

// The answers with their lines, and the case that the person reviews. It shows one state of the project and tells what the person
// wants. It starts no step by itself. Only the expected answer that the person types lives here.
internal sealed partial class EvidenceView : UserControl {
    // From here on both answers have a card of at least 480.
    private const double BesideFrom = 976;

    private readonly AnswerCard _first, _second;
    private readonly CultureInfo _culture;
    private ProjectState? _state;
    private WorkspaceLayout _layout;
    private SavedCase? _saved;

    // The person asks something else below the answer. Then the next action is there, and none here has the accent.
    private bool _requestIsOpen;

    // The answer that the expected answer belongs to, and the second answer that the person decided not to use.
    private ProjectAnswer? _expectedFor, _declined;

    public EvidenceView(FrameworkElement answer, FrameworkElement otherAnswer, CultureInfo culture) {
        InitializeComponent();
        _culture = culture;
        _first = new AnswerCard("First", answer);
        _second = new AnswerCard("Second", otherAnswer);
        Answers.Children.Add(_first);
        Answers.Children.Add(_second);
        foreach (FrameworkElement part in new FrameworkElement[] { DraftNote, _first, _second, About, Profiles, Expected, Reviewed }) SetShown(part, false);
        EntryPoint = this;

        SizeChanged += (_, _) => PlaceCards();
        ExpectedBox.TextChanged += (_, _) => Draw();
        foreach (AnswerCard card in new[] { _first, _second }) WhenReady(card.PassageButton, () => PassageRequested?.Invoke(card.Answer!));
        WhenReady(ReviewCaseButton, () => CaseReviewRequested?.Invoke(ExpectedBox.Text));
        WhenReady(ReviewOtherButton, () => Chosen?.Invoke(EvidenceAction.ReviewOther));
        WhenReady(UseOtherButton, () => Chosen?.Invoke(EvidenceAction.UseOther));
        WhenReady(RestoreButton, () => Chosen?.Invoke(EvidenceAction.Restore));
        WhenReady(KeepFirstButton, () => {
            _declined = _second.Answer;
            Draw();
            Chosen?.Invoke(EvidenceAction.KeepFirst);
        });
    }

    public event Action<ProjectAnswer>? PassageRequested;
    public event Action<string>? CaseReviewRequested;
    public event Action<EvidenceAction>? Chosen;

    // The person would lose words that no save of this answer holds. The same words in the case of another answer do not count.
    public bool HasUnsavedExpected => !string.IsNullOrWhiteSpace(ExpectedBox.Text) &&
        !(_state?.Answer is { } answer && _saved?.Draft.Case is { } last && IsCaseOf(last, answer) && last.ExpectedAnswer == ExpectedBox.Text);

    // Where the person goes on.
    public FrameworkElement EntryPoint { get; private set; }

    public void Show(ProjectState state, WorkspaceLayout layout, SavedCase? saved, bool requestIsOpen = false) {
        (_state, _layout, _saved, _requestIsOpen) = (state, layout, saved, requestIsOpen);
        bool goesOn = state.Answer is { } answer && ExpectedGoesOnTo(answer.Question, answer.Source);
        _expectedFor = state.Answer;
        if (!goesOn) ForgetExpected();
        Draw();
    }

    // Tells before a send if its answer would take away words that no save holds.
    internal bool WouldLoseExpected(SendReview review) => HasUnsavedExpected && !ExpectedGoesOnTo(review.Question, review.Source);

    public FrameworkElement? ShowPassage(ProjectAnswer answer, Passage passage) {
        if (answer != _first.Answer && answer != _second.Answer) return null;
        FrameworkElement box = (answer == _first.Answer ? _first : _second).ShowPassage(answer, passage);
        Draw();
        return box;
    }

    // While a step runs, a button keeps its place and the focus, but it asks for nothing.
    private void WhenReady(Button button, Action act) => button.Click += (_, _) => {
        if (_state is { Work: ProjectWork.None }) act();
    };

    // An expected answer goes on to a new answer for the same question and file, and to no other.
    private bool ExpectedGoesOnTo(string question, SourceSnapshot source) => _expectedFor is null || question == _expectedFor.Question && IsSameFile(source, _expectedFor.Source);

    // The way back of the editor must not lead to the words for another question.
    private void ForgetExpected() {
        ExpectedBox.Text = "";
        ExpectedBox.IsUndoEnabled = false;
        ExpectedBox.IsUndoEnabled = true;
    }

    private void Draw() {
        if (_state is not { } state) return;
        ProjectAnswer? first = state.Answer, second = first is null ? null : state.OtherAnswer;
        bool usesFirst = state.Profile == first?.Profile;
        if (second != _declined || !usesFirst) _declined = null;
        _first.Show(first, second is not null && usesFirst);
        _second.Show(second, !usesFirst);
        PlaceCards();
        DrawFacts(state, first);
        DrawProfiles(state, first, second, usesFirst);
        bool isSaved = DrawExpected(state);
        DrawReviewed(_saved?.Draft.Case ?? state.Case);

        (Button? main, EntryPoint) = Next(state, usesFirst, isSaved);
        foreach (Button button in new[] { _first.PassageButton, _second.PassageButton, ReviewOtherButton, UseOtherButton, ReviewCaseButton }) {
            button.Style = (Style)FindResource(button == main && !_requestIsOpen ? "MainAction" : "Action");
        }
    }

    // The one next action, and the place for the focus.
    private (Button? Main, FrameworkElement Entry) Next(ProjectState state, bool usesFirst, bool isSaved) {
        FrameworkElement editor = string.IsNullOrWhiteSpace(ExpectedBox.Text) ? (FrameworkElement)ExpectedBox : ReviewCaseButton;
        FrameworkElement reopened = Reviewed.Visibility == Visibility.Visible ? (FrameworkElement)ReviewedText : this;
        if (_first.Answer is null) return (null, reopened);
        if (_second.Answer is not null) {
            if (!usesFirst && state.ProfileBefore is not null) return (null, RestoreButton);
            if (!_second.HasPassage) return (_second.PassageButton, _second.PassageButton);
            if (usesFirst) return (UseOtherButton, UseOtherButton);
            return (null, _second.PassageText);
        }
        if (!_first.HasPassage) return (_first.PassageButton, _first.PassageButton);
        if (isSaved) return (ReviewOtherButton, ReviewOtherButton);
        return (ReviewCaseButton, editor);
    }

    // The facts of the answer itself. A new draft only gets a note.
    private void DrawFacts(ProjectState state, ProjectAnswer? answer) {
        SetShown(About, answer is not null);
        bool otherQuestion = answer is not null && state.Question != answer.Question;
        bool otherFile = answer is not null && state.Source is { } source && !IsSameFile(source, answer.Source);
        SetShown(DraftNote, otherQuestion || otherFile);
        DraftNote.Text = (otherQuestion, otherFile) switch {
            (true, true) => "You changed the question and the file. This answer is for the earlier ones. A change alone is not sent.",
            (true, false) => "You changed the question. This answer is for the earlier one. A change alone is not sent.",
            _ => "The chosen file is not the one of this answer. A choice alone is not sent."
        };
        if (answer is null) return;
        QuestionText.Text = answer.Question;
        FileText.Text = answer.Source.Name;
        PlaceText.Text = PlaceOf(answer.Source.Reference);
        ModelText.Text = answer.Server.Model;
        ServerText.Text = $"127.0.0.1:{answer.Server.Port}";
        BuildText.Text = answer.Server.Build;
        ContextText.Text = $"{Number(answer.Server.ContextTokens)} tokens";
        HashText.Text = answer.Source.Sha256;
        SetShown(PlaceRow, _layout != WorkspaceLayout.Simple);
        SetShown(ServerRows, _layout == WorkspaceLayout.Developer);
    }

    private void DrawProfiles(ProjectState state, ProjectAnswer? first, ProjectAnswer? second, bool usesFirst) {
        bool canReview = first is not null && second is null && state.CaseReviewed, canChoose = second is not null && usesFirst;
        SetShown(Profiles, canReview || second is not null || state.ProfileBefore is not null);
        SetShown(ReviewOtherButton, canReview);
        SetShown(UseOtherButton, canChoose);
        SetShown(KeepFirstButton, canChoose);
        SetShown(RestoreButton, state.ProfileBefore is not null);
        string own = $"{first?.Profile}", other = $"{(first?.Profile == AnswerProfile.Concise ? AnswerProfile.Explain : AnswerProfile.Concise)}";
        ReviewOtherButton.Content = $"Review {other}";
        UseOtherButton.Content = $"Use {other}";
        KeepFirstButton.Content = $"Keep {own}";
        RestoreButton.Content = $"Go back to {state.ProfileBefore}";
        ProfileNote.Text = canReview ? $"Ask the same question with the {other} profile. You review it before it is sent. This answer stays."
            : _declined is not null ? $"You kept {own}."
            : canChoose ? $"{own} is active. Check the lines of both answers. Then use {other} or keep {own}."
            : $"{state.Profile} is active for the next question.";
    }

    // Tells if the last save holds exactly these words for this answer.
    private bool DrawExpected(ProjectState state) {
        // Words that come during a step could be lost with the next answer. The field keeps its text, selection and focus.
        ExpectedBox.IsReadOnly = state.Work != ProjectWork.None;
        string text = ExpectedBox.Text;
        int most = ProjectLimits.ExpectedAnswerCharacters;
        bool isTooLong = text.Length > most;
        SetShown(Expected, state.Answer is not null && state.PassageSeen);
        ExpectedNote.Tag = isTooLong;
        ExpectedNote.Text = isTooLong ? $"{Number(text.Length)} characters. The most is {Number(most)}. Make it shorter before the review." : $"Up to {Number(most)} characters.";
        AutomationProperties.SetHelpText(ExpectedBox, ExpectedNote.Text);

        SavedCase? saved = state is { Answer: { } answer, CaseReviewed: true, ToSave: null } && _saved is { } last && IsCaseOf(last.Draft.Case, answer) ? _saved : null;
        bool isSaved = saved?.Draft.Case.ExpectedAnswer == text;
        CaseStatus.Text = state.ToSave is { } draft
            ? draft.Case.ExpectedAnswer == text ? "Reviewed. Not saved yet." : "Changed since the review. Review the case again."
            : saved is null ? "Not reviewed yet."
            : isSaved ? $"Saved in {saved.Path}." : "Changed since the save. Review the case again.";
        return isSaved;
    }

    private void DrawReviewed(ProjectCase? reviewed) {
        SetShown(Reviewed, reviewed is not null);
        if (reviewed is null) return;
        // The same words again would take the selection away.
        if (ReviewedText.Text != reviewed.ExpectedAnswer) ReviewedText.Text = reviewed.ExpectedAnswer;
        ReviewedQuestion.Text = reviewed.Question;
        ReviewedFile.Text = reviewed.Source.Name;
        ReviewedPlace.Text = PlaceOf(reviewed.Source);
        ReviewedLines.Text = AnswerCard.LinesOf(reviewed.FirstLine, reviewed.LastLine);
        ReviewedProfile.Text = $"{reviewed.Profile}";
        ReviewedHash.Text = reviewed.Sha256;
        SetShown(ReviewedPlaceRow, _layout != WorkspaceLayout.Simple);
        SetShown(ReviewedHashRow, _layout == WorkspaceLayout.Developer);
    }

    // Only the places of the cards change, so an answer never leaves its card.
    private void PlaceCards() {
        bool both = _second.Visibility == Visibility.Visible, beside = both && ActualWidth >= BesideFrom;
        Grid.SetColumnSpan(_first, beside ? 1 : 3);
        Grid.SetColumn(_second, beside ? 2 : 0);
        Grid.SetColumnSpan(_second, beside ? 1 : 3);
        Grid.SetRow(_second, beside ? 0 : 1);
        _second.Margin = new Thickness(0, beside ? 0 : 16, 0, 0);
    }

    private string Number(int number) => number.ToString("N0", _culture);

    private static string PlaceOf(FileReference file) => file.Distribution is null ? file.Folder : $"{file.Folder} in {file.Distribution} (WSL)";

    // As in Core, the name of a WSL distribution counts in any letter case. Each letter of the folder and the file counts.
    private static bool IsSamePlace(FileReference one, FileReference other) =>
        string.Equals(one.Distribution, other.Distribution, StringComparison.OrdinalIgnoreCase) && (one.Folder, one.Name) == (other.Folder, other.Name);

    private static bool IsSameFile(SourceSnapshot one, SourceSnapshot other) => one.Sha256 == other.Sha256 && IsSamePlace(one.Reference, other.Reference);

    private static bool IsCaseOf(ProjectCase reviewed, ProjectAnswer answer) => IsSamePlace(reviewed.Source, answer.Source.Reference) &&
        (reviewed.Sha256, reviewed.Question, reviewed.FirstLine, reviewed.LastLine, reviewed.Profile) == (answer.Source.Sha256, answer.Question, answer.FirstLine, answer.LastLine, answer.Profile);

    private static void SetShown(UIElement part, bool isShown) => part.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
}
