using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// What ends and what stays when the person takes the file back, or chooses another file or server than the ones of the answer.
public class ProjectChoiceTests {
    private const string Asked = "What is first?", Text = "One\nTwo\nThree\n", CasePath = "C:\\Shop\\lamp.forgecase";
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private static readonly FileReference Notes = Linux("Ubuntu", "/shop/Notes.md"), Other = Linux("Ubuntu", "/shop/Other.md");
    private readonly PretendFiles _windows = new();
    private readonly PretendLlama _llama = new() { Reply = PretendLlama.Cited("One.", 1, 1) };
    private readonly ProjectSession _session;

    public ProjectChoiceTests() {
        _windows.Add(Notes, Text);
        _windows.Add(Other, "Four\nFive\n");
        _windows.AddFolders(FileReference.Read(CasePath, ".forgecase"));
        _session = new ProjectSession(new ProjectFiles(_windows), new ModelServer(_llama.Connect, Long, Long), Long);
    }

    [Fact]
    public async Task ClearSource_EndsTheReviewAndKeepsTheOtherChoices() {
        _session.ChooseProfile(AnswerProfile.Explain);
        await Ready();
        ProjectState before = _session.State;
        var contacts = Contacts();
        List<bool> told = new();
        _session.Changed += (_, _) => told.Add(_session.State is { Source: null, ToSend: null });
        Assert.Equal((null, null, null), (_session.ClearSource(), _session.State.Source, _session.State.ToSend));
        Assert.Contains(true, told);
        Assert.Same(before.Server, _session.State.Server);
        Assert.Equal((Asked, 8080, AnswerProfile.Explain, ProjectWork.None), (_session.State.Question, _session.State.Port, _session.State.Profile, _session.State.Work));
        Assert.Equal((ProjectProblem.NotReviewed, ProjectProblem.NoSource), (await _session.SendAsync(before.ToSend), await _session.ReviewAsync()));
        Assert.Equal(contacts, Contacts());
    }

    // The same question and the same file bring back no permission. Only a new review does.
    [Fact]
    public async Task ClearSource_NeedsANewReviewAlsoForTheSameFile() {
        await Ready();
        SendReview old = _session.State.ToSend!;
        Assert.Equal((null, null), (_session.ClearSource(), _session.State.Source));
        _session.SetQuestion(Asked);
        Assert.Equal((null, "Notes.md", null), (await Choose(Notes), _session.State.Source?.Name, _session.State.ToSend));
        Assert.Equal((ProjectProblem.NotReviewed, 0), (await _session.SendAsync(old), _llama.Sends));
        Assert.Null(await _session.ReviewAsync());
        Assert.NotSame(old, _session.State.ToSend);
        Assert.Equal((null, 1), (await _session.SendAsync(_session.State.ToSend), _llama.Sends));
    }

    // The answer, its lines and its case are facts from before. They need no file, also when the file on the disk is another one by now.
    [Fact]
    public async Task ClearSource_KeepsTheAnswersTheLinesAndTheCase() {
        await Reviewed();
        Assert.Null(await _session.ReviewOtherProfileAsync());
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        Assert.Null(_session.UseOtherProfile());
        _session.SetQuestion("What is second?");
        Assert.Null(await _session.ReviewOtherProfileAsync());
        ProjectState before = _session.State;
        string lines = Lines(before.Answer!);
        Put(_windows[Notes.OpenPath], "Another text\n");
        var contacts = Contacts();
        Assert.Equal((null, null, null), (_session.ClearSource(), _session.State.Source, _session.State.ToSend));
        KeepsTheFirstResult(before);
        Assert.Same(before.OtherAnswer, _session.State.OtherAnswer);
        Assert.Equal(("What is second?", AnswerProfile.Explain, AnswerProfile.Concise), (_session.State.Question, _session.State.Profile, _session.State.ProfileBefore));
        Assert.Equal(lines, Lines(_session.State.Answer!));
        Assert.Equal((ProjectProblem.NoSource, ProjectProblem.NotReviewed, null), (await _session.ReviewOtherProfileAsync(), await _session.SendAsync(before.ToSend), _session.State.ToSend));
        Assert.Equal(contacts, Contacts());
        Assert.Null(await _session.SaveCaseAsync(_session.State.ToSave, CasePath));
        Assert.Equal(before.ToSave!.Text, System.Text.Encoding.UTF8.GetString(_windows[FileReference.Read(CasePath, ".forgecase").OpenPath].Bytes));
    }

