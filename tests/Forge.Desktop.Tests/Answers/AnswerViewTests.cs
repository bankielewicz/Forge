using System;
using System.IO;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

public class AnswerViewTests {
    private const string First = "Assign urgent priority.", Second = "Use routine priority.";
    private static readonly string Long = string.Concat(Enumerable.Repeat("Assign urgent priority and notify the duty lead. ", 208));

    // The native text

    [Theory]
    [InlineData(First)]
    [InlineData("  one\r\n\ttwo\n\nthree  ")]
    [InlineData("<b>bold</b> &amp; <script>alert(1)</script>")]
    [InlineData("\u00FC \u65E5\u672C \U0001F642")]
    public void Show_WithoutABrowser_GivesTheExactTextToReadAndCopy(string text) => AnswerStage.Use(s => {
        s.HasBrowser = false;
        AnswerView view = s.Add();
        view.Show(text, "Concise answer");
        s.Settle();
        Assert.Equal(("text, no button", text), (AnswerStage.State(view), view.AnswerText.Text));
        view.AnswerText.SelectAll();
        Assert.Equal((text, true, "Concise answer"), (view.AnswerText.SelectedText, view.AnswerText.IsReadOnly, AnswerStage.NameOf(view.AnswerText)));
        Assert.Same(view.AnswerText, view.Entry);
    });

    [Fact]
    public void Show_WithTheViewOfTheApp_NeedsNoWindow() => AnswerStage.Use(s => {
        AnswerView view = new();
        s.Attach(view);
        view.Paint(false);
        view.Show(First, "Concise answer");
        s.Settle();
        Assert.Equal(("text, no button", First), (AnswerStage.State(view), view.AnswerText.Text));
    });

    [Fact]
    public void Show_WithTheLongestAnswer_StaysWholeNativeText() => AnswerStage.Use(s => {
        string text = string.Concat(Enumerable.Repeat("0123456 ", 8 * 1024));
        AnswerView view = s.Add();
        view.Show(text, "Concise answer");
        s.Settle();
        Assert.Equal("text, no button", AnswerStage.State(view));
        view.AnswerText.SelectAll();
        Assert.Equal(text, view.AnswerText.SelectedText);
        Assert.True(s.HoldsAll(view), "The end of the answer is cut.");
        Assert.Empty(s.Browsers);
    });

