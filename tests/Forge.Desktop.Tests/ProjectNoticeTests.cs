using System;
using System.Collections.Generic;
using System.Net;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// A way in the bar leads out of the tools to a place that the person can use. A decision that takes words away says so where the
// person looks first, and in the words that a screen reader gets first.
public class ProjectNoticeTests {
    private const string Send = "send", StartOver = "start over", OpenCase = "open a case";
    private const string Expected = "The expected answer that you wrote is not saved.", Path = "The path that you typed is not used yet.";
    private const string Other = "Who can approve a refund?";

    [Theory]
    [InlineData(Desk.Narrow, Desk.Low)]
    [InlineData(Desk.Wide, Desk.Tall)]
    public void Refusal_LeadsFromTheToolsToTheField(double width, double height) => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.ChooseFile();
        d.Computer.Llama.Instead["GET /props"] = () => PretendLlama.Json("{}", HttpStatusCode.Unauthorized);
        d.CheckServer();
        d.Shortcut(Key.K, ModifierKeys.Control);
        AssertBarIsInReach(d, "Edit the port");
        d.Click("NextButton");
        TextBox port = d.Part<TextBox>("PortBox");
        Assert.Equal((false, "PortBox", true, true), (d.Sees("FinderPanel"), d.Focus, d.IsInView(port), d.IsReachable(port)));
    }, width, height);

    // The review ends while the person looks for a tool. The bar opens its decision, and the way back must not end under the tools.
    [Theory]
    [InlineData("Cancel")]
    [InlineData("Escape")]
    public void LateReview_GivesTheFocusBackToAPlaceInReach(string way) => Desk.Start(d => {
        using Hang hang = new();
        d.Prepare();
        hang.Keep(d.Computer.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        d.Shortcut(Key.K, ModifierKeys.Control);
        hang.Dispose();
        d.Rest();
        AssertBarIsInReach(d, "Open the review");
        d.Click("NextButton");
        Assert.StartsWith("Send to the local model?", d.Decision);
        Assert.Equal("SheetCancelButton", d.Focus);
        if (way == "Escape") d.Hit(d.Part<Button>("SheetCancelButton"), Key.Escape);
        else d.Click("SheetCancelButton");
        d.Rest();
        Assert.Equal(("none", 0), (d.Decision, d.Computer.Llama.Sends));
        Assert.True(d.Focused is { } place && d.IsReachable(place), $"The focus is on {d.Focus}, and the person cannot reach it.");
    });

    [Theory]
    [InlineData(Desk.Narrow, Desk.Low)]
    [InlineData(Desk.Wide, Desk.Tall)]
    public void Send_ShowsTheLossWithoutAScroll(double width, double height) => Desk.Start(d => {
        WriteWhatGoes(d, Send, Expected);
        Open(d, Send);
        AssertIsInView(d, Expected);
    }, width, height);

    [Theory]
    [InlineData(Send, Expected)]
    [InlineData(StartOver, Expected)]
    [InlineData(OpenCase, Expected)]
    [InlineData(StartOver, Path)]
    [InlineData(OpenCase, Path)]
    public void Decision_SaysTheLossOnce(string way, string loss) => Desk.Start(d => {
        WriteWhatGoes(d, way, loss);
        List<string> heard = d.Listen();
        string said = Open(d, way);
        Assert.Contains(loss, d.DecisionText());
        Assert.True(said.Split(loss).Length == 2, $"The loss is not said one time: {said}");
        Assert.Equal(said, Assert.Single(heard, words => words.Contains(loss, StringComparison.Ordinal)));
        string shown = d.DecisionText();
        Assert.Equal(shown.IndexOf(loss, StringComparison.Ordinal), shown.LastIndexOf(loss, StringComparison.Ordinal));
    });

    // Control: a short decision has room for its warning.
    [Theory]
    [InlineData(StartOver, Expected)]
    [InlineData(OpenCase, Expected)]
    [InlineData(StartOver, Path)]
    [InlineData(OpenCase, Path)]
    public void Replacement_ShowsTheLossWithoutAScroll(string way, string loss) => Desk.Start(d => {
        WriteWhatGoes(d, way, loss);
        Open(d, way);
        AssertIsInView(d, loss);
    }, Desk.Narrow, Desk.Low);

    // Control: a decision that only waits, or that the person cancels, takes nothing away.
    [Theory]
    [InlineData(Send)]
    [InlineData(StartOver)]
    [InlineData(OpenCase)]
    public void Decision_ThatWaitsKeepsTheExpectedAnswer(string way) => Desk.Start(d => {
        WriteWhatGoes(d, way, Expected);
        TextBox box = d.Part<TextBox>("ExpectedBox");
        Open(d, way);
        Assert.Equal((StandInComputer.Expected, 1, 1), (box.Text, d.Computer.Llama.Sends, d.Computer.Projects.Count));
        d.Click("SheetCancelButton");
        d.Rest();
        Assert.Equal((StandInComputer.Expected, 1, 1), (box.Text, d.Computer.Llama.Sends, d.Computer.Projects.Count));
    });

    // Control: without a loss there is no warning, neither to read nor to hear.
    [Theory]
    [InlineData(Send, "the question is the same")]
    [InlineData(Send, "the case is saved")]
    [InlineData(StartOver, "the case is saved")]
    public void Decision_WarnsOfNothingWhen(string way, string state) => Desk.Start(d => {
        d.GetAnswer();
        if (state == "the case is saved") d.SaveCase();
        else d.WriteExpected();
        if (way == Send) {
            d.Click("AskAgainButton");
            if (state == "the case is saved") d.Write("QuestionBox", Other);
        }
        List<string> heard = d.Listen();
        string said = Open(d, way);
        Assert.DoesNotContain("expected answer", said);
        Assert.DoesNotContain(Expected, string.Join("\n", heard));
        Assert.DoesNotContain(Path, string.Join("\n", heard));
        Assert.DoesNotContain(Path, d.DecisionText());
        Assert.DoesNotContain("expected answer", d.DecisionText());
    });

    // The person has something that the decision would take away: words for an answer, or a path that no step has used.
    private static void WriteWhatGoes(Desk d, string way, string loss) {
        if (loss == Path) {
            d.Click("PrimaryButton");
            d.Write("WindowsPathBox", StandInComputer.WindowsRules);
            return;
        }
        d.GetAnswer();
        d.WriteExpected();
        if (way != Send) return;
        d.Click("AskAgainButton");
        d.Write("QuestionBox", Other);
    }

    // Opens the decision and gives what was said for it. Words from before do not count.
    private static string Open(Desk d, string way) {
        string title = way == Send ? "Send to the local model?" : "This replaces the current project";
        if (way == StartOver) d.GoTo("HomeResult");
        if (way == OpenCase) d.Computer.Pick(StandInComputer.Place);
        List<string> said = d.Listen();
        if (way == Send) d.AskForReview();
        else if (way == StartOver) d.Click("StartOverButton");
        else d.GoTo("CaseResult");
        Assert.StartsWith(title, d.Decision);
        Assert.Equal("SheetCancelButton", d.Focus);
        return Assert.Single(said, text => text.StartsWith(title, StringComparison.Ordinal));
    }

    // The tools are open, and a pointer still hits the button in the bar.
    private static void AssertBarIsInReach(Desk d, string action) {
        Button next = d.Part<Button>("NextButton");
        Assert.Equal((true, "SearchBox", action, true), (d.Sees("FinderPanel"), d.Focus, d.NameOf(next), d.IsReachable(next)));
    }

    // The decision has the warning, and it stands in the part that shows before any scroll.
    private static void AssertIsInView(Desk d, string words) {
        Assert.Contains(words, d.DecisionText());
        bool isInView = false;
        foreach (TextBlock text in Desk.All<TextBlock>(d.Part<Grid>("SheetPanel"))) {
            if (!Desk.Shown(text) || !Desk.Plain(text.Text).Contains(words, StringComparison.Ordinal)) continue;
            Assert.Equal(0.0, Desk.PageOf(text)?.VerticalOffset);
            isInView |= d.IsInView(text);
        }
        Assert.True(isInView, $"The person must scroll to read: {words}");
    }
}
