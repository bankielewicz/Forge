using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The way to a review: what is missing, which part comes next, what a running step stops, and what a case brings.
public class RequestReviewTests {
    [Theory]
    [InlineData(false, false, 0, "File", "Before the review: choose a file, check the server, type a question.")]
    [InlineData(true, false, 0, "Server", "Before the review: check the server, type a question.")]
    [InlineData(false, true, 10, "File", "Before the review: choose a file.")]
    [InlineData(true, true, 0, "Question", "Before the review: type a question.")]
    [InlineData(true, true, 2001, "Question", "Before the review: shorten the question by 1 character.")]
    [InlineData(true, true, 3500, "Question", "Before the review: shorten the question by 1,500 characters.")]
    [InlineData(true, true, 2000, "", "")]
    public void Review_NamesWhatIsMissing(bool hasFile, bool hasServer, int length, string missing, string words) => RequestHost.Use(h => {
        string question = new('q', length);
        if (hasFile) h.UseFile();
        if (hasServer) h.CheckServer();
        h.Ask(question);
        h.Events.Clear();
        h.Press("ReviewButton");
        Assert.Equal(new[] { missing.Length > 0 ? $"Needed {missing}" : $@"Asked Review Windows C:\Shop\Policy.md | 8080 | {question} | Concise" }, h.Events);
        Assert.Equal((missing, words), (h.Editor.Missing?.ToString() ?? "", h.Editor.MissingText));
        Assert.Equal((question, words.Length > 0 ? words : "(not shown)"), (h.Text("QuestionBox"), h.Read("MissingNote")));
    });

    // The host still gives the old file and the old server. A button must not get a review with them, also not after a change back.
    [Theory]
    [InlineData("path", "File")]
    [InlineData("path and back", "File")]
    [InlineData("place and back", "File")]
    [InlineData("failed read", "File")]
    [InlineData("failed read of another path", "File")]
    [InlineData("distribution", "File")]
    [InlineData("distribution and back", "File")]
    [InlineData("WSL path", "File")]
    [InlineData("WSL path and back", "File")]
    [InlineData("WSL failed read", "File")]
    [InlineData("port", "Server")]
    [InlineData("port and back", "Server")]
    [InlineData("no port and back", "Server")]
    [InlineData("failed check", "Server")]
    [InlineData("failed check of another port", "Server")]
    public void Review_NeverTakesAnOldFileOrServer(string change, string missing) => RequestHost.Use(h => {
        h.Ready();
        bool isWsl = change.StartsWith("distribution") || change.StartsWith("WSL");
        if (isWsl) UseWsl();
        h.Events.Clear();
        h.Press("ReviewButton");
        string place = isWsl ? "Ubuntu /shop/Policy.md" : @"Windows C:\Shop\Policy.md", review = $"Asked Review {place} | 8080 | Who is told first? | Concise";
        Assert.Equal(new[] { review }, h.Events);

        h.Open(Enum.Parse<RequestPart>(missing));
        switch (change) {
            case "path": h.Set("WindowsPathBox", @"C:\Shop\Other.md"); break;
            case "path and back": h.Set("WindowsPathBox", @"C:\Shop\Other.md"); h.Set("WindowsPathBox", @"C:\Shop\Policy.md"); break;
            case "place and back": h.Choose("WslOption"); h.Choose("WindowsOption"); break;
            case "failed read" or "WSL failed read": h.Fail("UseFileButton", ProjectWork.Choosing); break;
            case "failed read of another path": h.Set("WindowsPathBox", @"C:\Shop\Other.md"); h.Fail("UseFileButton", ProjectWork.Choosing); break;
            case "distribution": h.Set("DistributionBox", "Debian"); break;
            case "distribution and back": h.Set("DistributionBox", "Debian"); h.Set("DistributionBox", "Ubuntu"); break;
            case "WSL path": h.Set("WslPathBox", "/shop/policy.md"); break;
            case "WSL path and back": h.Set("WslPathBox", "/shop/policy.md"); h.Set("WslPathBox", "/shop/Policy.md"); break;
            case "port": h.Set("PortBox", "8081"); break;
            case "port and back": h.Set("PortBox", "8081"); h.Set("PortBox", "8080"); break;
            case "no port and back": h.Set("PortBox", "80x"); h.Set("PortBox", "8080"); break;
            case "failed check of another port": h.Set("PortBox", "8081"); h.Fail("CheckServerButton", ProjectWork.Checking); break;
            default: h.Fail("CheckServerButton", ProjectWork.Checking); break;
        }
        // At once, and again after one more redraw.
        for (int redraws = 0; redraws < 2; redraws++) {
            CheckOld();
            h.Open(RequestPart.Question);
            CheckOld();
            h.Events.Clear();
            h.Press("ReviewButton");
            Assert.Equal(new[] { $"Needed {missing}" }, h.Events);
            CheckOld();
            h.Give(h.State);
            CheckOld();
        }

        if (isWsl) UseWsl();
        else if (missing == "File") h.UseFile();
        else h.CheckServer();
        h.Open(RequestPart.Question);
        h.Events.Clear();
        h.Press("ReviewButton");
        Assert.Equal(new[] { review }, h.Events);

        void CheckOld() => Assert.Equal((missing != "File", missing != "Server", missing), (h.Editor.FileIsCurrent, h.Editor.ServerIsCurrent, h.Editor.Missing?.ToString()));

        void UseWsl() {
            h.Open(RequestPart.File);
            h.Choose("WslOption");
            h.Set("DistributionBox", "Ubuntu");
            h.Set("WslPathBox", "/shop/Policy.md");
            h.Press("UseFileButton");
            h.Give(h.State with { Source = RequestHost.WslSource("Ubuntu", "/shop/Policy.md") });
        }
    });

