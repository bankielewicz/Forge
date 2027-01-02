using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// What an edit, a change on the computer and a late result do to the steps of a project.
public class ProjectStepTests {
    [Theory]
    [InlineData("8081")]
    [InlineData("80a")]
    [InlineData("")]
    public void Port_ThatChangesNeedsANewCheck(string port) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        d.Click("OpenServerButton");
        d.Write("PortBox", port);
        Assert.Equal("Rules.md, no server, no answer", pc.Holds);
        d.Write("PortBox", "8080");
        Assert.Equal("Rules.md, no server, no answer", pc.Holds);
        d.Click("OpenQuestionButton");
        d.AskForReview();
        Assert.Equal(("none", "PortBox", 1), (d.Decision, d.Focus, pc.Llama.Connections));
    });

    [Fact]
    public void Port_ThatIsNoneAsksNobody() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.ChooseFile();
        d.CheckServer("80a");
        Assert.Equal(("This is no port", 0), (d.Read("WorkTitle"), d.Computer.Llama.Connections));
        d.Click("NextButton");
        Assert.Equal(("PortBox", "80a"), (d.Focus, d.Part<TextBox>("PortBox").Text));
    });

    [Fact]
    public void Port_ThatThePersonChoseIsTheOneThatIsAsked() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.ChooseFile();
        d.CheckServer("8099");
        d.Write("QuestionBox", StandInComputer.Question);
        d.AskForReview();
        Assert.Contains("Server: 127.0.0.1:8099", d.Facts());
    });

    [Fact]
    public void File_ThatChangedIsNotSent() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        pc.Put(StandInComputer.Rules, "Other rules");
        d.AskForReview();
        Assert.Equal(("The file is not the same any more", "none", 0), (d.Read("WorkTitle"), d.Decision, pc.Llama.Sends));
        d.Click("NextButton");
        Assert.Equal(("DistributionBox", StandInComputer.Rules), (d.Focus, d.Part<TextBox>("WslPathBox").Text));
    });

    [Fact]
    public void Model_ThatChangedAfterTheReviewGetsNothing() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        d.AskForReview();
        pc.Llama.Model = "other-7b";
        d.Decide();
        Assert.Equal(("The server is not the same any more", "none", 0), (d.Read("WorkTitle"), d.Decision, pc.Llama.Sends));
        Assert.Equal("Rules.md, no server, no answer", pc.Holds);
    });

    [Fact]
    public void Answer_ThatNamesOtherLinesDoesNotCount() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        pc.Llama.Reply = PretendLlama.Cited("No.", 40, 41);
        d.GetAnswer();
        Assert.Equal(("The answer names lines that are not there", "Rules.md, lamp-7b, no answer", 1), (d.Read("WorkTitle"), pc.Holds, pc.Llama.Sends));
        Assert.Equal((false, false), (d.Sees("FirstAnswer"), d.Sees("ExpectedBox")));
    });

    [Fact]
    public void Answer_ThatComesElsewhereMovesNobody() => Desk.Start(d => {
        TaskCompletionSource reply = d.SendAndWait();
        d.GoTo("PlanResult");
        d.FocusOn(d.View.HereBox);
        reply.SetResult();
        d.Rest();
        Assert.Equal(("calculator", "HereBox"), (d.At, d.Focus));
        Assert.Equal(("The answer is ready", "Go to the answer"), (d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        d.Click("NextButton");
        Assert.Equal(("project", "No. Offer a repair.", "(hidden)"), (d.At, d.Reply(), d.Read("WorkTitle")));
    });

    [Fact]
    public void Review_ThatEndsElsewhereWaitsInTheProject() => Desk.Start(d => {
        using Hang hang = new();
        d.Prepare();
        hang.Keep(d.Computer.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        d.GoTo("PlanResult");
        d.FocusOn(d.View.HereBox);
        hang.Dispose();
        d.Rest();
        Assert.Equal(("calculator", "none", "HereBox"), (d.At, d.Decision, d.Focus));
        Assert.Equal(("The review is ready", "Open the review"), (d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        d.Click("NextButton");
        Assert.StartsWith("Send to the local model?", d.Decision);
        Assert.Equal(("project", 0), (d.At, d.Computer.Llama.Sends));
    });

    [Fact]
    public void Steps_AreSaidOnce() => Desk.Start(d => {
        d.Click("PrimaryButton");
        List<string> said = d.Listen();
        d.ChooseFile();
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
        d.AskForReview();
        d.Decide();
        Assert.Equal(new[] {
            "Forge reads the file.", "The file is ready. Rules.md, 8 lines.",
            "Forge checks the server.", "The server is ready. lamp-7b on port 8080.",
            "Forge prepares the review.", "Send to the local model? This sends the question and the text of the file one time.",
            "The model works on the answer.", "The answer is ready. It names line 4."
        }, said);
    });

    [Fact]
    public void Refusal_IsSaidOnceWithItsReason() => Desk.Start(d => {
        d.Click("PrimaryButton");
        List<string> said = d.Listen();
        d.ChooseFile("/shop/Missing.md");
        Assert.Equal(2, said.Count);
        Assert.StartsWith("The file is not there. ", said[1]);
        Assert.Equal($"{d.Read("WorkTitle")}. {d.Read("WorkDetail")}", said[1]);
    });

    [Fact]
    public void Stop_IsSaidOnce() => Desk.Start(d => {
        d.SendAndWait();
        List<string> said = d.Listen();
        d.Click("StopButton");
        d.Rest();
        string only = Assert.Single(said);
        Assert.StartsWith("The step was stopped. ", only);
        Assert.Equal($"{d.Read("WorkTitle")}. {d.Read("WorkDetail")}", only);
    });

    [Fact]
    public void Save_IsSaidOnce() => Desk.Start(d => {
        d.GetAnswer();
        d.WriteExpected();
        List<string> said = d.Listen();
        d.Computer.Pick(StandInComputer.Place);
        d.Click("ReviewCaseButton");
        d.Decide();
        Assert.Equal(new[] { "Save this case? This makes one new file with the facts below.", "Forge saves the case.", "The case is saved." }, said);
    });

    [Fact]
    public void Step_ThatRunsGivesItsStopTheFocus() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang file = new();
        TaskCompletionSource server = new();
        d.Click("PrimaryButton");
        d.Take("WslOption");
        d.Write("DistributionBox", StandInComputer.Distribution);
        d.Write("WslPathBox", StandInComputer.Rules);
        file.Keep(pc.RulesFile);
        d.Click("UseFileButton");
        d.Wait(() => file.Here.IsCompleted, "Forge does not read the file.");
        Assert.Equal(("Forge reads the file", "StopButton"), (d.Read("WorkTitle"), d.Focus));
        file.Dispose();
        d.Rest();
        Assert.Equal(("(hidden)", "PortBox"), (d.Read("WorkTitle"), d.Focus));
        pc.Llama.BeforeAnswer = () => server.Task;
        d.Click("CheckServerButton");
        Assert.Equal(("Forge checks the server", "StopButton"), (d.Read("WorkTitle"), d.Focus));
        server.SetResult();
        d.Rest();
        Assert.Equal(("(hidden)", "QuestionBox"), (d.Read("WorkTitle"), d.Focus));
    });

    [Fact]
    public void SecondTry_ThatFailsLeavesTheFirstAnswer() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.SaveCase();
        pc.Llama.Reply = PretendLlama.Cited("Yes.", 40, 41);
        d.Click("ReviewOtherButton");
        d.Rest();
        d.Decide();
        Assert.Equal(("The answer names lines that are not there", "No. Offer a repair.", false), (d.Read("WorkTitle"), d.Reply(), d.Sees("SecondAnswer")));
        Assert.Equal((2, $"Saved in {StandInComputer.Place}."), (pc.Llama.Sends, d.Read("CaseStatus")));
        d.Click("NextButton");
        Assert.Equal(("project", "ReviewOtherButton"), (d.At, d.Focus));
    });

    [Fact]
    public void NextQuestion_KeepsTheAnswerUntilTheNewOneIsThere() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.Click("AskAgainButton");
        Assert.Equal("QuestionBox", d.Focus);
        d.Write("QuestionBox", "Who can approve a refund?");
        Assert.Equal("No. Offer a repair.", d.Reply());
        Assert.StartsWith("You changed the question. This answer is for the earlier one.", d.Read("DraftNote"));
        pc.Llama.Reply = PretendLlama.Cited("The duty lead.", 5, 5);
        d.AskForReview();
        d.Decide();
        Assert.Equal(("The duty lead.", "(hidden)", false), (d.Reply(), d.Read("DraftNote"), d.Sees("QuestionBox")));
        Assert.Equal((2, 1), (pc.Llama.Sends, pc.Projects.Count));
    });

    [Fact]
    public void CaseWindow_ThatFailsKeepsTheWork() => Desk.Start(d => {
        d.GetAnswer();
        d.WriteExpected();
        d.Computer.WindowFault = new InvalidOperationException("The file window does not open.");
        Exception? place = Record.Exception(() => d.Click("ReviewCaseButton"));
        Assert.Null(place);
        Assert.Equal(("Windows does not show the file window", "none", StandInComputer.Expected), (d.Read("WorkTitle"), d.Decision, d.Part<TextBox>("ExpectedBox").Text));
        Exception? open = Record.Exception(() => d.GoTo("CaseResult"));
        Assert.Null(open);
        Assert.Equal(("project", "Windows does not show the file window", "No. Offer a repair."), (d.At, d.Read("WorkTitle"), d.Reply()));
    });

    [Fact]
    public void FileWindow_ThatFailsKeepsTheWork() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        d.Computer.WindowFault = new InvalidOperationException("The file window does not open.");
        Exception? fault = Record.Exception(() => d.Click("BrowseButton"));
        Assert.Null(fault);
        Assert.Equal(("Windows does not show the file window", StandInComputer.WindowsRules), (d.Read("WorkTitle"), d.Part<TextBox>("WindowsPathBox").Text));
    });
}
