using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// What one yes for the small reader in WSL allows, and when it ends. A file that came this way stays with the reader, and each doubt ends it.
public class WslSessionTests {
    private const string Linux = "/shop/Notes.md", Windows = @"C:\Shop\Notes.md", CasePath = @"C:\Shop\Later.forgecase", Text = "One\nTwo\nThree\n";
    private const string First = "Ubuntu /shop/Notes.md", Again = First + " again";
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private readonly PretendFiles _windows = new();
    private readonly PretendReader _reader = new();
    private readonly PretendLlama _llama = new() { Reply = PretendLlama.Cited("Two.", 2, 2) };
    private readonly PretendText _notes;
    private readonly ProjectFiles _files;
    private readonly ProjectSession _session;

    public WslSessionTests() {
        _windows.Add(ProjectFiles.Source("Ubuntu", Linux), Text);
        _windows.Add(ProjectFiles.Source(Windows), Text);
        _notes = _reader.Put("Ubuntu", Linux, Text);
        _files = _reader.With(_windows);
        _session = NewSession(Long);
    }

    [Theory]
    [InlineData("Ubuntu", "/home/me/My notes/Notes 1.md", "Ubuntu", "/home/me/My notes/Notes 1.md")]
    [InlineData(null, @"\\wsl.localhost\Ubuntu-24.04\shop\Notes.md", "Ubuntu-24.04", Linux)]
    [InlineData(null, @"\\WSL$\Ubuntu\shop\Notes.md", "Ubuntu", Linux)]
    public void Read_ShowsItsPlaceAndStartsNothing(string? distribution, string path, string shownDistribution, string shownPath) {
        Assert.Null(_session.ReviewWslRead(distribution, path));
        WslRead? read = _session.State.ToRead;
        Assert.NotNull(read);
        Assert.Equal((shownDistribution, shownPath), (read.Distribution, read.Path));
        Assert.Equal((0, 0), (_reader.Calls.Count, _windows.Steps.Count));
    }

    [Theory]
    [InlineData(null, Windows, ProjectProblem.DistributionNotNamed)]
    [InlineData("", Linux, ProjectProblem.DistributionNotNamed)]
    [InlineData("-d", Linux, ProjectProblem.DistributionNotNamed)]
    [InlineData("Ubuntu 24", Linux, ProjectProblem.DistributionNotNamed)]
    [InlineData(null, @"\\wsl$\-d\shop\Notes.md", ProjectProblem.DistributionNotNamed)]
    [InlineData("Ubuntu", "shop/Notes.md", ProjectProblem.PathNotFull)]
    [InlineData("Ubuntu", "/shop/../Notes.md", ProjectProblem.PathNotExact)]
    [InlineData("Ubuntu", "/shop/Notes.exe", ProjectProblem.FileTypeNotAllowed)]
    [InlineData(null, @"\\server\share\Notes.md", ProjectProblem.PathNotLocal)]
    public void Read_NeedsAnExactPlaceInWsl(string? distribution, string path, ProjectProblem problem) {
        Assert.Equal(problem, _session.ReviewWslRead(distribution, path));
        Assert.Null(_session.State.ToRead);
        Assert.Empty(_reader.Calls);
    }

    [Fact]
    public async Task Yes_CountsOneTimeAndOnlyForWhatIsShown() {
        WslRead old = Ask(), shown = Ask();
        Assert.Equal(ProjectProblem.NotReviewed, await _session.ReadWithWslAsync(old));
        Assert.Equal(ProjectProblem.NotReviewed, await _session.ReadWithWslAsync(shown));
        Assert.Equal(ProjectProblem.NotReviewed, await _session.ReadWithWslAsync(null));
        Assert.Empty(_reader.Calls);
        shown = Ask();
        Assert.Null(await _session.ReadWithWslAsync(shown));
        Assert.Equal(ProjectProblem.NotReviewed, await _session.ReadWithWslAsync(shown));
        Assert.Equal(new[] { First }, _reader.Calls);
        Assert.True(IsFromReader);
    }

