using System;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Forge.Core.ReaderMessages;

[assembly: InternalsVisibleTo("Forge.Core.Tests")]

namespace Forge.Core;

/// <summary>
/// One local project: a file, a question, a server on this computer, and what came of them. It starts idle. It reads a file or asks the
/// server only in a step that the person starts, and one such step runs at a time. A step gives null when it is done, or the reason why it
/// is not. Every step ends the permission for a send that was open before it. All calls come from the thread of the window.
/// </summary>
public sealed class ProjectSession {
    private readonly ProjectFiles _files;
    private readonly IModelServer _server;
    private readonly TimeSpan _fileTime;

    // All sessions of the program read through this one. So the limit for reads that stay behind is one of the program.
    private static readonly ProjectFiles Computer = new(new NativeFiles(), new WslFiles(WslProgram.RunAsync));

    // The step that runs now. The result of a step counts only while it is still this one.
    private CancellationTokenSource? _work;

    // The text of the send that runs now is out. Until then a change of the question takes it back.
    private bool _isOut;

    internal ProjectSession(ProjectFiles files, IModelServer server, TimeSpan fileTime) => (_files, _server, _fileTime) = (files, server, fileTime);

    /// <summary>A session with the files and the servers of this computer.</summary>
    public static ProjectSession Create() => new(Computer, Over(LoopbackConnection.Open), ProjectLimits.FileTime);

    /// <summary>A session with another way to a server. It gets the port and gives what carries the requests. The files are the ones of this computer too.</summary>
    public static ProjectSession Create(Func<int, HttpMessageHandler> connect) => new(Computer, Over(connect), ProjectLimits.FileTime);

    /// <summary>Tells that State is new. It comes on the thread that made the call.</summary>
    public event EventHandler? Changed;

    public ProjectState State { get; private set; } = new();

    /// <summary>Reads one text file of Windows, or of WSL with the path that Windows gives it.</summary>
    public Task<ProjectProblem?> ChooseFileAsync(string path) => ChooseAsync(() => ProjectFiles.Source(path));

    /// <summary>Reads one text file of a WSL distribution. Windows can start the distribution for that.</summary>
    public Task<ProjectProblem?> ChooseWslFileAsync(string distribution, string path) => ChooseAsync(() => ProjectFiles.Source(distribution, path));

    /// <summary>Shows the one file that the small reader of Forge would read in its WSL distribution. It starts nothing and asks nobody.</summary>
    public ProjectProblem? ReviewWslRead(string? distribution, string path) => Run(state => {
        FileReference file = distribution is null ? ProjectFiles.Source(path) : ProjectFiles.Source(distribution, path);
        // A name like an option would change what starts.
        if (file.Distribution is not { } name || name[0] == '-') throw new ProjectRefusal(ProjectProblem.DistributionNotNamed);
        return state with { ToRead = new WslRead(name, file) };
    });

    /// <summary>
    /// Reads one time the file that ReviewWslRead shows, with the small reader of Forge in WSL. The distribution can start for that. Each later
    /// check of this file goes the same way. Without the read that the state shows now, nothing starts.
    /// </summary>
    public Task<ProjectProblem?> ReadWithWslAsync(WslRead? read) {
        WslRead? shown = State.ToRead;
        return RunAsync(ProjectWork.ReadingInWsl, async cancel => {
            if (read is null || read != shown) throw new ProjectRefusal(ProjectProblem.NotReviewed);
            // The yes is for another file, so the one from before ends here.
            Show(State with { Source = null });
            SourceSnapshot source = await ReadInWslAsync(read.File, null, cancel);
            return state => state with { Source = source };
        });
    }

    /// <summary>Takes back the chosen file and ends the permission for a send. It opens no file and asks nobody.</summary>
    public ProjectProblem? ClearSource() => Run(state => state with { Source = null });

    /// <summary>Takes the question. It ends a review, and a send whose text is not out yet. A text that is out keeps its answer.</summary>
    public void SetQuestion(string question) {
        if (State.Work == ProjectWork.Reviewing || State.Work == ProjectWork.Sending && !_isOut) End();
        Show(State with { Question = question, ToRead = null, ToSend = null });
    }

