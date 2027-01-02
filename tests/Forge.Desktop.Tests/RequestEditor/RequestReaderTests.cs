using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// Beside "Use this file" the form has a second way for a file of WSL: the small reader that Forge can start there. Its button shows only when
// the fields can name such a file. A press only asks the window, so the file from before stays in use until the person says yes.
public class RequestReaderTests {
    private const string Reader = "ReadWithWslButton", Alias = @"\\wsl.localhost\Ubuntu\shop\Policy.md", Policy = "/shop/Policy.md";
    private const string Wait = "Wait for this step to end, or choose Stop.";

    [Theory]
    [InlineData("WindowsOption", "", "", false)]
    [InlineData("WindowsOption", "", @"C:\Shop\Policy.md", false)]
    [InlineData("WindowsOption", "", @"C:\wsl.localhost\Ubuntu\Policy.md", false)]
    [InlineData("WindowsOption", "", @"\\server\shop\Policy.md", false)]
    [InlineData("WindowsOption", "", Alias, true)]
    [InlineData("WindowsOption", "", @"\\WSL$\Ubuntu\shop\Policy.md", true)]
    [InlineData("WslOption", "", "", false)]
    [InlineData("WslOption", "Ubuntu", "", false)]
    [InlineData("WslOption", "Ubuntu", "  ", false)]
    [InlineData("WslOption", " ", Policy, false)]
    [InlineData("WslOption", "Ubuntu", Policy, true)]
    public void Reader_ShowsOnlyForAFileOfWsl(string place, string distribution, string path, bool isShown) => RequestHost.Use(h => {
        Fill(h, place, distribution, path);
        Assert.Equal((isShown, "UseFileButton"), (h.Find<Button>(Reader) is not null, h.MainActions()));
    });

    [Fact]
    public void Reader_SaysThatItAsksFirst() => RequestHost.Use(h => {
        Fill(h, "WslOption", "Ubuntu", Policy);
        Assert.Equal(("Read with WSL…", "Asks first. Then a small C# reader in WSL reads only this one file."), (h.NameOf(Reader), h.HelpOf(Reader)));
        // The way through Windows keeps its own words.
        Assert.Equal(("Use this file", "Reads only this one file. WSL can start Ubuntu."), (h.NameOf("UseFileButton"), h.HelpOf("UseFileButton")));
    });

    [Theory]
    [InlineData("WindowsOption", "", Alias, "WindowsOption WindowsPathBox BrowseButton UseFileButton ReadWithWslButton OpenServerButton OpenQuestionButton")]
    [InlineData("WslOption", "Ubuntu", Policy, "WslOption DistributionBox WslPathBox UseFileButton ReadWithWslButton OpenServerButton OpenQuestionButton")]
    public void Tab_ReachesTheReaderAfterTheWayThroughWindows(string place, string distribution, string path, string stops) => RequestHost.Use(h => {
        Fill(h, place, distribution, path);
        Assert.Equal(stops, h.Route(place, back: false));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reader_OnlyAsks(bool byKey) => RequestHost.Use(h => {
        h.UseFile(Alias);
        h.Open(RequestPart.File);
        h.Events.Clear();
        if (byKey) h.Hit(Reader, Key.Enter);
        else h.Press(Reader);
        Assert.Equal(new[] { "Asked ReadWithWsl" }, h.Events);
        Assert.Equal((true, false, Alias), (h.Editor.FileIsCurrent, h.Editor.HasFileDraft, h.Text("WindowsPathBox")));
    });

    [Fact]
    public void Reader_WaitsWhileAStepRuns() => RequestHost.Use(h => {
        Fill(h, "WslOption", "Ubuntu", Policy);
        h.Give(h.State with { Work = ProjectWork.ReadingInWsl });
        h.Events.Clear();
        h.Press(Reader);
        Assert.Empty(h.Events);
        Assert.Equal((Wait, Wait), (h.HelpOf(Reader), h.Read("WaitNote")));
        Assert.True(h.Find<TextBox>("WslPathBox")?.IsReadOnly, "The path can change while the reader runs.");
    });

    private static void Fill(RequestHost h, string place, string distribution, string path) {
        h.Choose(place);
        if (place == "WslOption") h.Set("DistributionBox", distribution);
        h.Set(place == "WslOption" ? "WslPathBox" : "WindowsPathBox", path);
    }
}
