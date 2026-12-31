using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// What comes over a page or takes the place of a part: the page of an answer, the tools and a decision. Each waits for the person,
// and what no longer counts never comes.
public class ProjectLayerTests {
    // The answer comes while the focus waits at Stop. The person presses nothing, and the page of the answer takes the place of its text.
    [Fact]
    public void AnswerPage_ShowsWithoutAPress() => Desk.Start(d => {
        d.Computer.HasBrowser = true;
        TaskCompletionSource reply = d.SendAndWait();
        Assert.Equal("StopButton", d.Focus);
        reply.SetResult();
        d.Rest();
        PretendBrowser browser = Assert.Single(d.Computer.Browsers);
        Assert.Equal((false, "No. Offer a repair."), (browser.Element.IsVisible, d.Reply()));
        browser.Ready();
        d.Settle();
        browser.Load();
        d.Settle();
        Assert.True(browser.Element.IsVisible, "The page of the answer waits behind its text.");
        Assert.Equal("", d.Reply());
        Assert.True(d.Focused is { IsVisible: true, IsEnabled: true }, "The focus is on nothing that shows.");
        d.Click("PlainTextButton");
        Assert.Equal((false, "No. Offer a repair."), (browser.Element.IsVisible, d.Reply()));
    });

    [Fact]
    public void AnswerPage_LeavesTheTextToAPersonWhoUsesIt() => Desk.Start(d => {
        d.Computer.HasBrowser = true;
        d.GetAnswer();
        PretendBrowser browser = Assert.Single(d.Computer.Browsers);
        TextBox text = d.Part<TextBox>("AnswerText");
        d.FocusOn(text);
        text.Select(4, 5);
        browser.Ready();
        d.Settle();
        browser.Load();
        d.Settle();
        Assert.Equal((false, "Offer", "AnswerText"), (browser.Element.IsVisible, text.SelectedText, d.Focus));
    });

    [Fact]
    public void SecondAnswer_HasItsOwnPageAndBothGoWithTheWindow() => Desk.Start(d => {
        d.Computer.HasBrowser = true;
        d.GetAnswer();
        d.SaveCase();
        d.Computer.Llama.Reply = PretendLlama.Cited("No. The limit is over, so offer a repair.", 4, 4);
        d.Click("ReviewOtherButton");
        d.Rest();
        d.Decide();
        Assert.Equal(2, d.Computer.Browsers.Count);
        foreach (PretendBrowser browser in d.Computer.Browsers) {
            browser.Ready();
            d.Settle();
            browser.Load();
            d.Settle();
        }
        Assert.Contains("No. Offer a repair.", Assert.Single(d.Computer.Browsers[0].Pages));
        Assert.Contains("The limit is over", Assert.Single(d.Computer.Browsers[1].Pages));
        d.Shell.Close();
        Assert.All(d.Computer.Browsers, browser => Assert.Equal(1, browser.Disposals));
    });

