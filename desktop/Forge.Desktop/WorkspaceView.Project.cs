using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;

namespace Forge.Desktop;

// The places of the window, the project in it, and the one decision that can stand over them. A place keeps its focus and its scroll position.
public partial class WorkspaceView {
    private const string NotSaved = "The expected answer that you wrote is not saved.";

    private readonly ProjectFlow _flow;
    private readonly AnswerView _first, _second;
    private readonly EvidenceView _evidence;
    private readonly RequestEditor _request = new(distribution => ProjectWords.WslStart(distribution).Detail);
    private readonly Dictionary<ScrollViewer, FrameworkElement> _last = new();
    private readonly Dictionary<ScrollViewer, (WorkspaceLayout Layout, Size Size)> _left = new();
    private HomeTarget _place = HomeTarget.Home;
    private WorkspaceLayout _drawnLayout;
    private ProjectAnswer? _shownFirst, _shownSecond;
    private FrameworkElement? _toolsFrom, _askedFrom;
    private Action? _go, _drop;
    private Late? _late;
    private bool _asksAgain, _isPicking, _isLeaving;

    // Goes up each time that the person goes to a place, opens the tools or the colors, or gets a decision.
    private int _turns;

    // The person agreed to close the window.
    internal event Action? Leaving;

    // What came while the person did something else. The bar leads to it as long as it counts.
    private sealed record Late(ProjectMessage Message, string Way, Func<bool> Counts, Action Open);

    private ScrollViewer ShownPage => _place switch { HomeTarget.Home => HomePage, HomeTarget.Project => ProjectPage, _ => Page };

    // Everything that waits behind a decision.
    private UIElement[] Parts => new UIElement[] { Header, WorkBar, Shortcuts, HomePage, ProjectPage, Page, FinderPanel };

    // Where the focus goes when its own place is gone. Open tools cover the page. While a case is read, the project has nothing to use but Stop.
    private FrameworkElement Entry => FinderPanel.IsVisible ? Finder.EntryPoint : _place switch {
        HomeTarget.Home => Home.EntryPoint,
        HomeTarget.Project when _flow.IsReplacing => StopButton,
        HomeTarget.Project => RequestPlace.Visibility == Visibility.Visible ? _request.EntryPoint : _evidence.EntryPoint,
        _ => EditButton.IsVisible ? EditButton : FileBox
    };

    private void ConnectProject() {
        EvidencePlace.Child = _evidence;
        RequestPlace.Child = _request;
        VersionText.Text = "Forge Desktop " + typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        // The colors move from place to place, so their session cannot come from the page around them.
        ColorsPanel.DataContext = _session;
        PlaceColors();

        ActionCommand tools = new(_ => OpenTools(Focused as FrameworkElement));
        foreach (UIElement part in Parts) part.InputBindings.Add(new KeyBinding(tools, Key.K, ModifierKeys.Control));
        foreach (ScrollViewer page in new[] { HomePage, ProjectPage, Page }) {
            page.AddHandler(GotFocusEvent, new RoutedEventHandler((_, e) => {
                if (e.OriginalSource is FrameworkElement part) _last[page] = part;
            }));
        }
        MenuButton.Click += (_, _) => {
            if (FinderPanel.IsVisible) CloseTools();
            else OpenTools(MenuButton);
        };
        Finder.Dismissed += CloseTools;
        FinderCover.MouseDown += (_, _) => CloseTools();
        Finder.Chosen += Choose;
        Home.Chosen += Open;
        Home.StartOverRequested += StartOver;
        ConnectShortcuts();

        _flow.Changed += DrawProject;
        _flow.Said += Say;
        _request.Edited += OnEdited;
        _request.Asked += OnAsked;
        _request.Needed += part => GoTo(_request.EntryOf(part));
        _evidence.PassageRequested += OnPassageRequested;
        _evidence.CaseReviewRequested += OnCaseReviewRequested;
        _evidence.Chosen += OnChosen;
        AskAgainButton.Click += (_, _) => Ask(RequestPart.Question);
        StopButton.Click += (_, _) => {
            _flow.Stop();
            KeepFocus();
        };
        NextButton.Click += (_, _) => GoNext();
        SheetCancelButton.Click += (_, _) => EndDecision(_drop);
        SheetActionButton.Click += (_, _) => EndDecision(_go);
        _request.Start(_flow.State);
        DrawProject();
    }

    // The places

    // A choice in the list of the tools, or on a shortcut beside the page.
    private void Choose(HomeTarget target) {
        if (FinderPanel.IsVisible) CloseTools();
        Open(target);
    }