    /// <summary>Takes the port of the server. What a port said before counts no more, also when the new number is no port.</summary>
    public ProjectProblem? SetPort(int port) {
        if (State.Work is ProjectWork.Checking or ProjectWork.Reviewing or ProjectWork.Sending) End();
        Show(State with { Port = port, Server = null, ToRead = null, ToSend = null });
        return IsPort(port) ? null : ProjectProblem.PortOutside;
    }

    /// <summary>Takes the profile for the next question.</summary>
    public ProjectProblem? ChooseProfile(AnswerProfile profile) => Run(state => state with { Profile = profile, ProfileBefore = null });

    /// <summary>Asks the server on the port which program and which model it is. It gets no word of the project.</summary>
    public Task<ProjectProblem?> CheckServerAsync() => RunAsync(ProjectWork.Checking, async cancel => {
        if (!IsPort(State.Port)) throw new ProjectRefusal(ProjectProblem.PortOutside);
        ServerFacts server = await _server.CheckAsync(State.Port, cancel);
        return state => state with { Server = server };
    });

    /// <summary>Shows what a send of the question would give to the model. It asks nobody.</summary>
    public Task<ProjectProblem?> ReviewAsync() => RunAsync(ProjectWork.Reviewing, async cancel => {
        SourceSnapshot source = State.Source ?? throw new ProjectRefusal(ProjectProblem.NoSource);
        string question = ProjectText.Take(State.Question, ProjectLimits.QuestionCharacters, ProjectProblem.NoQuestion, ProjectProblem.QuestionTooLong);
        return await ReviewAsync(source, question, State.Profile, isSecond: false, cancel);
    });

    /// <summary>
    /// Shows what a send of the answered question with the other profile would give to the model. The file and the server must be the ones
    /// of the answer, and the person must have reviewed a case for it. Another file or server that the person chose stays for a new question.
    /// </summary>
    public async Task<ProjectProblem?> ReviewOtherProfileAsync() {
        // This is no refusal inside the step, because after one the session forgets the choice.
        ProjectProblem? another = null;
        ProjectProblem? problem = await RunAsync(ProjectWork.Reviewing, async cancel => {
            ProjectAnswer first = State.Answer ?? throw new ProjectRefusal(ProjectProblem.NoAnswer);
            if (!State.CaseReviewed) throw new ProjectRefusal(ProjectProblem.CaseNotReviewed);
            SourceSnapshot source = State.Source ?? throw new ProjectRefusal(ProjectProblem.NoSource);
            if (!source.IsSame(first.Source)) another = ProjectProblem.SourceChanged;
            else if (State.Server is { } server && !server.IsSame(first.Server)) another = ProjectProblem.ServerChanged;
            if (another is not null) return state => state;
            return await ReviewAsync(source, first.Question, ProjectState.Other(first.Profile), isSecond: true, cancel);
        });
        return problem ?? another;
    }

    /// <summary>
    /// Sends one time what the review shows. The file and the server are checked right before it, the file once more as the last thing, and
    /// both again after it. Without the review that the state shows now, nothing goes out.
    /// </summary>
    public Task<ProjectProblem?> SendAsync(SendReview? review) {
        SendReview? shown = State.ToSend;
        return RunAsync(ProjectWork.Sending, async cancel => {
            if (review is null || review != shown) throw new ProjectRefusal(ProjectProblem.NotReviewed);
            await CheckSourceAsync(review.Source, cancel);
            ModelReply reply = await _server.AskAsync(review.Server, review.Body, stop => CheckSourceAsync(review.Source, stop), cancel, () => _isOut = true);
            await CheckSourceAsync(review.Source, cancel);
            if (reply.FirstLine < 1 || reply.LastLine < reply.FirstLine || reply.LastLine > review.LineCount) throw new ProjectRefusal(ProjectProblem.CitationOutside);
            ProjectAnswer answer = new(reply, review);
            return state => review.IsSecond
                ? state with { OtherAnswer = answer }
                : state with { Answer = answer, OtherAnswer = null, PassageSeen = false, ToSave = null, CaseReviewed = false };
        });
    }