    [Fact]
    public async Task ClearSource_KeepsAnOpenedCaseAndForgetsWhatItsFileWas() {
        await Opened();
        Assert.Null(await Choose(Notes));
        ProjectCase opened = _session.State.Case!;
        Assert.Equal(CaseSourceState.SameContent, _session.State.CaseSource);
        Assert.Equal((null, null, CaseSourceState.NotChecked), (_session.ClearSource(), _session.State.Source, _session.State.CaseSource));
        Assert.Same(opened, _session.State.Case);
    }

    [Theory]
    [InlineData("choose")]
    [InlineData("check")]
    [InlineData("review")]
    [InlineData("send")]
    public async Task ClearSource_ChangesNothingWhileAStepRuns(string step) {
        await Ready();
        bool isFile = step is "choose" or "review";
        using Hang hang = new();
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously), go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (isFile) hang.Keep(_windows[Notes.OpenPath]);
        else _llama.BeforeAnswer = () => { asked.TrySetResult(); return go.Task; };
        Task<ProjectProblem?> run = step switch {
            "choose" => Choose(Notes),
            "check" => _session.CheckServerAsync(),
            "review" => _session.ReviewAsync(),
            _ => _session.SendAsync(_session.State.ToSend)
        };
        await (isFile ? hang.Here : asked.Task).WaitAsync(Long);
        ProjectState before = _session.State;
        ProjectProblem? problem = _session.ClearSource();
        ProjectState after = _session.State;
        hang.Dispose();
        go.SetResult();
        ProjectProblem? end = await run.WaitAsync(Long);
        Assert.Equal((ProjectProblem.Busy, null, "Notes.md"), (problem, end, _session.State.Source?.Name));
        Assert.Same(before, after);
    }

    [Fact]
    public async Task ClearSource_DoesNotTouchASave() {
        await Reviewed();
        ProjectProblem? problem = null;
        _windows.Made = _ => problem = _session.ClearSource();
        ProjectProblem? end = await _session.SaveCaseAsync(_session.State.ToSave, CasePath);
        Assert.Equal((ProjectProblem.Busy, null, "Notes.md"), (problem, end, _session.State.Source?.Name));
    }

    [Fact]
    public async Task ClearSource_CanRunAgain() {
        Assert.Equal((null, null, null), (_session.ClearSource(), _session.ClearSource(), _session.State.Source));
        Assert.Equal((0, 0, 0, 0), Contacts());
        await Ready();
        ServerFacts server = _session.State.Server!;
        var contacts = Contacts();
        Assert.Equal((null, null, null), (_session.ClearSource(), _session.ClearSource(), _session.State.Source));
        Assert.Same(server, _session.State.Server);
        Assert.Equal((Asked, contacts), (_session.State.Question, Contacts()));
    }

    // The comparison cannot use the new file. But the person chose it, and nothing says that it is stale. So it stays for another question.
    [Theory]
    [InlineData("another file")]
    [InlineData("a copy")]
    [InlineData("new text")]
    [InlineData("another file and model")]
    public async Task ReviewOther_KeepsANewFileThatItCannotUse(string kind) {
        await Reviewed();
        ProjectState first = _session.State;
        FileReference place = kind == "new text" ? Notes : Other;
        if (kind == "a copy") Put(_windows[Other.OpenPath], Text);
        if (kind == "new text") Put(_windows[Notes.OpenPath], "Four\nFive\n");
        Assert.Null(await Choose(place));
        if (kind == "another file and model") await CheckAnother("model");
        await RefusesTheOtherProfile(first, ProjectProblem.SourceChanged);
    }

    [Theory]
    [InlineData("port")]
    [InlineData("model")]
    [InlineData("build")]
    public async Task ReviewOther_KeepsANewServerThatItCannotUse(string kind) {
        await Reviewed();
        ProjectState first = _session.State;
        await CheckAnother(kind);
        await RefusesTheOtherProfile(first, ProjectProblem.ServerChanged);
    }

    // The new choice stays, but it gets no trust. A later change of it still ends it.
    [Fact]
    public async Task Review_ForgetsTheNewFileWhenItChangesLater() {
        await Reviewed();
        Assert.Null(await Choose(Other));
        Assert.Equal(ProjectProblem.SourceChanged, await _session.ReviewOtherProfileAsync());
        Put(_windows[Other.OpenPath], "Six\n");
        Assert.Equal((ProjectProblem.SourceChanged, null, null, 1), (await _session.ReviewAsync(), _session.State.Source, _session.State.ToSend, _llama.Sends));
    }

    [Fact]
    public async Task Send_ForgetsTheNewServerWhenItChangesLater() {
        await Reviewed();
        await CheckAnother("model");
        Assert.Equal(ProjectProblem.ServerChanged, await _session.ReviewOtherProfileAsync());
        Assert.Null(await _session.ReviewAsync());
        _llama.Model = "lamp-70b";
        Assert.Equal((ProjectProblem.ServerChanged, null, null, 1), (await _session.SendAsync(_session.State.ToSend), _session.State.Server, _session.State.ToSend, _llama.Sends));
    }

    // Here nobody chose anything new. The file or the server is no longer what the session knows, so that choice ends.
    [Theory]
    [InlineData("other bytes")]
    [InlineData("another object")]
    [InlineData("gone")]
    public async Task ReviewOther_ForgetsAFileThatChangedOnTheDisk(string change) {
        await Reviewed();
        ProjectState first = _session.State;
        PretendFile file = _windows[Notes.OpenPath];
        if (change == "other bytes") Put(file, "Four\n");
        if (change == "another object") file.Facts = file.Facts with { Identity = "volume 1, another file" };
        if (change == "gone") file.Error = 2;
        Assert.Equal((ProjectProblem.SourceChanged, null, null, 1), (await _session.ReviewOtherProfileAsync(), _session.State.Source, _session.State.ToSend, _llama.Sends));
        KeepsTheFirstResult(first);
    }

    [Fact]
    public async Task SendOther_ForgetsAServerThatChangedByItself() {
        await Reviewed();
        ProjectState first = _session.State;
        Assert.Null(await _session.ReviewOtherProfileAsync());
        _llama.Model = "lamp-13b";
        Assert.Equal((ProjectProblem.ServerChanged, null, null, 1), (await _session.SendAsync(_session.State.ToSend), _session.State.Server, _session.State.ToSend, _llama.Sends));
        KeepsTheFirstResult(first);
    }

    // Windows takes the name of a distribution in any letter case. It can answer with its own spelling or with the one that was asked.
    [Theory]
    [InlineData("Ubuntu")]
    [InlineData("ubuntu")]
    public async Task Case_MatchesItsFileWithAnotherSpellingOfTheDistribution(string answered) {
        await Opened();
        PretendFile file = AddSpelled("ubuntu", answered);
        Assert.Equal((null, "ubuntu", CaseSourceState.SameContent), (await Choose(Linux("ubuntu", "/shop/Notes.md")), _session.State.Source?.Reference.Distribution, _session.State.CaseSource));
        Assert.Equal("Ubuntu", _session.State.Case?.Source.Distribution);
        Put(file, "Four\n");
        Assert.Equal((null, CaseSourceState.OtherContent), (await Choose(Linux("ubuntu", "/shop/Notes.md")), _session.State.CaseSource));
    }

    [Fact]
    public async Task ReviewOther_TakesTheSameFileWithAnotherSpellingOfTheDistribution() {
        await Reviewed();
        PretendFile file = AddSpelled("ubuntu", "Ubuntu");
        Assert.Equal((null, "ubuntu"), (await Choose(Linux("ubuntu", "/shop/Notes.md")), _session.State.Source?.Reference.Distribution));
        Assert.Equal((null, "ubuntu"), (await _session.ReviewOtherProfileAsync(), _session.State.ToSend?.Source.Reference.Distribution));
        Put(file, "Four\n");
        Assert.Equal((ProjectProblem.SourceChanged, 1), (await _session.SendAsync(_session.State.ToSend), _llama.Sends));
    }

    [Theory]
    [InlineData("Ubuntu-24.04", "/shop/Notes.md")]
    [InlineData("Debian", "/shop/Notes.md")]
    [InlineData("ubuntu", "/Shop/Notes.md")]
    [InlineData("ubuntu", "/shop/notes.md")]
    [InlineData("ubuntu", "/shop/old/Notes.md")]
    public async Task Case_DoesNotTakeTheSameTextAtAnotherPlace(string distribution, string path) {
        await Opened();
        FileReference place = Linux(distribution, path);
        _windows.Add(place, Text);
        Assert.Equal((null, CaseSourceState.OtherFile), (await Choose(place), _session.State.CaseSource));
    }

    // The comparison says no, the choice of the person and the first result stay, and only a new review lets something go out.
    private async Task RefusesTheOtherProfile(ProjectState first, ProjectProblem wanted) {
        SourceSnapshot source = _session.State.Source!;
        ServerFacts server = _session.State.Server!;
        Assert.Null(await _session.ReviewAsync());
        SendReview old = _session.State.ToSend!;
        (int Connections, int Requests, int Sends) before = (_llama.Connections, _llama.Asked.Count, _llama.Sends);
        Assert.Equal((wanted, null), (await _session.ReviewOtherProfileAsync(), _session.State.ToSend));
        Assert.Same(source, _session.State.Source);
        Assert.Same(server, _session.State.Server);
        Assert.Equal(ProjectProblem.NotReviewed, await _session.SendAsync(old));
        KeepsTheFirstResult(first);
        Assert.Null(await _session.ReviewAsync());
        SendReview review = _session.State.ToSend!;
        Assert.NotSame(old, review);
        Assert.Same(source, review.Source);
        Assert.Same(server, review.Server);
        Assert.Equal((false, AnswerProfile.Concise), (review.IsSecond, review.Profile));
        KeepsTheFirstResult(first);
        Assert.Equal(before, (_llama.Connections, _llama.Asked.Count, _llama.Sends));
        Assert.Null(await _session.SendAsync(review));
        Assert.Same(source, _session.State.Answer!.Source);
        Assert.Equal(before.Sends + 1, _llama.Sends);
    }

    private void KeepsTheFirstResult(ProjectState first) {
        Assert.NotNull(first.Answer);
        Assert.NotNull(first.ToSave);
        Assert.Same(first.Answer, _session.State.Answer);
        Assert.Same(first.ToSave, _session.State.ToSave);
        Assert.Equal((true, true), (_session.State.PassageSeen, _session.State.CaseReviewed));
    }

    private async Task CheckAnother(string kind) {
        if (kind == "port") _session.SetPort(8081);
        if (kind == "model") _llama.Model = "lamp-13b";
        if (kind == "build") _llama.Build = "b8001-1b2c3d4e";
        Assert.Null(await _session.CheckServerAsync());
        Assert.NotNull(_session.State.Server);
    }

    // The notes once more, for a path with another spelling of the distribution. Windows says that it is the same file.
    private PretendFile AddSpelled(string asked, string answered) {
        PretendFile file = _windows.Add(Linux(asked, "/shop/Notes.md"), Text);
        file.Facts = file.Facts with { FinalPath = Linux(answered, "/shop/Notes.md").OpenPath, Identity = _windows[Notes.OpenPath].Facts.Identity };
        return file;
    }

    private (int Steps, int Connections, int Requests, int Sends) Contacts() => (_windows.Steps.Count, _llama.Connections, _llama.Asked.Count, _llama.Sends);

    private string Lines(ProjectAnswer answer) => string.Join('\n', _session.ShowPassage(answer).Lines.Select(line => $"{line.IsCited} {line.Number} {line.Text}"));

    private Task<ProjectProblem?> Choose(FileReference place) => _session.ChooseWslFileAsync(place.Distribution!, place.Folder.TrimEnd('/') + "/" + place.Name);

    private async Task Ready() {
        Assert.Null(await Choose(Notes));
        _session.SetQuestion(Asked);
        Assert.Null(await _session.CheckServerAsync());
        Assert.Null(await _session.ReviewAsync());
        Assert.NotNull(_session.State.ToSend);
    }

    private async Task Reviewed() {
        await Ready();
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        _session.ShowPassage(_session.State.Answer!);
        Assert.Null(_session.ReviewCase("One."));
    }

    private async Task Opened() {
        await Reviewed();
        Assert.Null(await _session.SaveCaseAsync(_session.State.ToSave, CasePath));
        Assert.Null(await _session.OpenCaseAsync(CasePath));
    }

    private static void Put(PretendFile file, string text) {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        (file.Bytes, file.Facts) = (bytes, file.Facts with { Size = bytes.Length });
    }

    private static FileReference Linux(string distribution, string path) => FileReference.ReadWsl(distribution, path, ".md");
}