    private void Open(HomeTarget target) {
        if (target == HomeTarget.OpenCase) OpenCase();
        else Show(target);
    }

    private void Show(HomeTarget place) {
        _turns++;
        _left[ShownPage] = (_session.Layout, RenderSize);
        _place = place;
        SetShown(HomePage, place == HomeTarget.Home);
        SetShown(ProjectPage, place == HomeTarget.Project);
        SetShown(Page, place == HomeTarget.Calculator);
        PlaceColors();
        PlaceShortcuts();
        DrawBar();
        ScrollViewer page = ShownPage;
        double offset = page.VerticalOffset;
        if (place != HomeTarget.Home && _last.TryGetValue(page, out FrameworkElement? last) && last.IsVisible && last.IsEnabled) {
            GoTo(last);
            // The page comes back as the person left it. With another size or layout the old offset means nothing, so the focus stays in view.
            if (_left.TryGetValue(page, out var left) && left == (_session.Layout, RenderSize)) page.ScrollToVerticalOffset(offset);
        } else {
            GoTo(Entry);
        }
    }

    // One panel for the colors. It stands at the top of the place that shows.
    private void PlaceColors() {
        Panel board = _place switch { HomeTarget.Home => HomeBoard, HomeTarget.Project => ProjectBoard, _ => Board };
        if (ColorsPanel.Parent == board) return;
        ((Panel)ColorsPanel.Parent).Children.Remove(ColorsPanel);
        board.Children.Insert(0, ColorsPanel);
        (_before, _offset) = (null, 0);
    }

    private void OpenTools(FrameworkElement? from) {
        // The second call comes from the tools themselves. They still lead back to where the first one came from.
        if (!FinderPanel.IsVisible) {
            _turns++;
            _toolsFrom = from;
            Finder.Reset();
            SetShown(FinderPanel, true);
        }
        GoTo(Finder.EntryPoint);
    }

    private void CloseTools() {
        SetShown(FinderPanel, false);
        GoTo(OrMenu(_toolsFrom) is { IsVisible: true, IsEnabled: true } from ? from : Entry);
    }

    // The focus moves only when its own place is gone. While a file window of Windows is open, it waits.
    private void KeepFocus(FrameworkElement? next = null) {
        if (_isPicking || Focused is UIElement { IsVisible: true, IsEnabled: true }) return;
        bool isCovered = next is not null && FinderPanel.IsVisible && ShownPage.IsAncestorOf(next);
        GoTo(!isCovered && OrMenu(next) is { IsVisible: true, IsEnabled: true } place ? place : NextButton.IsVisible ? NextButton : Entry);
    }

    // What the window shows of the project

    private void DrawProject() {
        ProjectState state = _flow.State;
        _drawnLayout = _session.Layout;
        if (state.Answer != _shownFirst) _asksAgain = false;
        Fill(_first, state.Answer, ref _shownFirst);
        Fill(_second, state.OtherAnswer, ref _shownSecond);
        _evidence.Show(state, _drawnLayout, _flow.Saved, _asksAgain);
        _request.Show(state, _drawnLayout);
        bool hasAnswer = state.Answer is not null;
        SetShown(EvidencePlace, hasAnswer || state.Case is not null);
        SetShown(RequestPlace, !hasAnswer || _asksAgain);
        SetShown(AskAgainButton, hasAnswer && !_asksAgain);
        // A project that a case is about to replace only waits. The flow knows it, because the state of this project says nothing of it.
        EvidencePlace.IsEnabled = RequestPlace.IsEnabled = AskAgainButton.IsEnabled = !_flow.IsReplacing;
        Home.Show(state, _drawnLayout, _request.HasFileDraft || _evidence.HasUnsavedExpected);
        string? note = ProjectWords.CaseSource(state)?.Sentence;
        SetShown(CaseNote, note is not null);
        CaseNote.Text = note ?? "";
        DrawBar();
    }

    // The bar over every place: the running step, why the last one was refused, or what came while the person was elsewhere.
    private void DrawBar() {
        if (_late is { } late && (_flow.IsRunning || _flow.Refusal is not null || !late.Counts())) _late = null;
        ProjectMessage? message = _flow.Progress ?? _flow.Refusal ?? _late?.Message;
        string? way = _flow.IsRunning ? null : _late?.Way ?? WayTo(_flow.Refusal?.Next);
        SetShown(WorkBar, message is not null);
        SetShown(StopButton, _flow.CanStop);
        SetShown(NextButton, way is not null);
        NextButton.Content = way;
        WorkTitle.Text = message?.Title ?? "";
        WorkDetail.Text = message?.Detail ?? "";
    }

