using System;
using System.Linq;
using System.Text;
using System.Windows.Controls;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The view under an open request for another question, and places where it could say something else than the project.
public class OpenRequestTests {
    [Theory]
    [InlineData("answer", "FirstPassageButton")]
    [InlineData("case", "ReviewCaseButton")]
    [InlineData("saved", "ReviewOtherButton")]
    [InlineData("second", "SecondPassageButton")]
    [InlineData("choice", "UseOtherButton")]
    [InlineData("restore", "")]
    public void OpenRequest_HasTheOnlyMainAction(string stage, string main) => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        GoTo(h, stage);
        string next = h.Next(), seen = Seen(h);
        string[] buttons = h.Buttons().Split(' ');
        Assert.Equal(main, h.MainActions());
        Assert.Contains(main.Length > 0 ? main : "RestoreButton", buttons);

        ShowOpen(h, h.Project.State);
        Assert.Equal(("", seen), (h.MainActions(), Seen(h)));
        foreach (string button in buttons) {
            h.Press(button);
            Assert.Single(h.TakeIntents());
        }
        ShowOpen(h, h.Project.State with { Work = ProjectWork.Sending });
        foreach (string button in buttons) h.Press(button);
        Assert.Empty(h.TakeIntents());
        Assert.Equal(("", seen), (h.MainActions(), Seen(h)));

        h.Show();
        Assert.Equal((next, seen), (h.Next(), Seen(h)));
    });

    // The view draws itself again when a passage opens and when the words change.
    [Fact]
    public void OpenRequest_StaysTheNextActionWhileThePersonReads() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        h.Lay("Normal");
        ShowOpen(h, h.Project.State);
        string before = h.MainActions();
        h.Passage(h.Project.State.Answer!);
        string opened = h.MainActions();
        ShowOpen(h, h.Project.State);
        Assert.True(h.IsShown("ExpectedBox"));
        Assert.Empty(h.MainActions());
        h.Fill("ExpectedBox", EvidenceProject.Expected);
        Assert.Equal(("", "", ""), (before, opened, h.MainActions()));
        Assert.Equal((true, EvidenceProject.Expected), (h.IsShown("FirstPassageText"), h.Read("ExpectedBox")));
        h.Show();
        Assert.Equal("main ReviewCaseButton, entry ReviewCaseButton", h.Next());
    });

    [Fact]
    public void SameWordsForAnotherAnswer_AreNotSaved() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase earlier = project.Save();
        project.Ask("Who pays?");
        EvidenceHost.Use(project, h => {
            h.Saved = earlier;
            Write(h);
            Assert.Equal(("Not reviewed yet.", true), (h.Read("CaseStatus"), h.View.HasUnsavedExpected));
        });
    }

    [Fact]
    public void SameWordsForTheSavedAnswer_AreSaved() {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            Write(h);
            Assert.Equal(($"Saved in {EvidenceProject.CasePath}.", false), (h.Read("CaseStatus"), h.View.HasUnsavedExpected));
        });
    }

    // Windows takes the name of a distribution in any letter case. Linux does not do that with its folders and files.
    [Theory]
    [InlineData("ubuntu", "/shop/Notes.md", true)]
    [InlineData("UBUNTU", "/shop/Notes.md", true)]
    [InlineData("Ubuntu", "/Shop/Notes.md", false)]
    [InlineData("Ubuntu", "/shop/notes.md", false)]
    public void LetterCase_CountsOnlyInTheNamesOfLinux(string distribution, string path, bool isSame) {
        ServerFacts server = new EvidenceProject().Ask().State.Answer!.Server;
        SourceSnapshot first = Source("Ubuntu", EvidenceProject.Notes, "file 1"), other = Source(distribution, path, isSame ? "file 1" : "file 2");
        Assert.Equal(isSame, first.IsSame(other));
        EvidenceHost.Use(new EvidenceProject(), h => {
            ProjectState state = StateOf(first, server);
            h.Show(state);
            Assert.NotNull(h.Passage(state.Answer!));
            h.Fill("ExpectedBox", EvidenceProject.Expected);

            // The person chooses the file again, and then asks the same question again.
            h.Show(state with { Source = other });
            string note = h.Read("DraftNote");
            h.Show(StateOf(other, server));
            string noteAfter = h.Read("DraftNote");
            Assert.Equal((isSame, "(hidden)", isSame ? EvidenceProject.Expected : "", isSame), (note == "(hidden)", noteAfter, h.Read("ExpectedBox"), h.View.HasUnsavedExpected));
            if (!isSame) Assert.Contains("file", note);
        });
    }

    // As the window shows it while the editor for another question is open.
    private static void ShowOpen(EvidenceHost h, ProjectState state) {
        h.View.Show(state, WorkspaceLayout.Normal, h.Saved, requestIsOpen: true);
        h.Settle();
    }

    // The way of the person from the first answer to the choice between two profiles.
    private static void GoTo(EvidenceHost h, string stage) {
        EvidenceProject project = h.Project;
        h.Lay("Normal");
        if (stage == "answer") return;
        Write(h);
        if (stage != "case") {
            project.Review();
            h.Saved = project.Save();
            h.Show();
        }
        if (stage is not ("case" or "saved")) {
            Assert.Null(project.Second());
            h.Show();
        }
        if (stage is "choice" or "restore") h.Passage(project.State.OtherAnswer!);
        if (stage == "restore") {
            Assert.Null(project.Session.UseOtherProfile());
            h.Show();
        }
        h.Get<TextBox>("ExpectedBox").Select(EvidenceProject.Expected.IndexOf("Offer", StringComparison.Ordinal), 5);
    }

    private static void Write(EvidenceHost h) {
        h.Show();
        h.Passage(h.Project.State.Answer!);
        h.Show();
        h.Fill("ExpectedBox", EvidenceProject.Expected);
    }

    // What must stay in its place: the actions, both answers, their lines, the words with their selection, and the case.
    private static string Seen(EvidenceHost h) => string.Join(" | ", new[] { h.Buttons(), h.IsShown("ExpectedBox") ? h.Get<TextBox>("ExpectedBox").SelectedText : "" }
        .Concat(new[] { "FirstAnswer", "FirstPassageText", "SecondAnswer", "SecondPassageText", "ExpectedBox", "CaseStatus", "ReviewedText" }.Select(h.Read)));

    private static SourceSnapshot Source(string distribution, string path, string identity) =>
        new(FileReference.ReadWsl(distribution, path, ".md"), identity, Encoding.UTF8.GetBytes(string.Join('\n', EvidenceProject.Lines) + "\n"));

    private static ProjectState StateOf(SourceSnapshot source, ServerFacts server) => new() {
        Source = source, Server = server, Question = EvidenceProject.Question, PassageSeen = true,
        Answer = new ProjectAnswer(new ModelReply("No. Offer a repair.", 4, 4), new SendReview(source, server, EvidenceProject.Question, AnswerProfile.Concise, isSecond: false))
    };
}
