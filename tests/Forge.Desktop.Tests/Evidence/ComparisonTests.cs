using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The answer of the other profile beside the first one, and the choice between them.
public class ComparisonTests {
    [Fact]
    public void SecondTrial_LeavesTheFirstAnswerInItsPlace() => EvidenceHost.Use(new EvidenceProject().Ask().Review(), h => {
        EvidenceProject project = h.Project;
        h.Saved = project.Save();
        h.Show();
        h.Passage(project.State.Answer!);
        h.Fill("ExpectedBox", EvidenceProject.Expected);
        DependencyObject? place = VisualTreeHelper.GetParent(h.FirstAnswer), other = VisualTreeHelper.GetParent(h.SecondAnswer);
        Assert.NotNull(place);
        Assert.NotNull(other);
        void FirstStays() {
            Assert.Same(place, VisualTreeHelper.GetParent(h.FirstAnswer));
            Assert.Equal(("Concise answer", "Names line 4", "2 3 4* 5 6", EvidenceProject.Expected),
                (h.Read("FirstTitle"), h.Read("FirstLines"), h.Numbers("FirstNumbers"), h.Read("ExpectedBox")));
            Assert.True(h.FirstAnswer.IsVisible);
        }

        Assert.Equal(ProjectProblem.CitationOutside, project.Second(90, 91));
        h.Show();
        FirstStays();
        Assert.Equal((false, true), (h.SecondAnswer.IsVisible, h.IsShown("ReviewOtherButton")));

        project.HoldSecond();
        h.Show();
        FirstStays();
        project.StopSecond();
        h.Show();
        FirstStays();
        Assert.Equal((false, true), (h.SecondAnswer.IsVisible, h.IsShown("ReviewOtherButton")));

        Assert.Null(project.Second());
        h.Show();
        h.Resize(984, 601);
        h.Lay("Developer");
        FirstStays();
        Assert.Same(other, VisualTreeHelper.GetParent(h.SecondAnswer));
        Assert.Equal((true, "Explain answer", "Names lines 6 to 7"), (h.SecondAnswer.IsVisible, h.Read("SecondTitle"), h.Read("SecondLines")));
        Assert.False(h.IsShown("ReviewOtherButton"));
    });

    [Fact]
    public void EachAnswer_HasItsOwnPassage() => Compared(h => {
        Assert.Equal("main SecondPassageButton, entry SecondPassageButton", h.Next());
        FrameworkElement? box = h.Passage(h.Project.State.OtherAnswer!);
        Assert.Same(h.Get<FrameworkElement>("SecondPassageText"), box);
        Assert.Equal((string.Join('\n', EvidenceProject.Lines[3..8]), "4 5 6* 7* 8"), (h.Read("SecondPassageText"), h.Numbers("SecondNumbers")));
        Assert.Equal(("(hidden)", true), (h.Read("FirstPassageText"), h.IsShown("FirstPassageButton")));
        h.Passage(h.Project.State.Answer!);
        Assert.Equal(("2 3 4* 5 6", "4 5 6* 7* 8"), (h.Numbers("FirstNumbers"), h.Numbers("SecondNumbers")));
        Assert.True(h.Place("SecondCard").Contains(h.Place("SecondPassageText")));
        Assert.Equal("main UseOtherButton, entry UseOtherButton", h.Next());
    });

