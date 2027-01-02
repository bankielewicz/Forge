using System.Globalization;
using System.Windows;

namespace Forge.Desktop;

public partial class App : Application {
    // Everything that a start needs, without showing it.
    internal static MainWindow Compose(CultureInfo culture, ISystemLook system) => Compose(culture, system, new WindowsTools());

    // The same window with other tools for the project.
    internal static MainWindow Compose(CultureInfo culture, ISystemLook system, IProjectTools tools) => new(new WorkspaceSession(culture, tools), system);

    protected override void OnStartup(StartupEventArgs e) {
        base.OnStartup(e);
        MainWindow = Compose(CultureInfo.CurrentCulture, new WindowsLook());
        MainWindow.Show();
    }
}