    private static void Fill(AnswerView view, ProjectAnswer? answer, ref ProjectAnswer? shown) {
        if (answer == shown) return;
        shown = answer;
        if (answer is null) view.Clear();
        else view.Show(answer.Text, $"{answer.Profile} answer");
    }

    // The words for a way to the next step. It leads to a place and starts no work.
    private string? WayTo(ProjectNext? next) => next switch {
        ProjectNext.ChooseFile => "Choose the file",
        ProjectNext.EditQuestion => "Edit the question",
        ProjectNext.EditPort => "Edit the port",
        ProjectNext.CheckServer => "Go to the server",
        ProjectNext.Review => "Go to the question",
        ProjectNext.ReviewOther or ProjectNext.ShowPassage or ProjectNext.EditExpected or ProjectNext.ReviewCase => "Go to the answer",
        ProjectNext.ChoosePlace => "Choose another place",
        ProjectNext.OpenCase => "Open another case",
        // A second answer did not count and nothing else can be done about it. The first one is still there.
        ProjectNext.None when _flow.State.Answer is not null => "Return to answer",
        _ => null
    };

    private void GoNext() {
        // The way leads out of the tools. Nothing that it shows may lie below them.
        SetShown(FinderPanel, false);
        if (_late is { } late) {
            _late = null;
            Show(HomeTarget.Project);
            late.Open();
            return;
        }
        ProjectNext next = _flow.Refusal?.Next ?? ProjectNext.None;
        if (next == ProjectNext.OpenCase) {
            OpenCase();
            return;
        }
        if (_place != HomeTarget.Project) Show(HomeTarget.Project);
        if (next == ProjectNext.ChooseFile) Ask(RequestPart.File);
        else if (next is ProjectNext.EditPort or ProjectNext.CheckServer) Ask(RequestPart.Server);
        else if (next is ProjectNext.EditQuestion or ProjectNext.Review) Ask(RequestPart.Question);
        else if (next == ProjectNext.ChoosePlace && _flow.State.ToSave is { } draft) ChoosePlace(draft);
        else GoTo(_evidence.EntryPoint);
    }

    // Opens one part of the request, also below an answer.
    private void Ask(RequestPart part) {
        _asksAgain = true;
        _request.Open(part);
        DrawProject();
        GoTo(_request.EntryOf(part));
    }

    // What the person does in the project

    private void OnEdited(RequestPart part) {
        ProjectSession project = _flow.Session;
        if (part == RequestPart.File) project.ClearSource();
        else if (part == RequestPart.Server) project.SetPort(_request.Port);
        else if (part == RequestPart.Question) project.SetQuestion(_request.Question);
        else if (part == RequestPart.Profile) project.ChooseProfile(_request.Profile);
    }

    // Runs one step. Stop has the focus while it can be used. The end of the step gives the focus back, if nobody has moved it.
    private async Task<StepEnd> RunAsync(Task<StepEnd> step) {
        if (StopButton.IsVisible) GoTo(StopButton);
        return await step;
    }

    private async void OnAsked(RequestIntent intent) {
        FrameworkElement? from = Focused as FrameworkElement;
        switch (intent) {
            case RequestIntent.Browse:
                if (Pick(_flow.Tools.PickFile, ProjectNext.ChooseFile, "Type the path of the file instead.") is { } path) _request.Stage(path);
                break;
            case RequestIntent.UseFile:
                if (await RunAsync(_flow.ChooseFileAsync(_request.File)) != StepEnd.Dropped) KeepFocus(from);
                break;
            case RequestIntent.ReadWithWsl:
                AskToRead(_request.ReadWithWslButton);
                break;
            case RequestIntent.CheckServer:
                if (await RunAsync(_flow.CheckServerAsync()) != StepEnd.Dropped) KeepFocus(from);
                break;
            default:
                Review(isSecond: false);
                break;
        }
    }

    // The sheet names the one file and what would start. Only its yes starts the reader, and it is for this one file.
    private void AskToRead(FrameworkElement from) {
        if (_flow.ReviewWslRead(_request.File) is { } read) Decide(ProjectWords.ForRead(read), "Read with WSL", () => ReadWithWsl(read, from), _flow.Session.Stop, from);
        else KeepFocus(from);
    }

    private async void ReadWithWsl(WslRead read, FrameworkElement from) {
        if (await RunAsync(_flow.ReadWithWslAsync(read)) != StepEnd.Dropped) KeepFocus(from);
    }

