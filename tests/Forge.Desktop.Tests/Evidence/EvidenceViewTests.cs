using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The first answer, the words that the person expects, and the reviewed case.
public class EvidenceViewTests {
    private const string Words = " No.\r\n\r\n\tOffer a repair. ";

    [Fact]
    public void Answer_ShowsItsFactsAndOneNextAction() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Show();
        Assert.Equal(("Concise answer", "Names line 4"), (h.Read("FirstTitle"), h.Read("FirstLines")));
        Assert.Equal((EvidenceProject.Question, "lamp-7b", "Notes.md"), (h.Read("QuestionText"), h.Read("ModelText"), h.Read("FileText")));
        Assert.True(h.FirstAnswer.IsVisible);
        Assert.False(h.SecondAnswer.IsVisible);
        Assert.Equal("FirstPassageButton", h.Buttons());
        Assert.Equal("main FirstPassageButton, entry FirstPassageButton", h.Next());
        Assert.True(h.Place("FirstPassageButton").Bottom <= h.Place(h.FirstAnswer).Top, "A long answer would push its action away.");
        Assert.Equal(("(hidden)", "(hidden)", "(hidden)"), (h.Read("ExpectedBox"), h.Read("ReviewedText"), h.Read("DraftNote")));
    });

    [Fact]
    public void Project_WithoutAnAnswerShowsNoPart() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Show();
        Assert.True(h.FirstAnswer.IsVisible);
        h.Show(new EvidenceProject().Choose().State);
        Assert.False(h.FirstAnswer.IsVisible);
        Assert.Equal(("", "(hidden)", "(hidden)"), (h.Buttons(), h.Read("QuestionText"), h.Read("ReviewedText")));
    });

    [Theory]
    [InlineData("Simple", false, false)]
    [InlineData("Normal", true, false)]
    [InlineData("Developer", true, true)]
    public void Layout_AddsOnlyDetail(string layout, bool hasPlace, bool hasServer) => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Lay(layout);
        Assert.Equal((EvidenceProject.Question, "lamp-7b", "Notes.md"), (h.Read("QuestionText"), h.Read("ModelText"), h.Read("FileText")));
        Assert.Equal(hasPlace ? "/shop in Ubuntu (WSL)" : "(hidden)", h.Read("PlaceText"));
        string[] server = { "127.0.0.1:8080", "b8000-0a1b2c3d", "8,192 tokens", h.Project.State.Answer!.Source.Sha256 };
        Assert.Equal(hasServer ? server : Enumerable.Repeat("(hidden)", 4), new[] { "ServerText", "BuildText", "ContextText", "HashText" }.Select(h.Read));
        Assert.Equal("FirstPassageButton", h.Buttons());
    });

    [Theory]
    [InlineData("click")]
    [InlineData("Enter")]
    [InlineData("Space")]
    public void Button_GivesOneExactIntent(string way) => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        EvidenceProject project = h.Project;
        void Gives(string button, object intent) {
            h.Press(button, way);
            Assert.Equal(new[] { intent }, h.TakeIntents());
        }

        h.Show();
        Gives("FirstPassageButton", project.State.Answer!);
        h.Passage(project.State.Answer!);
        h.Show();
        h.Fill("ExpectedBox", Words);
        Gives("ReviewCaseButton", Words);
        project.Review(Words);
        h.Saved = project.Save();
        h.Show();
        Gives("ReviewOtherButton", EvidenceAction.ReviewOther);
        Assert.Null(project.Second());
        h.Show();
        Gives("SecondPassageButton", project.State.OtherAnswer!);
        Gives("KeepFirstButton", EvidenceAction.KeepFirst);
        Gives("UseOtherButton", EvidenceAction.UseOther);
        Assert.Null(project.Session.UseOtherProfile());
        h.Show();
        Gives("RestoreButton", EvidenceAction.Restore);
    });

    [Fact]
    public void OnlyAButton_GivesAnIntent() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Show();
        h.Passage(h.Project.State.Answer!);
        h.Show();
        h.Fill("ExpectedBox", "No.");
        h.FocusOn("ExpectedBox");
        h.Hit(h.Get<TextBox>("ExpectedBox"), Key.Enter);
        foreach (string layout in new[] { "Simple", "Developer", "Normal" }) h.Lay(layout);
        h.Resize(984, 601);
        h.Paint(Theme.Daylight, false);
        Assert.Empty(h.TakeIntents());
        h.Press("ReviewCaseButton");
        Assert.Single(h.TakeIntents());
    });

    [Fact]
    public void BusyProject_KeepsTheFocusAndTakesNoAction() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            h.Show();
            h.Passage(project.State.Answer!);
            h.Fill("ExpectedBox", EvidenceProject.Expected);
            h.Get<TextBox>("ExpectedBox").Select(4, 5);
            h.FocusOn("ReviewOtherButton");
            project.HoldSecond();
            h.Show();
            foreach (string button in new[] { "ReviewOtherButton", "ReviewCaseButton" }) {
                foreach (string way in new[] { "click", "Enter", "Space" }) h.Press(button, way);
            }
            Assert.Empty(h.TakeIntents());
            TextBox box = h.Get<TextBox>("ExpectedBox");
            Assert.Equal(("ReviewOtherButton", EvidenceProject.Expected, 4, 5), (h.Focus, box.Text, box.SelectionStart, box.SelectionLength));
            project.StopSecond();
            h.Show();
            h.Press("ReviewOtherButton");
            Assert.Equal(new object[] { EvidenceAction.ReviewOther }, h.TakeIntents());
        });
    }

    [Fact]
    public void Passage_OpensTheWayToTheExpectedAnswer() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Connect();
        h.Show();
        h.Press("FirstPassageButton");
        Assert.True(h.Project.State.PassageSeen);
        Assert.Equal("ReviewCaseButton", h.Buttons());
        Assert.Equal("main ReviewCaseButton, entry ExpectedBox", h.Next());
        Assert.Equal(("", "Not reviewed yet.", "Up to 8,000 characters."), (h.Read("ExpectedBox"), h.Read("CaseStatus"), h.Read("ExpectedNote")));
        h.Fill("ExpectedBox", "No.");
        Assert.Equal("main ReviewCaseButton, entry ReviewCaseButton", h.Next());
    });

    [Fact]
    public void ExpectedAnswer_TakesAWholePasteAndNamesItsLimit() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Show();
        h.Passage(h.Project.State.Answer!);
        h.Show();
        h.Paste("ExpectedBox", Words);
        Assert.Equal(Words, h.Get<TextBox>("ExpectedBox").Text);
        h.Hit(h.Get<TextBox>("ExpectedBox"), Key.Tab);
        Assert.Equal(Words, h.Get<TextBox>("ExpectedBox").Text);

        h.Fill("ExpectedBox", "");
        h.Paste("ExpectedBox", new string('a', ProjectLimits.ExpectedAnswerCharacters));
        Assert.Equal("Up to 8,000 characters.", h.Read("ExpectedNote"));
        h.Fill("ExpectedBox", "");
        string tooLong = new('b', ProjectLimits.ExpectedAnswerCharacters + 1);
        h.Paste("ExpectedBox", tooLong);
        Assert.Equal(tooLong, h.Get<TextBox>("ExpectedBox").Text);
        Assert.Contains("8,001", h.Read("ExpectedNote"));
        Assert.Contains("8,000", h.Read("ExpectedNote"));
        h.Press("ReviewCaseButton");
        Assert.Equal(new object[] { tooLong }, h.TakeIntents());
    });

    [Fact]
    public void ExpectedAnswer_StaysThroughLayoutsSizesAndColors() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Show();
        h.Passage(h.Project.State.Answer!);
        h.Show();
        h.Fill("ExpectedBox", Words);
        TextBox box = h.Get<TextBox>("ExpectedBox");
        box.Select(Words.IndexOf("Offer", StringComparison.Ordinal), 5);
        h.FocusOn("ExpectedBox");
        foreach (string layout in new[] { "Simple", "Developer", "Normal" }) {
            h.Lay(layout);
            h.Resize(984, 601);
            h.Paint(Theme.Bench, false);
            h.Paint(Theme.Foundry, true);
            h.Resize(1920, 1080);
            Assert.Same(box, h.Get<TextBox>("ExpectedBox"));
            Assert.Equal((Words, "Offer", "ExpectedBox"), (box.Text, box.SelectedText, h.Focus));
        }
    });

    [Fact]
    public void CaseStatus_NeverCallsAnotherTextSaved() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Connect();
        h.Show();
        h.Press("FirstPassageButton");
        h.Fill("ExpectedBox", EvidenceProject.Expected);
        Assert.Equal(("Not reviewed yet.", true), (h.Read("CaseStatus"), h.View.HasUnsavedExpected));

        h.Press("ReviewCaseButton");
        Assert.Null(h.Problem);
        Assert.Equal(("Reviewed. Not saved yet.", "(hidden)", true), (h.Read("CaseStatus"), h.Read("ReviewedText"), h.View.HasUnsavedExpected));
        Assert.Equal("main ReviewCaseButton, entry ReviewCaseButton", h.Next());
        h.Fill("ExpectedBox", "Yes.");
        Assert.Equal("Changed since the review. Review the case again.", h.Read("CaseStatus"));

        h.Fill("ExpectedBox", EvidenceProject.Expected);
        h.Saved = h.Project.Save();
        h.Show();
        Assert.Equal(($"Saved in {EvidenceProject.CasePath}.", EvidenceProject.Expected, false), (h.Read("CaseStatus"), h.Read("ReviewedText"), h.View.HasUnsavedExpected));
        Assert.Equal("main ReviewOtherButton, entry ReviewOtherButton", h.Next());

        h.Fill("ExpectedBox", "Yes.");
        Assert.Equal(("Changed since the save. Review the case again.", EvidenceProject.Expected, true), (h.Read("CaseStatus"), h.Read("ReviewedText"), h.View.HasUnsavedExpected));
        Assert.Equal("main ReviewCaseButton, entry ReviewCaseButton", h.Next());
        h.Press("ReviewCaseButton");
        Assert.Equal(("Reviewed. Not saved yet.", EvidenceProject.Expected), (h.Read("CaseStatus"), h.Read("ReviewedText")));
    });

    [Fact]
    public void RefusedReview_KeepsTheTextAndDoesNotCountAsReviewed() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Connect();
        h.Show();
        h.Press("FirstPassageButton");
        h.Fill("ExpectedBox", EvidenceProject.Expected);
        h.Press("ReviewCaseButton");
        string tooLong = new('c', ProjectLimits.ExpectedAnswerCharacters + 1);
        h.Fill("ExpectedBox", tooLong);
        h.Press("ReviewCaseButton");
        Assert.Equal(ProjectProblem.ExpectedAnswerTooLong, h.Problem);
        Assert.Equal(EvidenceProject.Expected, h.Project.State.ToSave!.Case.ExpectedAnswer);
        Assert.Equal((tooLong, "Changed since the review. Review the case again."), (h.Read("ExpectedBox"), h.Read("CaseStatus")));
    });

    [Fact]
    public void ChangedDraft_LeavesTheFactsOfTheAnswer() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Project.Session.SetQuestion("Who pays?");
        h.Show();
        Assert.Equal((EvidenceProject.Question, "Notes.md"), (h.Read("QuestionText"), h.Read("FileText")));
        Assert.Contains("question", h.Read("DraftNote"));
        Assert.Contains("not sent", h.Read("DraftNote"));
        Assert.DoesNotContain("file", h.Read("DraftNote"));

        h.Project.Session.SetQuestion(EvidenceProject.Question);
        h.Project.Add("/shop/Prices.md", "A lamp costs 40.");
        h.Project.Choose("/shop/Prices.md");
        h.Show();
        Assert.Equal((EvidenceProject.Question, "Notes.md"), (h.Read("QuestionText"), h.Read("FileText")));
        Assert.Contains("file", h.Read("DraftNote"));
        Assert.Contains("not sent", h.Read("DraftNote"));

        h.Project.Choose();
        h.Show();
        Assert.Equal(("(hidden)", "Notes.md"), (h.Read("DraftNote"), h.Read("FileText")));
    });

    [Fact]
    public void NewAnswer_KeepsTheExpectedAnswerOnlyForTheSameQuestionAndFile() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        EvidenceProject project = h.Project;
        string Expected() {
            h.Show();
            h.Passage(project.State.Answer!);
            h.Show();
            return h.Get<TextBox>("ExpectedBox").Text;
        }

        Assert.Equal("", Expected());
        h.Fill("ExpectedBox", Words);
        project.Ask();
        h.Show();
        Assert.Equal(("FirstPassageButton", true), (h.Buttons(), h.View.HasUnsavedExpected));
        Assert.Equal(Words, Expected());

        project.Ask("Who pays?");
        h.Show();
        Assert.False(h.View.HasUnsavedExpected);
        Assert.Equal("", Expected());

        h.Fill("ExpectedBox", Words);
        project.Add("/shop/Prices.md", "A lamp costs 40.", "A repair costs 10.", "A bulb costs 2.", "The shop pays.");
        project.Ask("Who pays?", "/shop/Prices.md");
        Assert.Equal("", Expected());

        h.Fill("ExpectedBox", Words);
        h.Show(new EvidenceProject().State);
        Assert.False(h.View.HasUnsavedExpected);
        Assert.Equal("", Expected());
    });

    [Fact]
    public void ReopenedCase_ShowsReviewedFactsAndNoAnswer() {
        EvidenceProject project = new EvidenceProject().Ask().Review(Words);
        project.Save();
        project.Open();
        EvidenceHost.Use(project, h => {
            h.Lay("Developer");
            Assert.Equal(("Your reviewed answer", Words), (h.Read("ReviewedTitle"), h.Read("ReviewedText")));
            Assert.Contains("not a reply of a model", h.Read("ReviewedNote"));
            Assert.Equal((EvidenceProject.Question, "Notes.md", "/shop in Ubuntu (WSL)", "Line 4", "Concise", project.State.Case!.Sha256),
                (h.Read("ReviewedQuestion"), h.Read("ReviewedFile"), h.Read("ReviewedPlace"), h.Read("ReviewedLines"), h.Read("ReviewedProfile"), h.Read("ReviewedHash")));
            Assert.True(h.Get<TextBox>("ReviewedText").IsReadOnly);
            Assert.False(h.FirstAnswer.IsVisible);
            Assert.Equal(("", "main , entry ReviewedText", "(hidden)", false), (h.Buttons(), h.Next(), h.Read("ExpectedBox"), h.View.HasUnsavedExpected));
        });
    }

    [Fact]
    public void ReopenedCase_StaysApartFromANewAnswer() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        project.Save();
        project.Open().Cite(6, 7).Ask("Who pays for the repair?");
        EvidenceHost.Use(project, h => {
            h.Show();
            Assert.Equal(("Who pays for the repair?", "Names lines 6 to 7"), (h.Read("QuestionText"), h.Read("FirstLines")));
            Assert.Equal((EvidenceProject.Expected, EvidenceProject.Question, "Line 4"), (h.Read("ReviewedText"), h.Read("ReviewedQuestion"), h.Read("ReviewedLines")));
            h.Passage(project.State.Answer!);
            h.Show();
            Assert.Equal(("", "Not reviewed yet."), (h.Read("ExpectedBox"), h.Read("CaseStatus")));
        });
    }

    [Fact]
    public void WindowsFile_ShowsItsOwnFolder() {
        ProjectAnswer sent = new EvidenceProject().Ask().State.Answer!;
        SourceSnapshot source = new(ProjectFiles.Source(@"C:\Shop\Rules.txt"), "one", "One rule."u8.ToArray());
        ProjectAnswer answer = new(new ModelReply("One.", 1, 1), new SendReview(source, sent.Server, "How many?", AnswerProfile.Explain, isSecond: false));
        EvidenceHost.Use(new EvidenceProject(), h => {
            h.Show(new ProjectState { Answer = answer });
            Assert.Equal(("Explain answer", "Rules.txt", @"C:\Shop"), (h.Read("FirstTitle"), h.Read("FileText"), h.Read("PlaceText")));
        });
    }

    [Fact]
    public void Keyboard_ReachesEachPartInReadingOrder() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            h.Show();
            Assert.Null(project.Second());
            h.Show();
            const string unseen = "FirstPassageButton FirstAnswer SecondPassageButton SecondAnswer UseOtherButton KeepFirstButton ExpectedBox ReviewCaseButton ReviewedText";
            Assert.Equal(unseen, h.Route("FirstPassageButton"));
            h.Passage(project.State.Answer!);
            h.Passage(project.State.OtherAnswer!);
            const string seen = "FirstAnswer FirstPassageText SecondAnswer SecondPassageText UseOtherButton KeepFirstButton ExpectedBox ReviewCaseButton ReviewedText";
            Assert.Equal(seen, h.Route("FirstAnswer"));
            string[] back = h.Route("FirstAnswer", back: true).Split(' ');
            Assert.Equal(seen.Split(' ').Skip(1).Reverse(), back.Skip(1));
        });
    }

    [Fact]
    public void EachPart_HasItsOwnNameAndRing() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        Assert.Null(project.Second());
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            h.Show();
            Assert.Equal(AutomationHeadingLevel.Level2, AutomationProperties.GetHeadingLevel(h.Get<TextBlock>("FirstTitle")));
            Assert.Contains("Concise", h.NameOf(h.Get<Button>("FirstPassageButton")));
            Assert.Contains("Explain", h.NameOf(h.Get<Button>("SecondPassageButton")));
            h.Passage(project.State.OtherAnswer!);
            Control[] stops = h.Stops().ToArray();
            string[] names = stops.Select(h.NameOf).ToArray();
            Assert.Equal(7, stops.Length);
            Assert.DoesNotContain("", names);
            Assert.Equal(names.Length, names.Distinct().Count());
            foreach (Control stop in stops) {
                Assert.False(h.HasRing(stop), stop.Name + " has a ring without the focus.");
                h.PretendKeyboard(stop, true);
                Assert.True(h.HasRing(stop), stop.Name + " has no ring.");
                h.PretendKeyboard(stop, false);
            }
        });
    }

    [Theory]
    [InlineData("Foundry", false)]
    [InlineData("Daylight", false)]
    [InlineData("Bench", false)]
    [InlineData("Foundry", true)]
    public void Colors_KeepEachPartClear(string theme, bool isHighContrast) {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        Assert.Null(project.Second());
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            h.Paint(Enum.Parse<Theme>(theme), isHighContrast);
            h.Lay("Developer");
            h.Passage(project.State.Answer!);
            Assert.True(h.IsShown("FirstPassageText") && h.IsShown("ReviewedText") && h.IsShown("UseOtherButton"), "A part is missing.");
            Assert.Empty(h.Pale());
        });
    }
}
