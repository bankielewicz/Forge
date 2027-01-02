using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// Cases that came after the first view: a paste with a tab, the focus of an opened part, and the reason why a button waits.
public class RequestAdditionTests {
    // A list or a table in a question has tabs. The model must get what the person pasted, and one paste is one edit.
    [Theory]
    [InlineData("Who is told first?\r\n\tOwner\tDuty lead\r\n\tNobody")]
    [InlineData("\tWho is told first?\t")]
    public void Paste_KeepsTheTabsOfAQuestion(string question) => RequestHost.Use(h => {
        h.Ready();
        h.Paste("QuestionBox", question);
        Assert.Equal((question, question), (h.Text("QuestionBox"), h.Editor.Question));
        Assert.Single(h.Events);
        Assert.All(h.Events, what => Assert.Equal("Edited Question", what));
        h.Events.Clear();
        h.Press("ReviewButton");
        Assert.Equal(new[] { $@"Asked Review Windows C:\Shop\Policy.md | 8080 | {question} | Concise" }, h.Events);
    });

    // The Tab key still leaves the question. The field must not take it for itself.
    [Fact]
    public void TabKey_IsNoTextOfTheQuestion() => RequestHost.Use(h => {
        h.Ready();
        h.FocusOn("QuestionBox");
        TextBox? box = h.Find<TextBox>("QuestionBox");
        Assert.NotNull(box);
        var press = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box!), 0, Key.Tab) { RoutedEvent = Keyboard.KeyDownEvent };
        box!.RaiseEvent(press);
        h.Settle();
        Assert.Equal((false, "Who is told first?"), (press.Handled, h.Text("QuestionBox")));
        Assert.Empty(h.Events);
    });

    // The pressed button goes away with its line, so the focus must go to the first field of the part.
    [Theory]
    [InlineData("OpenFileButton", "Question", false, "WindowsPathBox")]
    [InlineData("OpenFileButton", "Question", true, "DistributionBox")]
    [InlineData("OpenServerButton", "Question", false, "PortBox")]
    [InlineData("OpenQuestionButton", "File", false, "QuestionBox")]
    public void OpenButton_TakesTheFocusIntoItsPart(string button, string from, bool isWsl, string field) => RequestHost.Use(h => {
        h.Ready();
        h.Open(RequestPart.File);
        if (isWsl) h.Choose("WslOption");
        h.Open(Enum.Parse<RequestPart>(from));
        h.Events.Clear();
        h.FocusOn(button);
        Assert.Equal(button, h.Focus);
        h.Hit(button, Key.Enter);
        Assert.NotNull(h.Find<TextBox>(field));
        Assert.Equal(field, h.Focus);
        Assert.Empty(h.Events);
    });

    // A long question stays whole below the open part. It must not push away the reason why the buttons wait.
    [Theory]
    [InlineData("File", "UseFileButton", ProjectWork.Choosing)]
    [InlineData("Server", "CheckServerButton", ProjectWork.Checking)]
    public void WaitNote_StaysInViewWithALongQuestion(string part, string button, ProjectWork work) => RequestHost.Use(h => {
        h.Ready(string.Join("\r\n", Enumerable.Range(1, 60).Select(number => $"Line {number}")));
        h.Open(Enum.Parse<RequestPart>(part));
        h.Page.ScrollToTop();
        h.Press(button);
        h.Give(h.State with { Work = work });
        Assert.Equal("Wait for this step to end, or choose Stop.", h.Read("WaitNote"));
        Assert.True(h.IsInPage(button), "The button is not in view.");
        Assert.True(h.IsInPage("WaitNote"), "The reason to wait is not in view.");
    }, 984, 601);

    // Undo works while the person writes, and it brings back no word of the project before.
    [Fact]
    public void Undo_StopsAtANewProject() => RequestHost.Use(h => {
        h.Ready();
        h.Type("QuestionBox", "x");
        TextBox? box = h.Find<TextBox>("QuestionBox");
        Assert.True(box?.CanUndo, "The typed letter has no undo.");
        h.Begin(new ProjectState());
        h.Open(RequestPart.Question);
        h.Find<TextBox>("QuestionBox")?.Undo();
        h.Settle();
        Assert.Equal(("", ""), (h.Text("QuestionBox"), h.Editor.Question));
    });
}
