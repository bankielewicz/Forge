using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The ways between the start page, the project and the calculator. Each place keeps its work.
public class RouteTests {
    private static readonly string[] Places = { "HomeResult", "ProjectResult", "PlanResult" };

    [Theory]
    [InlineData("HomeResult", "start page", "PrimaryButton")]
    [InlineData("ProjectResult", "project", "WindowsPathBox")]
    [InlineData("PlanResult", "calculator", "FileBox")]
    public void Menu_LeadsFromEveryPlaceToEachPlace(string result, string place, string focus) => Desk.Start(d => {
        foreach (string from in Places) {
            d.GoTo(from);
            d.Click("MenuButton");
            Assert.Equal((true, "SearchBox"), (d.Sees("FinderPanel"), d.Focus));
            d.Click(result);
            Assert.Equal((place, focus, false), (d.At, d.Focus, d.Sees("FinderPanel")));
        }
        Assert.Equal(StandInComputer.Nothing, d.Computer.Uses);
    });

    [Fact]
    public void Menu_StandsFirstAndClosesAgain() => Desk.Start(d => {
        Button menu = d.Part<Button>("MenuButton");
        Assert.Equal("Menu", d.NameOf(menu));
        Assert.True(d.Place(menu).Right <= d.Place(d.View.LayoutGroup).Left, "The menu does not stand before the layouts.");
        d.Click("MenuButton");
        d.Click("MenuButton");
        Assert.Equal((false, "MenuButton"), (d.Sees("FinderPanel"), d.Focus));
        d.Click("MenuButton");
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        Assert.Equal((false, "MenuButton", "start page"), (d.Sees("FinderPanel"), d.Focus, d.At));
    });

    [Theory]
    [InlineData("HomeResult", "OpenCaseButton")]
    [InlineData("ProjectResult", "WslOption")]
    [InlineData("PlanResult", "HereBox")]
    public void Tools_OpenByKeyAndEscapeGivesTheFocusBack(string place, string focus) => Desk.Start(d => {
        d.GoTo(place);
        d.FocusOn(d.Part<Control>(focus));
        Assert.True(d.Shortcut(Key.K, ModifierKeys.Control), "Ctrl+K finds no tools.");
        Assert.Equal((true, "SearchBox"), (d.Sees("FinderPanel"), d.Focus));
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        Assert.Equal((false, focus), (d.Sees("FinderPanel"), d.Focus));
    });

    [Fact]
    public void Tools_KeepTheKeyboardWhileTheyAreOpen() => Desk.Start(d => {
        d.Click("MenuButton");
        TextBox search = d.Part<TextBox>("SearchBox");
        Assert.Equal(("HomeResult ProjectResult PlanResult CaseResult", "CaseResult PlanResult ProjectResult HomeResult"), (d.Route(search, back: false), d.Route(search, back: true)));
    });

    [Fact]
    public void CaseResult_AsksForACaseOnce() => Desk.Start(d => {
        d.GoTo("CaseResult");
        Assert.Equal(("case", "start page", false), (string.Join(", ", d.Computer.Windows), d.At, d.Sees("FinderPanel")));
        Assert.Equal("0 file steps, 0 connections, 1 file windows, 0 browsers", d.Computer.Uses);
    });

    [Theory]
    [InlineData("HomeResult", "start page")]
    [InlineData("ProjectResult", "project")]
    [InlineData("PlanResult", "calculator")]
    public void Colors_OpenWhereThePersonIs(string result, string place) => Desk.Start(d => {
        d.GoTo(result);
        d.Click("ColorsButton");
        Assert.Equal((place, true, "FoundryOption"), (d.At, d.Sees("ColorsPanel"), d.Focus));
        Assert.True(d.IsReachable(d.Part<RadioButton>("FoundryOption")), "The colors are out of reach.");
        d.Choose("Daylight");
        d.Hit(d.Part<RadioButton>("DaylightOption"), Key.Escape);
        Assert.Equal((place, false, "ColorsButton"), (d.At, d.Sees("ColorsPanel"), d.Focus));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Question_KeepsItsCaretAndItsPlaceThroughTheRoutes() => Desk.Start(d => {
        d.Prepare();
        TextBox question = d.Part<TextBox>("QuestionBox");
        question.Select(4, 6);
        ScrollViewer page = d.Part<ScrollViewer>("ProjectPage");
        (double place, string uses) = (page.VerticalOffset, d.Computer.Uses);
        d.GoTo("PlanResult");
        d.Fill("4", "3", "8");
        d.GoTo("ProjectResult");
        Assert.Same(question, d.Part<TextBox>("QuestionBox"));
        Assert.Equal((StandInComputer.Question, 4, 6, place), (question.Text, question.SelectionStart, question.SelectionLength, page.VerticalOffset));
        Assert.Equal(("QuestionBox", uses), (d.Focus, d.Computer.Uses));
        d.GoTo("PlanResult");
        Assert.Equal(("4", "3", "8"), (d.View.FileBox.Text, d.View.HereBox.Text, d.View.FreeBox.Text));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void StartPage_LeadsBackToTheWork() => Desk.Start(d => {
        d.GetAnswer();
        d.GoTo("HomeResult");
        Assert.Equal(("Resume project", "PrimaryButton", true), (d.NameOf(d.Part<Button>("PrimaryButton")), d.Focus, d.Sees("StartOverButton")));
        d.Click("PrimaryButton");
        Assert.Equal(("project", "No. Offer a repair.", 1), (d.At, d.Reply(), d.Computer.Llama.Sends));
    });

    [Fact]
    public void Stop_StaysInReachOnEveryRoute() => Desk.Start(d => {
        using Hang hang = new();
        hang.Keep(d.Computer.RulesFile);
        d.Click("PrimaryButton");
        d.Take("WslOption");
        d.Write("DistributionBox", StandInComputer.Distribution);
        d.Write("WslPathBox", StandInComputer.Rules);
        d.Click("UseFileButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file.");
        foreach (string place in Places) {
            d.GoTo(place);
            Assert.Equal(("Forge reads the file", true), (d.Read("WorkTitle"), d.IsReachable(d.Part<Button>("StopButton"))));
        }
        d.Click("StopButton");
        Assert.Equal((ProjectWork.None, false), (d.Computer.State.Work, d.Sees("StopButton")));
        hang.Dispose();
        d.Settle();
        Assert.Equal("no file, no server, no answer", d.Computer.Holds);
    });
}