    // The person looks for a tool. A decision would take the keys away from them.
    [Fact]
    public void Review_ThatEndsBehindTheToolsWaitsForThem() => Desk.Start(d => {
        using Hang hang = new();
        d.Prepare();
        hang.Keep(d.Computer.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        d.Shortcut(Key.K, ModifierKeys.Control);
        d.Write("SearchBox", "plan");
        hang.Dispose();
        d.Rest();
        Assert.Equal(("none", true, "SearchBox", "plan"), (d.Decision, d.Sees("FinderPanel"), d.Focus, d.Part<TextBox>("SearchBox").Text));
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        Assert.Equal((false, "none"), (d.Sees("FinderPanel"), d.Decision));
        Assert.Equal(("The review is ready", "Open the review"), (d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
        d.Click("NextButton");
        Assert.StartsWith("Send to the local model?", d.Decision);
        Assert.Equal(0, d.Computer.Llama.Sends);
    });

    // Another decision is open. Its buttons must not change their meaning under the pointer.
    [Fact]
    public void Review_ThatEndsUnderAnotherDecisionWaitsForIt() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        d.GetAnswer();
        d.SaveCase();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", "Who can approve a refund?");
        hang.Keep(pc.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        pc.Pick(StandInComputer.Place);
        d.GoTo("CaseResult");
        string decision = d.Decision;
        Assert.StartsWith("This replaces the current project", decision);
        hang.Dispose();
        d.Rest();
        Assert.Equal((decision, "Open the case", 1), (d.Decision, d.NameOf(d.Part<Button>("SheetActionButton")), pc.Projects.Count));
        d.Click("SheetCancelButton");
        Assert.Equal(("none", "The review is ready", "Open the review"), (d.Decision, d.Read("WorkTitle"), d.NameOf(d.Part<Button>("NextButton"))));
    });

    // A review that the person stopped or replaced opens no decision, and it moves nothing.
    [Theory]
    [InlineData("StopButton")]
    [InlineData("StartOverButton")]
    [InlineData("OpenCaseButton")]
    public void Review_ThatIsDroppedOpensNothing(string way) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        d.GetAnswer();
        d.SaveCase();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", "Who can approve a refund?");
        hang.Keep(pc.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        if (way == "StopButton") {
            d.Click(way);
        } else {
            if (way == "OpenCaseButton") pc.Pick(StandInComputer.Place);
            d.GoTo("HomeResult");
            d.Click(way);
            d.Click("SheetActionButton");
            d.Rest();
        }
        (string at, string focus, bool hasBar) = (d.At, d.Focus, d.Sees("WorkBar"));
        hang.Dispose();
        d.Rest();
        Assert.Equal(("none", at, focus, hasBar), (d.Decision, d.At, d.Focus, d.Sees("WorkBar")));
        Assert.Equal((1, null), (pc.Llama.Sends, pc.State.ToSend));
    });

    [Fact]
    public void PageKeys_LeaveThePageBehindTheTools() => Desk.Use(d => {
        ScrollViewer behind = d.View.Page;
        Assert.True(behind.ScrollableHeight > 0, "The whole page fits, so no key can move it.");
        double offset = behind.VerticalOffset;
        d.Shortcut(Key.K, ModifierKeys.Control);
        d.Hit(d.Part<TextBox>("SearchBox"), Key.PageDown);
        Assert.Equal((offset, "SearchBox"), (behind.VerticalOffset, d.Focus));
    }, Desk.Narrow, Desk.Low);

    // A save has no Stop, and nothing can take its place. So these buttons say what runs, and no file window opens for nothing.
    [Theory]
    [InlineData("StartOverButton")]
    [InlineData("OpenCaseButton")]
    public void Press_DuringASaveSaysWhatRuns(string button) => Desk.Start(d => {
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
        List<string> said = d.Listen();
        d.Click(button);
        Assert.Equal(("none", "place for case.forgecase"), (d.Decision, string.Join(", ", pc.Windows)));
        Assert.Equal("Forge saves the case.", Assert.Single(said));
        hang.Dispose();
        d.Rest();
        Assert.Equal((1, true), (pc.Projects.Count, pc.HasCase()));
    });

    [Fact]
    public void FileWindow_ThatIsCancelledKeepsTheTypedPath() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        d.Click("BrowseButton");
        Assert.Equal((StandInComputer.WindowsRules, "BrowseButton", false), (d.Part<TextBox>("WindowsPathBox").Text, d.Focus, d.Sees("WorkBar")));
        Assert.Equal("file", string.Join(", ", d.Computer.Windows));
    });

    // The way back after a second answer that does not count. It leads to the button and presses nothing.
    [Fact]
    public void ReturnToAnswer_OnlyMovesTheFocus() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.SaveCase();
        pc.Llama.Reply = PretendLlama.Cited("Yes.", 40, 41);
        d.Click("ReviewOtherButton");
        d.Rest();
        d.Decide();
        (int connections, int windows) = (pc.Llama.Connections, pc.Windows.Count);
        Assert.Equal("Return to answer", d.NameOf(d.Part<Button>("NextButton")));
        d.GoTo("PlanResult");
        d.Click("NextButton");
        d.Rest();
        Assert.Equal(("project", "none", "ReviewOtherButton"), (d.At, d.Decision, d.Focus));
        Assert.Equal((connections, windows, 2), (pc.Llama.Connections, pc.Windows.Count, pc.Llama.Sends));
        Assert.Equal("The answer names lines that are not there", d.Read("WorkTitle"));
    });
}
