using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using Xunit;

namespace Forge.Desktop.Tests;

// At larger widths closing the list leaves the tools in reach. The calculator always has the whole page.
public class ProjectShortcutTests {
    private static readonly string[] Tools = { "Home", "Project", "Plan a download", "Open a case" };

    [Theory]
    [InlineData("Simple", "Foundry")]
    [InlineData("Normal", "Daylight")]
    [InlineData("Developer", "Bench")]
    [InlineData("Developer", "High contrast")]
    public void WideMenu_ClosesToNamedIconsInTheKeyboardRoute(string layout, string theme) => Desk.Start(d => {
        d.Choose(layout);
        if (theme == "High contrast") d.Pc.Turn(true);
        else d.UseColors(theme, "#FF8A3D");
        d.Settle();
        d.Click("MenuButton");
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        Assert.Equal(("MenuButton", false), (d.Focus, d.Sees("FinderPanel")));
        Button[] icons = Icons(d);
        Assert.Equal(Tools, icons.Select(d.NameOf).ToArray());
        Button menu = d.Part<Button>("MenuButton");
        foreach (Button icon in icons) {
            Assert.Equal(d.NameOf(icon), icon.ToolTip as string);
            Assert.True(d.IsReachable(icon) && d.IsInView(icon), $"Cannot reach {d.NameOf(icon)}.");
            Assert.True(icon.ActualWidth >= 40 && icon.ActualHeight >= 40);
            Assert.True(icon.Focusable && icon.IsTabStop);
            Assert.False(string.IsNullOrWhiteSpace(d.HelpOf(icon)));
        }
        Assert.Equal(icons, d.Stops(menu, false).OfType<Button>().Where(icon => icons.Contains(icon)).ToArray());
        Assert.Equal(icons.Reverse().ToArray(), d.Stops(menu, true).OfType<Button>().Where(icon => icons.Contains(icon)).ToArray());
        Assert.Empty(d.Pale());
        Assert.Equal(StandInComputer.Nothing, d.Computer.Uses);
    });

    [Fact]
    public void Shortcuts_KeepTheDraftAndUseTheSameDestinations() => Desk.Start(d => {
        Pick(d, "Project");
        Assert.Equal(("project", "WindowsPathBox"), (d.At, d.Focus));
        AssertCurrent(d, "Project");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        Pick(d, "Home");
        Assert.Equal(("start page", "PrimaryButton"), (d.At, d.Focus));
        AssertCurrent(d, "Home");
        Assert.Equal("Resume project", d.NameOf(d.Part<Button>("PrimaryButton")));
        Pick(d, "Plan a download");
        Assert.Equal(("calculator", "FileBox"), (d.At, d.Focus));
        Assert.Empty(Icons(d));
        d.GoTo("ProjectResult");
        Assert.Equal(StandInComputer.WindowsRules, d.Part<TextBox>("WindowsPathBox").Text);
        Assert.Equal(StandInComputer.Nothing, d.Computer.Uses);
        Pick(d, "Open a case");
        Assert.Equal(("project", "case", "none"), (d.At, string.Join(", ", d.Computer.Windows), d.Decision));
        Assert.Equal("0 file steps, 0 connections, 1 file windows, 0 browsers", d.Computer.Uses);
        Assert.Equal(StandInComputer.WindowsRules, d.Part<TextBox>("WindowsPathBox").Text);
    });

    [Theory]
    [InlineData("HomeResult")]
    [InlineData("ProjectResult")]
    public void ShortcutFocus_MovesToMenuWhenTheWindowNarrows(string where) => Desk.Start(d => {
        d.GoTo(where);
        string page = d.At;
        d.Resize(1920, 1080);
        Button project = Find(d, "Project");
        d.FocusOn(project);
        Assert.True(d.Shortcut(Key.K, ModifierKeys.Control));
        Assert.Equal("SearchBox", d.Focus);
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        Assert.Same(project, d.Focused);
        foreach (var (width, height) in new[] { (1120, 670), (984, 601) }) {
            d.Resize(width, height);
            Assert.Empty(Icons(d));
            Assert.Equal((page, "MenuButton", true), (d.At, d.Focus, d.IsReachable(d.Part<Button>("MenuButton"))));
            d.Click("MenuButton");
            d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
            Assert.Equal((page, false, "MenuButton"), (d.At, d.Sees("FinderPanel"), d.Focus));
        }
        d.Resize(Desk.Wide, Desk.Tall);
        Assert.Equal(Tools, Icons(d).Select(d.NameOf).ToArray());
        Assert.Equal(StandInComputer.Nothing, d.Computer.Uses);
    });

    [Fact]
    public void Shortcuts_CannotActBehindAReview() => Desk.Start(d => {
        d.Prepare();
        Button[] icons = Icons(d);
        Assert.Equal(Tools, icons.Select(d.NameOf).ToArray());
        d.AskForReview();
        Assert.StartsWith("Send to the local model?", d.Decision);
        foreach (Button icon in icons) {
            Assert.False(icon.IsEnabled && icon.IsVisible);
            Assert.False(d.IsReachable(icon));
        }
        Assert.Equal(("SheetCancelButton", 0), (d.Focus, d.Computer.Llama.Sends));
        d.Click("SheetCancelButton");
        d.Rest();
        Assert.Equal(("project", "none", 0), (d.At, d.Decision, d.Computer.Llama.Sends));
        Assert.All(Icons(d), icon => Assert.True(d.IsReachable(icon)));
        AssertCurrent(d, "Project");
    });

    private static Button[] Icons(Desk d) => Desk.All<Button>(d.View).Where(button =>
        Desk.Shown(button) && Tools.Contains(d.NameOf(button)) && Desk.All<Path>(button).Any(Desk.Shown) &&
        !Desk.All<TextBlock>(button).Any(text => Desk.Shown(text) && !string.IsNullOrEmpty(text.Text))).ToArray();

    private static Button Find(Desk d, string task) => Assert.Single(Icons(d), button => d.NameOf(button) == task);

    private static void Pick(Desk d, string task) {
        Button button = Find(d, task);
        d.FocusOn(button);
        Assert.True(d.Press(button), $"Cannot open {task} from its icon.");
    }

    private static void AssertCurrent(Desk d, string task) {
        Button current = Assert.Single(Icons(d), button => !string.IsNullOrWhiteSpace(AutomationProperties.GetItemStatus(button)));
        Assert.Equal(task, d.NameOf(current));
    }
}
