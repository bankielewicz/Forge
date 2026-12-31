using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The exact lines that an answer names, and their numbers.
public class PassageTests {
    [Theory]
    [InlineData(1, 1, "1* 2 3", "Line 1 is in the file. Check that it supports the answer.")]
    [InlineData(4, 5, "2 3 4* 5* 6 7", "Lines 4 to 5 are in the file. Check that they support the answer.")]
    [InlineData(8, 8, "6 7 8*", "Line 8 is in the file. Check that it supports the answer.")]
    public void Passage_ShowsTheExactLinesAndTheirNumbers(int first, int last, string numbers, string note) => EvidenceHost.Use(new EvidenceProject().Cite(first, last).Ask(), h => {
        h.Show();
        FrameworkElement? box = h.Passage(h.Project.State.Answer!);
        TextBox text = h.Get<TextBox>("FirstPassageText");
        Assert.Same(text, box);
        int from = Math.Max(1, first - 2), to = Math.Min(8, last + 2);
        Assert.Equal(string.Join('\n', EvidenceProject.Lines[(from - 1)..to]), text.Text);
        Assert.Equal((numbers, note), (h.Numbers("FirstNumbers"), h.Read("FirstPassageNote")));
        Assert.True(text.IsReadOnly);
        text.SelectAll();
        Assert.Equal(text.Text, text.SelectedText);
        Assert.Contains($"Lines {from} to {to} of Notes.md", h.NameOf(text));
        Assert.False(h.IsShown("FirstPassageButton"));
    });

    [Fact]
    public void Passage_HoldsEachOf400Lines() {
        string[] lines = Enumerable.Range(1, ProjectLimits.SourceLines).Select(number => $"Rule {number}").ToArray();
        EvidenceHost.Use(new EvidenceProject(lines).Cite(1, lines.Length).Ask(), h => {
            h.Resize(984, 601);
            h.Show();
            h.Passage(h.Project.State.Answer!);
            Assert.Equal(string.Join('\n', lines), h.Get<TextBox>("FirstPassageText").Text);
            Assert.Equal(string.Join(' ', Enumerable.Range(1, lines.Length).Select(number => number + "*")), h.Numbers("FirstNumbers"));
            AssertBesideTheirLines(h);
            h.Show();
            AssertBesideTheirLines(h);
            h.Get<Button>("ReviewCaseButton").BringIntoView();
            h.Settle();
            Assert.InRange(h.Place("ReviewCaseButton").Bottom, 0, 601);
        });
    }

    [Fact]
    public void Numbers_StayBesideTheirLinesWhenTheTextWraps() {
        string words = string.Concat(Enumerable.Repeat("a long rule goes on ", 60)), solid = new('w', 900);
        EvidenceHost.Use(new EvidenceProject("One", words, solid, "", "\tFive", "Six").Cite(3, 4).Ask(), h => {
            h.Show();
            h.Passage(h.Project.State.Answer!);
            double wide = h.Get<TextBox>("FirstPassageText").ActualHeight;
            AssertBesideTheirLines(h);
            h.Resize(984, 601);
            Assert.True(h.Get<TextBox>("FirstPassageText").ActualHeight > wide, "The text must wrap more in the small window.");
            AssertBesideTheirLines(h);
            h.Lay("Developer");
            h.Resize(1920, 1080);
            AssertBesideTheirLines(h);
        });
    }

    [Fact]
    public void Passage_OfAnEarlierAnswerDoesNothing() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        ProjectAnswer earlier = h.Project.State.Answer!;
        h.Show();
        Assert.NotNull(h.Passage(earlier));
        h.Project.Ask("Who pays?");
        h.Show();
        Assert.Equal(("FirstPassageButton", "(hidden)"), (h.Buttons(), h.Read("FirstPassageText")));
        Assert.Null(h.Passage(earlier));
        Assert.Equal(("FirstPassageButton", "(hidden)"), (h.Buttons(), h.Read("FirstPassageText")));
    });

    [Fact]
    public void Button_StaysUntilTheLinesAreHere() => EvidenceHost.Use(new EvidenceProject().Ask(), h => {
        Passage lines = h.Project.Session.ShowPassage(h.Project.State.Answer!);
        h.Show();
        Assert.True(h.Project.State.PassageSeen);
        Assert.True(h.IsShown("FirstPassageButton"));
        Assert.NotNull(h.View.ShowPassage(h.Project.State.Answer!, lines));
        h.Settle();
        Assert.Equal((false, true), (h.IsShown("FirstPassageButton"), h.IsShown("FirstPassageText")));
    });

    [Fact]
    public void Wheel_OverATextMovesThePage() => EvidenceHost.Use(new EvidenceProject().Cite(1, 8).Ask(), h => {
        h.Resize(984, 601);
        h.Show();
        h.Passage(h.Project.State.Answer!);
        h.Show();
        h.Fill("ExpectedBox", string.Join('\n', Enumerable.Repeat("One more line.", 60)));
        foreach (string name in new[] { "FirstPassageText", "ExpectedBox" }) {
            h.Page.ScrollToTop();
            h.Settle();
            h.Wheel(h.Get<TextBox>(name), -120);
            Assert.True(h.Page.VerticalOffset > 0, name + " keeps the wheel.");
            h.Wheel(h.Get<TextBox>(name), 120);
            Assert.Equal(0, h.Page.VerticalOffset);
        }
    });

    private static void AssertBesideTheirLines(EvidenceHost h) {
        TextBox box = h.Get<TextBox>("FirstPassageText");
        TextBlock[] numbers = Desk.All<TextBlock>(h.Get<FrameworkElement>("FirstNumbers")).Where(Desk.Shown).ToArray();
        string[] lines = box.Text.Split('\n');
        Assert.Equal(lines.Length, numbers.Length);
        int start = 0;
        for (int i = 0; i < lines.Length; i++) {
            Rect line = h.PlaceOfLine(box, start), number = h.Place(numbers[i]);
            double off = Math.Abs(line.Top + line.Height / 2 - number.Top - number.Height / 2);
            Assert.True(off < 3 && number.Right <= line.Left, $"Number {numbers[i].Text} is {off:0.0} beside its line.");
            start += lines[i].Length + 1;
        }
    }
}
