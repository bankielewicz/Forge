using System;
using System.Windows;
using System.Windows.Media;
using Forge.Core;
using Microsoft.Win32;

namespace Forge.Desktop;

// The real tools of this computer. Each file window opens only when the person asks for it. It is a new one each time, so no earlier path
// comes back. It only gives a path. The project decides later whether it takes it.
internal sealed class WindowsTools : IProjectTools {
    private readonly Func<FileDialog, bool?> _show;

    public WindowsTools() : this(ShowOverTheWindow) { }

    // The same tools with another way to show a file window. It gives true when the person picked something.
    internal WindowsTools(Func<FileDialog, bool?> show) => _show = show;

    public ProjectSession NewProject() => ProjectSession.Create();

    public IAnswerBrowser? OpenBrowser(Visual place) => WebAnswerBrowser.Open(place);

    public string? PickFile() => PickOne("Text files (*.md, *.txt)|*.md;*.txt");

    public string? PickCase() => PickOne("Forge cases (*.forgecase)|*.forgecase");

    // The person reviewed the case before this, and the save never writes over a file. So Windows asks nothing and makes no file to try.
    public string? PickPlace(string name) => Pick(new SaveFileDialog {
        Filter = "Forge cases (*.forgecase)|*.forgecase", DefaultExt = "forgecase", AddExtension = true, FileName = name,
        CheckFileExists = false, CreatePrompt = false, OverwritePrompt = false, CreateTestFile = false
    });

    private string? PickOne(string types) => Pick(new OpenFileDialog { Filter = types, AddExtension = false, CheckFileExists = true, Multiselect = false });

    // A link stays a link here, and the choice leaves no trace in the recent files of Windows. An error goes on to the caller.
    private string? Pick(FileDialog dialog) {
        dialog.ValidateNames = true;
        dialog.CheckPathExists = true;
        dialog.AddToRecent = false;
        dialog.DereferenceLinks = false;
        dialog.RestoreDirectory = true;
        return _show(dialog) == true ? dialog.FileName : null;
    }

    // Without the shown window of the program nobody asked for this. That is an error and no cancel.
    private static bool? ShowOverTheWindow(FileDialog dialog) =>
        dialog.ShowDialog(Application.Current?.MainWindow is { IsVisible: true } owner ? owner : throw new InvalidOperationException("A file window needs the shown window of Forge."));
}
