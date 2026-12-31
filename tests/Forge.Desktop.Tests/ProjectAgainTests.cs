using System;
using System.Linq;
using System.Net;
using System.Windows.Controls;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The person has an answer and asks about something else on the same file. The answer, its passage and the words that the person wrote
// stay until a new answer takes their place. The window names each loss before the question goes out.
public class ProjectAgainTests {
    private const string Reply = "No. Offer a repair.", Other = "Who can approve a refund?", Edited = "No. Offer a repair and write down the day.";
    private const string Loss = "The expected answer that you wrote is not saved. A new answer removes it.";

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void AskAgain_LeavesOneMainActionBesideTheAnswer(string layout) => Desk.Start(d => {
        d.Choose(layout);
        d.GetAnswer();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", Other);
        Assert.Equal(("ReviewButton", Reply), (d.MainActions(), d.Reply()));
        d.Click("FirstPassageButton");
        Assert.Contains(StandInComputer.Lines[3], d.Part<TextBox>("FirstPassageText").Text);
        Assert.Equal(("ReviewButton", Reply), (d.MainActions(), d.Reply()));
    });

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void AskAgain_FitsBesideTheAnswer(string layout) => Desk.Start(d => {
        d.Choose(layout);
        d.GetAnswer();
        d.WriteExpected();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", Other);
        string[] hash = layout == "Developer" ? new[] { d.Computer.State.Source!.Sha256 } : Array.Empty<string>();
        DrawnParts.Fit(d, "ProjectPage", "ReviewButton", new (double, double)[] { (984, 601), (1120, 670), (1344, 861), (1920, 1080), (984, 601) }, hash);
        Assert.Equal((Other, StandInComputer.Expected), (d.Part<TextBox>("QuestionBox").Text, Expected(d)));
    });

    // The same holds for words that nobody saved and for a saved case that the person has changed since.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Send_NamesTheExpectedAnswerThatGoes(bool isSavedBefore) => Desk.Start(d => {
        WriteAndAskAgain(d, isSavedBefore);
        d.AskForReview();
        Assert.StartsWith("Send to the local model?", d.Decision);
        Assert.Contains(Loss, d.DecisionText());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Send_ThatIsCancelledKeepsTheExpectedAnswerAndTheReply(bool isSavedBefore) => Desk.Start(d => {
        WriteAndAskAgain(d, isSavedBefore);
        d.AskForReview();
        d.Click("SheetCancelButton");
        d.Rest();
        Assert.Equal(("none", isSavedBefore ? Edited : StandInComputer.Expected, Reply), (d.Decision, Expected(d), d.Reply()));
        Assert.Equal((1, Other), (d.Computer.Llama.Sends, d.Part<TextBox>("QuestionBox").Text));
    });

    // The warning is true: the words belong to the answer that goes.
    [Fact]
    public void Answer_ToAnotherQuestionTakesTheExpectedAnswerAway() => Desk.Start(d => {
        WriteAndAskAgain(d, isSavedBefore: false);
        d.Computer.Llama.Reply = PretendLlama.Cited("The duty lead.", 5, 5);
        d.AskForReview();
        d.Decide();
        Assert.Equal(("The duty lead.", ""), (d.Reply(), Expected(d)));
    });

    [Theory]
    [InlineData("nothing is written")]
    [InlineData("the case is saved")]
    [InlineData("the question is the same")]
    [InlineData("the other profile answers")]
    public void Send_NamesNoLossWhen(string state) => Desk.Start(d => {
        d.GetAnswer();
        if (state == "the question is the same") d.WriteExpected();
        else if (state != "nothing is written") d.SaveCase();
        if (state == "the other profile answers") {
            d.Write("ExpectedBox", Edited);
            d.Click("ReviewOtherButton");
            d.Rest();
        } else {
            d.Click("AskAgainButton");
            if (state != "the question is the same") d.Write("QuestionBox", Other);
            d.AskForReview();
        }
        string before = Expected(d);
        Assert.StartsWith("Send", d.Decision);
        Assert.DoesNotContain("expected answer", d.DecisionText());
        if (state is "nothing is written" or "the case is saved") return;
        d.Decide();
        Assert.Equal((2, before), (d.Computer.Llama.Sends, Expected(d)));
    });

    // None of these brings a new answer. So the words of the person stay.
    [Theory]
    [InlineData("another layout")]
    [InlineData("a save that is cancelled")]
    [InlineData("a name that is taken")]
    [InlineData("a question that fails")]
    public void ExpectedAnswer_StaysAfter(string what) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.WriteExpected();
        if (what == "another layout") {
            foreach (string layout in new[] { "Simple", "Developer", "Normal" }) d.Choose(layout);
        } else if (what == "a question that fails") {
            d.Click("AskAgainButton");
            d.Write("QuestionBox", Other);
            pc.Llama.Instead["POST /v1/chat/completions"] = () => PretendLlama.Json("{}", HttpStatusCode.InternalServerError);
            d.AskForReview();
            d.Decide();
        } else {
            pc.Pick(StandInComputer.Place);
            if (what == "a name that is taken") pc.Files.Add(ProjectFiles.Case(StandInComputer.Place), "A file of the person");
            d.Click("ReviewCaseButton");
            d.Click(what == "a name that is taken" ? "SheetActionButton" : "SheetCancelButton");
            d.Rest();
        }
        Assert.Equal((StandInComputer.Expected, Reply), (Expected(d), d.Reply()));
    });

    private static void WriteAndAskAgain(Desk d, bool isSavedBefore) {
        d.GetAnswer();
        if (isSavedBefore) {
            d.SaveCase();
            d.Write("ExpectedBox", Edited);
        } else {
            d.WriteExpected();
        }
        d.Click("AskAgainButton");
        d.Write("QuestionBox", Other);
    }

    // What the person wrote, also while a decision or a closed part hides it.
    private static string Expected(Desk d) => Desk.All<TextBox>(d.View).Single(box => box.Name == "ExpectedBox").Text;
}
