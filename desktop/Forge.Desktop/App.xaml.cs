using System.Globalization;
using System.Windows;

namespace Forge.Desktop;

public partial class App : Application {
    // Everything that a start needs, without showing it.
    internal static MainWindow Compose(CultureInfo culture, ISystemLook system) => new(new WorkspaceSession(culture), system);

    protected override void OnStartup(StartupEventArgs e) {
        base.OnStartup(e);
        MainWindow = Compose(CultureInfo.CurrentCulture, new WindowsLook());
        MainWindow.Show();
    }
}