    [Theory]
    [InlineData("question")]
    [InlineData("port")]
    [InlineData("profile")]
    [InlineData("no file")]
    [InlineData("file")]
    [InlineData("server")]
    [InlineData("review")]
    [InlineData("case")]
    [InlineData("stop")]
    public async Task Yes_EndsWithEachOtherStep(string step) {
        WslRead read = Ask();
        if (step == "question") _session.SetQuestion("What is second?");
        else if (step == "port") _session.SetPort(9001);
        else if (step == "profile") _session.ChooseProfile(AnswerProfile.Explain);
        else if (step == "no file") _session.ClearSource();
        else if (step == "file") await _session.ChooseFileAsync(Windows);
        else if (step == "server") await _session.CheckServerAsync();
        else if (step == "review") await _session.ReviewAsync();
        else if (step == "case") await _session.OpenCaseAsync(CasePath);
        else _session.Stop();
        Assert.Null(_session.State.ToRead);
        Assert.Equal(ProjectProblem.NotReviewed, await _session.ReadWithWslAsync(read));
        Assert.Empty(_reader.Calls);
    }

    [Fact]
    public async Task Read_RunsAlone() {
        using Gate go = new();
        _notes.Started = go.Hold;
        WslRead read = Ask();
        Task<ProjectProblem?> run = _session.ReadWithWslAsync(read);
        Assert.Equal(ProjectWork.ReadingInWsl, _session.State.Work);
        Assert.Null(_session.State.ToRead);
        Assert.Equal(ProjectProblem.Busy, _session.ReviewWslRead("Ubuntu", Linux));
        Assert.Equal(ProjectProblem.Busy, await _session.ReadWithWslAsync(read));
        Assert.Equal(ProjectProblem.Busy, await _session.ChooseFileAsync(Windows));
        go.Open();
        Assert.Null(await run);
        Assert.Equal((ProjectWork.None, true, 1), (_session.State.Work, IsFromReader, _reader.Calls.Count));
    }

    // Call 2 is the review, 3 and 4 come before the question goes out, and 5 comes after the reply.
    [Theory]
    [InlineData(2, "content", ProjectProblem.SourceChanged, 0)]
    [InlineData(2, "number", ProjectProblem.SourceChanged, 0)]
    [InlineData(2, "file", ProjectProblem.WslFileNotVerified, 0)]
    [InlineData(2, "reader", ProjectProblem.WslReaderNotReady, 0)]
    [InlineData(3, "owner", ProjectProblem.SourceChanged, 0)]
    [InlineData(3, "size", ProjectProblem.SourceChanged, 0)]
    [InlineData(4, "content", ProjectProblem.SourceChanged, 0)]
    [InlineData(4, "device", ProjectProblem.SourceChanged, 0)]
    [InlineData(4, "reader", ProjectProblem.WslReaderNotReady, 0)]
    [InlineData(5, "content", ProjectProblem.SourceChanged, 1)]
    [InlineData(5, "mount", ProjectProblem.SourceChanged, 1)]
    [InlineData(5, "file", ProjectProblem.WslFileNotVerified, 1)]
    public async Task File_ThatFailsALaterCheckIsChosenNoMore(int call, string change, ProjectProblem problem, int sends) {
        _notes.Started = _ => {
            if (_reader.Calls.Count == call) Change(change);
            return Task.CompletedTask;
        };
        Assert.Null(await _session.ReadWithWslAsync(Ask()));
        Assert.Equal(problem, await Answer(_session));
        Assert.Equal((call, sends), (_reader.Calls.Count, _llama.Sends));
        Assert.Null(_session.State.Source);
        Assert.Null(_session.State.ToSend);
        Assert.Null(_session.State.Answer);
        Assert.Equal("What is second?", _session.State.Question);
    }