    [Fact]
    public void Choice_IsFreeWithoutTheSecondPassageAndNeverMadeByItself() => Compared(h => {
        h.Connect();
        Assert.Equal((AnswerProfile.Concise, true, false), (h.Project.State.Profile, h.IsShown("FirstActive"), h.IsShown("SecondActive")));
        Assert.Equal(("Use Explain", "Keep Concise", "(hidden)"), (h.Read("UseOtherButton"), h.Read("KeepFirstButton"), h.Read("RestoreButton")));

        h.Press("KeepFirstButton");
        Assert.Equal((AnswerProfile.Concise, "You kept Concise."), (h.Project.State.Profile, h.Read("ProfileNote")));
        Assert.True(h.IsShown("UseOtherButton"));

        h.Press("UseOtherButton");
        Assert.Null(h.Problem);
        Assert.Equal((AnswerProfile.Explain, false, true), (h.Project.State.Profile, h.IsShown("FirstActive"), h.IsShown("SecondActive")));
        Assert.Equal(("(hidden)", "(hidden)", "Go back to Concise"), (h.Read("UseOtherButton"), h.Read("KeepFirstButton"), h.Read("RestoreButton")));
        Assert.NotEqual("You kept Concise.", h.Read("ProfileNote"));
        Assert.Equal("RestoreButton", h.View.EntryPoint.Name);

        h.Press("RestoreButton");
        Assert.Null(h.Problem);
        Assert.Equal((AnswerProfile.Concise, true, false), (h.Project.State.Profile, h.IsShown("FirstActive"), h.IsShown("SecondActive")));
        Assert.Equal(("Use Explain", "(hidden)"), (h.Read("UseOtherButton"), h.Read("RestoreButton")));
        Assert.True(h.FirstAnswer.IsVisible && h.SecondAnswer.IsVisible);
        Assert.Equal(2, h.Project.Llama.Sends);
    });

    [Fact]
    public void ProfileOfTheNextQuestion_ShowsAsTheActiveOne() => Compared(h => {
        Assert.True(h.IsShown("UseOtherButton"));
        Assert.Null(h.Project.Session.ChooseProfile(AnswerProfile.Explain));
        h.Show();
        Assert.Equal((false, true), (h.IsShown("FirstActive"), h.IsShown("SecondActive")));
        Assert.Equal(("(hidden)", "(hidden)", "(hidden)"), (h.Read("UseOtherButton"), h.Read("KeepFirstButton"), h.Read("RestoreButton")));
    });

    [Fact]
    public void Restore_StaysAfterALaterAnswer() => Compared(h => {
        Assert.Null(h.Project.Session.UseOtherProfile());
        h.Project.Ask("Who pays?");
        h.Saved = null;
        h.Show();
        Assert.Equal(("Explain answer", "Go back to Concise"), (h.Read("FirstTitle"), h.Read("RestoreButton")));
        Assert.False(h.SecondAnswer.IsVisible);
        Assert.Equal("main FirstPassageButton, entry FirstPassageButton", h.Next());
    });

    [Fact]
    public void Answers_StandSideBySideOnlyWhereBothFit() => Compared(h => {
        h.Passage(h.Project.State.Answer!);
        h.Passage(h.Project.State.OtherAnswer!);
        string Shape(double width, double height) {
            h.Resize(width, height);
            Rect first = h.Place("FirstCard"), second = h.Place("SecondCard");
            Assert.Empty(h.Cut());
            return second.Left >= first.Right && Math.Abs(first.Top - second.Top) < 1 && Math.Min(first.Width, second.Width) >= 480 ? "beside"
                : second.Top >= first.Bottom && Math.Abs(first.Left - second.Left) < 1 ? "below" : "mixed";
        }

        foreach (string layout in new[] { "Simple", "Normal", "Developer" }) {
            h.Lay(layout);
            Assert.Equal(new[] { "below", "beside", "beside", "beside", "below" },
                new[] { Shape(984, 601), Shape(1120, 670), Shape(1344, 861), Shape(1920, 1080), Shape(984, 601) });
        }
    });

    [Fact]
    public void LongFacts_StayWholeAndKeepTheActionInView() {
        string path = "/shop/" + new string('n', 200) + ".md", question = string.Concat(Enumerable.Repeat("Why is that so? ", 125));
        EvidenceProject project = new();
        project.Llama.Model = new string('m', 500);
        project.Add(path, EvidenceProject.Lines);
        EvidenceHost.Use(project.Ask(question, path), h => {
            foreach (string layout in new[] { "Simple", "Normal", "Developer" }) {
                h.Lay(layout);
                h.Resize(984, 601);
                Assert.Equal((question, project.Llama.Model, path[6..]), (h.Read("QuestionText"), h.Read("ModelText"), h.Read("FileText")));
                Assert.InRange(h.Place("FirstPassageButton").Bottom, 0, 601);
                Assert.Empty(h.Cut());
            }
        });
    }

    // Two answers, one saved case, and the first profile still in use.
    private static void Compared(Action<EvidenceHost> test) {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        Assert.Null(project.Second());
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            h.Show();
            test(h);
        });
    }
}
