using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Controls;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The browser of an answer and the end of the window. Nothing runs on, and nothing is lost without a question.
public class ProjectEndTests {
    [Fact]
    public void RealWindow_TakesTheToolsOfWindows() => Desk.Start(d => {
        MainWindow window = App.Compose(CultureInfo.InvariantCulture, new StandInLook());
        Assert.IsType<WindowsTools>(((WorkspaceSession)window.View.DataContext).Project.Tools);
        window.Close();
        Assert.Equal(StandInComputer.Nothing, d.Computer.Uses);
    });

    [Fact]
    public void Browser_ComesOnlyWithAnAnswerAndStaysOnEveryRoute() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        pc.HasBrowser = true;
        d.Prepare();
        d.AskForReview();
        Assert.Empty(pc.Browsers);
        d.Decide();
        PretendBrowser browser = Assert.Single(pc.Browsers);
        browser.Ready();
        d.Settle();
        browser.Load();
        d.Settle();
        Assert.Contains("Offer a repair.", Assert.Single(browser.Pages));
        d.GoTo("PlanResult");
        d.GoTo("ProjectResult");
        d.Choose("Developer");
        Assert.Equal((1, 0, 1), (pc.Browsers.Count, browser.Disposals, browser.Pages.Count));
    });

    [Fact]
    public void Browser_GoesWithTheWindow() => Desk.Start(d => {
        d.Computer.HasBrowser = true;
        d.GetAnswer();
        PretendBrowser browser = Assert.Single(d.Computer.Browsers);
        browser.Ready();
        d.Settle();
        d.Shell.Close();
        Assert.Equal(1, browser.Disposals);
    });

    [Fact]
    public void Browser_GoesWithItsProject() => Desk.Start(d => {
        d.Computer.HasBrowser = true;
        d.GetAnswer();
        PretendBrowser browser = Assert.Single(d.Computer.Browsers);
        browser.Ready();
        d.Settle();
        d.GoTo("HomeResult");
        d.Click("StartOverButton");
        d.Click("SheetActionButton");
        Assert.Equal((1, 1), (browser.Disposals, d.Computer.Browsers.Count));
    });

    [Fact]
    public void Answer_IsWholeWithoutABrowser() => Desk.Start(d => {
        d.Computer.Llama.Reply = PretendLlama.Cited("No.\n\n- Offer a **repair**.\n- Ask the duty lead.", 4, 5);
        d.GetAnswer();
        Assert.Contains("Ask the duty lead.", d.Reply());
        Assert.Empty(d.Computer.Browsers);
    });

    [Fact]
    public void Window_ThatClosesStopsTheWork() => Desk.Start(d => {
        TaskCompletionSource reply = d.SendAndWait();
        d.Shell.Close();
        Assert.Equal(ProjectWork.None, d.Computer.State.Work);
        reply.SetResult();
        d.Settle();
        Assert.Equal(("Rules.md, lamp-7b, no answer", 1), (d.Computer.Holds, d.Computer.Llama.Sends));
    });

    [Fact]
    public void Window_StaysOpenDuringASave() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        bool isClosed = false;
        d.Shell.Closed += (_, _) => isClosed = true;
        d.GetAnswer();
        d.WriteExpected();
        pc.Pick(StandInComputer.Place);
        d.Click("ReviewCaseButton");
        pc.Files.Made = file => hang.Keep(file);
        d.Click("SheetActionButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not save the case.");
        d.Shell.Close();
        Assert.False(isClosed, "The window closes during a save.");
        hang.Dispose();
        d.Rest();
        Assert.Equal((true, $"Saved in {StandInComputer.Place}."), (pc.HasCase(), d.Read("CaseStatus")));
        d.Shell.Close();
        Assert.True(isClosed, "The window does not close after the save.");
    });

    [Fact]
    public void Window_AsksBeforeAnExpectedAnswerIsLost() => Desk.Start(d => {
        bool isClosed = false;
        d.Shell.Closed += (_, _) => isClosed = true;
        d.GetAnswer();
        d.WriteExpected();
        d.Shell.Close();
        d.Settle();
        Assert.False(isClosed, "The window closes and the expected answer is lost.");
        Assert.Equal("Close Forge? The expected answer that you wrote is not saved.", d.Decision);
        d.Click("SheetCancelButton");
        Assert.Equal((false, StandInComputer.Expected), (isClosed, d.Part<TextBox>("ExpectedBox").Text));
        d.Shell.Close();
        d.Settle();
        d.Click("SheetActionButton");
        Assert.True(isClosed, "The window does not close.");
    });
}