    [Theory]
    [InlineData("  \r\n\t ", "6 of 2,000 characters", true)]
    [InlineData("Who?", "4 of 2,000 characters", false)]
    public void Question_ShowsItsLength(string question, string count, bool isMissing) => RequestHost.Use(h => {
        h.Ready(question);
        Assert.Equal((question, count, isMissing), (h.Editor.Question, h.Read("QuestionCount"), h.Editor.Missing == RequestPart.Question));
    });

    [Fact]
    public void Success_OpensTheNextMissingPart() => RequestHost.Use(h => {
        h.Set("WindowsPathBox", @"C:\Shop\Policy.md");
        h.Press("UseFileButton");
        bool file = h.Give(h.State with { Source = RequestHost.Source() });
        (string, string) first = (h.Editor.EntryPoint.Name, h.MainActions());
        h.Press("CheckServerButton");
        bool server = h.Give(h.State with { Server = RequestHost.Server() });
        (string, string) second = (h.Editor.EntryPoint.Name, h.MainActions());
        // With a current server, another read of the file leads back to the question.
        h.Press("OpenFileButton");
        h.Press("UseFileButton");
        bool again = h.Give(h.State with { Source = RequestHost.Source() });
        Assert.Equal((true, true, true), (file, server, again));
        Assert.Equal((("PortBox", "CheckServerButton"), ("QuestionBox", "ReviewButton"), "QuestionBox"), (first, second, h.Editor.EntryPoint.Name));
    });

    [Fact]
    public void Failure_AndALostFileMoveNothing() => RequestHost.Use(h => {
        h.Set("WindowsPathBox", @"C:\Shop\Policy.md");
        h.Press("UseFileButton");
        h.Give(h.State with { Work = ProjectWork.Choosing });
        bool failed = h.Give(h.State with { Work = ProjectWork.None });
        Assert.Equal((false, "UseFileButton", @"C:\Shop\Policy.md"), (failed, h.MainActions(), h.Text("WindowsPathBox")));
        h.Ready();
        bool lost = h.Give(h.State with { Source = null });
        Assert.Equal((false, "ReviewButton", false, RequestPart.File), (lost, h.MainActions(), h.Editor.FileIsCurrent, h.Editor.Missing));
        Assert.DoesNotContain("Policy.md", h.Read("FileLine"));
    });

