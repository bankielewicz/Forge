using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Xunit;
using Xunit.Abstractions;

namespace Forge.Desktop.Tests;

public class ReachTests(ITestOutputHelper output) {
    private const string Largest = "9223372036854775807 B";

    // Labels of at most 80 characters that need many lines as a title.
    private const string Groups = "WWWWWWWWWW WWWWWWWWWW WWWWWWWWWW WWWWWWWWWW WWWWWWWWWW WWWWWWWWWW WWWWWWWWWW";
    private const string Widest = "WWWWWWWWWWW WWWWWWWWWWW WWWWWWWWWWW WWWWWWWWWWW WWWWWWWWWWW WWWWWWWWWWW WWWWWWWW";
    private const string Words = "A long name for this plan that a person can still read in full, with many wo";

    [Theory]
    [InlineData("Simple", Desk.Narrow, Desk.Low)]
    [InlineData("Normal", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", Desk.Narrow, Desk.Low)]
    [InlineData("Simple", Desk.Wide, Desk.Tall)]
    [InlineData("Normal", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", Desk.Wide, Desk.Tall)]
    public void Estimate_FromTheBottomOfTheFormShowsTheResult(string layout, double width, double height) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill(Largest, "0", Largest);
        d.View.Page.ScrollToBottom();
        d.Settle();
        d.Hit(d.View.LabelBox, Key.Enter);
        Assert.Equal("8,589,934,592 GiB", d.Read(d.View.AmountText));
        Assert.Equal((true, true, true, true), (d.IsInView(d.View.TitleText), d.IsInView(d.View.StatusDetail), d.IsInView(d.View.AmountText), d.IsInView(d.View.MatchText)));
        Button next = layout == "Simple" ? d.View.EditButton : d.View.EstimateButton;
        Assert.True(d.Press(next), "The next action cannot be reached.");
    }, width, height);

    // A field can have no room on the page together with the answer. The focus must not stay behind there after Enter,
    // because the person would type on into a field that is out of view.
    [Theory]
    [InlineData("Normal", "LabelBox", Desk.Narrow, Desk.Low)]
    [InlineData("Normal", "FreeBox", Desk.Narrow, Desk.Low)]
    [InlineData("Normal", "EstimateButton", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", "LabelBox", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", "FreeBox", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", "EstimateButton", Desk.Narrow, Desk.Low)]
    [InlineData("Simple", "LabelBox", Desk.Narrow, Desk.Low)]
    [InlineData("Simple", "EstimateButton", Desk.Narrow, Desk.Low)]
    [InlineData("Normal", "LabelBox", Desk.Wide, Desk.Tall)]
    [InlineData("Normal", "EstimateButton", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", "LabelBox", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", "EstimateButton", Desk.Wide, Desk.Tall)]
    [InlineData("Simple", "LabelBox", Desk.Wide, Desk.Tall)]
    [InlineData("Simple", "EstimateButton", Desk.Wide, Desk.Tall)]
    public void Estimate_LeavesTheFocusInViewWithTheAnswer(string layout, string start, double width, double height) => Desk.Use(d => {
        var wrong = new List<string>();
        d.Choose(layout);
        // The last plan has the longest status.
        (string, string, string)[] plans = {
            ("4", "3", "8"), (Largest, "0", Largest), (Largest, "9223372036854775806 B", "1 B"), ("9000000000000000000 B", "0", "9100000000000000000 B") };
        foreach ((string file, string here, string free) in plans) {
            if (Desk.Shown(d.View.EditButton)) {
                Assert.True(d.Press(d.View.EditButton), "Edit plan cannot be pressed.");
                Assert.Equal(("FileBox", "in view"), (d.Focus, d.Where(d.Focused!)));
            }
            d.Fill(file, here, free);
            d.Set(d.View.LabelBox, "My model");
            var from = (Control)d.View.FindName(start);
            d.FocusOn(from);
            Focus(d, from, "bottom");
            if (d.Where(from) != "in view") wrong.Add($"{file}: {start} is not in view before Enter");
            d.Hit(from, Key.Enter);
            // Nothing here scrolls or moves the focus before the page is read.
            FrameworkElement at = d.Focused!;
            string place = d.Where(at);
            double both = d.Place(from).Bottom - d.Place(d.View.Summary).Top + 8;
            string target = layout == "Simple" ? "EditButton" : both <= d.View.Page.ViewportHeight ? start : "EstimateButton";
            if (at.Name != target || place != "in view") wrong.Add($"{file}: the focus is on {at.Name}, {place}. {target} should have it.");
            TextBlock[] answer = { d.View.TitleText, d.View.StatusTitle, d.View.StatusDetail, d.View.AmountText, d.View.MatchText };
            wrong.AddRange(answer.Where(text => !d.IsInView(text)).Select(text => $"{file}: {text.Name} is out of view"));
            wrong.AddRange(d.CutTexts().Concat(d.Overlaps()).Select(text => $"{file}: {text}"));
            d.Pretend(at, "IsKeyboardFocused", true);
            if (!d.HasRing((Control)at, "#9FD4FF")) wrong.Add($"{file}: {at.Name} has no ring");
            d.Pretend(at, "IsKeyboardFocused", false);
            string kept = d.Kept();
            d.TypeOn("7");
            if (d.Kept() != kept && place != "in view") wrong.Add($"{file}: typing changed {at.Name} out of view");
        }
        Assert.Empty(wrong);
    }, width, height);

    // In Developer the label box with its ring has room below the answer, so it keeps the focus.
    [Theory]
    [InlineData("Normal", "EstimateButton")]
    [InlineData("Developer", "LabelBox")]
    public void Enter_InTheLabelLeavesTheFocusOnThePage(string layout, string target) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "3", "8");
        d.Set(d.View.LabelBox, "My model");
        d.FocusOn(d.View.LabelBox);
        Focus(d, d.View.LabelBox, "top");
        string before = d.Where(d.View.LabelBox);
        d.Hit(d.View.LabelBox, Key.Enter);
        string focus = d.Focus, place = d.Where(d.Focused!), kept = d.Kept();
        Assert.Equal(("in view", target, "in view"), (before, focus, place));
        d.TypeOn("v1");
        Assert.Equal(target == "LabelBox" ? kept.Replace("My model", "My modelv1") : kept, d.Kept());
        // Tab goes back to the label, and Shift with Tab goes back to the sizes.
        Assert.StartsWith("LabelBox ", d.Route(d.View.EstimateButton, false));
        Assert.StartsWith("FreeBox ", d.Route(d.View.EstimateButton, true));
        d.FocusOn(d.View.LabelBox);
        Focus(d, d.View.LabelBox, "top");
        d.Set(d.View.LabelBox, "My model");
        d.TypeOn(" v2");
        Assert.Equal(("in view", "My model v2", "1 GiB left to download"), (d.Where(d.View.LabelBox), d.View.LabelBox.Text, d.Answer().Split('\n')[0]));
    }, Desk.Narrow, Desk.Low);

    // Under a title of many lines the focus, the amount and the status stay in view, and the title can start above the page.
    // The output has the measured places, counted from the top of the page.
    [Theory]
    [InlineData("Simple", Desk.Narrow, Desk.Low)]
    [InlineData("Normal", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", Desk.Narrow, Desk.Low)]
    [InlineData("Simple", Desk.Wide, Desk.Tall)]
    [InlineData("Normal", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", Desk.Wide, Desk.Tall)]
    public void Estimate_KeepsTheFocusInViewUnderALongTitle(string layout, double width, double height) => Desk.Use(d => {
        var wrong = new List<string>();
        d.Choose(layout);
        // The second plan is short of one byte, and the last one has the longest status.
        (string, string, string)[] plans = { ("4", "5", "4"), ("5 B", "0", "5 B"), ("9000000000000000000 B", "0", "9100000000000000000 B") };
        foreach (string label in new[] { Groups, Widest, Words })
        foreach ((string file, string here, string free) in plans)
        foreach ((string start, string end) in new[] { ("FileBox", "top"), ("LabelBox", "bottom"), ("EstimateButton", "bottom") }) {
            if (Desk.Shown(d.View.EditButton)) Assert.True(d.Press(d.View.EditButton), "Edit plan cannot be pressed.");
            d.Fill(file, here, free);
            d.Set(d.View.LabelBox, label);
            var from = (Control)d.View.FindName(start);
            d.FocusOn(from);
            Focus(d, from, end);
            d.Hit(from, Key.Enter);
            // Nothing here scrolls or moves the focus before the page is read.
            FrameworkElement at = d.Focused!;
            WorkspaceView v = d.View;
            string name = $"{layout} {label[..12]} {file} from {start} at the {end}", place = d.Where(at);
            Rect answer = d.Place(v.Summary);
            double room = v.Page.ViewportHeight, needed = d.Place(from).Bottom - answer.Top + 8;
            double whole = Math.Max(d.Place(at).Bottom, answer.Bottom) - answer.Top + 8;
            FrameworkElement[] parts = { v.Summary, v.TitleText, v.AmountText, v.StatusTitle, v.StatusDetail, at };
            output.WriteLine($"{name}: page {room:0}, {string.Join(", ", parts.Select(part => Spot(d, part)))}, with its ring {place}");
            string target = layout == "Simple" ? "EditButton" : needed <= room ? start : "EstimateButton";
            if (at.Name != target || place != "in view") wrong.Add($"{name}: the focus is on {at.Name}, {place}. {target} should have it.");
            TextBlock[] result = { v.AmountText, v.AmountCaption, v.RailText, v.MatchText, v.StatusTitle, v.StatusDetail };
            wrong.AddRange(result.Where(text => !d.IsInView(text)).Select(text => $"{name}: {text.Name} is out of view"));
            if (whole <= room && !d.IsInView(v.TitleText)) wrong.Add($"{name}: the title has room and is out of view");
            wrong.AddRange(d.CutTexts().Concat(d.Overlaps()).Select(text => $"{name}: {text}"));
            // The person can scroll up to the whole title.
            v.Page.ScrollToTop();
            d.Settle();
            if (d.Read(v.TitleText) != label || !d.IsInView(v.TitleText)) wrong.Add($"{name}: the title cannot be read in full");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong.Take(20)));
    }, width, height);

    // The whole task still works under such a title: an estimate, the way back, another number and the next estimate.
    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void LongTitle_LeavesTheWayBackToTheFields(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "5", "4");
        d.Set(d.View.LabelBox, Widest);
        d.FocusOn(d.View.LabelBox);
        Focus(d, d.View.LabelBox, "bottom");
        d.Hit(d.View.LabelBox, Key.Enter);
        Assert.Equal(("in view", "4 GiB left to download", "Not enough space"),
            (d.Where(d.Focused!), d.Answer().Split('\n')[0], d.Read(d.View.StatusTitle)));
        if (layout == "Simple") {
            // The key goes to the control that has the focus, without a scroll before it.
            d.Hit(d.Focused!, Key.Enter);
            Assert.Equal(("FileBox", "in view"), (d.Focus, d.Where(d.Focused!)));
            Focus(d, d.View.FreeBox, "top");
        }
        Assert.Equal("in view", d.Where(d.View.FreeBox));
        d.FocusOn(d.View.FreeBox);
        d.Set(d.View.FreeBox, "8");
        d.Hit(d.View.FreeBox, Key.Enter);
        Assert.Equal(("in view", true, true, "Enough space. 4 GiB stays free after the download."),
            (d.Where(d.Focused!), d.IsInView(d.View.AmountText), d.IsInView(d.View.StatusDetail), d.Status));
    }, Desk.Narrow, Desk.Low);

    // The header is always in view. A screen reader can press the main action while the focus is there.
    [Theory]
    [InlineData("Normal", "", "3", "8")]
    [InlineData("Developer", "", "3", "8")]
    [InlineData("Normal", Widest, "3", "8")]
    [InlineData("Normal", Widest, "5", "4")]
    [InlineData("Developer", Widest, "5", "4")]
    public void Estimate_LeavesTheFocusInTheHeader(string layout, string label, string here, string free) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", here, free);
        d.Set(d.View.LabelBox, label);
        d.FocusOn(d.Option(layout));
        d.View.Page.ScrollToBottom();
        Assert.True(d.Press(d.View.EstimateButton), "The main action cannot be pressed.");
        Assert.Equal((layout + "Option", true, true), (d.Focus, d.IsInView(d.View.AmountText), d.IsInView(d.View.StatusDetail)));
    }, Desk.Narrow, Desk.Low);

