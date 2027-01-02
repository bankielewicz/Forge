using System.Threading.Tasks;
using System.Windows.Controls;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// Cases and new projects. Nothing of the person goes away without a decision.
public class ProjectCaseTests {
    [Fact]
    public void PlaceWindow_ThatIsCancelledSavesNothing() => Desk.Start(d => {
        d.GetAnswer();
        d.WriteExpected();
        d.Click("ReviewCaseButton");
        Assert.Equal(("none", "place for case.forgecase", false), (d.Decision, string.Join(", ", d.Computer.Windows), d.Computer.HasCase()));
        Assert.Equal((StandInComputer.Expected, "Reviewed. Not saved yet."), (d.Part<TextBox>("ExpectedBox").Text, d.Read("CaseStatus")));
    });

    [Fact]
    public void Save_NeverReplacesAFileAndOffersAnotherPlace() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        byte[] before = pc.Files.Add(ProjectFiles.Case(StandInComputer.Place), "A file of the person").Bytes;
        d.GetAnswer();
        d.SaveCase();
        Assert.Equal(("The name is already taken", "Choose another place"), (d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        Assert.Same(before, pc.Case().Bytes);
        pc.Pick(StandInComputer.OtherPlace);
        d.Click("NextButton");
        Assert.StartsWith("New file: " + StandInComputer.OtherPlace, d.Facts());
        d.Decide();
        Assert.Equal((true, $"Saved in {StandInComputer.OtherPlace}."), (pc.HasCase(StandInComputer.OtherPlace), d.Read("CaseStatus")));
        Assert.Same(before, pc.Case().Bytes);
    });

    [Fact]
    public void Case_ThatIsNotClearLeavesTheWork() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        pc.Files.Add(ProjectFiles.Case(StandInComputer.OtherPlace), "This is no case.");
        d.GetAnswer();
        d.GoTo("HomeResult");
        pc.Pick(StandInComputer.OtherPlace);
        d.Click("OpenCaseButton");
        d.Decide();
        Assert.Equal(("start page", "The case file is not clear", "Open another case"), (d.At, d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        Assert.Contains("The current project did not change.", d.Read("WorkDetail"));
        d.Click("NextButton");
        Assert.Equal(("none", "case, case"), (d.Decision, string.Join(", ", pc.Windows)));
        d.Click("PrimaryButton");
        Assert.Equal(("project", "No. Offer a repair."), (d.At, d.Reply()));
    });

