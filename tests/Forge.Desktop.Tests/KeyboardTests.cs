using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Xunit;

namespace Forge.Desktop.Tests;

public class KeyboardTests {
    private const string Form = "FileBox HereBox FreeBox EstimateButton LabelBox HelpButton ClearButton";
    private const string Panel = "FoundryOption AccentBox CopperPreset BluePreset GreenPreset VioletPreset ResetAccentButton UseColorsButton CancelColorsButton";

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Tab_FollowsTheReadingOrderBothWays(string layout) => Desk.Use(d => {
        d.Choose(layout);
        string there = d.Route(d.Option(layout), back: false), home = d.Route(d.Option(layout), back: true);
        Assert.Equal(($"ColorsButton {Form} MenuButton", Turned($"ColorsButton {Form} MenuButton")), (there, home));
        d.Press(d.View.ColorsButton);
        string open = d.Route(d.Option(layout), back: false), openHome = d.Route(d.Option(layout), back: true);
        Assert.Equal(($"ColorsButton {Panel} {Form} MenuButton", Turned($"ColorsButton {Panel} {Form} MenuButton")), (open, openHome));
    });

    [Fact]
    public void Tab_InTheSimpleResultHasOneWayBack() => Desk.Use(d => {
        d.Choose("Simple");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        Assert.Equal(("ColorsButton EditButton MenuButton", "MenuButton EditButton ColorsButton"), (d.Route(d.View.SimpleOption, false), d.Route(d.View.SimpleOption, true)));
    });

    [Theory]
    [InlineData("Normal", Key.Right, "Developer Simple Normal", "Developer Simple Normal")]
    [InlineData("Normal", Key.Left, "Simple Developer Normal", "Simple Developer Normal")]
    [InlineData("Foundry", Key.Down, "Daylight Bench Foundry", "#F7F5EE #06121E #111317")]
    [InlineData("Foundry", Key.Up, "Bench Daylight Foundry", "#06121E #F7F5EE #111317")]
    public void Arrows_ChooseWithinOneGroup(string start, Key key, string names, string effects) => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.FocusOn(d.Option(start));
        List<string> seen = new(), done = new();
        for (int i = 0; i < 3; i++) {
            RadioButton at = Group().Single(o => o.IsChecked == true);
            d.Hit(at, key);
            RadioButton now = Group().Single(o => o.IsChecked == true);
            seen.Add(now.Name == d.Focus ? now.Name.Replace("Option", "") : $"{now.Name} without the focus");
            done.Add(start == "Normal" ? d.Session.Layout.ToString() : Desk.Hex(d.View.Background));
        }
        Assert.Equal((names, effects), (string.Join(" ", seen), string.Join(" ", done)));

