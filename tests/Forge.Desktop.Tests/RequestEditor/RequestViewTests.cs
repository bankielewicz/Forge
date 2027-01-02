using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// How the request looks and how the keyboard goes through it, in every layout and at every size of the window.
public class RequestViewTests {
    private static readonly (double Width, double Height)[] Sizes = { (984, 601), (1120, 670), (1344, 861), (1920, 1080), (984, 601) };

    [Theory]
    [InlineData("File")]
    [InlineData("Server")]
    [InlineData("Question")]
    public void Layouts_AndSizesKeepTheWork(string part) => RequestHost.Use(h => {
        h.Ready();
        h.Open(Enum.Parse<RequestPart>(part));
        string box = h.Editor.EntryPoint.Name, text = h.Text(box), action = h.MainActions();
        h.FocusOn(box);
        h.Find<TextBox>(box)?.Select(1, 2);
        foreach (string layout in new[] { "Simple", "Developer", "Normal" }) {
            foreach ((double width, double height) in Sizes) {
                h.Resize(width, height);
                h.Arrange(layout);
                Assert.Equal((text, 1, 2, box), (h.Text(box), h.Find<TextBox>(box)?.SelectionStart, h.Find<TextBox>(box)?.SelectionLength, h.Focus));
                Assert.Equal(action, h.MainActions());
                Assert.Empty(h.Faults());
            }
        }
        Assert.Empty(h.Events);
    });

    // In the file part WSL is the tall choice: it has one field more and a note.
    [Theory]
    [InlineData("File", "Simple", "UseFileButton")]
    [InlineData("File", "Normal", "UseFileButton")]
    [InlineData("File", "Developer", "UseFileButton")]
    [InlineData("Server", "Simple", "CheckServerButton")]
    [InlineData("Server", "Normal", "CheckServerButton")]
    [InlineData("Server", "Developer", "CheckServerButton")]
    [InlineData("Question", "Simple", "ReviewButton")]
    [InlineData("Question", "Normal", "ReviewButton")]
    [InlineData("Question", "Developer", "ReviewButton")]
    public void SmallWindow_ShowsTheOpenPartWithItsAction(string part, string layout, string action) => RequestHost.Use(h => {
        h.Ready();
        h.Arrange(layout);
        h.Open(Enum.Parse<RequestPart>(part));
        h.Choose("WslOption");
        Assert.Equal((action, true, true), (h.MainActions(), h.IsInPage(h.Editor.EntryPoint.Name), h.IsInPage(action)));
        Assert.Equal(0, h.Page.VerticalOffset);
    }, 984, 601);

    [Theory]
    [InlineData("Simple", false, false)]
    [InlineData("Normal", true, false)]
    [InlineData("Developer", true, true)]
    public void Lines_ShowMoreInALargerLayout(string layout, bool hasPlace, bool hasDetails) => RequestHost.Use(h => {
        h.Ready();
        h.Arrange(layout);
        string file = h.Read("FileLine"), server = h.Read("ServerLine");
        Assert.Contains("Policy.md", file);
        Assert.Contains("lamp-7b", server);
        Assert.Equal((hasPlace, hasPlace, hasPlace), (file.Contains(@"C:\Shop"), file.Contains("2 lines"), server.Contains("127.0.0.1:8080")));
        Assert.Equal((hasDetails, hasDetails), (file.Contains("8 bytes"), file.Contains(RequestHost.Source().Sha256)));
        Assert.Equal((hasDetails, hasDetails), (server.Contains("b8000-0a1b2c3d"), server.Contains("8,192 tokens")));
    });

