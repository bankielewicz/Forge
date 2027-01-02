using System;
using System.Globalization;
using System.Threading.Tasks;
using Forge.Core;

namespace Forge.Desktop;

// How a step ended. A dropped step was stopped or replaced by the person, so nothing of it counts any more.
internal enum StepEnd { Done, Refused, Dropped }

// The one project of the window. It runs one step at a time and keeps how the last one ended. It knows no control.
internal sealed class ProjectFlow {
    private readonly CultureInfo _culture;
    private ProjectSession _running;
    private ProjectStep _step;
    private bool _byReader;
    private object? _run;
    private bool _isStartSaid;

    public ProjectFlow(IProjectTools tools, CultureInfo culture) {
        (Tools, _culture) = (tools, culture);
        Session = _running = tools.NewProject();
        Session.Changed += OnChanged;
    }

    // There is something new to show: the project, its running step or how a step ended.
    public event Action? Changed;

    // The same for the ear, one time for each start and each end of a step.
    public event Action<string>? Said;

    public IProjectTools Tools { get; }
    public ProjectSession Session { get; private set; }
    public ProjectState State => Session.State;
    public SavedCase? Saved { get; private set; }

    // What the last step brought, or why it did not do its work. One of them, or nothing.
    public ProjectMessage? Result { get; private set; }
    public ProjectMessage? Refusal { get; private set; }

    // Each check of this file goes through the reader in WSL. After a check that failed the file is gone, so a step asks this when it begins.
    private bool IsFromReader => State.Source is { IsFromWslReader: true };

    public bool IsRunning => _run is not null;
    public bool IsSaving => IsRunning && _running.State.Work == ProjectWork.Saving;
    public bool CanStop => IsRunning && _running.State.Work is not (ProjectWork.None or ProjectWork.Saving);
    public ProjectMessage? Progress => IsRunning ? ProjectWords.Progress(_running.State, _culture) : null;

    // A case is read, and the project from before still shows. What somebody changed in it now would be gone with it.
    public bool IsReplacing => IsRunning && _running != Session;

    // The words for a refused file must know if this choice was a WSL file. The state keeps no refused file.
    public Task<StepEnd> ChooseFileAsync(FileChoice file) => RunAsync(ProjectStep.ChooseFile, Session, project =>
        file.Distribution is { } distribution ? project.ChooseWslFileAsync(distribution, file.Path) : project.ChooseFileAsync(file.Path), isWslFile: file.IsWsl);

    // The one file that the reader in WSL would read, or nothing with the words for it. Nothing starts before the person says yes to this file.
    public WslRead? ReviewWslRead(FileChoice file) {
        if (Session.ReviewWslRead(file.Distribution, file.Path) is not { } problem) return State.ToRead;
        End(ProjectStep.ChooseFile, problem, isWslFile: true, byReader: true);
        return null;
    }

    public Task<StepEnd> ReadWithWslAsync(WslRead read) =>
        RunAsync(ProjectStep.ChooseFile, Session, project => project.ReadWithWslAsync(read), isWslFile: true, byReader: true);

    public Task<StepEnd> CheckServerAsync() => RunAsync(ProjectStep.CheckServer, Session, project => project.CheckServerAsync());

    public Task<StepEnd> ReviewAsync(bool isSecond) => RunAsync(isSecond ? ProjectStep.ReviewOther : ProjectStep.ReviewSend, Session, project =>
        isSecond ? project.ReviewOtherProfileAsync() : project.ReviewAsync(), byReader: IsFromReader);

    public Task<StepEnd> SendAsync(SendReview review, bool isSecond) =>
        RunAsync(isSecond ? ProjectStep.SendOther : ProjectStep.Send, Session, project => project.SendAsync(review), byReader: IsFromReader);

    public Task<StepEnd> SaveCaseAsync(CaseDraft draft, string path) =>
        RunAsync(ProjectStep.SaveCase, Session, project => project.SaveCaseAsync(draft, path), () => Saved = new SavedCase(draft, path));

    // An opened case is a new project. The one from before stays until the case is there. Only its running step ends at once.
    public async Task<StepEnd> OpenCaseAsync(string path) {
        if (IsSaving) return StepEnd.Dropped;
        Drop();
        ProjectSession next = Tools.NewProject();
        next.Changed += OnChanged;
        StepEnd end = await RunAsync(ProjectStep.OpenCase, next, project => project.OpenCaseAsync(path), () => Take(next));
        if (end != StepEnd.Done) next.Changed -= OnChanged;
        return end;
    }

