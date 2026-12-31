using System.Windows.Media;
using Forge.Core;

namespace Forge.Desktop;

// What the window takes from this computer for a project. It asks for none of it before the person acts.
internal interface IProjectTools {
    ProjectSession NewProject();

    // A browser for one answer, or nothing when the plain text must do.
    IAnswerBrowser? OpenBrowser(Visual place);

    // The file windows of Windows. Each gives the path that the person picked, or nothing. No file is read or written here.
    string? PickFile();
    string? PickCase();
    string? PickPlace(string name);
}