    private async void Review(bool isSecond) {
        FrameworkElement? from = Focused as FrameworkElement;
        StepEnd end = await RunAsync(_flow.ReviewAsync(isSecond));
        if (end == StepEnd.Dropped) return;
        if (end == StepEnd.Refused || _flow.State.ToSend is not { } review) {
            KeepFocus(from);
        } else if (_place == HomeTarget.Project && !_isPicking && !SheetPanel.IsVisible && !FinderPanel.IsVisible) {
            AskToSend(review, isSecond, from);
        } else {
            // The person is at another place, chooses a file, answers another question or looks for a tool. A press there must never count for this review.
            var ready = new ProjectMessage("The review is ready", "Nothing was sent yet.", ProjectNext.None);
            PutInBar(new Late(ready, "Open the review", () => _flow.State.ToSend == review, () => AskToSend(review, isSecond, null)));
            Say(ready.Sentence);
        }
    }

    private void AskToSend(SendReview review, bool isSecond, FrameworkElement? from) {
        ProjectSheet sheet = ProjectWords.ForSend(review, _flow.State, isSecond, _session.Culture);
        // What the person would lose comes first. So it is seen and heard before anybody can agree.
        if (_evidence.WouldLoseExpected(review)) sheet = sheet with { Lead = NotSaved + " A new answer removes it. " + sheet.Lead };
        Decide(sheet, "Send once", () => Send(review, isSecond), _flow.Session.Stop, from);
    }

    private async void Send(SendReview review, bool isSecond) {
        StepEnd end = await RunAsync(_flow.SendAsync(review, isSecond));
        if (end == StepEnd.Refused) KeepFocus();
        // The next action gets the focus. In the text of the answer the focus means that the person reads there, and then the page of the answer stays behind it.
        else if (end == StepEnd.Done && _place == HomeTarget.Project) KeepFocus(_evidence.EntryPoint);
        else if (end == StepEnd.Done && _flow.Result is { } result && AnswerOf(isSecond) is { } answer) {
            // It counts for this one answer. Another project has nothing to go to.
            PutInBar(new Late(result, "Go to the answer", () => _place != HomeTarget.Project && AnswerOf(isSecond) == answer, () => GoTo(_evidence.EntryPoint)));
        }
    }

    private ProjectAnswer? AnswerOf(bool isSecond) => isSecond ? _flow.State.OtherAnswer : _flow.State.Answer;

    // The person does something else. Only the bar changes.
    private void PutInBar(Late late) {
        _late = late;
        DrawBar();
        KeepFocus();
    }

    private void OnPassageRequested(ProjectAnswer answer) {
        // The project knows first that the passage was opened. So the view gets that state before the passage.
        Passage passage = _flow.Session.ShowPassage(answer);
        if (_evidence.ShowPassage(answer, passage) is { } box) GoTo(box);
    }

    private void OnCaseReviewRequested(string expected) {
        if (_flow.ReviewCase(expected) is { } draft) ChoosePlace(draft);
        else KeepFocus();
    }

    private void ChoosePlace(CaseDraft draft) {
        if (Pick(() => _flow.Tools.PickPlace("case.forgecase"), ProjectNext.ReviewCase, "The case is not saved. Try it again.") is { } place) {
            Decide(ProjectWords.ForCase(draft, place, _session.Culture), "Save case", () => Save(draft, place));
        } else {
            KeepFocus();
        }
    }

    private async void Save(CaseDraft draft, string place) {
        if (await RunAsync(_flow.SaveCaseAsync(draft, place)) != StepEnd.Dropped) KeepFocus();
    }

    private void OnChosen(EvidenceAction action) {
        if (action == EvidenceAction.ReviewOther) Review(isSecond: true);
        else if (action == EvidenceAction.UseOther) Decide(ProjectWords.UseOther(_flow.State), _flow.UseOtherProfile);
        else if (action == EvidenceAction.Restore) Decide(ProjectWords.Restore(_flow.State), _flow.RestoreProfile);
    }

    // A file window of Windows can fail. Then the work stays as it is, and the bar says what happened.
    private string? Pick(Func<string?> window, ProjectNext next, string detail) {
        _isPicking = true;
        try {
            return window();
        } catch (Exception) {
            _flow.Tell(new ProjectMessage("Windows does not show the file window", detail, next));
            return null;
        } finally {
            _isPicking = false;
        }
    }

    // Another project

    // A save goes on to its end, and nothing can take its place. The bar shows it, and a press on something else says it again.
    private bool WaitsForSave() {
        if (!_flow.IsSaving || _flow.Progress is not { } save) return false;
        Say(save.Title + ".");
        return true;
    }

