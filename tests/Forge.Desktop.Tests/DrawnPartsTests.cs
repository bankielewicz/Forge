using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

// The measures of drawn parts find a real fault, and they take no part that a page has scrolled away for one.
public class DrawnPartsTests {
    // Longer than a line of the widest decision.
    private static readonly string LongName = new string('w', 120) + ".md";

    // The desk compares whole rectangles, so it puts a note that is out of view on the button below the page.
    [Fact]
    public void Note_BehindTheEdgeOfAPageLiesOnNoButton() => Desk.Start(d => {
        ScrollViewer page = LongDecision(d);
        Assert.Contains(d.Overlaps("SheetPanel"), pair => pair.EndsWith(" / Cancel", StringComparison.Ordinal));
        DrawnParts.EachStop(d, page, _ => {
            Assert.Empty(DrawnParts.Collisions(d, "SheetPanel"));
            Assert.Empty(DrawnParts.Covered(d, "SheetPanel", page));
        });
        Assert.Empty(DrawnParts.OutOfReach(d, page));
        Assert.Empty(DrawnParts.CutTexts(d, LongName));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Button_OnATextIsFound() => Desk.Start(d => {
        LongDecision(d);
        d.Part<Button>("SheetCancelButton").RenderTransform = new TranslateTransform(-60, -70);
        d.Settle();
        Assert.Contains(DrawnParts.Collisions(d, "SheetPanel"), pair => pair.Contains("Cancel", StringComparison.Ordinal));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Button_UnderACoverIsFound() => Desk.Start(d => {
        ScrollViewer page = LongDecision(d);
        var cover = new Border { Background = Brushes.Black };
        Grid.SetRow(cover, 1);
        ((Grid)d.Part<ProjectSheetView>("Sheet").Parent).Children.Add(cover);
        d.Settle();
        Assert.Equal(new[] { "SheetCancelButton: covered", "SheetActionButton: covered" }, DrawnParts.Covered(d, "SheetPanel", page));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Text_OnATextOfTheSamePageIsFound() => Desk.Start(d => {
        LongDecision(d);
        d.Part<TextBlock>("LeadText").RenderTransform = new TranslateTransform(0, -16);
        d.Settle();
        Assert.Contains("TitleText / LeadText", DrawnParts.Collisions(d, "SheetPanel"));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Part_WiderThanItsPageIsFound() => Desk.Start(d => {
        ScrollViewer page = LongDecision(d);
        d.Part<TextBlock>("LeadText").Width = 2000;
        d.Settle();
        Assert.Contains("LeadText: out of reach", DrawnParts.OutOfReach(d, page));
    }, Desk.Narrow, Desk.Low);

    // The value has several lines. One line less, or all of it in one line, cuts letters off.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Value_ThatIsCutIsFound(bool isOneLine) => Desk.Start(d => {
        LongDecision(d);
        TextBox value = Assert.IsType<TextBox>(Assert.Single(DrawnParts.Holders(d, "SheetPanel", LongName)));
        Assert.Empty(DrawnParts.CutTexts(d, LongName));
        Assert.True(DrawnParts.ShowsLetter(d, value, LongName, LongName.Length - 1), "The end of the name is out of reach.");
        if (isOneLine) value.TextWrapping = TextWrapping.NoWrap;
        else value.MaxHeight = value.ActualHeight - 12;
        d.Settle();
        Assert.Contains(DrawnParts.CutTexts(d, LongName), report => report.Contains(": a letter is cut", StringComparison.Ordinal));
        Assert.False(DrawnParts.ShowsLetter(d, value, LongName, LongName.Length - 1), "A letter that is cut counts as whole.");
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Value_UnderACoverIsFound() => Desk.Start(d => {
        LongDecision(d);
        FrameworkElement value = Assert.Single(DrawnParts.Holders(d, "SheetPanel", LongName));
        ((Grid)d.Part<ProjectSheetView>("Sheet").Parent).Children.Add(new Border { Background = Brushes.Black });
        d.Settle();
        Assert.False(DrawnParts.ShowsLetter(d, value, LongName, 0), "A letter under a cover counts as shown.");
    }, Desk.Narrow, Desk.Low);

    // The count stands whole on one line. Only the copy that the desk measures in the rounded width needs a second one.
    [Fact]
    public void Count_ThatIsWholeIsNoFault() => Desk.Start(d => {
        d.Prepare();
        d.Write("QuestionBox", string.Join(" ", Enumerable.Repeat(StandInComputer.Question, 40)));
        Assert.Equal(new[] { "QuestionCount: a line is missing" }, d.CutTexts());
        Assert.Empty(DrawnParts.CutTexts(d));
    }, Desk.Narrow, Desk.Low);

    // The same count loses a line in each of these ways. Its own lines show it, so every report of the desk stays.
    [Theory]
    [InlineData("the layout cuts a line off")]
    [InlineData("the lines lie on each other")]
    [InlineData("the text ends with dots")]
    public void Count_ThatLosesALineIsFound(string way) => Desk.Start(d => {
        d.Prepare();
        Assert.Empty(DrawnParts.CutTexts(d));
        TextBlock count = d.Part<TextBlock>("QuestionCount");
        count.Width = 80;
        d.Settle();
        if (way == "the lines lie on each other") (count.LineStackingStrategy, count.LineHeight) = (LineStackingStrategy.BlockLineHeight, 8);
        else count.MaxHeight = count.ActualHeight - 12;
        if (way == "the text ends with dots") count.TextTrimming = TextTrimming.WordEllipsis;
        d.Settle();
        List<string> desk = d.CutTexts(), drawn = DrawnParts.CutTexts(d);
        Assert.Contains(desk, report => report.StartsWith("QuestionCount: ", StringComparison.Ordinal));
        Assert.All(desk, report => Assert.Contains(report, drawn));
        Assert.Contains(drawn, fault => fault.StartsWith("QuestionCount: ", StringComparison.Ordinal) && !desk.Contains(fault));
        if (way == "the lines lie on each other") Assert.Contains("QuestionCount: a line is missing", drawn);
    }, Desk.Narrow, Desk.Low);

    // A long value may break inside. An ordinary word beside it may not.
    [Fact]
    public void Word_ThatBreaksIsFoundBesideALongValue() => Desk.Start(d => {
        LongDecision(d);
        d.Part<TextBlock>("LeadText").Width = 30;
        d.Settle();
        Assert.Contains("LeadText: a word is broken", DrawnParts.CutTexts(d, LongName));
    }, Desk.Narrow, Desk.Low);

    // A decision that is longer than the lowest window, with a name that is longer than a line. It gives the page that scrolls.
    private static ScrollViewer LongDecision(Desk d) {
        string path = $"/shop/{LongName}";
        d.Computer.Put(path, StandInComputer.Lines);
        d.Click("PrimaryButton");
        d.ChooseFile(path);
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
        d.AskForReview();
        ScrollViewer page = d.Part<ScrollViewer>("Page");
        Assert.True(page.ScrollableHeight > 0, "The whole decision fits, so nothing is behind an edge.");
        return page;
    }
}
