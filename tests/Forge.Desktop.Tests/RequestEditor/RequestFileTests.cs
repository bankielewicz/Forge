using System;
using System.Windows.Input;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The choice of the file and of the server: what an edit ends, what a button asks for, and what stays in the fields.
public class RequestFileTests {
    private const string Policy = @"C:\Shop\Policy.md", Overview = @"C:\Data files\Übersicht\Policy.md";

    [Fact]
    public void Start_OpensTheFilePartAndSaysNothing() => RequestHost.Use(h => {
        Assert.Equal(("Windows ", 8080, "", AnswerProfile.Concise), (h.Choice, h.Editor.Port, h.Editor.Question, h.Editor.Profile));
        Assert.Equal(("UseFileButton", "WindowsPathBox", true, ""), (h.MainActions(), h.Editor.EntryPoint.Name, h.IsChosen("WindowsOption"), h.Text("WindowsPathBox")));
        Assert.Empty(h.Events);
    });

    [Fact]
    public void Edits_NameTheirPartOnceAndAskForNothing() => RequestHost.Use(h => {
        h.Set("WindowsPathBox", Policy);
        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu");
        h.Set("WslPathBox", "/shop/Policy.md");
        h.Open(RequestPart.Server);
        h.Set("PortBox", "8081");
        h.Open(RequestPart.Question);
        h.Set("QuestionBox", "Who?");
        h.Choose("ExplainOption");
        Assert.Equal("Edited File, Edited File, Edited File, Edited File, Edited Server, Edited Question, Edited Profile", string.Join(", ", h.Events));
        Assert.Equal(("Ubuntu /shop/Policy.md", 8081, "Who?", AnswerProfile.Explain), (h.Choice, h.Editor.Port, h.Editor.Question, h.Editor.Profile));
    });

    [Theory]
    [InlineData("a click")]
    [InlineData("Enter")]
    [InlineData("Space")]
    public void Buttons_AskOnceWithTheExactValues(string way) => RequestHost.Use(h => {
        h.Set("WindowsPathBox", Overview);
        h.Events.Clear();
        Push("BrowseButton");
        Push("UseFileButton");
        h.Give(h.State with { Source = RequestHost.Source(Overview) });
        Push("CheckServerButton");
        h.Give(h.State with { Server = RequestHost.Server() });
        h.Ask("Who?");
        Push("ReviewButton");
        Assert.Equal(new[] {
            "Asked Browse", $"Asked UseFile Windows {Overview}", "Asked CheckServer 8080", "Edited Question", $"Asked Review Windows {Overview} | 8080 | Who? | Concise"
        }, h.Events);

        void Push(string name) {
            if (way == "a click") h.Press(name);
            else h.Hit(name, Enum.Parse<Key>(way));
        }
    });

    [Fact]
    public void Wsl_KeepsTheLettersOfTheDistributionAndThePath() => RequestHost.Use(h => {
        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu-24.04");
        h.Set("WslPathBox", "/home/Me/My notes/Policy.MD");
        h.Events.Clear();
        h.Press("UseFileButton");
        Assert.Equal(new[] { "Asked UseFile Ubuntu-24.04 /home/Me/My notes/Policy.MD" }, h.Events);
        h.Give(h.State with { Source = RequestHost.WslSource("Ubuntu-24.04", "/home/Me/My notes/Policy.MD") });
        Assert.True(h.Editor.FileIsCurrent);
    });

    [Fact]
    public void Places_KeepTheirOwnText() => RequestHost.Use(h => {
        h.Set("WindowsPathBox", Policy);
        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu");
        h.Set("WslPathBox", "/shop/Policy.md");
        h.Choose("WindowsOption");
        Assert.Equal(("Windows " + Policy, Policy, "(not shown)"), (h.Choice, h.Text("WindowsPathBox"), h.Text("WslPathBox")));
        h.Choose("WslOption");
        Assert.Equal(("Ubuntu /shop/Policy.md", "Ubuntu", "/shop/Policy.md"), (h.Choice, h.Text("DistributionBox"), h.Text("WslPathBox")));
    });