    [Fact]
    public void StartOver_AsksFirstAndBeginsAnew() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.WriteExpected();
        d.GoTo("HomeResult");
        d.Click("StartOverButton");
        Assert.StartsWith("This replaces the current project", d.Decision);
        Assert.Contains("The expected answer that you wrote is not saved.", d.DecisionText());
        d.Click("SheetCancelButton");
        Assert.Equal(("none", "StartOverButton", 1), (d.Decision, d.Focus, pc.Projects.Count));
        d.Click("StartOverButton");
        d.Click("SheetActionButton");
        Assert.Equal(("start page", "PrimaryButton", 2), (d.At, d.Focus, pc.Projects.Count));
        Assert.Equal(("Ask about a file", "no file, no server, no answer"), (d.NameOf(d.Part<Button>("PrimaryButton")), pc.Holds));
        d.Click("PrimaryButton");
        Assert.Equal(("", false, false), (d.Part<TextBox>("WindowsPathBox").Text, d.Sees("FirstAnswer"), d.Sees("WorkBar")));
    });

    [Fact]
    public void StartOver_NamesATypedPathToo() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        d.GoTo("HomeResult");
        d.Click("StartOverButton");
        Assert.StartsWith("This replaces the current project", d.Decision);
        Assert.Contains("The path that you typed is not used yet.", d.DecisionText());
        Assert.Equal(StandInComputer.Nothing, d.Computer.Uses);
    });

    [Fact]
    public void StartOver_DuringASendStopsItAndALateAnswerStaysOut() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        TaskCompletionSource reply = d.SendAndWait();
        d.GoTo("HomeResult");
        d.Click("StartOverButton");
        Assert.StartsWith("This replaces the current project", d.Decision);
        d.Click("SheetActionButton");
        Assert.Equal((2, "start page", false), (pc.Projects.Count, d.At, d.Sees("WorkBar")));
        reply.SetResult();
        d.Settle();
        Assert.Equal((null, ProjectWork.None, "no file, no server, no answer"), (pc.Projects[0].State.Answer, pc.Projects[0].State.Work, pc.Holds));
        Assert.Equal(("start page", false), (d.At, d.Sees("WorkBar")));
    });

    [Fact]
    public void StartOver_WaitsForASave() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        d.GetAnswer();
        d.WriteExpected();
        pc.Pick(StandInComputer.Place);
        d.Click("ReviewCaseButton");
        pc.Files.Made = file => hang.Keep(file);
        d.Click("SheetActionButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not save the case.");
        d.GoTo("HomeResult");
        d.Click("StartOverButton");
        Assert.Equal(("none", "Forge saves the case", false), (d.Decision, d.Read("WorkTitle"), d.Sees("StopButton")));
        Assert.Equal("place for case.forgecase", string.Join(", ", pc.Windows));
        hang.Dispose();
        d.Rest();
        Assert.Equal((1, true), (pc.Projects.Count, pc.HasCase()));
        d.Click("StartOverButton");
        Assert.StartsWith("This replaces the current project", d.Decision);
    });

    [Fact]
    public void Case_OpenedDuringASendStopsItAfterAQuestion() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.SaveCase();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", "Who can approve a refund?");
        TaskCompletionSource reply = d.SendAndWait();
        pc.Pick(StandInComputer.Place);
        d.GoTo("CaseResult");
        Assert.StartsWith("This replaces the current project", d.Decision);
        Assert.Equal((ProjectWork.Sending, 1), (pc.State.Work, pc.Projects.Count));
        d.Decide();
        Assert.Equal(("project", false, StandInComputer.Expected), (d.At, d.Sees("FirstAnswer"), d.Part<TextBox>("ReviewedText").Text));
        reply.SetResult();
        d.Settle();
        Assert.Equal((2, ProjectWork.None, StandInComputer.Question), (pc.Projects.Count, pc.Projects[0].State.Work, pc.Projects[0].State.Answer?.Question));
        Assert.Equal((false, false), (d.Sees("FirstAnswer"), d.Sees("WorkBar")));
    });

    [Fact]
    public void Case_OpeningNamesWhatIsNotUsedYet() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        pc.Pick(StandInComputer.Place);
        d.GoTo("CaseResult");
        Assert.StartsWith("This replaces the current project", d.Decision);
        Assert.Contains("The path that you typed is not used yet.", d.DecisionText());
        Assert.Equal((1, "0 file steps, 0 connections, 1 file windows, 0 browsers"), (pc.Projects.Count, pc.Uses));
        d.Click("SheetCancelButton");
        Assert.Equal(StandInComputer.WindowsRules, d.Part<TextBox>("WindowsPathBox").Text);
    });

    [Theory]
    [InlineData(StandInComputer.Rules, "", "The file is still the same.")]
    [InlineData(StandInComputer.Rules, "Other rules", "The file changed.")]
    [InlineData("/shop/Copy.md", "Other rules", "This is another file.")]
    public void Case_SaysHowTheChosenFileStandsToIt(string path, string text, string words) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.SaveCase();
        pc.Pick(StandInComputer.Place);
        d.GoTo("CaseResult");
        d.Decide();
        Assert.StartsWith("The file of the case is not checked.", d.Read("CaseNote"));
        if (text.Length > 0) pc.Put(path, text);
        d.ChooseFile(path);
        Assert.StartsWith(words, d.Read("CaseNote"));
    });
}