    /// <summary>Ends the step that runs, and the permission for a send. A late result counts for nothing. A save always runs to its end.</summary>
    public void Stop() {
        if (State.Work == ProjectWork.Saving) return;
        // A stop in the middle of a check also takes back the yes for the reader in WSL.
        bool takesBack = State is { Source.IsFromWslReader: true, Work: ProjectWork.Reviewing or ProjectWork.Sending };
        End();
        Show(State with { Source = takesBack ? null : State.Source, ToRead = null, ToSend = null });
    }

    /// <summary>Gives the lines that an answer names, from the text that was sent. It opens no file.</summary>
    public Passage ShowPassage(ProjectAnswer answer) {
        if (answer == State.Answer) Show(State with { PassageSeen = true });
        return answer.Source.PassageOf(answer.FirstLine, answer.LastLine);
    }

    /// <summary>Takes the answer that the person expects, and shows the case that a save would write.</summary>
    public ProjectProblem? ReviewCase(string expectedAnswer) => Run(state => {
        ProjectAnswer answer = state.Answer ?? throw new ProjectRefusal(ProjectProblem.NoAnswer);
        if (!state.PassageSeen) throw new ProjectRefusal(ProjectProblem.PassageNotSeen);
        string expected = ProjectText.Take(expectedAnswer, ProjectLimits.ExpectedAnswerCharacters, ProjectProblem.NoExpectedAnswer, ProjectProblem.ExpectedAnswerTooLong);
        ProjectCase reviewed = new(answer.Source.Reference, answer.Source.Sha256, answer.Question, expected, answer.FirstLine, answer.LastLine, answer.Profile);
        return state with { ToSave = new CaseDraft(reviewed), CaseReviewed = true };
    });

    /// <summary>Writes the case that the state shows to a new file. It never changes a file that is there.</summary>
    public Task<ProjectProblem?> SaveCaseAsync(CaseDraft? draft, string path) => RunAsync(ProjectWork.Saving, async _ => {
        if (draft is null || draft != State.ToSave) throw new ProjectRefusal(ProjectProblem.CaseNotReviewed);
        FileReference place = ProjectFiles.Case(path);
        await Task.Run(() => _files.SaveCase(place, draft.Text), CancellationToken.None);
        return state => state with { ToSave = null };
    });

    /// <summary>Reads one case file and starts again with its facts. It reads no other file, and the person must choose the source again.</summary>
    public Task<ProjectProblem?> OpenCaseAsync(string path) => RunAsync(ProjectWork.Opening, async cancel => {
        ProjectCase opened = await InTimeAsync(_files.ReadCaseAsync(ProjectFiles.Case(path)), cancel);
        return state => new ProjectState { Case = opened, Question = opened.Question, Profile = opened.Profile, Port = state.Port };
    });

    /// <summary>Makes the profile of the second answer the active one. It asks nobody.</summary>
    public ProjectProblem? UseOtherProfile() => Run(state => state is { Answer: { } first, OtherAnswer: { } second }
        ? state with { Profile = second.Profile, ProfileBefore = first.Profile }
        : throw new ProjectRefusal(ProjectProblem.NoOtherAnswer));

    /// <summary>Brings back the profile from before. It asks nobody.</summary>
    public ProjectProblem? RestoreProfile() => Run(state => state.ProfileBefore is { } before
        ? state with { Profile = before, ProfileBefore = null }
        : throw new ProjectRefusal(ProjectProblem.NoOtherProfile));

    private Task<ProjectProblem?> ChooseAsync(Func<FileReference> name) => RunAsync(ProjectWork.Choosing, async cancel => {
        // The yes for the reader in WSL was for one file. It ends with the next choice, also when that one fails.
        if (State.Source is { IsFromWslReader: true }) Show(State with { Source = null });
        SourceSnapshot source = await InTimeAsync(_files.ReadSourceAsync(name()), cancel);
        return state => state with { Source = source };
    });

    private async Task<Func<ProjectState, ProjectState>> ReviewAsync(SourceSnapshot source, string question, AnswerProfile profile, bool isSecond, CancellationToken cancel) {
        ServerFacts server = State.Server ?? throw new ProjectRefusal(ProjectProblem.NoServer);
        await CheckSourceAsync(source, cancel);
        SendReview review = new(source, server, question, profile, isSecond);
        return state => state with { ToSend = review };
    }