    [Fact]
    public void Show_WithTheSameAnswer_KeepsWhatThePersonDoes() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, First);
        view.AnswerText.Select(7, 6);
        view.Show(First, "Concise answer");
        s.Settle();
        Assert.Equal(("urgent", 0), (view.AnswerText.SelectedText, browser.Disposals));
        Assert.Single(s.Browsers);
    });

    // The start of a browser

    [Theory]
    [InlineData("not painted")]
    [InlineData("not in the window")]
    [InlineData("high contrast")]
    [InlineData("plain text chosen")]
    public void Browser_StartsOnlyWhenItCanBeUsed(string reason) => AnswerStage.Use(s => {
        AnswerView view = s.Add(isPainted: reason != "not painted");
        if (reason == "not in the window") s.Detach(view);
        if (reason == "high contrast") s.Use(Look.First, isHighContrast: true);
        view.IsPlain = reason == "plain text chosen";
        Assert.Equal(0, s.Asked);
        view.Show(First, "Concise answer");
        s.Settle();
        Assert.Equal((First, 0), (view.AnswerText.Text, s.Asked));

        if (reason == "not in the window") s.Attach(view);
        view.IsPlain = false;
        s.Use(Look.First);
        Assert.Equal(("text, no button", 1), (AnswerStage.State(view), s.Asked));
        Assert.True(Assert.Single(s.Browsers).WasInTheWindow, "The browser started without a place in the window.");
    });

    [Fact]
    public void Browser_TakesThePlaceOfTheTextOnlyWithItsPage() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        Assert.Equal("none, no button", AnswerStage.State(view));
        PretendBrowser browser = s.Start(view, First);
        Assert.Empty(browser.Pages);
        browser.Ready();
        s.Settle();
        Assert.Equal("text, no button", AnswerStage.State(view));
        Assert.Contains(First, Assert.Single(browser.Pages));
        browser.Load();
        s.Settle();
        Assert.Equal("browser, Show plain text", AnswerStage.State(view));
        Assert.True(view.BrowserHost.IsAncestorOf(browser.Element));
        Assert.Equal("Concise answer", AutomationProperties.GetName(browser.Element));
        Assert.Same(view.PlainTextButton, view.Entry);
    });

    [Fact]
    public void Browser_OpensOnlyThePageOfTheView() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, First);
        bool early = browser.Begin(1);
        browser.Ready();
        s.Settle();
        bool own = browser.Begin(2), other = browser.Begin(3);
        browser.End(3, false);
        s.Settle();
        Assert.Equal((false, true, false, "text, no button"), (early, own, other, AnswerStage.State(view)));
        browser.End(2, true);
        s.Settle();
        bool late = browser.Begin(4);
        browser.End(4, false);
        s.Settle();
        Assert.Equal((false, "browser, Show plain text"), (late, AnswerStage.State(view)));
        Assert.Single(browser.Pages);
    });

    // What can go wrong

    [Theory]
    [InlineData("open")]
    [InlineData("start")]
    [InlineData("later start")]
    [InlineData("page")]
    [InlineData("load")]
    [InlineData("process")]
    public void Failure_LeavesTheTextAndTriesNoMore(string fault) => AnswerStage.Use(s => {
        var error = new FileNotFoundException("A part of the browser is not there.");
        if (fault == "open") s.OpenFault = error;
        s.Prepare = browser => {
            if (fault == "start") browser.StartFault = error;
            if (fault == "page") browser.PageFault = error;
        };
        AnswerView view = s.Add();
        view.Show(First, "Concise answer");
        s.Settle();
        Assert.Equal(("text, no button", First, 1), (AnswerStage.State(view), view.AnswerText.Text, s.Asked));

        foreach (PretendBrowser browser in s.Browsers) {
            if (fault == "later start") browser.Refuse();
            else browser.Ready();
            s.Settle();
            if (fault == "load") browser.Load(isThere: false);
            if (fault != "process") continue;
            browser.Load();
            s.Settle();
            Assert.Equal("browser, Show plain text", AnswerStage.State(view));
            s.FocusOn(browser.Element);
            browser.Crash();
        }
        s.Settle();
        Assert.Equal(("text, no button", First), (AnswerStage.State(view), view.AnswerText.Text));
        Assert.All(s.Browsers, browser => Assert.Equal(1, browser.Disposals));
        if (fault == "process") Assert.Equal("AnswerText", s.Focus);

        view.Show(Second, "Concise answer");
        s.Settle();
        Assert.Equal(("text, no button", Second, 1), (AnswerStage.State(view), view.AnswerText.Text, s.Asked));
    });

    [Theory]
    [InlineData("new answer", "text", Second)]
    [InlineData("clear", "none", "")]
    [InlineData("contrast", "text", First)]
    [InlineData("unload", "none", First)]
    [InlineData("dispose", "none", "")]
    public void LateStart_AfterTheViewWentOn_ChangesNothing(string way, string shown, string text) => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser old = s.Start(view, First);
        Leave(s, view, way);
        old.Ready();
        s.Settle();
        Assert.Equal((shown, text, 1), (AnswerStage.Shown(view), view.AnswerText.Text, old.Disposals));
        Assert.Empty(old.Pages);
    });

    [Theory]
    [InlineData("new answer", "text", Second)]
    [InlineData("clear", "none", "")]
    [InlineData("contrast", "text", First)]
    [InlineData("unload", "none", First)]
    [InlineData("dispose", "none", "")]
    public void LatePage_AfterTheViewWentOn_ShowsNothingOld(string way, string shown, string text) => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser old = s.Start(view, First);
        old.Ready();
        s.Settle();
        Assert.True(old.Begin(1));
        Leave(s, view, way);
        old.End(1, true);
        bool another = old.Begin(2);
        old.Crash();
        s.Settle();
        Assert.Equal((shown, text, false), (AnswerStage.Shown(view), view.AnswerText.Text, another));

        // The late failure belongs to the old browser. The next one works, except after the end of the view.
        if (way == "unload") s.Attach(view);
        if (way == "contrast") s.Use(Look.First);
        if (way is "clear" or "dispose") view.Show(Second, "Concise answer");
        s.Settle();
        if (way == "dispose") {
            Assert.Equal(("none", 1), (AnswerStage.Shown(view), s.Browsers.Count));
            return;
        }
        Assert.Equal(2, s.Browsers.Count);
        s.Finish(s.Browsers[^1]);
        Assert.Equal("browser, Show plain text", AnswerStage.State(view));
        Assert.Contains(view.AnswerText.Text, s.Browsers[^1].Pages[^1]);
    });

    [Fact]
    public void NewAnswer_TakesTheOldPageAwayAtOnce() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser old = s.Format(view, First);
        PretendBrowser next = s.Start(view, Second, "Explain answer");
        Assert.Equal((1, false), (old.Disposals, view.BrowserHost.IsAncestorOf(old.Element)));
        Assert.Equal("Explain answer", AnswerStage.NameOf(view.AnswerText));
        s.Finish(next);
        Assert.Equal("browser, Show plain text", AnswerStage.State(view));
        Assert.Contains(Second, Assert.Single(next.Pages));
    });

    [Fact]
    public void TwoAnswers_DependOnThemselvesOnly() => AnswerStage.Use(s => {
        AnswerView one = s.Add(), other = s.Add();
        PretendBrowser first = s.Format(one, First), second = s.Format(other, Second, "Explain answer");
        first.Crash();
        s.Settle();
        Assert.Equal(("text, no button", "browser, Show plain text"), (AnswerStage.State(one), AnswerStage.State(other)));
        one.Dispose();
        one.Dispose();
        s.Settle();
        Assert.Equal(("none", "browser, Show plain text", Second), (AnswerStage.Shown(one), AnswerStage.State(other), other.AnswerText.Text));
        Assert.Equal((1, 0), (first.Disposals, second.Disposals));
    });

    // The choice of the person

    [Theory]
    [InlineData("focus")]
    [InlineData("selection")]
    public void Page_WhileTheTextIsInUse_WaitsForAChoice(string use) => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, First);
        view.AnswerText.Select(7, use == "selection" ? 6 : 0);
        s.FocusOn(use == "focus" ? view.AnswerText : s.Before);
        string before = s.Focus;
        s.Finish(browser);
        Assert.Equal(("text, Show formatted view", before), (AnswerStage.State(view), s.Focus));
        s.FocusOn(s.After);
        Assert.Equal("text, Show formatted view", AnswerStage.State(view));

        s.Press(view.PlainTextButton);
        Assert.Equal(("browser, Show plain text", "PlainTextButton"), (AnswerStage.State(view), s.Focus));
        s.Press(view.PlainTextButton);
        Assert.Equal(("text, Show formatted view", "PlainTextButton"), (AnswerStage.State(view), s.Focus));
        Assert.Equal((7, use == "selection" ? "urgent" : ""), (view.AnswerText.SelectionStart, view.AnswerText.SelectedText));
        Assert.Single(browser.Pages);
    });

    [Fact]
    public void PlainText_StaysChosenForTheNextAnswer() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        s.Format(view, First);
        s.Press(view.PlainTextButton);
        Assert.True(view.IsPlain);
        view.Show(Second, "Explain answer");
        s.Settle();
        Assert.Equal(("text, Show formatted view", Second, 1), (AnswerStage.State(view), view.AnswerText.Text, s.Asked));

        s.Press(view.PlainTextButton);
        Assert.Equal((false, 2), (view.IsPlain, s.Browsers.Count));
        s.Finish(s.Browsers[^1]);
        Assert.Equal("browser, Show plain text", AnswerStage.State(view));
        Assert.Contains(Second, s.Browsers[^1].Pages[^1]);
    });

    // Colors

    [Fact]
    public void Colors_DrawThePageAgainOnlyWhenItUsesThem() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Format(view, First);
        s.Use(Look.First with { Accent = Color.FromRgb(0x12, 0x34, 0x56) });
        Assert.Single(browser.Pages);

        s.Use(Look.First with { Theme = Theme.Daylight });
        Assert.Equal(2, browser.Pages.Count);
        Assert.All(new[] { "#201E1B", "#FFFEFA", "#005D89" }, color => Assert.Contains(color, browser.Pages[^1]));
        browser.Load();
        s.Settle();
        Assert.Equal(("browser, Show plain text", 0), (AnswerStage.State(view), browser.Disposals));
    });

    // Two pages on their way could change places.
    [Fact]
    public void Colors_DuringALoad_WaitForItsEnd() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, First);
        browser.Ready();
        s.Settle();
        s.Use(Look.First with { Theme = Theme.Bench });
        Assert.Single(browser.Pages);
        browser.Load();
        s.Settle();
        Assert.Equal(2, browser.Pages.Count);
        Assert.Contains("#0A2031", browser.Pages[^1]);
        browser.Load();
        s.Settle();
        Assert.Equal(("browser, Show plain text", 2), (AnswerStage.State(view), browser.Pages.Count));
    });

    [Fact]
    public void HighContrast_ShowsTheTextAndEndsTheBrowser() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Format(view, First);
        s.FocusOn(browser.Element);
        s.Use(Look.First, isHighContrast: true);
        Assert.Equal(("text, no button", "AnswerText", 1), (AnswerStage.State(view), s.Focus, browser.Disposals));
        Assert.Equal(s.Hex("Ink"), Desk.Hex(view.AnswerText.Foreground));
        view.Show(Second, "Concise answer");
        s.Settle();
        Assert.Equal((Second, 1), (view.AnswerText.Text, s.Asked));
    });

    [Theory]
    [InlineData("Foundry")]
    [InlineData("Daylight")]
    [InlineData("Bench")]
    public void Text_IsClearAndShowsItsFocusInEachTheme(string theme) => AnswerStage.Use(s => {
        s.HasBrowser = false;
        AnswerView view = s.Add();
        s.Use(Look.First with { Theme = Enum.Parse<Theme>(theme) });
        view.Show(First, "Concise answer");
        s.Settle();
        Assert.Equal(("text", s.Hex("Ink")), (AnswerStage.Shown(view), Desk.Hex(view.AnswerText.Foreground)));
        Assert.True(Ratio.Of(Desk.Paint(s.Hex("Ink")), Desk.Paint(Desk.Hex(Desk.Face(view.AnswerText)?.Background))) >= 4.5);
        Assert.False(HasRing(view.AnswerText, s.Hex("Focus")));
        s.PretendKeyboard(view.AnswerText, true);
        Assert.True(HasRing(view.AnswerText, s.Hex("Focus")), "The focus does not show.");
    });

    // Place and keys

    [Fact]
    public void Resize_KeepsTheWholeAnswerInBothViews() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, Long);
        Assert.True(s.HoldsAll(view), "The end of the answer is cut.");
        s.Finish(browser);
        double height = view.AnswerText.ActualHeight;
        foreach ((double width, double tall) in new[] { (Desk.Narrow, Desk.Low), (1120.0, 670.0), (1920.0, 1080.0), (Desk.Wide, Desk.Tall) }) {
            s.Resize(width, tall);
            Assert.Equal("browser, Show plain text", AnswerStage.State(view));
            Assert.True(s.HoldsAll(view), $"The end of the answer is cut at {width}.");
            Assert.True(view.BrowserHost.ActualHeight >= view.AnswerText.ActualHeight, $"The browser is too low at {width}.");
        }
        Assert.Equal(height, view.AnswerText.ActualHeight);
        Assert.Single(browser.Pages);
    });

    // A browser cannot draw an endless surface. The native text can.
    [Fact]
    public void Resize_ToAVeryLongColumn_ShowsTheText() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        s.Format(view, Long);
        s.Resize(320, Desk.Tall);
        Assert.Equal("text", AnswerStage.Shown(view));
        Assert.True(s.HoldsAll(view), "The end of the answer is cut.");
        s.Resize(Desk.Wide, Desk.Tall);
        Assert.Equal("browser, Show plain text", AnswerStage.State(view));
    });

    [Fact]
    public void Wheel_OverTheAnswer_MovesThePage() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, Long);
        s.TurnWheel(view.AnswerText);
        double moved = s.Page.VerticalOffset;
        Assert.True(moved > 0, "The page stays over the text.");
        s.Page.ScrollToTop();
        s.Finish(browser);
        s.TurnWheel(browser.Element);
        Assert.Equal((moved, 0), (s.Page.VerticalOffset, browser.Wheels));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Tab_FindsTheButtonAndTheOneAnswer() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, First);
        Assert.Equal(("AnswerText AfterButton", "AfterButton AnswerText"), (s.Route(back: false), s.Route(back: true)));
        s.FocusOn(s.Before);
        s.Finish(browser);
        Assert.Equal(("PlainTextButton Browser AfterButton", "AfterButton Browser PlainTextButton"), (s.Route(back: false), s.Route(back: true)));
        s.Press(view.PlainTextButton);
        Assert.Equal(("PlainTextButton AnswerText AfterButton", "AfterButton AnswerText PlainTextButton"), (s.Route(back: false), s.Route(back: true)));
    });

    // More cases after the first review

    [Theory]
    [InlineData("focus")]
    [InlineData("selection")]
    public void Resize_WhileTheTextIsInUse_KeepsTheText(string use) => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        s.Format(view, Long);
        s.Resize(320, Desk.Tall);
        Assert.Equal("text", AnswerStage.Shown(view));
        view.AnswerText.Select(7, use == "selection" ? 6 : 0);
        s.FocusOn(use == "focus" ? view.AnswerText : s.Before);
        string before = s.Focus;

        s.Resize(Desk.Wide, Desk.Tall);
        Assert.Equal(("text, Show formatted view", before), (AnswerStage.State(view), s.Focus));
        Assert.Equal((7, use == "selection" ? "urgent" : ""), (view.AnswerText.SelectionStart, view.AnswerText.SelectedText));
        s.Press(view.PlainTextButton);
        Assert.Equal("browser, Show plain text", AnswerStage.State(view));
    });

    [Fact]
    public void HighContrast_WithTheFocusOnTheButton_LeadsToTheText() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        s.Format(view, First);
        s.FocusOn(view.PlainTextButton);
        s.Use(Look.First, isHighContrast: true);
        Assert.Equal(("text, no button", "AnswerText"), (AnswerStage.State(view), s.Focus));
    });

    // A browser starts with an empty page. It can report that page as finished, too.
    [Theory]
    [InlineData("Answer", "browser")]
    [InlineData("", "text")]
    [InlineData("about:blank", "text")]
    [InlineData(null, "text")]
    public void Page_TakesThePlaceOfTheTextOnlyWithItsOwnTitle(string? title, string shown) => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Start(view, First);
        browser.Title = title;
        s.Finish(browser);
        Assert.Equal((shown, First), (AnswerStage.Shown(view), view.AnswerText.Text));
    });

    [Fact]
    public void Page_WithoutItsTitleAfterNewColors_GivesTheTextBack() => AnswerStage.Use(s => {
        AnswerView view = s.Add();
        PretendBrowser browser = s.Format(view, First);
        s.Use(Look.First with { Theme = Theme.Daylight });
        browser.Title = "";
        browser.Load();
        s.Settle();
        Assert.Equal(("text", First), (AnswerStage.Shown(view), view.AnswerText.Text));
    });

    private static void Leave(AnswerStage s, AnswerView view, string way) {
        switch (way) {
            case "new answer":
                view.Show(Second, "Concise answer");
                break;
            case "clear":
                view.Clear();
                break;
            case "contrast":
                s.Use(Look.First, isHighContrast: true);
                break;
            case "unload":
                s.Detach(view);
                break;
            default:
                view.Dispose();
                break;
        }
        s.Settle();
    }

    private static bool HasRing(Control control, string color) =>
        Desk.All<Border>(control).Any(part => part.IsVisible && part.BorderThickness.Left >= 2 && Desk.Hex(part.BorderBrush) == color);
}
