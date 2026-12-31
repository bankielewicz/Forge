using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The start page, the project and a decision in every size, layout and color, with the keyboard.
public class ProjectPageTests {
    // The four sizes that the window must work in, and the way back to the first.
    private static readonly (double Width, double Height)[] Sizes = { (984, 601), (1120, 670), (1344, 861), (1920, 1080), (984, 601) };

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Pages_KeepTheirNextActionInReach(string layout) => Desk.Start(d => {
        d.Choose(layout);
        Fits(d, "HomePage");
        d.Click("PrimaryButton");
        Fits(d, "ProjectPage");
        d.ChooseFile();
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
        // Only the Developer layout shows the hash of the file. In a narrow place it is longer than a line.
        string[] hash = layout == "Developer" ? new[] { d.Computer.State.Source!.Sha256 } : Array.Empty<string>();
        Fits(d, "ProjectPage", hash);
        d.AskForReview();
        // Its decision also shows the exact text for the server. That is data, so a full line of it can end inside a word.
        Fits(d, "SheetPanel", layout == "Developer" ? hash.Append(d.Computer.State.ToSend!.Body).ToArray() : hash);
        d.Decide();
        Fits(d, "ProjectPage", hash);
        d.WriteExpected();
        Fits(d, "ProjectPage", hash);
        Assert.Equal(StandInComputer.Expected, d.Part<TextBox>("ExpectedBox").Text);
    });

    [Fact]
    public void Decision_KeepsItsActionsInReachWithLongValues() => Desk.Start(d => {
        string folder = new('s', 120), name = new string('f', 120) + ".md", model = new('m', 200);
        string path = $"/{folder}/{name}";
        d.Computer.Put(path, StandInComputer.Lines);
        d.Computer.Llama.Model = model;
        d.Click("PrimaryButton");
        d.ChooseFile(path);
        d.CheckServer();
        d.Write("QuestionBox", string.Join(" ", Enumerable.Repeat(StandInComputer.Question, 40)));
        Fits(d, "ProjectPage", folder, name, model);
        d.AskForReview();
        Fits(d, "SheetPanel", folder, name, model);
        Assert.True(d.IsReachable(d.Part<Button>("SheetCancelButton")), "Cancel is out of reach.");
        Assert.Contains("File: " + new string('f', 120) + ".md", d.Facts());
    });

    [Theory]
    [InlineData("Foundry")]
    [InlineData("Daylight")]
    [InlineData("Bench")]
    [InlineData("High contrast")]
    public void Colors_KeepThePagesReadable(string theme) => Desk.Start(d => {
        if (theme == "High contrast") d.Pc.Turn(true);
        else d.UseColors(theme, "#FF8A3D");
        d.Settle();
        var pale = new List<string>(d.Pale());
        d.Computer.Llama.Instead["GET /props"] = () => PretendLlama.Json("{}", System.Net.HttpStatusCode.Forbidden);
        d.Click("PrimaryButton");
        d.ChooseFile();
        d.CheckServer();
        pale.AddRange(d.Pale());
        d.Computer.Llama.Instead.Clear();
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
        d.AskForReview();
        d.Decide();
        d.WriteExpected();
        pale.AddRange(d.Pale());
        d.Click("MenuButton");
        pale.AddRange(d.Pale());
        Assert.Empty(pale);
    });

