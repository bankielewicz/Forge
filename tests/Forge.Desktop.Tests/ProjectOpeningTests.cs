using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// Opening a case reads into a different project. The old one stays on screen until the read succeeds.
public class ProjectOpeningTests {
    private const string Draft = "I still need to check the receipt.";

    [Theory]
    [InlineData("ExpectedBox", "Offer another repair.")]
    [InlineData("QuestionBox", "Can the customer keep the lamp?")]
    [InlineData("WslPathBox", "/shop/Returns.md")]
    [InlineData("DistributionBox", "Another")]
    [InlineData("PortBox", "8099")]
    public void SlowOpen_AcceptsNoEditsThatWouldBeThrownAway(string name, string typed) => Desk.Start(d => {
        using Hang hold = new();
        Prepare(d);
        if (name == "PortBox") d.Click("OpenServerButton");
        if (name is "WslPathBox" or "DistributionBox") d.Click("OpenFileButton");
        TextBox box = d.Part<TextBox>(name);
        Assert.True(CanEdit(box), $"Cannot edit {name} before opening the case.");
        Begin(d, hold);
        Assert.Same(box, d.Part<TextBox>(name));
        bool allowed = CanEdit(box);
        if (allowed) d.Write(name, typed);
        bool tookEdit = box.Text == typed;
        Finish(d, hold);
        Assert.Equal((false, StandInComputer.Expected), (d.Sees("FirstAnswer"), d.Part<TextBox>("ReviewedText").Text));
        Assert.Equal((false, false, false), (allowed, tookEdit, box.Text == typed));
    }, Desk.Narrow, Desk.Low);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void SlowOpen_KeepsStopAndProtectsTheQuestionAcrossLayouts(string layout) => Desk.Start(d => {
        using Hang hold = new();
        Prepare(d);
        Begin(d, hold);
        d.Choose(layout);
        TextBox question = d.Part<TextBox>("QuestionBox");
        bool canEdit = CanEdit(question);
        Assert.True(d.IsReachable(d.Part<Button>("StopButton")));
        d.Click("StopButton");
        Finish(d, hold);
        Assert.Equal(("project", true, true, Draft), (d.At, d.Sees("FirstAnswer"), CanEdit(question), question.Text));
        d.Write("QuestionBox", "Is the receipt enough?");
        Assert.Equal("Is the receipt enough?", d.Computer.Projects[0].State.Question);
        Assert.Equal((false, 1, "none"), (canEdit, d.Computer.Llama.Sends, d.Decision));
    });

    [Theory]
    [InlineData("calculator")]
    [InlineData("tools")]
    [InlineData("start page")]
    public void SlowOpen_LeavesThePersonWhereTheyWent(string where) => Desk.Start(d => {
        using Hang hold = new();
        Prepare(d);
        Begin(d, hold);
        if (where == "calculator") {
            d.GoTo("PlanResult");
            d.Write("FileBox", "250");
        } else if (where == "tools") {
            d.Shortcut(Key.K, ModifierKeys.Control);
            d.Write("SearchBox", "plan");
        } else {
            d.GoTo("HomeResult");
        }
        string page = d.At;
        string focus = d.Focus;
        Assert.Equal(where == "tools" ? "project" : where, page);
        Finish(d, hold);
        Assert.Equal((page, focus, true), (d.At, d.Focus, d.Focused is { } part && d.IsReachable(part)));
        if (where == "calculator") Assert.Equal("250", d.Part<TextBox>("FileBox").Text);
        if (where == "tools") {
            Assert.Equal("plan", d.Part<TextBox>("SearchBox").Text);
            d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        }
        if (d.At != "project") d.GoTo("ProjectResult");
        Assert.Equal(StandInComputer.Expected, d.Part<TextBox>("ReviewedText").Text);
        Assert.Equal((false, false, 1), (d.Sees("FirstAnswer"), d.Sees("StopButton"), d.Computer.Llama.Sends));
    });

    [Fact]
    public void SlowOpen_WithoutAnotherDestinationShowsTheCase() => Desk.Start(d => {
        using Hang hold = new();
        Prepare(d);
        d.GoTo("HomeResult");
        Begin(d, hold);
        Finish(d, hold);
        Assert.Equal(("project", StandInComputer.Expected, false, 1),
            (d.At, d.Part<TextBox>("ReviewedText").Text, d.Sees("WorkBar"), d.Computer.Llama.Sends));
        Assert.Null(d.Computer.State.ToSend);
        Assert.Null(d.Computer.State.Server);
    });

    [Fact]
    public void FailedOpen_LeavesTheDraftEditable() => Desk.Start(d => {
        using Hang hold = new();
        Prepare(d);
        d.Computer.Files.Add(ProjectFiles.Case(StandInComputer.OtherPlace), "This is no case.");
        Begin(d, hold, StandInComputer.OtherPlace);
        Finish(d, hold);
        Assert.Equal(("The case file is not clear", Draft, "No. Offer a repair."),
            (d.Read("WorkTitle"), d.Part<TextBox>("QuestionBox").Text, d.Reply()));
        Assert.True(CanEdit(d.Part<TextBox>("QuestionBox")));
        d.Write("QuestionBox", "Where does the receipt go?");
        Assert.Equal(("Where does the receipt go?", 1), (d.Computer.Projects[0].State.Question, d.Computer.Llama.Sends));
    });

    private static bool CanEdit(TextBox box) => box.IsEnabled && !box.IsReadOnly;

    private static void Prepare(Desk d) {
        d.GetAnswer();
        d.SaveCase();
        d.Click("AskAgainButton");
        d.Write("QuestionBox", Draft);
    }

    private static void Begin(Desk d, Hang hold, string path = StandInComputer.Place) {
        hold.Keep(d.Computer.Case(path));
        d.Computer.Pick(path);
        d.GoTo("CaseResult");
        Assert.StartsWith("This replaces the current project", d.Decision);
        d.Click("SheetActionButton");
        d.Wait(() => hold.Here.IsCompleted, "Forge never reads the selected case.");
        Assert.Equal((ProjectWork.Opening, "none", true), (d.Computer.State.Work, d.Decision, d.Sees("StopButton")));
    }

    private static void Finish(Desk d, Hang hold) {
        hold.Dispose();
        d.Rest();
        d.Wait(() => !d.Sees("StopButton"), "The case did not finish opening.");
    }
}