    [Fact]
    public void LongNames_StayWhole() => RequestHost.Use(h => {
        string folder = @"C:\" + string.Join(@"\", Enumerable.Repeat(new string('f', 100), 7)), name = new string('n', 200) + ".md";
        h.UseFile(folder + @"\" + name);
        h.CheckServer();
        h.Ask(string.Join(" ", Enumerable.Repeat("word", 400)));
        Assert.Contains(folder, h.Read("FileLine"));
        Assert.Contains(name, h.Read("FileLine"));
        Assert.Empty(h.Faults());
    }, 984, 601);

    [Theory]
    [InlineData("File", "WindowsOption", "WindowsOption WindowsPathBox BrowseButton UseFileButton OpenServerButton OpenQuestionButton")]
    [InlineData("File", "WslOption", "WslOption DistributionBox WslPathBox UseFileButton OpenServerButton OpenQuestionButton")]
    [InlineData("Server", null, "OpenFileButton PortBox CheckServerButton OpenQuestionButton")]
    [InlineData("Question", "ExplainOption", "OpenFileButton OpenServerButton QuestionBox ExplainOption ReviewButton")]
    public void Tab_GoesFromTopToBottomAndBack(string part, string? option, string stops) => RequestHost.Use(h => {
        h.Open(Enum.Parse<RequestPart>(part));
        if (option is not null) h.Choose(option);
        string[] way = stops.Split(' ');
        string back = string.Join(" ", way.Take(1).Concat(way.Skip(1).Reverse()));
        Assert.Equal((stops, back), (h.Route(way[0], back: false), h.Route(way[0], back: true)));
    });

    [Theory]
    [InlineData("File", "WindowsOption", "WslOption", Key.Right, "Edited File")]
    [InlineData("File", "WindowsOption", "WslOption", Key.Up, "Edited File")]
    [InlineData("Question", "ConciseOption", "ExplainOption", Key.Down, "Edited Profile")]
    [InlineData("Question", "ConciseOption", "ExplainOption", Key.Left, "Edited Profile")]
    public void Arrows_ChooseAndTakeTheFocusAlong(string part, string from, string to, Key key, string told) => RequestHost.Use(h => {
        h.Open(Enum.Parse<RequestPart>(part));
        h.FocusOn(from);
        h.Hit(from, key);
        Assert.Equal((true, to), (h.IsChosen(to), h.Focus));
        Assert.Equal(new[] { told }, h.Events);
    });

    // Only a button asks. In the question, Enter can add a line.
    [Theory]
    [InlineData("File", "WindowsPathBox", "UseFileButton", "Asked UseFile")]
    [InlineData("Server", "PortBox", "CheckServerButton", "Asked CheckServer")]
    [InlineData("Question", "QuestionBox", "ReviewButton", "Asked Review")]
    public void Enter_InAFieldAsksForNothing(string part, string box, string button, string asked) => RequestHost.Use(h => {
        h.Ready();
        h.Open(Enum.Parse<RequestPart>(part));
        h.Hit(box, Key.Enter);
        Assert.DoesNotContain(h.Events, what => what.StartsWith("Asked") || what.StartsWith("Needed"));
        h.Events.Clear();
        h.Hit(button, Key.Enter);
        Assert.StartsWith(asked, Assert.Single(h.Events));
    });

    [Fact]
    public void Names_SayWhatEachFieldTakes() => RequestHost.Use(h => {
        Assert.Equal(("Windows file", "WSL file", "Full Windows path"), (h.NameOf("WindowsOption"), h.NameOf("WslOption"), h.NameOf("WindowsPathBox")));
        foreach (string limit in new[] { ".txt", ".md", "32 KiB", "400 lines" }) {
            Assert.Contains(limit, h.Read("FileNote"));
            Assert.Contains(limit, h.HelpOf("WindowsPathBox"));
        }
        h.Choose("WslOption");
        Assert.Equal(("WSL distribution", "Full path in WSL"), (h.NameOf("DistributionBox"), h.NameOf("WslPathBox")));
        Assert.Contains("WSL can start.", h.HelpOf("UseFileButton"));
        h.Open(RequestPart.Server);
        Assert.Equal("Port of the local server", h.NameOf("PortBox"));
        foreach (string fact in new[] { "127.0.0.1", "one model", "already run" }) Assert.Contains(fact, h.Read("ServerNote"));
        h.Open(RequestPart.Question);
        Assert.Equal(("Question", "Concise answer", "Explain the answer"), (h.NameOf("QuestionBox"), h.NameOf("ConciseOption"), h.NameOf("ExplainOption")));
        Assert.Equal("Before the review: choose a file, check the server, type a question.", h.HelpOf("ReviewButton"));
        Assert.Equal(("Change file", "Change server"), (h.NameOf("OpenFileButton"), h.NameOf("OpenServerButton")));
    });

    [Theory]
    [InlineData("Foundry", false)]
    [InlineData("Daylight", false)]
    [InlineData("Bench", false)]
    [InlineData("Foundry", true)]
    public void Colors_ReadWellAndShowTheFocus(string theme, bool isHighContrast) => RequestHost.Use(h => {
        h.Paint(Enum.Parse<Theme>(theme), isHighContrast);
        h.Settle();
        foreach ((RequestPart part, string box) in new[] { (RequestPart.File, "WindowsPathBox"), (RequestPart.Server, "PortBox"), (RequestPart.Question, "QuestionBox") }) {
            h.Open(part);
            Assert.True(h.HasRing(box), $"{box} shows no focus ring.");
            Assert.Empty(h.Pale());
        }
    });

    [Fact]
    public void Wheel_LeavesALongQuestionAtItsEnds() => RequestHost.Use(h => {
        h.Ask(string.Join("\r\n", Enumerable.Range(1, 60).Select(number => $"Line {number}")));
        h.Page.ScrollToTop();
        h.Settle();
        h.Wheel("QuestionBox", -120);
        TextBox? box = h.Find<TextBox>("QuestionBox");
        Assert.Equal((true, 0), (box?.VerticalOffset > 0, h.Page.VerticalOffset));
        for (int i = 0; i < 100 && h.Page.VerticalOffset == 0; i++) h.Wheel("QuestionBox", -120);
        double down = h.Page.VerticalOffset;
        Assert.True(down > 0, "The page did not move at the end of the question.");
        for (int i = 0; i < 100 && h.Page.VerticalOffset >= down; i++) h.Wheel("QuestionBox", 120);
        Assert.Equal((0, true), (box?.VerticalOffset, h.Page.VerticalOffset < down));
    }, 984, 440);
}