    [Fact]
    public void Lines_DoNotNameAnOldFileOrServer() => RequestHost.Use(h => {
        h.Ready();
        Assert.Contains("Policy.md", h.Read("FileLine"));
        Assert.Contains("lamp-7b", h.Read("ServerLine"));
        h.Open(RequestPart.File);
        h.Set("WindowsPathBox", @"C:\Shop\Other.md");
        h.Open(RequestPart.Server);
        h.Set("PortBox", "8081");
        h.Open(RequestPart.Question);
        Assert.DoesNotContain("Policy.md", h.Read("FileLine"));
        Assert.DoesNotContain("lamp-7b", h.Read("ServerLine"));
    });

    [Theory]
    [InlineData("File", "WindowsPathBox")]
    [InlineData("Server", "PortBox")]
    [InlineData("Question", "QuestionBox")]
    [InlineData("Profile", "ConciseOption")]
    public void Retry_OpensThePartWithItsField(string part, string entry) => RequestHost.Use(h => {
        h.Ready();
        RequestPart wanted = Enum.Parse<RequestPart>(part);
        h.Open(wanted);
        Assert.Equal((entry, true), (h.Editor.EntryOf(wanted).Name, h.Editor.EntryOf(wanted).IsVisible));
        Assert.Empty(h.Events);
    });

    // A save always runs to its end, so only the other steps offer Stop.
    [Theory]
    [InlineData(ProjectWork.Choosing)]
    [InlineData(ProjectWork.Checking)]
    [InlineData(ProjectWork.Reviewing)]
    [InlineData(ProjectWork.Sending)]
    [InlineData(ProjectWork.Saving)]
    [InlineData(ProjectWork.Opening)]
    public void Work_KeepsTheTextAndTheFocusAndAsksForNothing(ProjectWork work) => RequestHost.Use(h => {
        h.Ready();
        h.FocusOn("QuestionBox");
        h.Find<TextBox>("QuestionBox")?.Select(4, 2);
        h.Give(h.State with { Work = work });
        h.Type("QuestionBox", "x");
        h.Choose("ExplainOption");
        foreach (string button in new[] { "ReviewButton", "OpenFileButton", "OpenServerButton" }) h.Press(button);
        TextBox? box = h.Find<TextBox>("QuestionBox");
        Assert.Equal(("Who is told first?", 4, 2, "QuestionBox"), (h.Text("QuestionBox"), box?.SelectionStart, box?.SelectionLength, h.Focus));
        Assert.Equal((AnswerProfile.Concise, true, "ReviewButton"), (h.Editor.Profile, h.IsChosen("ConciseOption"), h.MainActions()));
        Assert.Equal(work == ProjectWork.Saving ? "Wait for this step to end." : "Wait for this step to end, or choose Stop.", h.Read("WaitNote"));
        Assert.Empty(h.Events);
        h.Give(h.State with { Work = ProjectWork.None });
        h.Type("QuestionBox", "x");
        Assert.Equal(("Who x told first?", "(not shown)"), (h.Editor.Question, h.Read("WaitNote")));
        Assert.Equal(new[] { "Edited Question" }, h.Events);
    });

    [Fact]
    public void Work_KeepsTheFileFields() => RequestHost.Use(h => {
        h.Set("WindowsPathBox", @"C:\Shop\Policy.md");
        h.Press("UseFileButton");
        h.Events.Clear();
        h.Give(h.State with { Work = ProjectWork.Choosing });
        h.Type("WindowsPathBox", "x");
        h.Choose("WslOption");
        h.Press("UseFileButton");
        h.Press("BrowseButton");
        Assert.Equal((@"C:\Shop\Policy.md", true), (h.Text("WindowsPathBox"), h.IsChosen("WindowsOption")));
        Assert.Empty(h.Events);
        Assert.True(h.Give(h.State with { Work = ProjectWork.None, Source = RequestHost.Source() }));
        Assert.True(h.Editor.FileIsCurrent);
    });

