using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Forge.Desktop;

// The tools as icons at the side of a wide start page or project. The calculator always has the whole page.
public partial class WorkspaceView {
    // From here on the page beside them is still as wide as a window that has no shortcuts.
    private const double ShortcutsFrom = 1200;

    private (Button Icon, HomeTarget Place)[] Icons => new[] {
        (HomeShortcut, HomeTarget.Home), (ProjectShortcut, HomeTarget.Project), (PlanShortcut, HomeTarget.Calculator), (CaseShortcut, HomeTarget.OpenCase)
    };

    // The words come from the list of the tools, and a press goes the way of a choice there.
    private void ConnectShortcuts() {
        foreach ((Button icon, HomeTarget place) in Icons) {
            ToolWords words = Finder.WordsOf(place);
            icon.ToolTip = words.Name;
            AutomationProperties.SetName(icon, words.Name);
            AutomationProperties.SetHelpText(icon, words.About);
            icon.Click += (_, _) => Choose(place);
        }
    }

    private void PlaceShortcuts() {
        bool isShown = _place != HomeTarget.Calculator && ActualWidth >= ShortcutsFrom;
        SetShown(Shortcuts, isShown);
        HomePage.Margin = ProjectPage.Margin = new Thickness(isShown ? Shortcuts.Width : 0, 0, 0, 0);
        SetShown(HomeMark, _place == HomeTarget.Home);
        SetShown(ProjectMark, _place == HomeTarget.Project);
        foreach ((Button icon, HomeTarget place) in Icons) AutomationProperties.SetItemStatus(icon, place == _place ? "You are here" : "");
    }

    // A window that got narrow has no shortcuts. The menu leads to the same tools.
    private FrameworkElement? OrMenu(FrameworkElement? place) => place is { IsVisible: false } && Shortcuts.IsAncestorOf(place) ? MenuButton : place;
}