    // The wheel can move the page away from the field that has the focus.
    [Theory]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Enter_AfterTheWheelShowsTheFocusWithTheAnswer(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "3", "8");
        d.Press(d.View.ColorsButton);
        d.FocusOn(d.View.FileBox);
        d.View.Page.ScrollToTop();
        d.Settle();
        string before = d.Where(d.View.FileBox);
        d.Hit(d.View.FileBox, Key.Enter);
        Assert.NotEqual("in view", before);
        Assert.Equal(("in view", true, true, true),
            (d.Where(d.Focused!), d.IsInView(d.View.TitleText), d.IsInView(d.View.AmountText), d.IsInView(d.View.StatusDetail)));
    }, Desk.Narrow, Desk.Low);

    [Theory]
    [InlineData("Simple", Desk.Narrow, Desk.Low)]
    [InlineData("Normal", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", Desk.Narrow, Desk.Low)]
    [InlineData("Simple", Desk.Wide, Desk.Tall)]
    [InlineData("Normal", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", Desk.Wide, Desk.Tall)]
    [InlineData("Simple", 1904, 1001)]
    [InlineData("Normal", 1904, 1001)]
    [InlineData("Developer", 1904, 1001)]
    [InlineData("Normal", 1101, 720)]
    [InlineData("Developer", 1099, 720)]
    [InlineData("Developer", 1101, 720)]
    [InlineData("Developer", 1259, 720)]
    [InlineData("Developer", 1261, 720)]
    public void Text_FitsInEveryState(string layout, double width, double height) => Desk.Use(d => {
        var wrong = new List<string>();
        d.Choose(layout);
        Act(d.View.HelpButton);
        Look("start");
        Act(d.View.EstimateButton);
        Look("errors");
        d.Fill("1.5 B", "8589934592", "00000000000000000000000000000000000000000000000000000000000000008");
        Act(d.View.EstimateButton);
        Look("other errors");
        d.Set(d.View.LabelBox, "A long name for this plan that a person can still read in full, with many words"[..75]);
        d.Fill(Largest, "0", Largest);
        Act(d.View.EstimateButton);
        Look("largest");
        if (d.Read(d.View.AmountText) != "8,589,934,592 GiB") wrong.Add($"largest: the result is {d.Read(d.View.AmountText)}");
        Act(d.View.ColorsButton);
        d.Set(d.View.AccentBox, "#12");
        Look("colors");
        Act(d.View.CancelColorsButton);
        int estimates = 0;
        d.View.Announced += _ => estimates++;
        if (layout == "Simple") Act(d.View.EditButton);
        if (!Desk.Shown(d.View.FileBox)) wrong.Add("largest part: the sizes go into hidden fields");
        d.Fill(Largest, "9223372036854775806 B", "1 B");
        Act(d.View.EstimateButton);
        if (estimates != 1) wrong.Add($"largest part: {estimates} estimates");
        if (d.Answer().Split('\n')[0] != "1 B left to download") wrong.Add($"largest part: the result is {d.Read(d.View.AmountText)}");
        Look("largest part");
        Assert.Empty(wrong);

        void Act(ButtonBase button) {
            if (!d.Press(button)) wrong.Add($"{button.Name} cannot be pressed");
        }

        void Look(string state) => wrong.AddRange(d.CutTexts().Concat(d.Overlaps()).Select(w => $"{state}: {w}"));
    }, width, height);

    [Theory]
    [InlineData(Desk.Narrow, Desk.Low)]
    [InlineData(1101, 720)]
    [InlineData(1261, 720)]
    [InlineData(Desk.Wide, Desk.Tall)]
    public void Details_ShowTheLargestNumberOnOneLine(double width, double height) => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill(Largest, "0", Largest);
        d.Press(d.View.EstimateButton);
        TextBlock? number = Desk.All<TextBlock>(d.View.DetailsRows).FirstOrDefault(t => Desk.Plain(t.Text) == "9,407,839,477,591,871,324 B");
        Assert.Equal("one whole line", Fits(number));

        string Fits(TextBlock? text) {
            if (text == null || !Desk.Shown(text)) return "not shown";
            var line = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize };
            line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Rect at = d.Place(text), card = d.Place(d.View.Details);
            bool whole = line.DesiredSize.Width <= text.ActualWidth + 1 && text.ActualHeight < line.DesiredSize.Height * 1.5;
            return whole && at.Left >= card.Left && at.Right <= card.Right ? "one whole line" : $"{text.ActualWidth:F0} of {line.DesiredSize.Width:F0} wide";
        }
    }, width, height);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Controls_CanAllBeReachedInTheSmallestWindow(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Press(d.View.ColorsButton);
        d.Press(d.View.HelpButton);
        Control[] controls = {
            d.View.SimpleOption, d.View.NormalOption, d.View.DeveloperOption, d.View.ColorsButton, d.View.FoundryOption, d.View.DaylightOption, d.View.BenchOption,
            d.View.AccentBox, d.View.CopperPreset, d.View.BluePreset, d.View.GreenPreset, d.View.VioletPreset, d.View.ResetAccentButton, d.View.UseColorsButton, d.View.CancelColorsButton,
            d.View.FileBox, d.View.HereBox, d.View.FreeBox, d.View.EstimateButton, d.View.LabelBox, d.View.HelpButton, d.View.ClearButton };
        var missing = new List<string>();
        foreach (Control control in controls) {
            control.BringIntoView();
            d.Settle();
            if (!d.IsReachable(control)) missing.Add(control.Name);
            else if (d.Place(control).Height < 24 || d.Place(control).Width < 24) missing.Add($"{control.Name} is too small");
        }
        Assert.Empty(missing);
    }, Desk.Narrow, Desk.Low);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Error_ShowsTheFieldWithItsReason(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "3", "1.5 B");
        d.Press(d.View.ColorsButton);
        d.Hit(d.View.FreeBox, Key.Enter);
        Assert.Equal(("FreeBox", true, true), (d.Focus, d.IsInView(d.View.FreeBox), d.IsInView(d.View.FreeNote)));
    }, Desk.Narrow, Desk.Low);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Help_OpensInView(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Press(d.View.HelpButton);
        bool isOpen = d.IsInView(d.View.HelpText);
        d.Press(d.View.HelpButton);
        Assert.Equal((true, "(hidden)"), (isOpen, d.Read(d.View.HelpText)));
    }, Desk.Narrow, Desk.Low);

    // WPF asks for this scrolling itself when a control gets the keyboard focus.
    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Focus_ScrollsTheWholeRingIntoView(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Press(d.View.ColorsButton);
        Control[] controls = { d.View.AccentBox, d.View.UseColorsButton, d.View.FileBox, d.View.FreeBox, d.View.EstimateButton, d.View.LabelBox, d.View.ClearButton };
        var cut = new List<string>();
        foreach (Control control in controls) {
            foreach (string start in new[] { "top", "bottom" }) {
                Focus(d, control, start);
                Rect ring = d.Place(control), page = d.Place(d.View.Page);
                ring.Inflate(4, 4);
                if (ring.Top < page.Top || ring.Bottom > page.Bottom) cut.Add($"{control.Name} from the {start}");
            }
        }
        Assert.Empty(cut);
    }, Desk.Narrow, Desk.Low);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Focus_ShowsAFieldWithItsTitleAndItsNote(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Press(d.View.ColorsButton);
        d.Press(d.View.HelpButton);
        (TextBox, TextBlock)[] fields = { (d.View.AccentBox, d.View.AccentNote), (d.View.FileBox, d.View.FileNote), (d.View.HereBox, d.View.HereNote), (d.View.FreeBox, d.View.FreeNote) };
        var missing = new List<string>();
        foreach ((TextBox box, TextBlock note) in fields) {
            foreach (string start in new[] { "top", "bottom" }) {
                Focus(d, box, start);
                if (!d.IsInView(Title(d, box)) || !d.IsInView(note)) missing.Add($"{box.Name} from the {start}");
            }
        }
        Assert.Empty(missing);
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Error_BringsBackAFieldThatIsOutOfView() => Desk.Use(d => {
        d.Choose("Simple");
        d.Fill("x", "3", "8");
        d.Press(d.View.HelpButton);
        d.View.Page.ScrollToBottom();
        d.Settle();
        bool before = d.IsInView(Title(d, d.View.FileBox));
        d.LastUsed(Mouse.PrimaryDevice);
        Assert.True(d.Press(d.View.EstimateButton), "The main action cannot be reached.");
        Assert.Equal((false, "FileBox", true, true), (before, d.Focus, d.IsInView(Title(d, d.View.FileBox)), d.IsInView(d.View.FileNote)));
    }, Desk.Narrow, Desk.Low);

    // A press gives a control the focus, and WPF scrolls it into view. Then the release can miss it, and the click is lost.
    [Fact]
    public void Press_MovesNothingUnderTheMouse() => Desk.Use(d => {
        d.Choose("Simple");
        double hidden = d.Place(d.View.ClearButton).Bottom - d.Place(d.View.Page).Bottom;
        d.View.Page.ScrollToVerticalOffset(hidden - 20);
        d.Settle();
        double before = d.View.Page.VerticalOffset;
        d.LastUsed(Mouse.PrimaryDevice);
        d.View.ClearButton.BringIntoView();
        d.Settle();
        double byMouse = d.View.Page.VerticalOffset;
        d.LastUsed(Keyboard.PrimaryDevice);
        d.View.ClearButton.BringIntoView();
        d.Settle();
        Assert.Equal((true, before, true), (before > 0, byMouse, d.View.Page.VerticalOffset > before));
    }, Desk.Narrow, Desk.Low);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Clear_ShowsWhatItDid(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "3", "8");
        d.View.Page.ScrollToBottom();
        d.Press(d.View.ClearButton);
        Assert.Equal(("FileBox", true, true), (d.Focus, d.IsInView(d.View.FileBox), d.IsInView(d.View.StatusTitle)));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Colors_OpenInViewAndGiveThePlaceBack() => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        d.FocusOn(d.View.LabelBox);
        d.View.Page.ScrollToVerticalOffset(150);
        d.Settle();
        double before = d.View.Page.VerticalOffset;
        d.Press(d.View.ColorsButton);
        bool open = d.IsInView(d.Option("Foundry"));
        d.Choose("Daylight");
        d.Press(d.View.CancelColorsButton);
        Assert.Equal((150.0, true, 150.0, "LabelBox"), (before, open, d.View.Page.VerticalOffset, d.Focus));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void Stack_IsDecorationOnly() => Desk.Use(d => {
        var parts = Desk.All<UIElement>(d.View.Art).ToList();
        Assert.Equal((4, false, false), (parts.OfType<ContentPresenter>().Count(), d.View.Art.IsHitTestVisible, parts.Any(p => p.Focusable || p is TextBlock)));
        Assert.All(parts, p => Assert.Null(UIElementAutomationPeer.CreatePeerForElement(p)));
        Assert.All(parts.OfType<System.Windows.Shapes.Path>(), p => Assert.True(p.Fill is SolidColorBrush || p.Stroke is SolidColorBrush));
    });

    [Fact]
    public void Page_MovesByWheelAndByPageKeysUnderAFixedHeader() => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        d.View.Page.ScrollToTop();
        d.Settle();
        d.View.FileBox.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.MouseWheelEvent });
        d.Settle();
        bool wheel = d.View.Page.VerticalOffset > 0;
        for (int i = 0; i < 4; i++) d.Hit(d.View.FileBox, Key.PageDown);
        bool down = d.IsInView(d.View.CreditText);
        Rect header = d.Place(d.View.Header);
        for (int i = 0; i < 4; i++) d.Hit(d.View.FileBox, Key.PageUp);
        Assert.Equal((true, true, 0.0, 0.0), (wheel, down, header.Top, d.View.Page.VerticalOffset));
        Assert.Equal((ScrollBarVisibility.Disabled, 0.0), (d.View.Page.HorizontalScrollBarVisibility, d.View.Page.ScrollableWidth));
    }, Desk.Narrow, Desk.Low);

    // The same call as WPF makes when a control gets the keyboard focus.
    private static string Spot(Desk d, FrameworkElement part) {
        double top = d.Place(part).Top - d.Place(d.View.Page).Top;
        return FormattableString.Invariant($"{part.Name} {top:0} to {top + part.ActualHeight:0}");
    }

    private static void Focus(Desk d, Control control, string start) {
        if (start == "top") d.View.Page.ScrollToTop();
        else d.View.Page.ScrollToBottom();
        d.Settle();
        control.BringIntoView();
        d.Settle();
    }

    private static TextBlock Title(Desk d, TextBox box) => Desk.All<TextBlock>(d.View.Board).First(text => text.Text == d.NameOf(box));
}