    [Fact]
    public void Work_KeepsTheWslFields() => RequestHost.Use(h => {
        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu");
        h.Set("WslPathBox", "/shop/Policy.md");
        h.Press("UseFileButton");
        h.Events.Clear();
        h.Give(h.State with { Work = ProjectWork.Choosing });
        h.Type("DistributionBox", "x");
        h.Type("WslPathBox", "x");
        h.Choose("WindowsOption");
        foreach (string button in new[] { "UseFileButton", "OpenServerButton", "OpenQuestionButton" }) h.Press(button);
        Assert.Equal(("Ubuntu", "/shop/Policy.md", true), (h.Text("DistributionBox"), h.Text("WslPathBox"), h.IsChosen("WslOption")));
        Assert.Empty(h.Events);
    });

    [Fact]
    public void Work_KeepsThePort() => RequestHost.Use(h => {
        h.Open(RequestPart.Server);
        h.Set("PortBox", "8081");
        h.Press("CheckServerButton");
        h.Events.Clear();
        h.Give(h.State with { Work = ProjectWork.Checking });
        h.Type("PortBox", "9");
        foreach (string button in new[] { "CheckServerButton", "OpenFileButton", "OpenQuestionButton" }) h.Press(button);
        Assert.Equal(("8081", 8081, "CheckServerButton"), (h.Text("PortBox"), h.Editor.Port, h.MainActions()));
        Assert.Empty(h.Events);
        h.Give(h.State with { Work = ProjectWork.None, Server = RequestHost.Server(8081) });
        Assert.True(h.Editor.ServerIsCurrent);
    });

    [Fact]
    public void Profile_CanGoBack() => RequestHost.Use(h => {
        h.Ready();
        h.Choose("ExplainOption");
        AnswerProfile other = h.Editor.Profile;
        h.Choose("ConciseOption");
        Assert.Equal((AnswerProfile.Explain, AnswerProfile.Concise), (other, h.Editor.Profile));
        Assert.Equal(new[] { "Edited Profile", "Edited Profile" }, h.Events);
    });

    // A new project must not show or send a word of the one before.
    [Fact]
    public void Start_ForANewProjectKeepsNothing() => RequestHost.Use(h => {
        h.Ready();
        h.CheckServer(8081);
        h.Open(RequestPart.Question);
        h.Choose("ExplainOption");
        h.Open(RequestPart.File);
        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu");
        h.Set("WslPathBox", "/shop/Policy.md");
        Assert.Equal(("Ubuntu /shop/Policy.md", 8081, "Who is told first?", AnswerProfile.Explain), (h.Choice, h.Editor.Port, h.Editor.Question, h.Editor.Profile));
        h.Events.Clear();
        h.Begin(new ProjectState());
        Assert.Equal(("Windows ", 8080, "", AnswerProfile.Concise), (h.Choice, h.Editor.Port, h.Editor.Question, h.Editor.Profile));
        Assert.Equal((false, false, RequestPart.File, "UseFileButton"), (h.Editor.FileIsCurrent, h.Editor.ServerIsCurrent, h.Editor.Missing, h.MainActions()));
        Assert.Empty(h.Events);
        h.Choose("WslOption");
        Assert.Equal(("", ""), (h.Text("DistributionBox"), h.Text("WslPathBox")));
        h.Open(RequestPart.Server);
        Assert.Equal("8080", h.Text("PortBox"));
        h.Open(RequestPart.Question);
        Assert.Equal(("", true), (h.Text("QuestionBox"), h.IsChosen("ConciseOption")));
    });

    // The state can be older than the last key. A redraw must not take a word back.
    [Fact]
    public void Show_NeverWritesIntoAField() => RequestHost.Use(h => {
        h.Ready();
        h.Set("QuestionBox", "Who is told last?");
        h.Open(RequestPart.Server);
        h.Set("PortBox", "80x");
        h.Give(h.State with { Port = 9000, Question = "Another one?" });
        Assert.Equal(("80x", "Who is told last?"), (h.Text("PortBox"), h.Editor.Question));
    });

    // The profile can change outside, with Use or Restore.
    [Fact]
    public void Show_FollowsTheProfileOfTheProject() => RequestHost.Use(h => {
        h.Ready();
        h.Give(h.State with { Profile = AnswerProfile.Explain });
        Assert.Equal((AnswerProfile.Explain, true), (h.Editor.Profile, h.IsChosen("ExplainOption")));
        Assert.Empty(h.Events);
    });