    // The window for files gives a path of Windows, also when WSL was chosen before.
    [Theory]
    [InlineData("WindowsOption")]
    [InlineData("WslOption")]
    public void Stage_ShowsThePathAndReadsNothing(string place) => RequestHost.Use(h => {
        h.Choose(place);
        h.Events.Clear();
        h.Editor.Stage(@"D:\Rules\Night shift.txt");
        h.Settle();
        Assert.Equal((@"D:\Rules\Night shift.txt", @"Windows D:\Rules\Night shift.txt", true), (h.Text("WindowsPathBox"), h.Choice, h.Editor.HasFileDraft));
        Assert.Equal(new[] { "Edited File" }, h.Events);
    });

    // The host still gives the old file each time. It must not count again without a new read.
    [Theory]
    [InlineData("other path")]
    [InlineData("other path and back")]
    [InlineData("other place and back")]
    [InlineData("the same path from Browse")]
    [InlineData("a failed read")]
    [InlineData("a failed read of another path")]
    [InlineData("a failed read of another path and back")]
    public void File_IsOldAfter(string change) => RequestHost.Use(h => {
        h.UseFile();
        bool before = h.Editor.FileIsCurrent;
        h.Open(RequestPart.File);
        switch (change) {
            case "other path": h.Set("WindowsPathBox", @"C:\Shop\Other.md"); break;
            case "other path and back": h.Set("WindowsPathBox", @"C:\Shop\Other.md"); h.Set("WindowsPathBox", Policy); break;
            case "other place and back": h.Choose("WslOption"); h.Choose("WindowsOption"); break;
            case "the same path from Browse": h.Editor.Stage(Policy); break;
            case "a failed read": h.Fail("UseFileButton", ProjectWork.Choosing); break;
            default:
                h.Set("WindowsPathBox", @"C:\Shop\Other.md");
                h.Fail("UseFileButton", ProjectWork.Choosing);
                if (change.EndsWith("back")) h.Set("WindowsPathBox", Policy);
                break;
        }
        Assert.Equal((true, false, true, RequestPart.File), (before, h.Editor.FileIsCurrent, h.Editor.HasFileDraft, h.Editor.Missing));
        bool moved = h.Give(h.State with { Question = "Who?" });
        Assert.Equal((false, false, true), (h.Editor.FileIsCurrent, moved, h.Editor.HasFileDraft));
        Assert.Equal(RequestPart.File, h.Editor.Missing);
        h.Press("UseFileButton");
        h.Give(h.State with { Source = RequestHost.Source(h.Editor.File.Path) });
        Assert.Equal((true, false), (h.Editor.FileIsCurrent, h.Editor.HasFileDraft));
    });

    [Theory]
    [InlineData("other port")]
    [InlineData("other port and back")]
    [InlineData("no port and back")]
    [InlineData("a failed check")]
    [InlineData("a failed check of another port and back")]
    public void Server_IsOldAfter(string change) => RequestHost.Use(h => {
        h.CheckServer();
        bool before = h.Editor.ServerIsCurrent;
        h.Open(RequestPart.Server);
        switch (change) {
            case "other port": h.Set("PortBox", "8081"); break;
            case "other port and back": h.Set("PortBox", "8081"); h.Set("PortBox", "8080"); break;
            case "no port and back": h.Set("PortBox", "80x"); h.Set("PortBox", "8080"); break;
            case "a failed check": h.Fail("CheckServerButton", ProjectWork.Checking); break;
            default:
                h.Set("PortBox", "8081");
                h.Fail("CheckServerButton", ProjectWork.Checking);
                h.Set("PortBox", "8080");
                break;
        }
        Assert.Equal((true, false), (before, h.Editor.ServerIsCurrent));
        bool moved = h.Give(h.State with { Question = "Who?" });
        Assert.Equal((false, false), (h.Editor.ServerIsCurrent, moved));
        h.Press("CheckServerButton");
        h.Give(h.State with { Server = RequestHost.Server(h.Editor.Port) });
        Assert.True(h.Editor.ServerIsCurrent);
    });

