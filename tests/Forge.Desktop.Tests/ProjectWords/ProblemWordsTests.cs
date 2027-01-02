using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;
using static Forge.Core.ProjectProblem;

namespace Forge.Desktop.Tests;

// What the window says when a step does not happen, while it runs, and before a choice that changes the project.
public class ProblemWordsTests {
    private const string Before = "Nothing was sent.";
    private const string May = "The question and the text of the file may have reached the server.";
    private const string Got = "The server received the question and the text of the file.";
    private const string OnlyChecked = "The check sent no question and no text of the file.";
    private const string NewReview = "Sending again needs a new review.";
    private const string SameFacts = "The second answer needs the same server and model as the first one.";
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    private static readonly ProjectProblem[] Paths = { PathNotFull, PathNotExact, PathNotLocal, DistributionNotNamed, FileTypeNotAllowed };
    private static readonly ProjectProblem[] Reads = {
        FolderIsLink, FileNotFound, FileNotAllowed, FileInUse, NotAPlainFile, FileHasOtherNames, FileNotOnComputer, FileNotVerified, FileTooSlow, EarlierReadRuns,
        FileTooLarge, NotUtf8
    };

    // The source stays chosen after these, because Windows only cannot tell it now.
    private static readonly ProjectProblem[] Unsure = { FileInUse, FileNotAllowed, FileNotVerified, FileNotOnComputer, FileTooSlow, EarlierReadRuns, DistributionNotFound };
    private static readonly ProjectProblem[] SameServer = {
        ServerNotFound, ServerTooSlow, ServerRefused, ServerLoading, ServerAsleep, ServerHasNoModel, ServerFailed, ServerLost, ServerAnswerTooLarge, ServerAnswerUnclear
    };
    private static readonly ProjectProblem[] AnotherServer = { ServerNeedsKey, ServerHasManyModels, ServerNotLlama };
    private static readonly ProjectProblem[] Replies = { ReplyCutOff, ReplyEmpty, ReplyUnclear, CitationOutside };

