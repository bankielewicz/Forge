using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Xunit;

namespace Forge.Desktop.Tests;

// The view of a sheet with live styles and layout: every value can be read whole, selected and reached.
public class SheetViewTests {
    private static readonly string LongFolder = "/" + new string('W', 999);
    private static readonly string LongQuestion = string.Concat(Enumerable.Repeat("Which words are here? ", 90)) + "END";
    private static readonly string LongExact = string.Concat(Enumerable.Repeat("{\"line\":\"One more line of the file\"} ", 2000)) + "END";
    private static readonly string LongNote = string.Concat(Enumerable.Repeat("The server can keep all of it in its logs. ", 12)) + "END";

    [Fact]
    public void Show_GivesEachValueItsNameAndItsExactText() => WordsHost.Use(h => {
        const string question = "What is second?\n\tPlease say it.  ";
        h.Show(Sheet(question));
        Assert.Equal("File, Folder, Question", h.Labels());
        Assert.Equal(("Notes.md", "/shop", question), (h.Value("File").Text, h.Value("Folder").Text, h.Value("Question").Text));
        foreach (TextBox box in h.Values()) {
            box.SelectAll();
            Assert.Equal((true, box.Text.ReplaceLineEndings("\n")), (box.IsReadOnly, box.SelectedText.ReplaceLineEndings("\n")));
        }
        Assert.Null(h.Focused);
    });

    [Fact]
    public void Show_GivesTheTitleTheLabelsAndTheNotes() => WordsHost.Use(h => {
        h.Show(Sheet("What is second?"));
        TextBlock[] texts = h.Texts();
        Assert.Equal("Send to the local model? | This counts one time. | File | Folder | Question | The server can keep logs.", string.Join(" | ", texts.Select(text => text.Text)));
        Assert.Equal(AutomationHeadingLevel.Level2, AutomationProperties.GetHeadingLevel(texts[0]));
    });

    // As many facts and notes as a real sheet has. Each label is right above its own value, and no note is left out.
    [Fact]
    public void EveryFactAndNote_ShowsInItsPlace() => WordsHost.Use(h => {
        ProjectFact[] facts = Enumerable.Range(1, 12).Select(i => new ProjectFact($"Fact {i}", $"Value {i}", i % 3 == 0)).ToArray();
        string[] notes = Enumerable.Range(1, 7).Select(i => $"Note {i}.").ToArray();
        h.Show(new ProjectSheet("Title", "Lead", facts, notes));
        foreach (bool details in new[] { false, true }) {
            h.View.ShowDetails = details;
            h.Settle();
            ProjectFact[] shown = facts.Where(fact => details || !fact.IsDetail).ToArray();
            TextBox[] values = h.Values();
            TextBlock[] texts = h.Texts();
            Assert.Equal(string.Join(", ", shown.Select(fact => fact.Label)), h.Labels());
            Assert.Equal(shown.Select(fact => fact.Value), values.Select(value => value.Text));
            Assert.Equal(new[] { "Title", "Lead" }.Concat(shown.Select(fact => fact.Label)).Concat(notes), texts.Select(text => text.Text));
            double end = h.Place(texts[1]).Bottom;
            for (int i = 0; i < shown.Length; i++) {
                Rect label = h.Place(texts[i + 2]), value = h.Place(values[i]);
                Assert.True(label.Top >= end - 1 && value.Top >= label.Bottom - 1, $"{shown[i].Label} is not in its place.");
                end = value.Bottom;
            }
            foreach (TextBlock note in texts[^notes.Length..]) {
                Assert.True(h.Place(note).Top >= end - 1, $"{note.Text} is not in its place.");
                end = h.Place(note).Bottom;
            }
        }
    });