    [Fact]
    public void Server_OfAnotherPortDoesNotCount() => RequestHost.Use(h => {
        h.Open(RequestPart.Server);
        h.Set("PortBox", "8081");
        h.Press("CheckServerButton");
        h.Give(h.State with { Server = RequestHost.Server(8080) });
        bool other = h.Editor.ServerIsCurrent;
        h.Give(h.State with { Server = RequestHost.Server(8081) });
        Assert.Equal((false, true), (other, h.Editor.ServerIsCurrent));
    });

    [Theory]
    [InlineData("1", 1)]
    [InlineData("65535", 65535)]
    [InlineData("0", 0)]
    [InlineData("65536", 0)]
    [InlineData("99999999999", 0)]
    [InlineData("-1", 0)]
    [InlineData("80x", 0)]
    [InlineData("80,80", 0)]
    [InlineData("", 0)]
    public void Port_IsAWholeNumberOrNone(string text, int port) => RequestHost.Use(h => {
        h.Open(RequestPart.Server);
        h.Set("PortBox", text);
        h.Press("CheckServerButton");
        Assert.Equal((text, port), (h.Text("PortBox"), h.Editor.Port));
        Assert.Equal(new[] { "Edited Server", $"Asked CheckServer {port}" }, h.Events);
    });

    [Fact]
    public void Draft_IsTextThatIsNoFileYet() => RequestHost.Use(h => {
        bool empty = h.Editor.HasFileDraft;
        h.Set("WindowsPathBox", "   ");
        bool blank = h.Editor.HasFileDraft;
        h.Choose("WslOption");
        h.Set("DistributionBox", "Ubuntu");
        bool name = h.Editor.HasFileDraft;
        h.UseFile();
        bool used = h.Editor.HasFileDraft;
        h.Begin(new ProjectState());
        Assert.Equal((false, false, true, false, false), (empty, blank, name, used, h.Editor.HasFileDraft));
    });

    [Theory]
    [InlineData("WindowsOption", "", @"\\wsl.localhost\Ubuntu\shop\Policy.md", "WSL can start.")]
    [InlineData("WindowsOption", "", @"\\WSL$\Ubuntu\shop\Policy.md", "WSL can start.")]
    [InlineData("WindowsOption", "", @"C:\wsl.localhost\Policy.md", "(not shown)")]
    [InlineData("WslOption", "", "", "WSL can start.")]
    [InlineData("WslOption", "Ubuntu", "/shop/Policy.md", "WSL can start Ubuntu.")]
    public void WslStart_IsExplainedBeforeTheFileIsUsed(string place, string distribution, string path, string words) => RequestHost.Use(h => {
        h.Choose(place);
        h.Set("DistributionBox", distribution);
        h.Set(place == "WslOption" ? "WslPathBox" : "WindowsPathBox", path);
        Assert.Equal((words, "UseFileButton"), (h.Read("WslNote"), h.MainActions()));
        Assert.DoesNotContain(h.Events, what => what.StartsWith("Asked"));
    });

    // Core refuses a path that is too long. The field must still show all of it.
    [Fact]
    public void Paste_KeepsTheWholeText() => RequestHost.Use(h => {
        string path = @"C:\" + new string('a', 1200) + ".md", question = new string('b', 1500) + "\r\n\r\n" + new string('c', 1500);
        h.Paste("WindowsPathBox", path + "\r\n");
        Assert.Equal($"Windows {path}", h.Choice);
        h.Choose("WslOption");
        h.Paste("DistributionBox", "Ubuntu\n");
        h.Paste("WslPathBox", "/home/me/Policy.md\n");
        Assert.Equal("Ubuntu /home/me/Policy.md", h.Choice);
        h.Open(RequestPart.Server);
        h.Paste("PortBox", "123456789\n");
        Assert.Equal(("123456789", 0), (h.Text("PortBox"), h.Editor.Port));
        h.Open(RequestPart.Question);
        h.Paste("QuestionBox", question);
        Assert.Equal((question, question), (h.Text("QuestionBox"), h.Editor.Question));
    });
}