    // The stop ends the reader in WSL too. The file must then be chosen again with a fresh yes.
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(4, 0)]
    [InlineData(5, 1)]
    public async Task Stop_EndsTheReaderAndTheFile(int call, int sends) {
        using Gate go = new();
        _notes.Started = cancel => _reader.Calls.Count == call ? go.Hold(cancel) : Task.CompletedTask;
        Task<ProjectProblem?> run = ReadAndAnswer();
        CancellationToken seen = await go.Reached(run);
        _session.Stop();
        Assert.Equal(ProjectProblem.Stopped, await run);
        Assert.Equal((true, sends), (seen.IsCancellationRequested, _llama.Sends));
        Assert.Null(_session.State.Source);
        _notes.Started = null;
        Assert.Null(await ReadSoon());
    }

    // Without a running step there is only a yes to take back. The chosen file stays, as after Cancel in a question of the window.
    [Fact]
    public async Task Stop_WithoutAStepKeepsTheFile() {
        Assert.Null(await _session.ReadWithWslAsync(Ask()));
        Ask();
        _session.Stop();
        Assert.True(IsFromReader);
        Assert.Null(await Answer(_session));
        Assert.Equal(5, _reader.Calls.Count);
    }

    [Fact]
    public async Task Reader_ThatGivesNothingInTimeIsEnded() {
        ProjectSession session = NewSession(TimeSpan.FromMilliseconds(50));
        using Gate go = new();
        _notes.Started = go.Hold;
        Assert.Equal(ProjectProblem.FileTooSlow, await session.ReadWithWslAsync(Ask(session)));
        Assert.True((await go.Reached()).IsCancellationRequested);
        Assert.Null(session.State.Source);
    }

    // A call of Linux can hang, and then the reader ends late. Until then its distribution takes no other read, also not through Windows.
    [Fact]
    public async Task Reader_ThatEndsLateKeepsItsDistribution() {
        ProjectSession session = NewSession(TimeSpan.FromMilliseconds(50));
        using Gate go = new();
        _notes.Started = _ => go.Hold(CancellationToken.None);
        Assert.Equal(ProjectProblem.FileTooSlow, await session.ReadWithWslAsync(Ask(session)));
        Assert.Equal(ProjectProblem.EarlierReadRuns, await _session.ReadWithWslAsync(Ask()));
        Assert.Equal(ProjectProblem.EarlierReadRuns, await _session.ChooseWslFileAsync("ubuntu", Linux));
        Assert.Null(await _session.ChooseFileAsync(Windows));
        go.Open();
        Assert.Null(await ReadSoon());
    }

    [Fact]
    public async Task Readers_ShareTheLimitOfAllReads() {
        using Gate go = new();
        List<Task<ProjectProblem?>> runs = new();
        foreach (string name in new[] { "One", "Two", "Three", "Four" }) {
            _reader.Put(name, Linux, Text).Started = go.Hold;
            ProjectSession session = NewSession(Long);
            runs.Add(session.ReadWithWslAsync(Ask(session, name)));
        }
        Assert.Equal(ProjectProblem.EarlierReadRuns, await _session.ChooseFileAsync(Windows));
        Assert.Equal(ProjectProblem.EarlierReadRuns, await _session.ReadWithWslAsync(Ask()));
        go.Open();
        Assert.All(await Task.WhenAll(runs), problem => Assert.Null(problem));
    }

    // Windows verifies the same file with the same content too. It is another choice all the same, and no step changes the way by itself.
    [Fact]
    public async Task File_NeverChangesItsWay() {
        Assert.Null(await ReadAndAnswer());
        Assert.Equal((5, 0), (_reader.Calls.Count, _windows.Steps.Count));
        ReviewCase(_session);
        Assert.Null(await _session.ChooseWslFileAsync("Ubuntu", Linux));
        Assert.False(IsFromReader);
        Assert.Equal(ProjectProblem.SourceChanged, await _session.ReviewOtherProfileAsync());
        Assert.Equal(5, _reader.Calls.Count);
    }

    [Fact]
    public async Task OtherProfile_ChecksTheFileTheSameWay() {
        Assert.Null(await ReadAndAnswer());
        ReviewCase(_session);
        Assert.Null(await _session.ReviewOtherProfileAsync());
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        Assert.Equal("Two.", _session.State.OtherAnswer?.Text);
        Assert.Equal(Enumerable.Repeat(Again, 8).Prepend(First), _reader.Calls);
        Assert.Equal((2, 0), (_llama.Sends, _windows.Steps.Count));
    }

    // What goes to the model and what a case holds is the same for both ways. So neither has a word of the reader or of its numbers.
    [Fact]
    public async Task Texts_SayNothingOfTheReader() {
        (string Prompt, string Case) windows = await Texts(session => session.ChooseWslFileAsync("Ubuntu", Linux));
        (string Prompt, string Case) reader = await Texts(session => session.ReadWithWslAsync(Ask(session)));
        Assert.Equal(windows, reader);
    }

    // An opened case brings no yes back and reads no source. The same file after a fresh yes has the content of the case.
    [Fact]
    public async Task Case_NeedsAFreshYes() {
        Assert.Null(await ReadAndAnswer());
        ReviewCase(_session);
        Assert.Null(await _session.SaveCaseAsync(_session.State.ToSave, CasePath));
        WslRead old = Ask();
        Assert.Null(await _session.OpenCaseAsync(CasePath));
        Assert.Null(_session.State.Source);
        Assert.Equal(ProjectProblem.NotReviewed, await _session.ReadWithWslAsync(old));
        Assert.Equal(5, _reader.Calls.Count);
        Assert.Null(await _session.ReadWithWslAsync(Ask()));
        Assert.Equal(CaseSourceState.SameContent, _session.State.CaseSource);
        Assert.Equal(First, _reader.Calls[^1]);
    }

    [Theory]
    [InlineData("windows")]
    [InlineData("wsl")]
    public async Task File_FromTheReaderEndsWithTheNextChoice(string way) {
        Assert.Null(await _session.ReadWithWslAsync(Ask()));
        _notes.Code = 2;
        Assert.NotNull(way == "wsl" ? await _session.ReadWithWslAsync(Ask()) : await _session.ChooseFileAsync(@"C:\Shop\Missing.md"));
        Assert.Null(_session.State.Source);
    }

    // The question of the window leaves the file from before alone. The yes ends it, so a reader that gives none cannot bring it back.
    [Fact]
    public async Task File_FromBeforeEndsWithTheYes() {
        Assert.Null(await _session.ChooseFileAsync(Windows));
        SourceSnapshot? before = _session.State.Source;
        Assert.NotNull(before);
        _notes.Code = 2;
        WslRead read = Ask();
        Assert.Same(before, _session.State.Source);
        Assert.Equal(ProjectProblem.WslFileNotVerified, await _session.ReadWithWslAsync(read));
        Assert.Null(_session.State.Source);
    }

    [Theory]
    [InlineData("", ProjectProblem.FileEmpty)]
    [InlineData("One\0", ProjectProblem.NotText)]
    [InlineData("400 lines", null)]
    [InlineData("401 lines", ProjectProblem.TooManyLines)]
    [InlineData("no UTF-8", ProjectProblem.NotUtf8)]
    public async Task File_FromTheReaderHasTheSameLimits(string text, ProjectProblem? problem) {
        _notes.Bytes = text switch {
            "400 lines" => Bytes(string.Concat(Enumerable.Repeat("a\n", 400))),
            "401 lines" => Bytes(string.Concat(Enumerable.Repeat("a\n", 401))),
            "no UTF-8" => [0x4F, 0xFF, 0x6B],
            _ => Bytes(text)
        };
        Assert.Equal(problem, await _session.ReadWithWslAsync(Ask()));
        Assert.Equal(problem is null, IsFromReader);
    }

    [Fact]
    public async Task Session_WithoutAReaderSaysSo() {
        ProjectSession session = new(new ProjectFiles(_windows), new ModelServer(_llama.Connect, Long, Long), Long);
        Assert.Equal(ProjectProblem.WslReaderNotReady, await session.ReadWithWslAsync(Ask(session)));
        Assert.Null(session.State.Source);
    }

    private bool IsFromReader => _session.State.Source is { IsFromWslReader: true };

    private static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private ProjectSession NewSession(TimeSpan fileTime) => new(_files, new ModelServer(_llama.Connect, Long, Long), fileTime);

    private WslRead Ask() => Ask(_session);

    // What the window shows before the yes.
    private static WslRead Ask(ProjectSession session, string distribution = "Ubuntu") {
        Assert.Null(session.ReviewWslRead(distribution, Linux));
        WslRead? read = session.State.ToRead;
        Assert.NotNull(read);
        return read;
    }

    // The way from a chosen file to the answer, or the first problem on it.
    private static async Task<ProjectProblem?> Answer(ProjectSession session) {
        session.SetQuestion("What is second?");
        return await session.CheckServerAsync() ?? await session.ReviewAsync() ?? await session.SendAsync(session.State.ToSend);
    }

    private async Task<ProjectProblem?> ReadAndAnswer() => await _session.ReadWithWslAsync(Ask()) ?? await Answer(_session);

    private static void ReviewCase(ProjectSession session) {
        ProjectAnswer? answer = session.State.Answer;
        Assert.NotNull(answer);
        session.ShowPassage(answer);
        Assert.Null(session.ReviewCase("Two."));
    }

    private async Task<(string Prompt, string Case)> Texts(Func<ProjectSession, Task<ProjectProblem?>> choose) {
        ProjectSession session = NewSession(Long);
        Assert.Null(await choose(session));
        Assert.Null(await Answer(session));
        ReviewCase(session);
        return (_llama.Prompts[^1], session.State.ToSave?.Text ?? "no case");
    }

    // A reader that was ended needs a moment to leave its distribution.
    private async Task<ProjectProblem?> ReadSoon() {
        for (int i = 0; ; i++) {
            ProjectProblem? problem = await _session.ReadWithWslAsync(Ask());
            if (problem != ProjectProblem.EarlierReadRuns || i == 500) return problem;
            await Task.Delay(10);
        }
    }

    private void Change(string what) {
        if (what == "content") _notes.Bytes = Bytes("One\nToo\nThree\n");
        else if (what == "number") _notes.Identity = _notes.Identity with { Number = 4712 };
        else if (what == "owner") _notes.Identity = _notes.Identity with { Owner = 1001 };
        else if (what == "device") _notes.Identity = _notes.Identity with { Device = 2081 };
        else if (what == "mount") _notes.Identity = _notes.Identity with { Mount = 28 };
        else if (what == "file") _notes.Code = 2;
        else if (what == "size") _notes.Code = 4;
        else if (what == "reader") _notes.Code = 5;
    }

    // Holds the reader of a test at one place. Each wait for it has an end, and when the test is over, also by a failure, the reader goes on.
    private sealed class Gate : IDisposable {
        private readonly TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<CancellationToken> _here = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // For the reader. It stays here until the test opens the gate or Forge ends the read.
        public Task Hold(CancellationToken cancel) {
            _here.TrySetResult(cancel);
            return _go.Task.WaitAsync(cancel);
        }

        // For the test. It gets what Forge ends the reader with. A run that ends before the reader is here fails the test with its own error.
        public async Task<CancellationToken> Reached(Task? run = null) {
            Task late = Task.Delay(TimeSpan.FromSeconds(10));
            if (await Task.WhenAny(_here.Task, run ?? late, late) == run && run is not null) await run;
            Assert.True(_here.Task.IsCompleted, "The reader did not start.");
            return await _here.Task;
        }

        public void Open() => _go.TrySetResult();

        public void Dispose() => Open();
    }
}
