using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// The order of the steps: what runs beside what, what a change ends, and what stays.
public class ProjectSessionTests {
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private static readonly FileReference Notes = FileReference.ReadWsl("Ubuntu", "/shop/Notes.md", ".md");
    private readonly PretendFiles _windows = new();
    private readonly PretendLlama _llama = new() { Reply = PretendLlama.Cited("One.", 1, 1) };
    private readonly ProjectSession _session;

    public ProjectSessionTests() {
        _windows.Add(Notes, "One\nTwo\nThree\n");
        _session = new ProjectSession(new ProjectFiles(_windows), new ModelServer(_llama.Connect, Long, Long), Long);
    }

    [Fact]
    public void Session_StartsEmptyAndTouchesNothing() {
        ProjectState start = _session.State;
        Assert.Equal((null, "", 8080, null, AnswerProfile.Concise, ProjectWork.None), (start.Source, start.Question, start.Port, start.Server, start.Profile, start.Work));
        Assert.Equal((null, null, null, null, null), (start.ToSend, start.Answer, start.OtherAnswer, start.ToSave, start.Case));
        Assert.Equal((0, 0), (_windows.Steps.Count, _llama.Connections));
    }

    [Fact]
    public async Task Send_RunsAlone() {
        await Ready();
        TaskCompletionSource asked = new(), reply = new();
        _llama.BeforeReply = () => { asked.SetResult(); return reply.Task; };
        SendReview review = _session.State.ToSend!;
        Task<ProjectProblem?> send = _session.SendAsync(review);
        await asked.Task.WaitAsync(Long);
        ProjectProblem?[] others = {
            await _session.SendAsync(review), await _session.ReviewAsync(), await _session.ReviewOtherProfileAsync(), await _session.CheckServerAsync(),
            await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"), await _session.ChooseFileAsync("C:\\a.md"), await _session.OpenCaseAsync("C:\\a.forgecase"),
            _session.UseOtherProfile(), _session.RestoreProfile()
        };
        Assert.All(others, other => Assert.Equal(ProjectProblem.Busy, other));
        Assert.Equal((ProjectWork.Sending, 1), (_session.State.Work, _llama.Sends));
        _session.SetQuestion("Another one?");
        reply.SetResult();
        Assert.Null(await send);
        Assert.Equal(("One.", "What is first?", "Another one?", ProjectWork.None), (_session.State.Answer!.Text, _session.State.Answer.Question, _session.State.Question, _session.State.Work));
    }

    [Fact]
    public async Task Stop_EndsASendBeforeItsReplyAndTakesNothingFromIt() {
        await Ready();
        TaskCompletionSource asked = new(), reply = new();
        _llama.BeforeReply = () => { asked.SetResult(); return reply.Task; };
        Task<ProjectProblem?> send = _session.SendAsync(_session.State.ToSend);
        await asked.Task.WaitAsync(Long);
        _session.Stop();
        Assert.Equal((ProjectProblem.Stopped, ProjectWork.None), (await send, _session.State.Work));
        _llama.BeforeReply = null;
        await _session.ReviewAsync();
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        ProjectAnswer answer = _session.State.Answer!;
        reply.SetResult();
        await Task.Yield();
        Assert.Same(answer, _session.State.Answer);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("question")]
    [InlineData("port")]
    [InlineData("check")]
    [InlineData("choose")]
    [InlineData("profile")]
    [InlineData("question and back")]
    [InlineData("port and back")]
    [InlineData("profile and back")]
    [InlineData("an old review")]
    public async Task Review_CountsOnlyUntilTheNextStep(string step) {
        await Ready();
        SendReview review = _session.State.ToSend!;
        int asked = _llama.Asked.Count;
        switch (step) {
            case "stop": _session.Stop(); break;
            case "question": _session.SetQuestion("What is second?"); break;
            case "port": _session.SetPort(8081); break;
            case "profile": _session.ChooseProfile(AnswerProfile.Explain); break;
            case "question and back": _session.SetQuestion("What is second?"); _session.SetQuestion(review.Question); break;
            case "port and back": _session.SetPort(8081); _session.SetPort(8080); break;
            case "profile and back": _session.ChooseProfile(AnswerProfile.Explain); _session.ChooseProfile(AnswerProfile.Concise); break;
            case "check": await _session.CheckServerAsync(); break;
            case "choose": await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"); break;
            default: await _session.ReviewAsync(); break;
        }
        Assert.Equal(step == "an old review", _session.State.ToSend is not null);
        Assert.Equal((ProjectProblem.NotReviewed, 0), (await _session.SendAsync(review), _llama.Sends));
        Assert.Null(_session.State.ToSend);
        Assert.Equal(asked + (step == "check" ? 2 : 0), _llama.Asked.Count);
    }