    // Begins an empty project. What the one from before still gives does not count. A save is not a step to leave.
    public void StartOver() {
        if (IsSaving) return;
        Drop();
        ProjectSession next = Tools.NewProject();
        next.Changed += OnChanged;
        Take(next);
        (_running, Result, Refusal) = (next, null, null);
        Changed?.Invoke();
    }

    // The reviewed case that can be saved, or nothing.
    public CaseDraft? ReviewCase(string expected) {
        ProjectProblem? problem = Session.ReviewCase(expected);
        End(ProjectStep.ReviewCase, problem);
        return problem is null ? State.ToSave : null;
    }

    public void UseOtherProfile() => End(ProjectStep.ChangeProfile, Session.UseOtherProfile());

    public void RestoreProfile() => End(ProjectStep.ChangeProfile, Session.RestoreProfile());

    // What the step gives after this does not count, so the person hears of the stop at once.
    public void Stop() {
        if (!CanStop) return;
        Drop();
        End(_step, ProjectProblem.Stopped, byReader: _byReader);
    }

    // Something of the window itself did not work. The person finds it where they find a refusal.
    public void Tell(ProjectMessage message) {
        (Result, Refusal) = (null, message);
        Changed?.Invoke();
        Say(message);
    }

    // The window is gone. Nothing goes on, and nobody is told of it.
    public void Close() {
        Session.Changed -= OnChanged;
        _running.Changed -= OnChanged;
        Drop();
        Session.Stop();
    }

    private async Task<StepEnd> RunAsync(ProjectStep step, ProjectSession project, Func<ProjectSession, Task<ProjectProblem?>> begin, Action? done = null,
        bool isWslFile = false, bool byReader = false) {
        if (IsRunning) return StepEnd.Dropped;
        object run = new();
        (_run, _step, _byReader, _running, _isStartSaid, Result, Refusal) = (run, step, byReader, project, false, null, null);
        ProjectProblem? problem = await begin(project);
        if (_run != run) return StepEnd.Dropped;
        _run = null;
        if (problem is null) done?.Invoke();
        End(step, problem, isWslFile, byReader);
        return problem is null ? StepEnd.Done : StepEnd.Refused;
    }

    private void Drop() {
        if (!IsRunning) return;
        _run = null;
        _running.Stop();
    }

    private void Take(ProjectSession next) {
        Session.Changed -= OnChanged;
        Session.Stop();
        (Session, Saved) = (next, null);
    }

    private void End(ProjectStep step, ProjectProblem? problem, bool isWslFile = false, bool byReader = false) {
        Refusal = problem is { } reason ? ProjectWords.Explain(reason, step, State, _culture, isWslFile, byReader) : null;
        Result = problem is null ? ResultOf(step) : null;
        Changed?.Invoke();
        if ((Refusal ?? Result) is { } end) Say(end);
    }

    // What a step brought. A review speaks with its own decision, and a changed profile is in the window at once.
    private ProjectMessage? ResultOf(ProjectStep step) => step switch {
        ProjectStep.ChooseFile when State.Source is { } file => Brought("The file is ready", $"{file.Name}, {(file.Lines.Length == 1 ? "1 line" : $"{Number(file.Lines.Length)} lines")}."),
        ProjectStep.CheckServer when State.Server is { } server => Brought("The server is ready", $"{server.Model} on port {server.Port}."),
        ProjectStep.Send when State.Answer is { } answer => Brought("The answer is ready", LinesOf(answer)),
        ProjectStep.SendOther when State.OtherAnswer is { } answer => Brought("The answer is ready", LinesOf(answer)),
        ProjectStep.SaveCase => Brought("The case is saved", ""),
        ProjectStep.OpenCase => Brought("The case is open", ""),
        _ => null
    };

    private static ProjectMessage Brought(string title, string detail) => new(title, detail, ProjectNext.None);

    private string LinesOf(ProjectAnswer answer) => answer.FirstLine == answer.LastLine
        ? $"It names line {Number(answer.FirstLine)}." : $"It names lines {Number(answer.FirstLine)} to {Number(answer.LastLine)}.";

    private string Number(int value) => value.ToString("N0", _culture);

    private void Say(ProjectMessage message) => Said?.Invoke(message.Detail.Length == 0 ? message.Title + "." : message.Sentence);

    // Between the last state of a step and its end there is nothing to show.
    private void OnChanged(object? sender, EventArgs e) {
        if (IsRunning && _running.State.Work == ProjectWork.None) return;
        Changed?.Invoke();
        if (_isStartSaid || Progress is not { } progress) return;
        _isStartSaid = true;
        Said?.Invoke(progress.Title + ".");
    }
}