        RadioButton[] Group() => new[] { "Simple", "Normal", "Developer", "Foundry", "Daylight", "Bench" }.Select(d.Option).Where(o => o.GroupName == d.Option(start).GroupName).ToArray();
    });

    [Theory]
    [InlineData("FileBox")]
    [InlineData("HereBox")]
    [InlineData("FreeBox")]
    [InlineData("LabelBox")]
    public void Enter_InAFieldEstimates(string box) => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.FocusOn(d.Box(box));
        d.Hit(d.Box(box), Key.Enter);
        Assert.Equal(("1 GiB left to download", box), (d.Answer().Split('\n')[0], d.Focus));
    });

    [Theory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void Keys_DoTheSameAsAClick(Key key) => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Hit(d.View.EstimateButton, key);
        string byKey = d.Answer();
        d.Hit(d.View.ClearButton, key);
        string cleared = d.Kept();
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        Assert.Equal(("1 GiB left to download", d.Answer()), (byKey.Split('\n')[0], byKey));
        Assert.StartsWith(" |  |  |  | ", cleared);
        d.Hit(d.View.ColorsButton, key);
        d.Hit(d.View.BluePreset, key);
        d.Hit(d.View.UseColorsButton, key);
        Assert.Equal(("#4EA1FF with #000000", false), (d.Action(), Desk.Shown(d.View.ColorsPanel)));
    });

    [Fact]
    public void Enter_HeldDownActsOnce() => Desk.Use(d => {
        d.Choose("Simple");
        d.Fill("4", "3", "8");
        d.Hit(d.View.FreeBox, Key.Enter);
        Hold(d.View.EditButton);
        string estimate = d.Shape();
        d.Hit(d.View.ColorsButton, Key.Enter);
        Hold(d.View.FoundryOption);
        Assert.Equal(("fields hidden, stack beside, no details, edit", true), (estimate, Desk.Shown(d.View.ColorsPanel)));

        void Hold(UIElement focused) {
            if (!d.Raise(focused, Key.Enter, Keyboard.PreviewKeyDownEvent, true)) d.Raise(focused, Key.Enter, Keyboard.KeyDownEvent, true);
            d.Settle();
        }
    });

    [Fact]
    public void Enter_InTheAccentFieldUsesTheColors() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Press(d.View.ColorsButton);
        d.Set(d.View.AccentBox, "#336699");
        d.Hit(d.View.AccentBox, Key.Enter);
        Assert.Equal(("#336699 with #FFFFFF", false, "no result"), (d.Action(), Desk.Shown(d.View.ColorsPanel), d.Answer()));
    });

    [Fact]
    public void Colors_GiveTheFocusBackToTheirButtonOrTheFieldBefore() => Desk.Use(d => {
        d.FocusOn(d.View.ColorsButton);
        d.Hit(d.View.ColorsButton, Key.Space);
        string open = d.Focus;
        d.Hit(d.View.FoundryOption, Key.Escape);
        string byKey = d.Focus;
        d.FocusOn(d.View.FreeBox);
        var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
        d.View.ColorsButton.RaiseEvent(down);
        d.FocusOn(d.View.ColorsButton);
        d.Press(d.View.ColorsButton);
        d.Press(d.View.UseColorsButton);
        Assert.Equal(("FoundryOption", "ColorsButton", "FreeBox"), (open, byKey, d.Focus));
    });

    [Fact]
    public void Colors_ForgetAPressThatWasNoClick() => Desk.Use(d => {
        d.FocusOn(d.View.FreeBox);
        d.View.ColorsButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent });
        d.FocusOn(d.View.ColorsButton);
        d.FocusOn(d.View.HereBox);
        d.FocusOn(d.View.ColorsButton);
        d.Hit(d.View.ColorsButton, Key.Space);
        d.Hit(d.View.FoundryOption, Key.Escape);
        Assert.Equal("ColorsButton", d.Focus);
    });

    [Fact]
    public void Colors_PressedAgainGoesBackToThePanel() => Desk.Use(d => {
        d.FocusOn(d.View.HereBox);
        d.Press(d.View.ColorsButton);
        d.Choose("Daylight");
        d.FocusOn(d.View.AccentBox);
        d.Press(d.View.ColorsButton);
        (bool, string, string) again = (Desk.Shown(d.View.ColorsPanel), d.Focus, Desk.Hex(d.View.Background));
        d.Press(d.View.CancelColorsButton);
        Assert.Equal(((true, "DaylightOption", "#F7F5EE"), "HereBox", "#111317"), (again, d.Focus, Desk.Hex(d.View.Background)));
    });

    [Fact]
    public void Colors_LeaveTheFocusInTheFormWhenThePersonWentBack() => Desk.Use(d => {
        d.FocusOn(d.View.FileBox);
        d.Press(d.View.ColorsButton);
        d.Choose("Daylight");
        d.FocusOn(d.View.FreeBox);
        d.Hit(d.View.FreeBox, Key.Escape);
        Assert.Equal(("#111317", false, "FreeBox"), (Desk.Hex(d.View.Background), Desk.Shown(d.View.ColorsPanel), d.Focus));
    });

    [Fact]
    public void Colors_FindAPlaceForTheFocusWhenTheFieldIsGone() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        d.FocusOn(d.View.FileBox);
        d.Press(d.View.ColorsButton);
        d.Choose("Simple");
        d.Press(d.View.CancelColorsButton);
        Assert.Equal(("fields hidden, stack beside, no details, edit", "EditButton"), (d.Shape(), d.Focus));
    });

    [Fact]
    public void Names_TellWhatEachControlIs() => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        FrameworkElement[] controls = {
            d.View.SimpleOption, d.View.NormalOption, d.View.DeveloperOption, d.View.ColorsButton, d.View.FoundryOption, d.View.DaylightOption, d.View.BenchOption,
            d.View.AccentBox, d.View.ResetAccentButton, d.View.UseColorsButton, d.View.CancelColorsButton,
            d.View.FileBox, d.View.HereBox, d.View.FreeBox, d.View.EstimateButton, d.View.LabelBox, d.View.HelpButton, d.View.ClearButton };
        Assert.Equal(
            "Simple layout, Normal layout, Developer layout, Colors, Foundry colors, Daylight colors, Bench colors, " +
            "Accent color, Reset accent, Use colors, Cancel, " +
            "File size, Already here, Free space, Estimate space, Model label (optional), How to type sizes, Clear plan",
            string.Join(", ", controls.Select(d.NameOf)));
        Assert.Equal(("1 of 3", "3 of 3"), (Position(d.View.SimpleOption), Position(d.View.BenchOption)));
        Assert.Equal("Sample of the accent color", d.NameOf(Desk.All<TextBlock>(d.View.AccentSample).Single()));

        static string Position(UIElement e) => $"{AutomationProperties.GetPositionInSet(e)} of {AutomationProperties.GetSizeOfSet(e)}";
    });

    [Fact]
    public void Help_OfAFieldIsItsHintOrItsError() => Desk.Use(d => {
        string hint = d.HelpOf(d.View.HereBox), accent = d.HelpOf(d.View.AccentBox);
        d.Press(d.View.EstimateButton);
        Assert.Equal(("Type 0 for a new file.", "Type # and six hex digits, for example #FF8A3D.", "Type 0 for a new file, or the size that is already here."),
            (hint, accent, d.HelpOf(d.View.HereBox)));
        Assert.Equal("Estimate only. No files will change.", d.HelpOf(d.View.EstimateButton));
        Assert.Equal((true, true, true, false), (AutomationProperties.GetIsRequiredForForm(d.View.FileBox), AutomationProperties.GetIsRequiredForForm(d.View.HereBox),
            AutomationProperties.GetIsRequiredForForm(d.View.FreeBox), AutomationProperties.GetIsRequiredForForm(d.View.LabelBox)));
    });

    [Fact]
    public void Status_IsReadOnceForEachCommittedStep() => Desk.Use(d => {
        var read = new List<string>();
        d.View.Announced += text => read.Add(Desk.Plain(text));
        d.Fill("4", "3", "");
        d.Press(d.View.EstimateButton);
        d.TypeInto(d.View.FreeBox, "1");
        d.TypeInto(d.View.FreeBox, "0");
        d.Press(d.View.EstimateButton);
        d.TypeInto(d.View.FreeBox, "0");
        d.TypeInto(d.View.FreeBox, "0");
        Assert.Equal(new[] {
            "Check 1 field. Free space: Type the free space, for example 120 GiB.",
            "Enough space. 1 GiB left to download. 9 GiB stays free after the download." }, read);
        Assert.Equal((AutomationLiveSetting.Polite, "The sizes changed. Choose Update estimate to see the new result."),
            (AutomationProperties.GetLiveSetting(d.View.StatusTitle), Desk.Plain(d.NameOf(d.View.StatusTitle))));
        Assert.Equal(AutomationHeadingLevel.Level1, AutomationProperties.GetHeadingLevel(d.View.TitleText));
    });

    private static string Turned(string route) => string.Join(" ", route.Split(' ').Reverse());
}