    // Use and Restore bring back a profile and never a permission, also when the review from before is handed over again.
    [Theory]
    [InlineData("use")]
    [InlineData("use and restore")]
    [InlineData("choose")]
    public async Task SecondReview_DoesNotComeBack(string step) {
        await Reviewed();
        Assert.Null(await _session.ReviewOtherProfileAsync());
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        int asked = _llama.Asked.Count;
        Assert.Null(await _session.ReviewOtherProfileAsync());
        SendReview review = _session.State.ToSend!;
        ProjectAnswer first = _session.State.Answer!, second = _session.State.OtherAnswer!;
        CaseDraft draft = _session.State.ToSave!;
        if (step == "choose") {
            Assert.Null(await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"));
        } else {
            Assert.Null(_session.UseOtherProfile());
            Assert.True(step == "use" || _session.RestoreProfile() is null);
        }
        Assert.Null(_session.State.ToSend);
        Assert.Equal((ProjectProblem.NotReviewed, 2, asked), (await _session.SendAsync(review), _llama.Sends, _llama.Asked.Count));
        Assert.Equal((true, true, true), (ReferenceEquals(first, _session.State.Answer), ReferenceEquals(second, _session.State.OtherAnswer), ReferenceEquals(draft, _session.State.ToSave)));
    }

    // The same file means the same object with the same bytes, right before the prompt and after the reply. When Windows only cannot
    // tell it now, the choice stays, but nothing is sent and no answer counts.
    [Theory]
    [InlineData("other bytes", false, ProjectProblem.SourceChanged)]
    [InlineData("another object", false, ProjectProblem.SourceChanged)]
    [InlineData("another owner", false, ProjectProblem.SourceChanged)]
    [InlineData("no owner", false, ProjectProblem.FileNotVerified)]
    [InlineData("gone", false, ProjectProblem.SourceChanged)]
    [InlineData("no text", false, ProjectProblem.SourceChanged)]
    [InlineData("in use", false, ProjectProblem.FileInUse)]
    [InlineData("other bytes", true, ProjectProblem.SourceChanged)]
    [InlineData("another object", true, ProjectProblem.SourceChanged)]
    [InlineData("another owner", true, ProjectProblem.SourceChanged)]
    [InlineData("gone", true, ProjectProblem.SourceChanged)]
    [InlineData("in use", true, ProjectProblem.FileInUse)]
    public async Task Send_NeedsTheSameFile(string change, bool duringTheReply, ProjectProblem wanted) {
        await Ready();
        int asked = _llama.Asked.Count;
        if (duringTheReply) {
            _llama.BeforeReply = () => { Change(change); return Task.CompletedTask; };
        } else {
            Change(change);
        }
        Assert.Equal(wanted, await _session.SendAsync(_session.State.ToSend));
        Assert.Equal((null, null, "What is first?", wanted == ProjectProblem.SourceChanged), (_session.State.Answer, _session.State.ToSend, _session.State.Question, _session.State.Source is null));
        Assert.Equal(duringTheReply ? (1, asked + 5) : (0, asked), (_llama.Sends, _llama.Asked.Count));
    }

    // Somebody can change the file while the server answers. So it is read once more right before the text goes out.
    [Theory]
    [InlineData("other bytes", ProjectProblem.SourceChanged)]
    [InlineData("another object", ProjectProblem.SourceChanged)]
    [InlineData("another owner", ProjectProblem.SourceChanged)]
    [InlineData("gone", ProjectProblem.SourceChanged)]
    [InlineData("in use", ProjectProblem.FileInUse)]
    public async Task Send_ReadsTheFileAgainAfterTheServerAnswered(string change, ProjectProblem wanted) {
        await Ready();
        SendReview review = _session.State.ToSend!;
        int asked = _llama.Asked.Count;
        _llama.Instead["GET /v1/models"] = () => {
            Change(change);
            return PretendLlama.Json(PretendLlama.List(_llama.Entry()));
        };
        Assert.Equal((wanted, 0, asked + 2), (await _session.SendAsync(review), _llama.Sends, _llama.Asked.Count));
        Assert.Equal((null, null, "What is first?", wanted == ProjectProblem.SourceChanged), (_session.State.Answer, _session.State.ToSend, _session.State.Question, _session.State.Source is null));
        Assert.Equal((ProjectProblem.NotReviewed, 0, asked + 2), (await _session.SendAsync(review), _llama.Sends, _llama.Asked.Count));
    }

    [Fact]
    public async Task Stop_EndsTheLastLookAtTheFileAndSendsNothing() {
        await Ready();
        int asked = _llama.Asked.Count;
        TaskCompletionSource looks = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var go = new System.Threading.ManualResetEventSlim();
        _llama.Instead["GET /v1/models"] = () => {
            _windows[Notes.OpenPath].When = _ => { looks.TrySetResult(); go.Wait(); };
            return PretendLlama.Json(PretendLlama.List(_llama.Entry()));
        };
        ProjectProblem? ended;
        try {
            Task<ProjectProblem?> send = _session.SendAsync(_session.State.ToSend);
            await looks.Task.WaitAsync(Long);
            _session.Stop();
            ended = await send.WaitAsync(Long);
        } finally {
            go.Set();
        }
        Assert.Equal((ProjectProblem.Stopped, 0, asked + 2, ProjectWork.None, null), (ended, _llama.Sends, _llama.Asked.Count, _session.State.Work, _session.State.ToSend));
    }

    [Fact]
    public async Task Send_EndsAtAServerThatWantsAKey() {
        await Ready();
        int asked = _llama.Asked.Count;
        _llama.Instead["POST /v1/chat/completions"] = () => PretendLlama.Json("""{"error":{"code":401,"message":"Invalid API Key","type":"authentication_error"}}""", System.Net.HttpStatusCode.Unauthorized);
        SendReview review = _session.State.ToSend!;
        ProjectProblem? first = await _session.SendAsync(review), again = await _session.SendAsync(review);
        Assert.Equal((ProjectProblem.ServerNeedsKey, ProjectProblem.NotReviewed, asked + 3), (first, again, _llama.Asked.Count));
        Assert.Equal((null, null, "What is first?", "Notes.md"), (_session.State.Answer, _session.State.Server, _session.State.Question, _session.State.Source?.Name));
    }

    [Fact]
    public async Task ReviewOther_KeepsTheQuestionOfTheAnswer() {
        await Reviewed();
        _session.SetQuestion("What is second?");
        Assert.Null(await _session.ReviewOtherProfileAsync());
        Assert.Equal(("What is first?", AnswerProfile.Explain, "What is second?"), (_session.State.ToSend?.Question, _session.State.ToSend?.Profile, _session.State.Question));
    }

    [Fact]
    public async Task Use_TwoTimesKeepsTheWayBack() {
        await Reviewed();
        await _session.ReviewOtherProfileAsync();
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        ProjectProblem? use = _session.UseOtherProfile(), again = _session.UseOtherProfile();
        AnswerProfile used = _session.State.Profile;
        ProjectProblem? restore = _session.RestoreProfile(), more = _session.RestoreProfile();
        Assert.Equal((null, null, AnswerProfile.Explain, null, ProjectProblem.NoOtherProfile, AnswerProfile.Concise), (use, again, used, restore, more, _session.State.Profile));
    }

    [Fact]
    public async Task SetPort_EndsACheckOfTheOldPort() {
        TaskCompletionSource late = new();
        PretendLlama slow = new();
        ProjectSession session = new(new ProjectFiles(_windows), new ModelServer(port => new Waiting(late.Task, slow.Connect(port)), Long, Long), Long);
        Task<ProjectProblem?> check = session.CheckServerAsync();
        Assert.Null(session.SetPort(9090));
        late.SetResult();
        Assert.Equal((ProjectProblem.Stopped, 9090, true), (await check, session.State.Port, session.State.Server is null));
    }

    [Fact]
    public async Task Stop_DoesNotEndASave() {
        await Reviewed();
        FileReference place = FileReference.Read("C:\\Shop\\lamp.forgecase", ".forgecase");
        _windows.AddFolders(place);
        _windows.Made = _ => _session.Stop();
        Assert.Null(await _session.SaveCaseAsync(_session.State.ToSave, "C:\\Shop\\lamp.forgecase"));
        Assert.True(_windows.Has(place.OpenPath));
        Assert.Contains("\"distribution\": \"Ubuntu\"", System.Text.Encoding.UTF8.GetString(_windows[place.OpenPath].Bytes));
    }

    // A case brings back facts and no trust: not the file, not the server and no permission. Only the number of the port stays.
    [Fact]
    public async Task Open_NeedsTheFileAndTheServerAgain() {
        const string path = "C:\\Shop\\lamp.forgecase";
        await Reviewed();
        _windows.AddFolders(FileReference.Read(path, ".forgecase"));
        Assert.Null(await _session.SaveCaseAsync(_session.State.ToSave, path));
        _session.SetPort(8081);
        Assert.Null(await _session.CheckServerAsync());
        ProjectState before = _session.State;
        int asked = _llama.Asked.Count;
        Assert.Equal(ProjectProblem.FileNotFound, await _session.OpenCaseAsync("C:\\Shop\\other.forgecase"));
        Assert.Equal((before.Source, before.Server, before.Answer, before.ToSave), (_session.State.Source, _session.State.Server, _session.State.Answer, _session.State.ToSave));
        Assert.Null(await _session.OpenCaseAsync(path));
        Assert.Equal((null, null, 8081, "What is first?"), (_session.State.Source, _session.State.Server, _session.State.Port, _session.State.Question));
        Assert.Null(await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"));
        Assert.Equal((ProjectProblem.NoServer, null, asked), (await _session.ReviewAsync(), _session.State.ToSend, _llama.Asked.Count));
        Assert.Null(await _session.CheckServerAsync());
        Assert.Null(await _session.ReviewAsync());
        Assert.Equal((null, 2, asked + 7), (await _session.SendAsync(_session.State.ToSend), _llama.Sends, _llama.Asked.Count));
    }

    // A model that nobody can tell apart gets no text.
    [Fact]
    public async Task Check_TakesNoModelWithoutItsNumbers() {
        _llama.Instead["GET /v1/models"] = () => PretendLlama.Json(PretendLlama.List("""{"id":"lamp-7b","object":"model","created":1,"owned_by":"llamacpp","meta":{}}"""));
        Assert.Null(await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"));
        _session.SetQuestion("What is first?");
        Assert.Equal((ProjectProblem.ServerAnswerUnclear, null), (await _session.CheckServerAsync(), _session.State.Server));
        Assert.Equal((ProjectProblem.NoServer, ProjectProblem.NotReviewed, 0), (await _session.ReviewAsync(), await _session.SendAsync(_session.State.ToSend), _llama.Sends));
    }

    // The owner only helps to see that it is the same file. It goes into no request and into no case.
    [Fact]
    public async Task Owner_StaysInMemory() {
        await Reviewed();
        FileReference place = FileReference.Read("C:\\Shop\\lamp.forgecase", ".forgecase");
        _windows.AddFolders(place);
        Assert.Null(await _session.SaveCaseAsync(_session.State.ToSave, "C:\\Shop\\lamp.forgecase"));
        string saved = System.Text.Encoding.UTF8.GetString(_windows[place.OpenPath].Bytes);
        Assert.DoesNotContain("owner 1", string.Join('\n', _llama.Prompts) + string.Join('\n', _llama.Asked) + saved);
    }

    [Fact]
    public async Task Save_TakesOnlyTheCaseThatIsShown() {
        await Reviewed();
        CaseDraft old = _session.State.ToSave!;
        _session.ReviewCase("Something else.");
        Assert.Equal((ProjectProblem.CaseNotReviewed, ProjectProblem.CaseNotReviewed), (await _session.SaveCaseAsync(old, "C:\\a.forgecase"), await _session.SaveCaseAsync(null, "C:\\a.forgecase")));
        Assert.DoesNotContain(_windows.Steps, step => step.StartsWith("create"));
    }

    [Fact]
    public async Task Case_NamesAnotherFileThanItsOwn() {
        await Reviewed();
        FileReference saved = FileReference.Read("C:\\Shop\\lamp.forgecase", ".forgecase"), copy = FileReference.ReadWsl("Ubuntu", "/copy/Notes.md", ".md");
        _windows.AddFolders(saved);
        await _session.SaveCaseAsync(_session.State.ToSave, "C:\\Shop\\lamp.forgecase");
        _windows.Add(copy, "One\nTwo\nThree\n");
        Assert.Null(await _session.OpenCaseAsync("C:\\Shop\\lamp.forgecase"));
        int steps = _windows.Steps.Count;
        Assert.DoesNotContain(_windows.Steps.TakeLast(3), step => step.Contains("Notes.md"));
        await _session.ChooseWslFileAsync("Ubuntu", "/copy/Notes.md");
        CaseSourceState? other = _session.State.CaseSource;
        await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
        Assert.Equal((CaseSourceState.OtherFile, CaseSourceState.SameContent), (other, _session.State.CaseSource));
        Assert.True(_windows.Steps.Count > steps);
    }

    [Fact]
    public async Task Changed_TellsEachStepAndTheEndOfIt() {
        List<ProjectWork> told = new();
        _session.Changed += (_, _) => told.Add(_session.State.Work);
        await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
        _session.SetQuestion("What is first?");
        await _session.CheckServerAsync();
        Assert.Equal(new[] { ProjectWork.Choosing, ProjectWork.None, ProjectWork.None, ProjectWork.Checking, ProjectWork.None }, told);
    }

    [Fact]
    public async Task Error_OfTheProgramLeavesTheSessionFree() {
        _windows[Notes.OpenPath].When = _ => throw new InvalidOperationException("A mistake in the program.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"));
        _windows[Notes.OpenPath].When = null;
        Assert.Equal((null, "Notes.md"), (await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"), _session.State.Source?.Name));
    }

    [Fact]
    public async Task Choose_EndsWhenAFileDoesNotAnswer() {
        ProjectSession session = new(new ProjectFiles(_windows), new ModelServer(_llama.Connect, Long, Long), TimeSpan.FromMilliseconds(50));
        using var open = new System.Threading.ManualResetEventSlim();
        _windows[Notes.OpenPath].When = _ => open.Wait();
        ProjectProblem? slow = await session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
        open.Set();
        Assert.Equal((ProjectProblem.FileTooSlow, ProjectWork.None, true), (slow, session.State.Work, session.State.Source is null));
    }

    [Fact]
    public async Task Nothing_TellsItsContentAsText() {
        await Reviewed();
        ProjectState state = _session.State;
        object[] parts = { state, state.Source!, state.Source!.Reference, state.Answer!, state.ToSave!, state.ToSave!.Case, state.Server!, _session.ShowPassage(state.Answer!) };
        Assert.All(parts, part => Assert.EndsWith(part.GetType().Name, part.ToString()));
    }

    // A number that is no port is a change too. What the old port said ends with it, and so does the permission that came from it.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public async Task SetPort_EndsTheOldServerAlsoWithANumberThatIsNoPort(int port) {
        await Ready();
        SendReview review = _session.State.ToSend!;
        int asked = _llama.Asked.Count;
        Assert.Equal(ProjectProblem.PortOutside, _session.SetPort(port));
        Assert.Equal((null, null, "What is first?", "Notes.md"), (_session.State.Server, _session.State.ToSend, _session.State.Question, _session.State.Source?.Name));
        Assert.Equal((ProjectProblem.NotReviewed, ProjectProblem.NoServer), (await _session.SendAsync(review), await _session.ReviewAsync()));
        Assert.Equal((null, ProjectProblem.NotReviewed, 0, asked), (_session.SetPort(8080), await _session.SendAsync(review), _llama.Sends, _llama.Asked.Count));
        await Ready();
        Assert.Equal((null, 1), (await _session.SendAsync(_session.State.ToSend), _llama.Sends));
    }

    [Fact]
    public async Task Check_AsksNobodyWhileTheNumberIsNoPort() {
        _session.SetPort(65536);
        Assert.Equal((ProjectProblem.PortOutside, 0, 65536), (await _session.CheckServerAsync(), _llama.Connections, _session.State.Port));
        Assert.Equal((null, null, 1, 8081), (_session.SetPort(8081), await _session.CheckServerAsync(), _llama.Connections, _session.State.Server?.Port));
    }

    [Fact]
    public async Task SetPort_EndsACheckAlsoWithANumberThatIsNoPort() {
        TaskCompletionSource late = new();
        ProjectSession session = new(new ProjectFiles(_windows), new ModelServer(port => new Waiting(late.Task, _llama.Connect(port)), Long, Long), Long);
        Task<ProjectProblem?> check = session.CheckServerAsync();
        ProjectProblem? outside = session.SetPort(0);
        late.SetResult();
        Assert.Equal((ProjectProblem.PortOutside, ProjectProblem.Stopped, null), (outside, await check, session.State.Server));
    }

    [Fact]
    public async Task SetPort_EndsAReviewAlsoWithANumberThatIsNoPort() {
        await Ready();
        using Hang hang = new();
        hang.Keep(_windows[Notes.OpenPath]);
        Task<ProjectProblem?> review = _session.ReviewAsync();
        await hang.Here.WaitAsync(Long);
        ProjectProblem? outside = _session.SetPort(0);
        hang.Dispose();
        Assert.Equal((ProjectProblem.PortOutside, ProjectProblem.Stopped, null, null), (outside, await review.WaitAsync(Long), _session.State.ToSend, _session.State.Server));
    }

    // The window takes other events between two turns of a send. At each of these moments a change ends the send, or the text is already out.
    // The text that is out keeps its answer when only the question is another one.
    [Theory]
    [InlineData("question")]
    [InlineData("question and back")]
    [InlineData("no port")]
    [InlineData("port")]
    [InlineData("stop")]
    public async Task Send_GivesNoTextAwayAfterAChange(string change) {
        int early = 0, late = 0;
        for (int at = 1; ; at++) {
            ProjectSessionTests one = new();
            await one.Ready();
            one._llama.BeforeAnswer = async () => await Task.Yield();
            int turn = 0, sends = -1;
            ProjectProblem? end = PretendWindow.Run(() => one._session.SendAsync(one._session.State.ToSend), () => {
                if (++turn != at) return;
                sends = one._llama.Sends;
                Edit(one._session, change);
            });
            if (sends < 0) break;
            bool isKept = sends == 1 && change[0] == 'q';
            ProjectProblem? wanted = isKept ? null : ProjectProblem.Stopped;
            Assert.Equal((at, wanted, sends, isKept ? "What is first?" : null, null), (at, end, one._llama.Sends, one._session.State.Answer?.Question, one._session.State.ToSend));
            if (sends == 0) early++; else late++;
        }
        Assert.True(early > 5 && late > 5, $"{early} moments before the text and {late} after it");
    }

    // While Windows looks at the file, the text is not out. A change of the question takes it back, and the session is free at once.
    [Theory]
    [InlineData(false, "question")]
    [InlineData(false, "question and back")]
    [InlineData(true, "question")]
    [InlineData(true, "question and back")]
    public async Task SetQuestion_EndsASendWhileWindowsLooksAtTheFile(bool isLastLook, string change) {
        await Ready();
        SendReview review = _session.State.ToSend!;
        int asked = _llama.Asked.Count;
        using Hang hang = new();
        if (!isLastLook) hang.Keep(_windows[Notes.OpenPath]);
        _llama.Instead["GET /v1/models"] = () => {
            hang.Keep(_windows[Notes.OpenPath]);
            return PretendLlama.Json(PretendLlama.List(_llama.Entry()));
        };
        Task<ProjectProblem?> send = _session.SendAsync(review);
        await hang.Here.WaitAsync(Long);
        Edit(_session, change);
        ProjectProblem? next = await _session.ReviewAsync();
        hang.Dispose();
        Assert.Equal((ProjectProblem.EarlierReadRuns, ProjectProblem.Stopped, 0, isLastLook ? asked + 2 : asked), (next, await send.WaitAsync(Long), _llama.Sends, _llama.Asked.Count));
        Assert.Equal((ProjectProblem.NotReviewed, "Notes.md", null), (await _session.SendAsync(review), _session.State.Source?.Name, _session.State.Answer));
        Assert.Equal((null, _session.State.Question), (await Again(() => _session.ReviewAsync()), _session.State.ToSend?.Question));
    }

    // Nobody can end a read from outside while Windows does not answer. So its place gets no second one, and all other work goes on.
    [Theory]
    [InlineData("stop")]
    [InlineData("time")]
    public async Task Choose_StartsNoReadBesideOneThatHangs(string end) {
        _windows.Add(FileReference.ReadWsl("Ubuntu", "/shop/Other.md", ".md"), "Other\n");
        _windows.Add(FileReference.Read("C:\\Shop\\Here.md", ".md"), "Here\n");
        (ProjectSession session, Hang hang) = await Left(end);
        using Hang kept = hang;
        int steps = _windows.Steps.Count;
        Task<ProjectProblem?> same = session.ChooseWslFileAsync("ubuntu", "/shop/Other.md");
        Assert.True(same.IsCompleted, "Another read started in the place that hangs.");
        Assert.Equal((ProjectProblem.EarlierReadRuns, steps, ProjectWork.None), (await same, _windows.Steps.Count, session.State.Work));
        Assert.Equal((null, "Here.md", null), (await session.ChooseFileAsync("C:\\Shop\\Here.md"), session.State.Source?.Name, await session.CheckServerAsync()));
        hang.Dispose();
        Assert.Equal((null, "Other.md"), (await Again(() => session.ChooseWslFileAsync("Ubuntu", "/shop/Other.md")), session.State.Source?.Name));
    }

    [Fact]
    public async Task Choose_LeavesNoMoreReadsThanTheLimit() {
        Hang[] hangs = Enumerable.Range(0, ProjectLimits.FileReads).Select(_ => new Hang()).ToArray();
        try {
            for (int i = 0; i < hangs.Length; i++) {
                hangs[i].Keep(_windows.Add(FileReference.ReadWsl("Linux-" + i, "/shop/Notes.md", ".md"), "One\n"));
                Task<ProjectProblem?> slow = _session.ChooseWslFileAsync("Linux-" + i, "/shop/Notes.md");
                await hangs[i].Here.WaitAsync(Long);
                _session.Stop();
                Assert.Equal(ProjectProblem.Stopped, await slow.WaitAsync(Long));
            }
            int steps = _windows.Steps.Count;
            Task<ProjectProblem?> more = _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
            Assert.True(more.IsCompleted, "One more read started than the limit says.");
            Assert.Equal((ProjectProblem.EarlierReadRuns, steps), (await more, _windows.Steps.Count));
            hangs[0].Dispose();
            Assert.Equal((null, "Notes.md"), (await Again(() => _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md")), _session.State.Source?.Name));
            Assert.Equal(ProjectProblem.EarlierReadRuns, await _session.ChooseWslFileAsync("Linux-1", "/shop/Notes.md"));
        } finally {
            foreach (Hang hang in hangs) hang.Dispose();
        }
    }

    [Fact]
    public async Task Case_IsSavedAndOpenedWhileTheFileOfTheProjectHangs() {
        const string path = "C:\\Shop\\lamp.forgecase";
        await Reviewed();
        _windows.AddFolders(FileReference.Read(path, ".forgecase"));
        using Hang hang = new();
        hang.Keep(_windows[Notes.OpenPath]);
        Task<ProjectProblem?> slow = _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
        await hang.Here.WaitAsync(Long);
        _session.Stop();
        Assert.Equal((ProjectProblem.Stopped, null, null), (await slow.WaitAsync(Long), await _session.SaveCaseAsync(_session.State.ToSave, path), await _session.OpenCaseAsync(path)));
        Assert.Equal("What is first?", _session.State.Case?.Question);
    }

    // A read that stayed behind can end with an error. The step is over, so nobody asks for it, and it is no lost error of the program.
    [Fact]
    public async Task Choose_LosesNoErrorOfAReadThatStayedBehind() {
        const string text = "An error after the step.";
        System.Collections.Concurrent.ConcurrentQueue<string> lost = new();
        EventHandler<UnobservedTaskExceptionEventArgs> hear = (_, told) => lost.Enqueue(told.Exception.ToString());
        TaskScheduler.UnobservedTaskException += hear;
        try {
            (ProjectSession session, Hang hang) = await Left("stop", text);
            hang.Dispose();
            _windows.Add(FileReference.ReadWsl("Ubuntu", "/shop/Other.md", ".md"), "Other\n");
            Assert.Null(await Again(() => session.ChooseWslFileAsync("Ubuntu", "/shop/Other.md")));
            for (int i = 0; i < 20 && !lost.Any(told => told.Contains(text, StringComparison.Ordinal)); i++) {
                await Task.Delay(20);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.DoesNotContain(lost, told => told.Contains(text, StringComparison.Ordinal));
        } finally {
            TaskScheduler.UnobservedTaskException -= hear;
        }
    }

    // The limit for reads is one of the program, also when the window starts another session.
    [Fact]
    public void Create_GivesEachSessionTheSameFiles() {
        var files = typeof(ProjectSession).GetField("_files", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Same(files.GetValue(ProjectSession.Create()), files.GetValue(ProjectSession.Create()));
    }

    // Another way to the server brings no files of its own. Only a test inside the program has its own files.
    [Fact]
    public void Create_WithAnotherWayToAServerGivesTheSameFiles() {
        var files = typeof(ProjectSession).GetField("_files", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        object? shared = files.GetValue(ProjectSession.Create());
        Assert.NotSame(shared, files.GetValue(_session));
        Assert.Same(shared, files.GetValue(ProjectSession.Create(_llama.Connect)));
        Assert.Equal((0, 0), (_llama.Connections, _windows.Steps.Count));
    }

    // llama-server gives the name of its one model in both answers. With two names nobody can say which model would get the text.
    [Fact]
    public async Task Send_EndsWhenTheServerGivesItsModelTwoNames() {
        await Ready();
        SendReview review = _session.State.ToSend!;
        int asked = _llama.Asked.Count;
        _llama.Instead["GET /props"] = () => PretendLlama.Json(_llama.Props(",\"model_alias\":\"lamp-13b\""));
        Assert.Equal((ProjectProblem.ServerAnswerUnclear, 0, asked + 2), (await _session.SendAsync(review), _llama.Sends, _llama.Asked.Count));
        Assert.Equal((null, null, null, "What is first?"), (_session.State.Answer, _session.State.Server, _session.State.ToSend, _session.State.Question));
        Assert.Equal((ProjectProblem.ServerAnswerUnclear, ProjectProblem.NoServer), (await _session.CheckServerAsync(), await _session.ReviewAsync()));
    }

    private static void Edit(ProjectSession session, string change) {
        switch (change) {
            case "question": session.SetQuestion("What is second?"); break;
            case "question and back": session.SetQuestion("What is second?"); session.SetQuestion("What is first?"); break;
            case "no port": session.SetPort(0); break;
            case "port": session.SetPort(8081); break;
            case "stop": session.Stop(); break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    // A session after a read of the notes that is over for the person, by a stop or by the time, but not for Windows.
    private async Task<(ProjectSession Session, Hang Hang)> Left(string end, string? error = null) {
        ProjectFiles files = new(_windows);
        ModelServer server = new(_llama.Connect, Long, Long);
        ProjectSession session = new(files, server, Long), first = end == "stop" ? session : new(files, server, TimeSpan.FromMilliseconds(500));
        Hang hang = new();
        hang.Keep(_windows[Notes.OpenPath], error);
        Task<ProjectProblem?> slow = first.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
        await hang.Here.WaitAsync(Long);
        if (end == "stop") first.Stop();
        Assert.Equal(end == "stop" ? ProjectProblem.Stopped : ProjectProblem.FileTooSlow, await slow.WaitAsync(Long));
        return (session, hang);
    }

    // The person tries again until Windows has ended the earlier read.
    private static async Task<ProjectProblem?> Again(Func<Task<ProjectProblem?>> step) {
        for (int i = 0; ; i++) {
            ProjectProblem? problem = await step();
            if (problem != ProjectProblem.EarlierReadRuns || i == 1000) return problem;
            await Task.Delay(10);
        }
    }

    private async Task Ready() {
        await _session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md");
        _session.SetQuestion("What is first?");
        await _session.CheckServerAsync();
        Assert.Null(await _session.ReviewAsync());
        Assert.NotNull(_session.State.ToSend);
    }

    private void Change(string change) {
        PretendFile file = _windows[Notes.OpenPath];
        switch (change) {
            case "other bytes": (file.Bytes, file.Facts) = ("One\nTwo\nFour!\n"u8.ToArray(), file.Facts with { Size = 14 }); break;
            case "another object": file.Facts = file.Facts with { Identity = "volume 1, another file" }; break;
            case "another owner": file.Facts = file.Facts with { Owner = "owner 2" }; break;
            case "no owner": file.Facts = file.Facts with { Owner = "" }; break;
            case "gone": file.Error = 2; break;
            case "no text": (file.Bytes, file.Facts) = ([0, 1], file.Facts with { Size = 2 }); break;
            case "in use": file.Error = 32; break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
    }

    private async Task Reviewed() {
        await Ready();
        Assert.Null(await _session.SendAsync(_session.State.ToSend));
        Assert.NotNull(_session.State.Answer);
        _session.ShowPassage(_session.State.Answer!);
        Assert.Null(_session.ReviewCase("One."));
    }

    // Lets a request go on only when the test says so.
    private sealed class Waiting(Task go, System.Net.Http.HttpMessageHandler inner) : System.Net.Http.DelegatingHandler(inner) {
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancel) {
            await go;
            return await base.SendAsync(request, System.Threading.CancellationToken.None);
        }
    }
}