    [Theory]
    [InlineData(984, 601)]
    [InlineData(1344, 861)]
    [InlineData(420, 300)]
    public void LongValues_WrapAndEndInsideTheirField(double width, double height) => WordsHost.Use(h => {
        string title = "Send " + LongNote, lead = "Read " + LongNote;
        h.View.ShowDetails = true;
        h.Show(Sheet(LongQuestion, LongFolder, LongExact, LongNote) with { Title = title, Lead = lead });
        IsWhole();
        double tall = h.Value("Question").ActualHeight;
        h.Resize(300, height);
        IsWhole();
        Assert.True(h.Value("Question").ActualHeight > tall, "The question did not wrap again.");
        h.Resize(width, height);
        IsWhole();
        Assert.Equal(tall, h.Value("Question").ActualHeight);

        void IsWhole() {
            double room = h.Page().ViewportWidth + 1;
            foreach ((string label, string whole) in new[] { ("Folder", LongFolder), ("Question", LongQuestion), ("Exact text", LongExact) }) {
                TextBox box = h.Value(label);
                Assert.Equal(whole, box.Text);
                Rect last = box.GetRectFromCharacterIndex(box.Text.Length - 1), at = h.Place(box);
                Assert.True(box.LineCount > 1, label + " does not wrap.");
                Assert.True(last.Bottom <= box.ActualHeight + 1 && last.Right <= box.ActualWidth + 1, $"{label} ends at {last} in a field of {box.RenderSize}.");
                Assert.True(at.Left >= 0 && at.Right <= room, $"{label} leaves the page.");
                Assert.True(LayoutInformation.GetLayoutClip(box) is null, label + " is cut.");
            }
            TextBlock[] texts = h.Texts();
            Assert.Equal((title, lead, LongNote), (texts[0].Text, texts[1].Text, texts[^1].Text));
            foreach (TextBlock text in texts) {
                Rect at = h.Place(text);
                Assert.Equal(TextTrimming.None, text.TextTrimming);
                Assert.True(at.Left >= 0 && at.Right <= room && LayoutInformation.GetLayoutClip(text) is null, $"{text.Text} is cut.");
            }
            foreach (TextBlock text in new[] { texts[0], texts[1], texts[^1] }) Assert.True(text.ActualHeight > 2 * text.FontSize, $"{text.Text} does not wrap.");
        }
    }, width, height);

    [Fact]
    public void ScrollPage_ReachesBothEnds() => WordsHost.Use(h => {
        h.Show(Sheet(LongQuestion, LongFolder));
        ScrollViewer page = h.Page();
        Assert.True(page.ScrollableHeight > page.ViewportHeight, "The sheet is too short for this test.");
        Assert.True(page.ViewportHeight > 100 && page.ActualHeight <= h.View.ActualHeight && LayoutInformation.GetLayoutClip(page) is null, "The scroll area does not fit in its place.");
        h.ScrollPage(down: true);
        Assert.InRange(page.VerticalOffset, 1, page.ViewportHeight);
        for (int i = 0; i < 20; i++) h.ScrollPage(down: true);
        Assert.Equal(page.ScrollableHeight, page.VerticalOffset);
        Assert.True(h.Place(h.Texts()[^1]).Bottom <= page.ViewportHeight + 1, "The last note is out of view.");
        for (int i = 0; i < 20; i++) h.ScrollPage(down: false);
        Assert.Equal(0, page.VerticalOffset);
    }, 600, 260);

    [Fact]
    public void Wheel_OverAValueMovesTheSheet() => WordsHost.Use(h => {
        h.Show(Sheet(LongQuestion, LongFolder));
        ScrollViewer page = h.Page();
        page.ScrollToVerticalOffset(200);
        h.Settle();
        h.Wheel(h.Value("Folder"), -120);
        double down = page.VerticalOffset;
        Assert.True(down > 200, "The wheel stays in the value.");
        h.Wheel(h.Value("Folder"), 120);
        Assert.True(page.VerticalOffset < down, "The wheel does not go back.");
        page.ScrollToEnd();
        h.Settle();
        h.Wheel(h.Value("Question"), -120);
        Assert.Equal(page.ScrollableHeight, page.VerticalOffset);
        h.Wheel(h.Value("Question"), 120);
        Assert.True(page.VerticalOffset < page.ScrollableHeight, "The wheel cannot leave the end.");
    }, 600, 260);