    // Each reason that a step of Core can give, and where the person can go on.
    private static readonly (ProjectStep Step, ProjectNext Next, ProjectProblem[] Problems)[] Ways = {
        (ProjectStep.ChooseFile, ProjectNext.ChooseFile, [.. Paths, .. Reads, DistributionNotFound, FileEmpty, TooManyLines, NotText, Stopped]),
        (ProjectStep.ChooseFile, ProjectNext.ChooseFile, [WslFileNotVerified, WslReaderNotReady, NotReviewed]),
        (ProjectStep.ChooseFile, ProjectNext.Wait, [Busy]),
        (ProjectStep.SetPort, ProjectNext.EditPort, [PortOutside]),
        (ProjectStep.CheckServer, ProjectNext.CheckServer, [.. SameServer, Stopped]),
        (ProjectStep.CheckServer, ProjectNext.EditPort, AnotherServer),
        (ProjectStep.CheckServer, ProjectNext.Wait, [Busy]),
        (ProjectStep.ReviewSend, ProjectNext.ChooseFile, [NoSource, SourceChanged, WslFileNotVerified, WslReaderNotReady]),
        (ProjectStep.ReviewSend, ProjectNext.EditQuestion, [NoQuestion, QuestionTooLong, NotText]),
        (ProjectStep.ReviewSend, ProjectNext.CheckServer, [NoServer]),
        (ProjectStep.ReviewSend, ProjectNext.Review, [.. Unsure, Stopped]),
        (ProjectStep.ReviewSend, ProjectNext.Wait, [Busy]),
        (ProjectStep.ReviewOther, ProjectNext.Review, [NoAnswer]),
        (ProjectStep.ReviewOther, ProjectNext.ReviewCase, [CaseNotReviewed]),
        (ProjectStep.ReviewOther, ProjectNext.ChooseFile, [NoSource, SourceChanged, WslFileNotVerified, WslReaderNotReady]),
        (ProjectStep.ReviewOther, ProjectNext.CheckServer, [NoServer, ServerChanged]),
        (ProjectStep.ReviewOther, ProjectNext.ReviewOther, [.. Unsure, Stopped]),
        (ProjectStep.ReviewOther, ProjectNext.Wait, [Busy]),
        (ProjectStep.Send, ProjectNext.ChooseFile, [SourceChanged, WslFileNotVerified, WslReaderNotReady]),
        (ProjectStep.Send, ProjectNext.CheckServer, [.. SameServer, ServerChanged]),
        (ProjectStep.Send, ProjectNext.EditPort, AnotherServer),
        (ProjectStep.Send, ProjectNext.EditQuestion, [.. Replies, ContextTooSmall]),
        (ProjectStep.Send, ProjectNext.Review, [.. Unsure, NotReviewed, Stopped]),
        (ProjectStep.Send, ProjectNext.Wait, [Busy]),
        (ProjectStep.SendOther, ProjectNext.ChooseFile, [SourceChanged, WslFileNotVerified, WslReaderNotReady]),
        (ProjectStep.SendOther, ProjectNext.CheckServer, [.. SameServer, .. AnotherServer, ServerChanged]),
        (ProjectStep.SendOther, ProjectNext.ReviewOther, [.. Unsure, NotReviewed, Stopped]),
        // Core sends a fixed request, so the same review would most likely bring the same reply.
        (ProjectStep.SendOther, ProjectNext.None, [.. Replies, ContextTooSmall]),
        (ProjectStep.SendOther, ProjectNext.Wait, [Busy]),
        (ProjectStep.ReviewCase, ProjectNext.Review, [NoAnswer]),
        (ProjectStep.ReviewCase, ProjectNext.ShowPassage, [PassageNotSeen]),
        (ProjectStep.ReviewCase, ProjectNext.EditExpected, [NoExpectedAnswer, ExpectedAnswerTooLong, NotText]),
        (ProjectStep.ReviewCase, ProjectNext.Wait, [Busy]),
        (ProjectStep.SaveCase, ProjectNext.ReviewCase, [CaseNotReviewed]),
        (ProjectStep.SaveCase, ProjectNext.ChoosePlace, [.. Paths, FolderNotFound, FolderIsLink, FileNotAllowed, FileInUse, FileNotVerified, CaseExists, CaseNotSaved]),
        (ProjectStep.SaveCase, ProjectNext.Wait, [Busy]),
        (ProjectStep.OpenCase, ProjectNext.OpenCase, [.. Paths, .. Reads, CaseUnclear, CaseNotSupported, Stopped]),
        (ProjectStep.OpenCase, ProjectNext.Wait, [Busy]),
        (ProjectStep.ChangeProfile, ProjectNext.ReviewOther, [NoOtherAnswer]),
        (ProjectStep.ChangeProfile, ProjectNext.None, [NoOtherProfile]),
        (ProjectStep.ChangeProfile, ProjectNext.Wait, [Busy])
    };