    private void OpenCase() {
        if (WaitsForSave()) return;
        if (Pick(_flow.Tools.PickCase, ProjectNext.OpenCase, "The project stays as it is.") is not { } path) {
            KeepFocus();
            return;
        }
        if (Loss() is { } loss) Decide(loss, "Open the case", () => Load(path));
        else Load(path);
    }

    // Somebody who waited for the case gets it at once. Somebody who went on to something else stays there, and the bar leads to the case.
    private async void Load(string path) {
        FrameworkElement? from = Focused as FrameworkElement;
        int before = _turns;
        StepEnd end = await RunAsync(_flow.OpenCaseAsync(path));
        if (end == StepEnd.Refused) KeepFocus(from);
        if (end != StepEnd.Done) return;
        Renew();
        if (!_isPicking && _turns == before) {
            Show(HomeTarget.Project);
        } else if (_flow.Result is { } result) {
            ProjectSession opened = _flow.Session;
            PutInBar(new Late(result, "Go to the case", () => _place != HomeTarget.Project && _flow.Session == opened, () => GoTo(Entry)));
        }
    }

    private void StartOver() {
        if (WaitsForSave()) return;
        if (Loss() is { } loss) Decide(loss, "Start over", Begin);
        else Begin();
    }

    private void Begin() {
        _flow.StartOver();
        Renew();
        Show(HomeTarget.Home);
    }

    // Nothing that was typed or read for the project before stays on its page. The person stays where they are.
    private void Renew() {
        _asksAgain = false;
        _last.Remove(ProjectPage);
        _request.Start(_flow.State);
        DrawProject();
        ProjectPage.ScrollToTop();
    }

    // What goes away with this project, and first of it what no file holds. Without a loss there is no question.
    private ProjectSheet? Loss() {
        var lead = new List<string>();
        if (_evidence.HasUnsavedExpected) lead.Add(NotSaved);
        if (_request.HasFileDraft) lead.Add("The path that you typed is not used yet.");
        ProjectMessage? lost = ProjectWords.Replace(_flow.State);
        if (lost is null && lead.Count == 0) return null;
        lead.Add(lost?.Detail ?? "No file is deleted.");
        return new ProjectSheet(lost?.Title ?? "This replaces the current project", string.Join(" ", lead), Array.Empty<ProjectFact>(), Array.Empty<string>());
    }

    // The window wants to close. A save ends first, and words that are not saved need a decision.
    internal bool MayClose() {
        if (_isLeaving) return true;
        if (_flow.IsSaving) return false;
        if (SheetPanel.IsVisible) EndDecision(_drop);
        if (!_evidence.HasUnsavedExpected) return true;
        Decide(new ProjectSheet("Close Forge?", NotSaved, Array.Empty<ProjectFact>(), Array.Empty<string>()), "Close Forge", () => {
            _isLeaving = true;
            Leaving?.Invoke();
        });
        return false;
    }

    // The window is gone.
    private void ReleaseProject() {
        _flow.Close();
        _first.Dispose();
        _second.Dispose();
    }

    // The decision

    private void Decide(ProjectMessage choice, Action go) => Decide(Words(choice), choice.Title, go);

    // The focus goes back to the part that asked, unless the decision leads somewhere else.
    private void Decide(ProjectSheet sheet, string action, Action go, Action? drop = null, FrameworkElement? from = null) {
        _turns++;
        (_go, _drop, _askedFrom) = (go, drop, from ?? Focused as FrameworkElement);
        Sheet.ShowDetails = _session.IsDeveloper;
        Sheet.Show(sheet);
        SheetActionButton.Content = action;
        SetShown(SheetPanel, true);
        GoTo(SheetCancelButton);
        foreach (UIElement part in Parts) part.IsEnabled = false;
        Say($"{(sheet.Title.EndsWith('?') ? sheet.Title : sheet.Title + ".")} {sheet.Lead}");
    }

    // The answer is used up before its work starts, so nothing can use it again.
    private void EndDecision(Action? next) {
        FrameworkElement? from = _askedFrom;
        (_go, _drop, _askedFrom) = (null, null, null);
        foreach (UIElement part in Parts) part.IsEnabled = true;
        SetShown(SheetPanel, false);
        Sheet.Clear();
        next?.Invoke();
        KeepFocus(from);
    }

    private static ProjectSheet Words(ProjectMessage message) => new(message.Title, message.Detail, Array.Empty<ProjectFact>(), Array.Empty<string>());
}