    // The file must still be the same one with the same content. A file that is gone or no plain text any more has changed too. When Windows
    // only cannot tell it now, the person can try again. A file from the reader in WSL goes that way again and never another one, and it needs
    // a new yes after each check that fails.
    private async Task CheckSourceAsync(SourceSnapshot source, CancellationToken cancel) {
        ProjectProblem problem = ProjectProblem.SourceChanged;
        try {
            SourceSnapshot current = source.InWsl is { } known
                ? await ReadInWslAsync(source.Reference, known, cancel)
                : await InTimeAsync(_files.ReadSourceAsync(source.Reference), cancel);
            if (current.IsSame(source)) return;
        } catch (ProjectRefusal refusal) {
            if (refusal.Problem is ProjectProblem.FileInUse or ProjectProblem.FileNotAllowed or ProjectProblem.FileNotVerified or ProjectProblem.FileNotOnComputer
                or ProjectProblem.FileTooSlow or ProjectProblem.EarlierReadRuns or ProjectProblem.DistributionNotFound
                or ProjectProblem.WslFileNotVerified or ProjectProblem.WslReaderNotReady) problem = refusal.Problem;
        }
        throw new ProjectRefusal(problem) { EndsSource = source.IsFromWslReader };
    }

    // The reader hears when its step ends or its time is over, so that it does not go on for nobody.
    private async Task<SourceSnapshot> ReadInWslAsync(FileReference file, FileIdentity? known, CancellationToken cancel) {
        using CancellationTokenSource own = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try {
            return await InTimeAsync(_files.ReadWslSourceAsync(file, known, own.Token), cancel);
        } finally {
            own.Cancel();
        }
    }

    // A file that does not answer in time ends the step, and what it gives later is lost.
    private async Task<T> InTimeAsync<T>(Task<T> read, CancellationToken cancel) {
        try {
            return await read.WaitAsync(_fileTime, cancel);
        } catch (TimeoutException) {
            throw new ProjectRefusal(ProjectProblem.FileTooSlow);
        }
    }

    private static bool IsPort(int port) => port is >= 1 and <= 65535;

    private static ModelServer Over(Func<int, HttpMessageHandler> connect) => new(connect, ProjectLimits.ProbeTime, ProjectLimits.ReplyTime);

    // A step without a wait.
    private ProjectProblem? Run(Func<ProjectState, ProjectState> step) {
        if (_work is not null) return ProjectProblem.Busy;
        ProjectState next = State with { ToRead = null, ToSend = null };
        ProjectProblem? problem = null;
        try {
            next = step(next);
        } catch (ProjectRefusal refusal) {
            problem = refusal.Problem;
        }
        Show(next);
        return problem;
    }

    // A step that waits. It gives the change that its result makes, so that a change of the person in the meantime stays.
    private async Task<ProjectProblem?> RunAsync(ProjectWork work, Func<CancellationToken, Task<Func<ProjectState, ProjectState>>> step) {
        if (_work is not null) return ProjectProblem.Busy;
        using CancellationTokenSource own = new();
        _work = own;
        _isOut = false;
        Func<ProjectState, ProjectState> change = state => state;
        ProjectProblem? problem = null;
        try {
            Show(State with { Work = work, ToRead = null, ToSend = null });
            change = await step(own.Token);
        } catch (ProjectRefusal refusal) {
            problem = refusal.Problem;
            change = state => Without(state, refusal);
        } catch (OperationCanceledException) when (own.IsCancellationRequested) {
            // Only End cancels it, so the check below sees another step or none.
        } finally {
            if (_work == own) {
                _work = null;
                Show(change(State) with { Work = ProjectWork.None });
            } else {
                problem = ProjectProblem.Stopped;
            }
        }
        return problem;
    }

    // What the session must not go on with after a problem.
    private static ProjectState Without(ProjectState state, ProjectRefusal refusal) => refusal switch {
        { EndsSource: true } or { Problem: ProjectProblem.SourceChanged } => state with { Source = null },
        { Problem: >= ProjectProblem.ServerNotFound and <= ProjectProblem.ServerChanged } => state with { Server = null },
        _ => state
    };

    // First nothing runs any more, then the step hears of it. So its result cannot count, however late it comes.
    private void End() {
        CancellationTokenSource? work = _work;
        _work = null;
        State = State with { Work = ProjectWork.None };
        work?.Cancel();
    }

    private void Show(ProjectState state) {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