    [Fact]
    public void Details_ComeAndGoWithoutANewPage() => WordsHost.Use(h => {
        h.Show(Sheet(LongQuestion, LongFolder));
        TextBox question = h.Value("Question");
        question.Select(6, 5);
        h.Page().ScrollToVerticalOffset(40);
        h.Settle();
        foreach (bool details in new[] { true, false, true }) {
            h.View.ShowDetails = details;
            h.Settle();
            Assert.Equal(details ? "File, Folder, Question, Exact text" : "File, Folder, Question", h.Labels());
            Assert.Equal(details, h.Texts().Any(text => text.Text == "Exact text"));
            Assert.Same(question, h.Value("Question"));
            Assert.Equal(("words", 40.0), (question.SelectedText, h.Page().VerticalOffset));
        }
        Assert.Equal("{\"model\":\"lamp-7b\"}", h.Value("Exact text").Text);
        // The choice of the layout stays for the next sheet.
        h.Show(Sheet("Another one?"));
        Assert.Equal("File, Folder, Question, Exact text", h.Labels());
    }, 600, 260);

    [Fact]
    public void NextSheet_StartsAtItsTopWithNothingFromBefore() => WordsHost.Use(h => {
        h.Show(Sheet(LongQuestion, LongFolder));
        h.Page().ScrollToEnd();
        h.Settle();
        Assert.True(h.Page().VerticalOffset > 0, "The first sheet does not scroll.");
        h.Show(new ProjectSheet("Save this case?", "This makes one new file.",
            new ProjectFact[] { new("New file", @"C:\a.forgecase", false), new("Question", LongQuestion, false) }, new[] { "It gives no permission." }));
        Assert.Equal((0.0, "New file, Question"), (h.Page().VerticalOffset, h.Labels()));
        Assert.Equal("Save this case? | This makes one new file. | New file | Question | It gives no permission.", string.Join(" | ", h.Texts().Select(text => text.Text)));
        h.View.Clear();
        h.Settle();
        Assert.Equal("", h.Labels() + string.Join(" | ", h.Texts().Select(text => text.Text)));
    }, 600, 260);

    [Fact]
    public void Tab_VisitsEachShownValueThenTheActions() => WordsHost.Use(h => {
        h.Show(Sheet("What is second?"));
        Assert.Equal("Folder, Question, Cancel", h.Route(h.Value("File")));
        h.View.ShowDetails = true;
        h.Settle();
        Assert.Equal("Folder, Question, Exact text, Cancel", h.Route(h.Value("File")));
    });

    [Fact]
    public void Focus_ShowsARing() => WordsHost.Use(h => {
        h.Show(Sheet("What is second?"));
        TextBox file = h.Value("File");
        Assert.False(HasRing(), "A ring shows without the focus.");
        h.PretendFocus(file);
        Assert.True(HasRing(), "The value with the focus has no ring.");

        bool HasRing() => Desk.All<Border>(file).Any(border => border.IsVisible && border.BorderThickness.Left >= 2 && Desk.Hex(border.BorderBrush) == h.Brush("FocusBrush"));
    });

    [Fact]
    public void Colors_FollowTheWindowWithoutANewPage() => WordsHost.Use(h => {
        h.Show(Sheet("What is second?"));
        TextBox question = h.Value("Question");
        foreach ((Theme theme, bool isHighContrast) in new[] { (Theme.Daylight, false), (Theme.Bench, false), (Theme.Foundry, true), (Theme.Foundry, false) }) {
            h.Paint(theme, isHighContrast);
            Assert.Same(question, h.Value("Question"));
            Assert.Equal(h.Brush("InkBrush"), Desk.Hex(question.Foreground));
            Border? face = Desk.Face(question);
            Assert.True(face is not null, "The value has no field.");
            string canvas = h.Brush("CanvasBrush");
            Assert.True(Contrast(Desk.Hex(question.Foreground), Desk.Hex(face.Background)) >= 4.5, $"The value is pale in {theme}.");
            Assert.True(Contrast(Desk.Hex(face.BorderBrush), canvas) >= 3, $"The edge is pale in {theme}.");
            foreach (TextBlock text in h.Texts()) Assert.True(Contrast(Desk.Hex(text.Foreground), canvas) >= 4.5, $"{text.Text} is pale in {theme}.");
        }

        static double Contrast(string one, string other) => Ratio.Of(Desk.Paint(one), Desk.Paint(other));
    });

    private static ProjectSheet Sheet(string question, string folder = "/shop", string exact = "{\"model\":\"lamp-7b\"}", string note = "The server can keep logs.") => new("Send to the local model?", "This counts one time.", new ProjectFact[] {
        new("File", "Notes.md", false), new("Folder", folder, false), new("Question", question, false), new("Exact text", exact, true)
    }, new[] { note });
}