    [Fact]
    public void PageKeys_MoveThePageThatShows() => Desk.Start(d => {
        d.GetAnswer();
        d.WriteExpected();
        ScrollViewer page = d.Part<ScrollViewer>("ProjectPage");
        // The passage is open, so its button is gone. This one stands at the start of the page.
        Button target = d.Part<Button>("AskAgainButton");
        d.FocusOn(target);
        page.ScrollToTop();
        d.Settle();
        Assert.Equal(("AskAgainButton", true), (d.Focus, d.IsReachable(target)));
        d.Hit(target, Key.PageDown);
        d.Settle();
        Assert.True(page.VerticalOffset > 0, "Page Down does not move the project.");
        Assert.Equal("AskAgainButton", d.Focus);
        d.Hit(target, Key.PageUp);
        d.Settle();
        Assert.Equal(0, page.VerticalOffset);
        Assert.True(d.IsReachable(target), "The button with the focus does not come back into view.");
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void PageKeys_MoveTheDecisionAndNothingBehindIt() => Desk.Start(d => {
        d.Choose("Developer");
        d.Prepare();
        ScrollViewer behind = d.Part<ScrollViewer>("ProjectPage");
        d.AskForReview();
        ScrollViewer page = d.Part<ScrollViewer>("Page");
        double offset = behind.VerticalOffset;
        d.Hit(d.Part<Button>("SheetCancelButton"), Key.PageDown);
        d.Settle();
        Assert.True(page.VerticalOffset > 0, "Page Down does not move the decision.");
        Assert.Equal(offset, behind.VerticalOffset);
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void PageKeys_StayInALongQuestionUntilItsEnd() => Desk.Start(d => {
        d.Prepare();
        TextBox question = d.Part<TextBox>("QuestionBox");
        d.Write("QuestionBox", string.Join("\n", Enumerable.Range(1, 60).Select(i => "Line " + i)));
        question.CaretIndex = 0;
        d.Settle();
        d.Hit(question, Key.PageDown);
        d.Settle();
        Assert.True(question.CaretIndex > 0, "Page Down does not move the caret in a long question.");
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Refusal_KeepsItsWayOnInReach() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.ChooseFile($"/{new string('s', 120)}/Missing.md");
        foreach ((double width, double height) in Sizes) {
            d.Resize(width, height);
            Assert.True(d.IsReachable(d.Part<Button>("NextButton")), $"The way on is out of reach at {width} x {height}.");
            Assert.Empty(d.CutTexts());
            Assert.Empty(d.Overlaps("WorkBar"));
        }
    });

    [Fact]
    public void Focus_IsInViewAfterAChangeElsewhere() => Desk.Start(d => {
        d.GetAnswer();
        d.WriteExpected();
        d.GoTo("PlanResult");
        d.Choose("Developer");
        d.Resize(Desk.Narrow, Desk.Low);
        d.GoTo("ProjectResult");
        Assert.Equal("ExpectedBox", d.Focus);
        Assert.True(d.IsReachable(d.Part<TextBox>("ExpectedBox")), "The focus is out of view.");
    });

    [Fact]
    public void Colors_TakeThePlaceOfTheTools() => Desk.Start(d => {
        d.Click("MenuButton");
        d.Click("ColorsButton");
        Assert.Equal((false, true, "FoundryOption"), (d.Sees("FinderPanel"), d.Sees("ColorsPanel"), d.Focus));
        d.Hit(d.Part<RadioButton>("FoundryOption"), Key.Escape);
        Assert.Equal((false, "ColorsButton"), (d.Sees("ColorsPanel"), d.Focus));
    });

    [Fact]
    public void Tools_AskedForTwiceStillLeadBack() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.FocusOn(d.Part<RadioButton>("WslOption"));
        Assert.True(d.Shortcut(Key.K, ModifierKeys.Control));
        Assert.True(d.Shortcut(Key.K, ModifierKeys.Control));
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        Assert.Equal((false, "WslOption"), (d.Sees("FinderPanel"), d.Focus));
    });

    [Fact]
    public void Tools_CloseByAPressBesideThem() => Desk.Start(d => {
        d.Click("MenuButton");
        Border beside = d.Part<Border>("FinderCover");
        beside.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
        d.Settle();
        Assert.Equal((false, "start page"), (d.Sees("FinderPanel"), d.At));
    });

    // One next action. It can be reached in each size, and no text is cut off or lies on another one.
    private static void Fits(Desk d, string part, params string[] longValues) {
        string action = d.MainActions();
        Assert.DoesNotContain(" ", action);
        Assert.NotEqual("", action);
        DrawnParts.Fit(d, part, action, Sizes, longValues);
    }
}
