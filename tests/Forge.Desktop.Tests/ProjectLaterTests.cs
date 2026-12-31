using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// What comes late belongs to the project and the moment it was asked in. It never speaks for a new project, and it never takes the place
// of another question.
public class ProjectLaterTests {
    [Fact]
    public void AnswerInTheBar_GoesWithItsProject() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        TaskCompletionSource reply = d.SendAndWait();
        d.GoTo("HomeResult");
        reply.SetResult();
        d.Rest();
        Assert.Equal(("start page", "The answer is ready", "Go to the answer"), (d.At, d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        int connections = pc.Llama.Connections;
        d.Click("StartOverButton");
        Assert.StartsWith("This replaces the current project", d.Decision);
        d.Click("SheetActionButton");
        Assert.Equal((2, "no file, no server, no answer", "start page"), (pc.Projects.Count, pc.Holds, d.At));
        Assert.Equal(("(hidden)", false, false), (d.Read("WorkTitle"), d.Sees("WorkBar"), d.Sees("NextButton")));
        Assert.Equal(("Ask about a file", "PrimaryButton", false), (d.NameOf(d.Part<Button>("PrimaryButton")), d.Focus, d.Sees("StartOverButton")));
        d.Click("PrimaryButton");
        Assert.Equal(("project", false, false), (d.At, d.Sees("FirstAnswer"), d.Sees("WorkBar")));
        Assert.Equal((1, connections), (pc.Llama.Sends, pc.Llama.Connections));
    });

    // A file window of Windows lets the rest of the program go on. The review ends in that time.
    [Fact]
    public void Review_ThatEndsBehindAFileWindowWaitsForTheChoice() => Desk.Start(d => {
        const string question = "Who can approve a refund?";
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        d.GetAnswer();
        d.SaveCase();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", question);
        hang.Keep(pc.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        // The window catches what a file window throws. So this only takes notes, and the test reads them after it.
        ProjectWork before = ProjectWork.None;
        bool hasReview = false;
        int connections = 0;
        string focusBefore = "", focusAfter = "", behind = "";
        Exception? fault = null;
        pc.WhileOpen = () => fault = Record.Exception(() => {
            (before, focusBefore) = (pc.State.Work, d.Focus);
            hang.Dispose();
            d.Rest();
            (hasReview, connections, behind, focusAfter) = (pc.State.ToSend is not null, pc.Llama.Connections, d.Decision, d.Focus);
        });
        pc.Pick(StandInComputer.Place);
        d.GoTo("CaseResult");
        Assert.Null(fault);
        Assert.Equal((ProjectWork.Reviewing, true), (before, hasReview));
        Assert.Equal(("none", focusBefore), (behind, focusAfter));

        Assert.StartsWith("This replaces the current project", d.Decision);
        Assert.Equal(("Open the case", "SheetCancelButton"), (d.NameOf(d.Part<Button>("SheetActionButton")), d.Focus));
        d.Click("SheetCancelButton");
        Assert.Equal(("none", "The review is ready", "Open the review"), (d.Decision, d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        Assert.Equal((focusBefore, 1, "place for case.forgecase, case"), (d.Focus, pc.Projects.Count, string.Join(", ", pc.Windows)));
        d.Click("NextButton");
        Assert.StartsWith("Send to the local model?", d.Decision);
        Assert.Contains(question, d.Facts());
        Assert.Equal((1, connections), (pc.Llama.Sends, pc.Llama.Connections));
    });
}