    [Theory]
    [InlineData("ChooseFile")]
    [InlineData("SetPort")]
    [InlineData("CheckServer")]
    [InlineData("ReviewSend")]
    [InlineData("ReviewOther")]
    [InlineData("Send")]
    [InlineData("SendOther")]
    [InlineData("ReviewCase")]
    [InlineData("SaveCase")]
    [InlineData("OpenCase")]
    [InlineData("ChangeProfile")]
    public void Problem_SaysWhatHappenedAndWhereToGoOn(string step) {
        var wrong = new List<string>();
        var told = new HashSet<string>();
        foreach ((ProjectStep at, ProjectNext next, ProjectProblem[] problems) in Ways.Where(way => way.Step.ToString() == step)) {
            foreach (ProjectProblem problem in problems) {
                ProjectMessage message = Tell(problem, at);
                if (message.Next != next) wrong.Add($"{problem}: goes to {message.Next} and not to {next}");
                if (!told.Add(message.Sentence)) wrong.Add($"{problem}: the same words as another reason");
                wrong.AddRange(Rough(message).Select(fault => $"{problem}: {fault}"));
            }
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    // A reason that Core does not give for a step today must not leave the person without words later.
    [Fact]
    public void Problem_HasWordsInEveryStep() {
        var wrong = new List<string>();
        foreach (ProjectProblem problem in Enum.GetValues<ProjectProblem>()) {
            if (!Ways.Any(way => way.Problems.Contains(problem))) wrong.Add($"{problem}: no step of these tests gives it");
            foreach (ProjectStep step in Enum.GetValues<ProjectStep>()) wrong.AddRange(Rough(Tell(problem, step)).Select(fault => $"{problem} in {step}: {fault}"));
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    [Fact]
    public void Send_SaysHowFarTheQuestionCame() {
        const string notStarted = "This step did not start.";
        var wrong = new List<string>();
        foreach ((ProjectStep step, _, ProjectProblem[] problems) in Ways.Where(way => way.Step is ProjectStep.Send or ProjectStep.SendOther)) {
            foreach (ProjectProblem problem in problems) {
                string detail = Tell(problem, step).Detail;
                // Another step runs when Core is busy, and that one can be a send.
                string expected = problem == Busy ? notStarted
                    : problem == NotReviewed || problem == ServerNotFound ? Before
                    : problem == ContextTooSmall || Replies.Contains(problem) ? Got : May;
                string[] said = new[] { notStarted, Before, May, Got }.Where(text => detail.Contains(text, StringComparison.Ordinal)).ToArray();
                if (!said.SequenceEqual(new[] { expected })) wrong.Add($"{step} {problem}: says ({string.Join(' ', said)}) and not ({expected})");
                if (problem != Busy && !detail.Contains(NewReview, StringComparison.Ordinal)) wrong.Add($"{step} {problem}: does not say that the permission is used up");
                if (step == ProjectStep.SendOther && !detail.Contains("The first answer stays.", StringComparison.Ordinal)) wrong.Add($"{problem}: does not say that the first answer stays");
            }
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    [Fact]
    public void Check_IsNoSend() {
        var wrong = new List<string>();
        foreach (ProjectProblem problem in SameServer.Concat(AnotherServer).Append(Stopped)) {
            string detail = Tell(problem, ProjectStep.CheckServer).Detail;
            if (!detail.Contains(OnlyChecked, StringComparison.Ordinal)) wrong.Add($"{problem}: does not say what the check sent");
            if (new[] { May, Got, NewReview }.Any(text => detail.Contains(text, StringComparison.Ordinal))) wrong.Add($"{problem}: speaks of a send");
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("GET /props", "CheckServer")]
    [InlineData("GET /props", "Send")]
    [InlineData("POST /v1/chat/completions", "Send")]
    [InlineData("GET /props", "SendOther")]
    [InlineData("POST /v1/chat/completions", "SendOther")]
    public async Task ServerWithAKey_KeepsTheQuestionAndItsProtection(string refuses, string name) {
        ProjectStep step = Enum.Parse<ProjectStep>(name);
        bool isSend = step != ProjectStep.CheckServer;
        WordsProject project = new();
        if (step == ProjectStep.SendOther) {
            await project.ReviewCaseAsync();
            Assert.Null(await project.Session.ReviewOtherProfileAsync());
        } else {
            await project.ReviewAsync();
        }
        ProjectAnswer? first = project.State.Answer;
        project.Llama.Instead[refuses] = () => PretendLlama.Json("{}", HttpStatusCode.Unauthorized);
        ProjectProblem? problem = isSend ? await project.Session.SendAsync(project.State.ToSend) : await project.Session.CheckServerAsync();
        Assert.Equal((ServerNeedsKey, WordsProject.Question), (problem, project.State.Question));
        Assert.Same(first, project.State.Answer);
        ProjectMessage message = ProjectWords.Explain(ServerNeedsKey, step, project.State, English);
        Assert.Contains("requires an API key", message.Sentence);
        Assert.Contains("This version cannot supply an API key.", message.Detail);
        Assert.Contains("Your question stays here.", message.Detail);
        Assert.Contains(isSend ? May : OnlyChecked, message.Detail);
        foreach (string advice in new[] { "turn off", "disable", "remove", "--api-key", "type the key", "enter the key" }) {
            Assert.DoesNotContain(advice, message.Sentence, StringComparison.OrdinalIgnoreCase);
        }
    }

    // The second answer must come from the server and the model of the first one, so another server is no way on there.
    [Fact]
    public void AnotherServer_HelpsOnlyBeforeTheFirstAnswer() {
        var wrong = new List<string>();
        foreach (ProjectProblem problem in AnotherServer) {
            foreach (ProjectStep step in new[] { ProjectStep.CheckServer, ProjectStep.Send }) {
                if (!Tell(problem, step).Detail.Contains("another server", StringComparison.Ordinal)) wrong.Add($"{step} {problem}: does not name the way on");
            }
            string second = Tell(problem, ProjectStep.SendOther).Detail;
            if (second.Contains("another server", StringComparison.Ordinal)) wrong.Add($"SendOther {problem}: leads to another server");
            if (!second.Contains(SameFacts, StringComparison.Ordinal)) wrong.Add($"SendOther {problem}: does not say what the second answer needs");
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("CheckServer")]
    [InlineData("Send")]
    [InlineData("SendOther")]
    public void ServerThatRefuses_IsNoQuestionOfAKey(string step) {
        ProjectMessage message = Tell(ServerRefused, Enum.Parse<ProjectStep>(step));
        Assert.Contains("refused", message.Sentence);
        Assert.Contains("Look for the reason in the log of the server.", message.Detail);
        Assert.DoesNotContain("key", message.Sentence, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ServerThatIsGone_GotNothing() {
        WordsProject project = new();
        Assert.Null(project.Session.SetPort(8123));
        await project.ReviewAsync();
        project.Llama.Instead["GET /props"] = () => throw new HttpRequestException(HttpRequestError.ConnectionError);
        ProjectProblem? problem = await project.Session.SendAsync(project.State.ToSend);
        Assert.Equal((ServerNotFound, 0), (problem, project.Llama.Sends));
        string detail = ProjectWords.Explain(ServerNotFound, ProjectStep.Send, project.State, English).Detail;
        Assert.Contains("127.0.0.1:8123", detail);
        Assert.Contains(Before, detail);
    }

    // The words must lead to the same place as the button that the window offers.
    [Fact]
    public void Advice_NamesTheSameWayAsTheNextPlace() {
        var wrong = new List<string>();
        foreach ((ProjectStep step, ProjectNext next, ProjectProblem[] problems) in Ways) {
            string advice = next switch {
                ProjectNext.Wait => "Wait",
                ProjectNext.ChooseFile => "Choose",
                ProjectNext.EditQuestion => "Change the question",
                ProjectNext.EditPort => "Enter",
                ProjectNext.CheckServer => "Check the server",
                ProjectNext.Review => "Review the question",
                ProjectNext.ReviewOther => "Review the other profile",
                ProjectNext.ShowPassage => "Show the passage",
                ProjectNext.EditExpected => "expected answer",
                ProjectNext.ReviewCase => "Review the case",
                ProjectNext.ChoosePlace => "Choose another place",
                ProjectNext.OpenCase => "Open",
                _ => "Keep the current profile"
            };
            foreach (ProjectProblem problem in problems) {
                string words = problem == NoQuestion ? "Type a question" : advice;
                if (!Tell(problem, step).Detail.Contains(words, StringComparison.Ordinal)) wrong.Add($"{step} {problem}: does not say \"{words}\"");
            }
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    // From the check to the second answer, the end of each text is fixed: how far the question came, what stays, and one way on.
    // The reason before it gives no other way. A send never says "try again", because a new send needs a new review.
    [Fact]
    public void Retry_HasOneWayOn() {
        var wrong = new List<string>();
        foreach ((ProjectStep step, ProjectNext next, ProjectProblem[] problems) in Ways) {
            if (step is not (ProjectStep.CheckServer or ProjectStep.ReviewSend or ProjectStep.Send or ProjectStep.ReviewOther or ProjectStep.SendOther)) continue;
            // Busy, and the two reasons that lead back to the first answer, have their own words.
            foreach (ProjectProblem problem in problems.Except(new[] { Busy, NoAnswer, CaseNotReviewed })) {
                string sent = step == ProjectStep.CheckServer ? OnlyChecked
                    : step is ProjectStep.ReviewSend or ProjectStep.ReviewOther || problem == NotReviewed || problem == ServerNotFound ? Before
                    : problem == ContextTooSmall || Replies.Contains(problem) ? Got : May;
                bool isSecond = step is ProjectStep.ReviewOther or ProjectStep.SendOther;
                string stays = isSecond ? " The first answer stays." : "", again = step is ProjectStep.Send or ProjectStep.SendOther ? " " + NewReview : "";
                wrong.AddRange(Astray(Tell(problem, step), $"{sent}{stays}{again} {(isSecond ? WayToTheSecond(next) : WayToTheFirst(problem, next))}").Select(fault => $"{step} {problem}: {fault}"));
            }
        }
        Assert.Equal("", string.Join("\n", wrong));

        static string WayToTheFirst(ProjectProblem problem, ProjectNext next) => next switch {
            ProjectNext.ChooseFile => problem == NoSource ? "Choose a file." : "Choose the file again.",
            ProjectNext.EditQuestion => problem == NoQuestion ? "Type a question." : "Change the question.",
            ProjectNext.EditPort => "Enter the port of another server.",
            ProjectNext.CheckServer => problem == NoServer ? "Check the server." : "Check the server again.",
            _ => "Review the question again."
        };

        static string WayToTheSecond(ProjectNext next) => next switch {
            ProjectNext.ChooseFile => "The second answer needs the same file with the same content as the first one. Choose the same file again.",
            ProjectNext.CheckServer => SameFacts + " Check the server again.",
            ProjectNext.ReviewOther => "Both answers need the same question. Review the other profile again.",
            _ => "Both answers need the same question. Keep the current profile."
        };
    }

    // The way back from a failed second send goes over a check. With an answer there, it leads to the same server and to no other one.
    [Fact]
    public async Task CheckAfterAnAnswer_StaysWithItsServer() {
        WordsProject project = new();
        await project.ReviewCaseAsync();
        var wrong = new List<string>();
        foreach (ProjectProblem problem in SameServer.Concat(AnotherServer).Append(Stopped)) {
            ProjectMessage message = ProjectWords.Explain(problem, ProjectStep.CheckServer, project.State, English);
            if (message.Next != ProjectNext.CheckServer) wrong.Add($"{problem}: goes to {message.Next}");
            wrong.AddRange(Astray(message, $"{OnlyChecked} {SameFacts} Check the server again.").Select(fault => $"{problem}: {fault}"));
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    // Windows still holds a read from before. A new try helps only after that one has ended.
    [Theory]
    [InlineData("ChooseFile")]
    [InlineData("ReviewSend")]
    [InlineData("ReviewOther")]
    [InlineData("Send")]
    [InlineData("SendOther")]
    [InlineData("OpenCase")]
    public void EarlierRead_AsksForALaterTry(string step) {
        string detail = Tell(EarlierReadRuns, Enum.Parse<ProjectStep>(step)).Detail;
        Assert.Contains("Windows has not ended an earlier read", detail);
        Assert.Contains("Forge did not open the file again.", detail);
        Assert.Contains("Wait a moment.", detail);
        Assert.DoesNotContain("changed", detail);
    }

    [Theory]
    [InlineData(CaseNotReviewed, "SaveCase", "before you save")]
    [InlineData(CaseNotReviewed, "ReviewOther", "other profile")]
    [InlineData(PathNotLocal, "ChooseFile", "network")]
    [InlineData(PathNotLocal, "SaveCase", "Windows drive")]
    [InlineData(PathNotLocal, "OpenCase", "Windows drive")]
    [InlineData(FileTypeNotAllowed, "ChooseFile", ".txt or .md")]
    [InlineData(FileTypeNotAllowed, "SaveCase", ".forgecase")]
    [InlineData(FileTypeNotAllowed, "OpenCase", ".forgecase")]
    [InlineData(FileTooLarge, "ChooseFile", "32 KiB")]
    [InlineData(FileTooLarge, "OpenCase", "128 KiB")]
    [InlineData(NotText, "ChooseFile", "The file")]
    [InlineData(NotText, "ReviewSend", "The question")]
    [InlineData(NotText, "ReviewCase", "The expected answer")]
    [InlineData(CaseExists, "SaveCase", "The file that is there did not change.")]
    [InlineData(ServerChanged, "ReviewOther", "the same model")]
    public void Problem_FitsTheStep(ProjectProblem problem, string step, string words) =>
        Assert.Contains(words, Desk.Plain(Tell(problem, Enum.Parse<ProjectStep>(step)).Sentence));

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void Limits_AreTheOnesOfCore(string name) {
        CultureInfo culture = CultureInfo.GetCultureInfo(name);
        ProjectState state = new() { Server = WordsProject.Server() };
        (ProjectProblem, ProjectStep, string)[] limits = {
            (PathNotExact, ProjectStep.ChooseFile, Number(ProjectLimits.PathCharacters)),
            (TooManyLines, ProjectStep.ChooseFile, Number(ProjectLimits.SourceLines)),
            (FileTooSlow, ProjectStep.ChooseFile, Number(ProjectLimits.FileTime.TotalSeconds) + " seconds"),
            (EarlierReadRuns, ProjectStep.ChooseFile, "at most " + Number(ProjectLimits.FileReads)),
            (QuestionTooLong, ProjectStep.ReviewSend, Number(ProjectLimits.QuestionCharacters)),
            (ExpectedAnswerTooLong, ProjectStep.ReviewCase, Number(ProjectLimits.ExpectedAnswerCharacters)),
            (PortOutside, ProjectStep.SetPort, "1 to 65535"),
            (ServerTooSlow, ProjectStep.CheckServer, Number(ProjectLimits.ProbeTime.TotalSeconds) + " seconds"),
            (ReplyCutOff, ProjectStep.Send, Number(ProjectLimits.ReplyTokens)),
            (ContextTooSmall, ProjectStep.Send, Number(8192))
        };
        foreach ((ProjectProblem problem, ProjectStep step, string limit) in limits) {
            Assert.Contains(limit, Desk.Plain(ProjectWords.Explain(problem, step, state, culture).Detail));
        }

        string Number(double value) => value.ToString("N0", culture);
    }

    [Fact]
    public async Task Failure_SaysWhatStays() {
        WordsProject project = new();
        await project.ReviewAsync();
        Assert.Contains("The file from before stays chosen.", ProjectWords.Explain(FileNotFound, ProjectStep.ChooseFile, project.State, English).Detail);
        Assert.DoesNotContain("stays chosen", Tell(FileNotFound, ProjectStep.ChooseFile).Detail);
        var wrong = new List<string>();
        foreach ((ProjectStep step, _, ProjectProblem[] problems) in Ways.Where(way => way.Next != ProjectNext.Wait)) {
            string? stays = step switch { ProjectStep.SaveCase => "The case is not saved.", ProjectStep.OpenCase => "The current project did not change.", _ => null };
            if (stays is null) continue;
            wrong.AddRange(problems.Where(problem => !Tell(problem, step).Detail.Contains(stays, StringComparison.Ordinal)).Select(problem => $"{step} {problem}"));
        }
        Assert.Equal("", string.Join("\n", wrong));
    }

    [Theory]
    [InlineData(ProjectWork.Choosing, "30 seconds")]
    [InlineData(ProjectWork.ReadingInWsl, "30 seconds")]
    [InlineData(ProjectWork.ReadingInWsl, "Nothing is sent.")]
    [InlineData(ProjectWork.Checking, "The check sends no question and no text of the file.")]
    [InlineData(ProjectWork.Reviewing, "Nothing is sent.")]
    [InlineData(ProjectWork.Sending, May)]
    [InlineData(ProjectWork.Sending, "5 minutes")]
    [InlineData(ProjectWork.Sending, "a late answer does not count")]
    [InlineData(ProjectWork.Saving, "A save runs to its end.")]
    [InlineData(ProjectWork.Opening, "Forge reads only the case file.")]
    public void Progress_SaysWhatRuns(ProjectWork work, string words) {
        ProjectMessage? message = ProjectWords.Progress(new ProjectState { Work = work }, English);
        Assert.NotNull(message);
        Assert.Contains(words, message.Detail);
        // Core ends every step except a save.
        Assert.Equal(work != ProjectWork.Saving, message.Detail.Contains("Stop", StringComparison.Ordinal));
        Assert.Equal((ProjectNext.Wait, ""), (message.Next, string.Join("\n", Rough(message))));
    }

    [Fact]
    public async Task Progress_NamesTheDistributionThatCanStart() {
        WordsProject wsl = new(), windows = new();
        await wsl.ReviewAsync();
        await windows.ReviewAsync(isWsl: false);
        foreach (ProjectWork work in new[] { ProjectWork.Reviewing, ProjectWork.Sending }) {
            Assert.Contains("Windows can start Ubuntu", ProjectWords.Progress(wsl.State with { Work = work }, English)?.Detail);
            Assert.DoesNotContain("can start", ProjectWords.Progress(windows.State with { Work = work }, English)?.Detail);
        }
    }

    [Fact]
    public void Progress_IsSilentWhenNothingRuns() => Assert.Null(ProjectWords.Progress(new ProjectState(), English));

    [Theory]
    [InlineData("Ubuntu", "Windows can start Ubuntu")]
    [InlineData(null, "Windows can start its WSL distribution")]
    public void WslStart_ComesBeforeTheFileIsRead(string? distribution, string words) {
        ProjectMessage message = ProjectWords.WslStart(distribution);
        Assert.Contains(words, message.Sentence);
        Assert.Contains("Forge runs no command there.", message.Detail);
        Assert.Equal((ProjectNext.ChooseFile, ""), (message.Next, string.Join("\n", Rough(message))));
    }

    [Fact]
    public async Task Replace_NamesOnlyWhatGoesAway() {
        WordsProject project = new();
        Assert.Null(ProjectWords.Replace(project.State));
        project.Session.SetQuestion(" \n");
        Assert.Null(ProjectWords.Replace(project.State));
        project.Session.SetQuestion("What is second?");
        Assert.Equal((true, false, false, false), Named(project.State));
        await project.ReviewAsync();
        Assert.Equal((true, true, false, false), Named(project.State));
        await project.SendAsync();
        Assert.Equal((true, true, true, false), Named(project.State));
        project.Session.ShowPassage(project.State.Answer!);
        Assert.Null(project.Session.ReviewCase(WordsProject.Expected));
        Assert.Equal((true, true, true, true), Named(project.State));
        // After a save the case is in its file.
        Assert.Equal((true, true, true, false), Named(project.State with { ToSave = null }));

        static (bool Question, bool File, bool Answer, bool Case) Named(ProjectState state) {
            ProjectMessage? message = ProjectWords.Replace(state);
            Assert.NotNull(message);
            string detail = message.Detail;
            Assert.Contains("No file is deleted.", detail);
            Assert.Equal("", string.Join("\n", Rough(message)));
            return (Has("the question"), Has("the choice of the file"), Has("the answer"), Has("the case that is not saved"));

            bool Has(string words) => detail.Contains(words, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Replace_AsksNothingForACaseThatIsOnlyOpen() {
        ProjectCase opened = await CaseAsync();
        ProjectState state = new() { Case = opened, Question = opened.Question };
        Assert.Null(ProjectWords.Replace(state));
        Assert.Contains("the question", ProjectWords.Replace(state with { Question = "Another one?" })?.Detail);
    }

    [Fact]
    public async Task Profiles_ChangeWithoutARequestAndWithoutAScore() {
        WordsProject project = new();
        await project.ReviewCaseAsync();
        Assert.Null(await project.Session.ReviewOtherProfileAsync());
        await project.SendAsync();
        ProjectMessage use = ProjectWords.UseOther(project.State);
        Assert.Contains("Explain", use.Title);
        Assert.Contains("This does not show that its answers are better.", use.Detail);
        Assert.Contains("You can restore Concise.", use.Detail);
        Assert.Null(project.Session.UseOtherProfile());
        ProjectMessage restore = ProjectWords.Restore(project.State);
        Assert.Contains("Concise", restore.Title);
        foreach (ProjectMessage message in new[] { use, restore }) {
            Assert.Contains("This sends nothing.", message.Detail);
            Assert.Equal((ProjectNext.None, ""), (message.Next, string.Join("\n", Rough(message))));
        }
    }

    [Fact]
    public async Task CaseSource_SaysOnlyWhatIsKnown() {
        WordsProject project = new();
        await project.ReviewAsync();
        ProjectCase opened = await CaseAsync(), changed = Like(opened, new string('0', 64), opened.Source);
        ProjectCase other = Like(opened, opened.Sha256, FileReference.ReadWsl("Ubuntu", "/shop/Other.md", ".md"));
        Assert.Null(ProjectWords.CaseSource(project.State));
        (ProjectState State, string Words, ProjectNext Next)[] known = {
            (new ProjectState { Case = opened }, "Choose the file again", ProjectNext.ChooseFile),
            (project.State with { Case = opened }, "the same content", ProjectNext.None),
            (project.State with { Case = changed }, "other content", ProjectNext.None),
            (project.State with { Case = other }, "another file", ProjectNext.ChooseFile)
        };
        foreach ((ProjectState state, string words, ProjectNext next) in known) {
            ProjectMessage? message = ProjectWords.CaseSource(state);
            Assert.NotNull(message);
            Assert.Contains(words, message.Sentence);
            Assert.Equal((next, ""), (message.Next, string.Join("\n", Rough(message))));
        }

        static ProjectCase Like(ProjectCase from, string sha256, FileReference source) =>
            new(source, sha256, from.Question, from.ExpectedAnswer, from.FirstLine, from.LastLine, from.Profile);
    }

    private static ProjectMessage Tell(ProjectProblem problem, ProjectStep step) =>
        ProjectWords.Explain(problem, step, new ProjectState { Server = WordsProject.Server() }, English);

    private static async Task<ProjectCase> CaseAsync() {
        WordsProject project = new();
        await project.ReviewCaseAsync();
        return project.State.ToSave!.Case;
    }

    // What is wrong with the end of a text, or with the reason before it.
    private static IEnumerable<string> Astray(ProjectMessage message, string end) {
        if (!message.Detail.EndsWith(" " + end, StringComparison.Ordinal)) {
            yield return $"does not end with \"{end}\"";
            yield break;
        }
        string reason = message.Detail[..^end.Length];
        string[] otherWays = { "try again", "send again", "send it again", "another", "different", "choose", "enter the", "type a", "change the", "shorter", "check the server", "review the", "a port", "the port" };
        foreach (string way in otherWays) {
            if (reason.Contains(way, StringComparison.OrdinalIgnoreCase)) yield return $"the reason says \"{way}\"";
        }
    }

    // What no message may have or miss: it is whole, in plain words and without a name from the code.
    private static IEnumerable<string> Rough(ProjectMessage message) {
        if (message.Title.Trim().Length == 0 || message.Title.EndsWith('.')) yield return "no plain title";
        if (!message.Detail.EndsWith('.')) yield return "no whole sentence in the detail";
        if (message.Sentence != $"{message.Title}. {message.Detail}") yield return "the announcement is not the title and the detail";
        if (message.Sentence.Contains('\'') || message.Sentence.Contains((char)0x2019)) yield return "a contraction";
        foreach (string name in Enum.GetNames<ProjectProblem>().Where(name => name.Count(char.IsUpper) > 1)) {
            if (message.Sentence.Contains(name, StringComparison.Ordinal)) yield return $"the name {name}";
        }
    }
}
