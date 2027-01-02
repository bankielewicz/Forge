using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// Windows can refuse a file of WSL each time, because it does not say who owns it. Beside the way through Windows the person then has a second
// one: the small reader of Forge in WSL. It asks first, and it starts only after a yes. These tests came before the window had that button.
// So they look for it when they run. Without it a person has only "Use this file", and the tests press that one.
public class ProjectWslReadTests {
    private const string Local = @"\\wsl.localhost\Ubuntu\shop\Rules.md", Dollar = @"\\WSL$\Ubuntu\shop\Rules.md";
    private const string Call = "Ubuntu /shop/Rules.md", Again = Call + " again", Ready = "Rules.md, no server, no answer";

    [Theory]
    [InlineData(Desk.Narrow, Desk.Low, "Simple")]
    [InlineData(Desk.Narrow, Desk.Low, "Developer")]
    [InlineData(Desk.Wide, Desk.Tall, "Normal")]
    public void WslFile_ThatWindowsCannotVerifyIsReadInWslAfterAYes(double width, double height, string layout) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        HideOwner(pc);
        d.Choose(layout);
        d.Click("PrimaryButton");
        d.ChooseFile();
        Assert.Equal(("no file, no server, no answer", 0), (pc.Holds, pc.Reader.Calls.Count));
        ReadWithWsl(d);
        Assert.Equal(Ready, pc.Holds);
        Assert.Equal(new[] { Call }, pc.Reader.Calls);
    }, width, height);

    // The file window of Windows shows the files of WSL too. The reader gets the name that WSL itself uses.
    [Theory]
    [InlineData(Local)]
    [InlineData(Dollar)]
    public void WslFile_FromTheFileWindowIsReadInWslAfterAYes(string path) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        HideOwner(pc);
        d.Click("PrimaryButton");
        pc.Pick(path);
        d.Click("BrowseButton");
        ReadWithWsl(d);
        Assert.Equal(Ready, pc.Holds);
        Assert.Equal(new[] { Call }, pc.Reader.Calls);
    });

    // The choice, the review, two checks before the question goes out and one after the reply. Windows opens nothing for any of them.
    [Fact]
    public void WslFile_ReadInWslIsCheckedThereUntilTheAnswer() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        HideOwner(pc);
        d.Click("PrimaryButton");
        d.ChooseFile();
        int steps = pc.Files.Steps.Count;
        ReadWithWsl(d);
        Assert.Equal(Ready, pc.Holds);
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
        d.AskForReview();
        d.Decide();
        Assert.Equal(("Rules.md, lamp-7b, No. Offer a repair.", steps, 1), (pc.Holds, pc.Files.Steps.Count, pc.Llama.Sends));
        Assert.Equal(new[] { Call, Again, Again, Again, Again }, pc.Reader.Calls);
    });

    [Fact]
    public void WindowsFile_HasNoButtonForTheReader() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        Assert.False(d.Sees("ReadWithWslButton"), "A file of Windows offers the reader in WSL.");
        d.Click("UseFileButton");
        d.Rest();
        Assert.Equal((Ready, 0), (pc.Holds, pc.Reader.Calls.Count));
    });

    [Theory]
    [InlineData("")]
    [InlineData(Local)]
    [InlineData(Dollar)]
    public void WslFile_ThatWindowsVerifiesStaysWithWindows(string path) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        if (path.Length == 0) {
            d.ChooseFile();
        } else {
            d.Write("WindowsPathBox", path);
            d.Click("UseFileButton");
            d.Rest();
        }
        Assert.Equal((Ready, StandInComputer.Distribution, 0), (pc.Holds, pc.State.Source?.Reference.Distribution, pc.Reader.Calls.Count));
    });

    // The person asks for the reader and then says no. The file from before, the server and the question stay, and the work goes on with them.
    [Theory]
    [InlineData("Cancel")]
    [InlineData("Escape")]
    public void Reader_StartsNothingAfterANo(string way) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        d.Click("OpenFileButton");
        object? before = pc.State.Source;
        int steps = pc.Files.Steps.Count;
        if (HasReader) {
            d.Click("ReadWithWslButton");
            Button cancel = d.Part<Button>("SheetCancelButton");
            if (way == "Cancel") d.Click(cancel.Name);
            else d.Hit(cancel, Key.Escape);
            Assert.Equal("ReadWithWslButton", d.Focus);
        }
        Assert.Same(before, pc.State.Source);
        Assert.Equal(("none", "Rules.md, lamp-7b, no answer", steps, 0), (d.Decision, pc.Holds, pc.Files.Steps.Count, pc.Reader.Calls.Count));
        d.Click("OpenQuestionButton");
        d.AskForReview();
        d.Decide();
        Assert.Equal(("Rules.md, lamp-7b, No. Offer a repair.", 0), (pc.Holds, pc.Reader.Calls.Count));
    });

    private static bool HasReader => Enum.GetNames<RequestIntent>().Contains("ReadWithWsl");

    // Presses the button for the reader and agrees to the one file that the window names.
    private static void ReadWithWsl(Desk d) {
        d.Click(HasReader ? "ReadWithWslButton" : "UseFileButton");
        if (HasReader) d.Click("SheetActionButton");
        d.Rest();
    }

    // Windows opens the file of WSL, but it names no owner.
    private static void HideOwner(StandInComputer pc) => pc.RulesFile.Facts = pc.RulesFile.Facts with { Owner = "" };
}