    [Fact]
    public void Case_BringsItsQuestionAndNeedsAFreshFileAndServer() => RequestHost.Use(h => {
        h.Ready();
        h.Open(RequestPart.File);
        h.Choose("WslOption");
        h.Set("WslPathBox", "/shop/Policy.md");
        h.Events.Clear();
        var opened = new ProjectCase(RequestHost.Source().Reference, new string('a', 64), "When is it urgent?", "When all lost access.", 1, 2, AnswerProfile.Explain);
        h.Begin(new ProjectState { Case = opened, Question = opened.Question, Profile = opened.Profile, Port = 8081 });
        Assert.Equal(("Windows ", 8081, "When is it urgent?", AnswerProfile.Explain), (h.Choice, h.Editor.Port, h.Editor.Question, h.Editor.Profile));
        Assert.Equal((false, false, false, RequestPart.File), (h.Editor.HasFileDraft, h.Editor.FileIsCurrent, h.Editor.ServerIsCurrent, h.Editor.Missing));
        Assert.Equal(("", "UseFileButton"), (h.Text("WindowsPathBox"), h.MainActions()));
        Assert.Empty(h.Events);
        h.Choose("WslOption");
        Assert.Equal("", h.Text("WslPathBox"));
        h.UseFile();
        h.CheckServer(8081);
        Assert.Equal(("", "When is it urgent?"), (h.Editor.MissingText, h.Text("QuestionBox")));
    });

    // The real session with files and a server that exist only here. The first try finds no file, and the second needs no new text.
    [Fact]
    public void Session_GetsExactlyTheRequestOfThePerson() => RequestHost.Use(h => {
        var files = new PretendFiles();
        var llama = new PretendLlama();
        TimeSpan time = TimeSpan.FromSeconds(15);
        var session = new ProjectSession(new ProjectFiles(files), new ModelServer(llama.Connect, time, time), time);
        RequestEditor editor = h.Editor;
        Task<ProjectProblem?>? step = null;
        session.Changed += (_, _) => editor.Show(session.State, WorkspaceLayout.Normal);
        editor.Edited += part => {
            if (part == RequestPart.Server) session.SetPort(editor.Port);
            if (part == RequestPart.Question) session.SetQuestion(editor.Question);
            if (part == RequestPart.Profile) session.ChooseProfile(editor.Profile);
        };
        editor.Asked += intent => step = intent switch {
            RequestIntent.UseFile when editor.File.Distribution is { } name => session.ChooseWslFileAsync(name, editor.File.Path),
            RequestIntent.UseFile => session.ChooseFileAsync(editor.File.Path),
            RequestIntent.CheckServer => session.CheckServerAsync(),
            RequestIntent.Review => session.ReviewAsync(),
            _ => null
        };

        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu");
        h.Set("WslPathBox", "/shop/Policy.md");
        int early = files.Steps.Count;
        h.Press("UseFileButton");
        ProjectProblem? missed = h.Wait(step);
        Assert.Equal((ProjectProblem.FileNotFound, false, "/shop/Policy.md"), (missed, editor.FileIsCurrent, h.Text("WslPathBox")));

        files.Add(FileReference.ReadWsl("Ubuntu", "/shop/Policy.md", ".md"), "One\nTwo\nThree\n");
        h.Press("UseFileButton");
        ProjectProblem? read = h.Wait(step);
        h.Set("PortBox", "8081");
        int asked = llama.Connections;
        h.Press("CheckServerButton");
        ProjectProblem? checkedServer = h.Wait(step);
        h.Set("QuestionBox", "Who is\r\ntold first?");
        h.Choose("ExplainOption");
        h.Press("ReviewButton");
        ProjectProblem? reviewed = h.Wait(step);
        Assert.Equal((null, null, null), (read, checkedServer, reviewed));
        SendReview? review = session.State.ToSend;
        Assert.Equal(("Policy.md", "Ubuntu", 8081, "Who is\r\ntold first?", AnswerProfile.Explain),
            (review?.FileName, review?.Source.Reference.Distribution, review?.Port, review?.Question, review?.Profile));
        Assert.Equal((0, 0, 0), (early, asked, llama.Sends));
    });
}
