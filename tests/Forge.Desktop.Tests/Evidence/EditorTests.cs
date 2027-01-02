using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The words of the person while a step runs, and after another answer or case takes the place of this one.
public class EditorTests {
    private const string Late = " Keep the receipt.";

    [Theory]
    [InlineData("Choosing")]
    [InlineData("Checking")]
    [InlineData("Reviewing")]
    [InlineData("Sending")]
    [InlineData("Saving")]
    [InlineData("Opening")]
    public void RunningStep_TakesNoWords(string work) => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        TextBox box = Editor(h);
        Type(h, box, "No.");
        Assert.Equal("No.", box.Text);
        h.Show(h.Project.State with { Work = Enum.Parse<ProjectWork>(work) });
        Type(h, box, Late);
        Assert.Equal("No.", box.Text);
        h.Show();
        Type(h, box, Late);
        Assert.Equal("No." + Late, box.Text);
    });

    [Fact]
    public void HeldRequest_KeepsTheChosenWordsUntilStop() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            TextBox box = Editor(h);
            h.Fill("ExpectedBox", EvidenceProject.Expected);
            box.Select(EvidenceProject.Expected.IndexOf("Offer", StringComparison.Ordinal), 5);
            h.FocusOn("ExpectedBox");
            project.HoldSecond();
            h.Show();
            Type(h, box, "Give");
            Assert.Equal((EvidenceProject.Expected, "Offer", "ExpectedBox"), (box.Text, box.SelectedText, h.Focus));
            project.StopSecond();
            h.Show();
            Type(h, box, "Give");
            Assert.Equal(EvidenceProject.Expected.Replace("Offer", "Give"), box.Text);
        });
    }

    // The window asked before the step began, and then there was nothing to lose.
    [Theory]
    [InlineData("Sending")]
    [InlineData("Opening")]
    public void WordsDuringAStep_AreNeverTakenAndThenLost(string work) {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            TextBox box = Editor(h);
            h.Fill("ExpectedBox", EvidenceProject.Expected);
            Assert.False(h.View.HasUnsavedExpected);
            h.Show(project.State with { Work = Enum.Parse<ProjectWork>(work) });
            box.CaretIndex = box.Text.Length;
            Type(h, box, Late);
            bool wasTaken = box.Text != EvidenceProject.Expected;

            if (work == "Sending") project.Ask("Who pays?");
            else project.Open();
            h.Saved = null;
            h.Show();
            bool isThere = box.Text.EndsWith(Late, StringComparison.Ordinal);
            Assert.True(!wasTaken || isThere, "The view took words during the step and then dropped them.");
        });
    }

    // The project already holds the next question while its request runs. The reply on the page is still the earlier one.
    [Fact]
    public void WordsForTheEarlierAnswer_StayWithItWhileTheNextQuestionIsSent() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        TextBox box = Editor(h);
        Type(h, box, EvidenceProject.Expected);
        h.Project.Session.SetQuestion("Who pays?");
        h.Show(h.Project.State with { Work = ProjectWork.Sending });
        Assert.Equal(("Who pays?", EvidenceProject.Question), (h.Project.State.Question, h.Read("QuestionText")));
        Type(h, box, Late);
        Assert.Equal((EvidenceProject.Expected, true), (h.Read("ExpectedBox"), h.View.HasUnsavedExpected));

        h.Project.Ask("Who pays?");
        Assert.Same(box, Editor(h));
        Assert.Equal(("Who pays?", "", false), (h.Read("QuestionText"), h.Read("ExpectedBox"), h.View.HasUnsavedExpected));
        Type(h, box, "The shop.");
        Assert.Equal("The shop.", h.Read("ExpectedBox"));
    });

    [Fact]
    public void ChangedQuestionAndFile_AreBothNamed() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Project.Add("/shop/Prices.md", "A lamp costs 40.");
        h.Project.Choose("/shop/Prices.md");
        h.Project.Session.SetQuestion("Who pays?");
        h.Show();
        string note = h.Read("DraftNote");
        Assert.Contains("question", note);
        Assert.Contains("file", note);
        Assert.Contains("not sent", note);
        Assert.Equal((EvidenceProject.Question, "Notes.md"), (h.Read("QuestionText"), h.Read("FileText")));
    });

    [Fact]
    public void SaveOfAnEarlierAnswer_IsNotTheSaveOfThisOne() {
        const string place = @"C:\Cases\second.forgecase";
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase earlier = project.Save();
        project.Ask("Who pays?").Review();
        SavedCase own = project.Save(place);
        EvidenceHost.Use(project, h => {
            h.Saved = earlier;
            Editor(h);
            h.Fill("ExpectedBox", EvidenceProject.Expected);
            Assert.DoesNotContain("Saved in", h.Read("CaseStatus"));
            Assert.NotEqual("(hidden)", h.Read("CaseStatus"));
            h.Saved = own;
            h.Show();
            Assert.Equal($"Saved in {place}.", h.Read("CaseStatus"));
        });
    }

    [Fact]
    public void Undo_BringsBackNoWordsForAnotherQuestion() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        TextBox box = Editor(h);
        Type(h, box, "No.");
        Assert.True(box.CanUndo, "The editor must have a step to undo.");
        h.Project.Ask("Who pays?");
        Assert.Same(box, Editor(h));
        Assert.Equal("", box.Text);
        box.Undo();
        h.Settle();
        Assert.Equal("", box.Text);
        box.Redo();
        h.Settle();
        Assert.Equal("", box.Text);
        Type(h, box, "The shop.");
        Assert.Equal("The shop.", box.Text);
    });

    // The way of the person to the editor: the answer, its lines, then the words.
    private static TextBox Editor(EvidenceHost h) {
        h.Show();
        h.Passage(h.Project.State.Answer!);
        h.Show();
        return h.Get<TextBox>("ExpectedBox");
    }

    // Typed text as WPF brings it to a field. It takes the place of the chosen words.
    private static void Type(EvidenceHost h, TextBox box, string text) {
        var typed = new TextComposition(InputManager.Current, box, text);
        box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, typed) { RoutedEvent = UIElement.TextInputEvent });
        h.Settle();
    }
}
