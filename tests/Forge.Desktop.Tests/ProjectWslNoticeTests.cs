using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// Windows can open a WSL file and still not say which file it is or who owns it. Forge then does not use the file. A new try with
// the same file ends the same way, so the words name the limit and a way that can work.
public class ProjectWslNoticeTests {
    private const string Title = "Windows could not verify the WSL file";
    private const string Reason = "Forge needs the file ID and owner. Windows may not report both.";
    private const string Way = "Check the distribution and path, or choose a Windows file you can share.";
    private const string Before = "The file from before stays chosen.";

    // The words for a Windows file, and for a chosen file that a review reads again. They stay as they are.
    private const string OtherTitle = "Windows cannot identify the file";
    private const string OtherReason = "Forge must be able to know the same file again later.";

    private const string Nothing = "no file, no server, no answer";
    private const string Corrected = "/shop/Policy.md";

    [Theory]
    [InlineData(Desk.Narrow, Desk.Low, "Simple")]
    [InlineData(Desk.Narrow, Desk.Low, "Developer")]
    [InlineData(Desk.Wide, Desk.Tall, "Normal")]
    public void WslFile_ThatCannotBeVerifiedNamesTheLimit(double width, double height, string layout) => Desk.Start(d => {
        d.Choose(layout);
        d.Click("PrimaryButton");
        d.Click("OpenQuestionButton");
        d.Write("QuestionBox", StandInComputer.Question);
        d.Click("OpenFileButton");
        List<string> steps = HideOwner(d.Computer.RulesFile), said = d.Listen();
        d.ChooseFile();
        string words = Words(d, said);

        Assert.Equal(Nothing, d.Computer.Holds);
        IsNotUsed(d, steps);
        Assert.True(d.IsReachable(d.Part<Button>("NextButton")), "The way on is out of reach.");
        Assert.Empty(d.CutTexts());
        Assert.Empty(d.Overlaps("WorkBar"));
        KeepsWhatIsTyped(d);
        d.Click("NextButton");
        d.Write("WslPathBox", Corrected);
        Assert.Equal(Corrected, d.Part<TextBox>("WslPathBox").Text);
        Says(Title, $"{Reason} {Way}", words);
    }, width, height);

    // The file window of Windows shows the files of WSL too. The person can pick one there.
    [Fact]
    public void WslFile_FromTheFileWindowNamesTheLimit() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        pc.Pick(@"\\wsl.localhost\Ubuntu\shop\Rules.md");
        d.Click("BrowseButton");
        List<string> steps = HideOwner(pc.RulesFile), said = d.Listen();
        d.Click("UseFileButton");
        d.Rest();
        Assert.Equal(Nothing, pc.Holds);
        IsNotUsed(d, steps);
        Says(Title, $"{Reason} {Way}", Words(d, said));
    });

    // The file before it came from Windows. The words follow the file that was refused.
    [Fact]
    public void WslFile_AfterAWindowsFileNamesTheLimit() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        UseWindowsFile(d);
        Assert.Equal(@"C:\Shop", pc.State.Source?.Reference.Folder);
        d.Click("OpenFileButton");
        List<string> steps = HideOwner(pc.RulesFile), said = d.Listen();
        d.ChooseFile();
        // The first change of a field takes the Windows file out of use. So the words do not say that it stays.
        Assert.Equal(Nothing, pc.Holds);
        IsNotUsed(d, steps);
        Says(Title, $"{Reason} {Way}", Words(d, said));
    });

    // The same WSL file was in use, and the person changes no field. That file stays, and the words still say it.
    [Fact]
    public void WslFile_TriedAgainNamesTheLimitAndWhatStays() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        object? source = pc.State.Source;
        d.Click("OpenFileButton");
        List<string> steps = HideOwner(pc.RulesFile), said = d.Listen();
        d.Click("UseFileButton");
        d.Rest();
        string words = Words(d, said);

        Assert.Equal("Rules.md, lamp-7b, no answer", pc.Holds);
        Assert.Same(source, pc.State.Source);
        IsNotUsed(d, steps);
        KeepsWhatIsTyped(d);
        Says(Title, $"{Reason} {Before} {Way}", words);
    });

    // A review that waits in the bar can still become a send. The refused file ends it, and the bar leads to the file again.
    [Fact]
    public void WslFile_RefusalClearsTheWaitingReview() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        d.Prepare();
        hang.Keep(pc.RulesFile);
        d.Click("ReviewButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file again.");
        d.Shortcut(Key.K, ModifierKeys.Control);
        d.Write("SearchBox", "plan");
        hang.Dispose();
        d.Rest();
        d.Hit(d.Part<TextBox>("SearchBox"), Key.Escape);
        object? source = pc.State.Source, review = pc.State.ToSend;
        Assert.NotNull(review);

        d.Click("OpenFileButton");
        List<string> steps = HideOwner(pc.RulesFile);
        Button next = d.Part<Button>("NextButton");
        Assert.Equal(("none", "Open the review", true), (d.Decision, d.NameOf(next), d.IsReachable(next)));
        Assert.Same(review, pc.State.ToSend);
        d.Click("UseFileButton");
        d.Rest();
        Assert.Same(source, pc.State.Source);
        IsNotUsed(d, steps);
        Assert.Equal("Choose the file", d.NameOf(next));
        d.Click("NextButton");
        Assert.Equal(("none", "DistributionBox"), (d.Decision, d.Focus));
    });

    [Fact]
    public void WslFile_CanBeCorrectedAfterTheRefusal() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        pc.Put(Corrected, "A lamp can come back for 30 days.");
        HideOwner(pc.RulesFile);
        d.Click("PrimaryButton");
        d.ChooseFile();
        d.Click("NextButton");
        Assert.Equal("DistributionBox", d.Focus);
        d.Write("WslPathBox", Corrected);
        d.Click("UseFileButton");
        d.Rest();
        Assert.Equal(("Policy.md, no server, no answer", "(hidden)"), (pc.Holds, d.Read("WorkTitle")));
    }, Desk.Narrow, Desk.Low);

    [Fact]
    public void WslFile_ThatIsNotAllowedKeepsItsWords() => Desk.Start(d => {
        d.Computer.RulesFile.Error = 5;
        d.Click("PrimaryButton");
        List<string> said = d.Listen();
        d.ChooseFile();
        Assert.Equal(Nothing, d.Computer.Holds);
        Says("Windows does not allow it", "This account may not read the file. Choose the file again.", Words(d, said));
    });

    [Fact]
    public void WslFile_InAReviewKeepsItsWords() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        HideOwner(pc.RulesFile);
        List<string> said = d.Listen();
        d.AskForReview();
        Assert.Equal(("none", "Rules.md, lamp-7b, no answer", 0), (d.Decision, pc.Holds, pc.Llama.Sends));
        Says(OtherTitle, $"{OtherReason} Nothing was sent. Review the question again.", Words(d, said));
    });

    [Fact]
    public void WindowsFile_AfterAWslFileKeepsItsWords() => Desk.Start(d => {
        d.Click("PrimaryButton");
        d.ChooseFile();
        Assert.Equal("Rules.md, no server, no answer", d.Computer.Holds);
        HideOwner(WindowsFile(d));
        d.Click("OpenFileButton");
        List<string> said = d.Listen();
        UseWindowsFile(d);
        Assert.Equal(Nothing, d.Computer.Holds);
        Says(OtherTitle, $"{OtherReason} Choose the file again.", Words(d, said));
    });

    [Fact]
    public void WindowsFile_TriedAgainKeepsItsWords() => Desk.Start(d => {
        d.Click("PrimaryButton");
        UseWindowsFile(d);
        HideOwner(WindowsFile(d));
        d.Click("OpenFileButton");
        List<string> said = d.Listen();
        d.Click("UseFileButton");
        d.Rest();
        Assert.Equal("Rules.md, no server, no answer", d.Computer.Holds);
        Says(OtherTitle, $"{OtherReason} {Before} Choose the file again.", Words(d, said));
    });

    private static PretendFile WindowsFile(Desk d) => d.Computer.Files[ProjectFiles.Source(StandInComputer.WindowsRules).OpenPath];

    private static void UseWindowsFile(Desk d) {
        d.Take("WindowsOption");
        d.Write("WindowsPathBox", StandInComputer.WindowsRules);
        d.Click("UseFileButton");
        d.Rest();
    }

    // Windows opens the file, but it names no owner. The list gets what Forge does with the file from here on.
    private static List<string> HideOwner(PretendFile file) {
        var steps = new List<string>();
        file.Facts = file.Facts with { Owner = "" };
        file.When = steps.Add;
        return steps;
    }

    // Forge opened the file, read none of its text and closed it. No decision waits, and nothing was sent.
    private static void IsNotUsed(Desk d, List<string> steps) {
        Assert.Contains("read", steps);
        Assert.DoesNotContain("bytes", steps);
        Assert.Equal(("none", 0, 0), (d.Decision, d.Computer.Files.Open, d.Computer.Llama.Sends));
        Assert.Null(d.Computer.State.ToSend);
    }

    private static void KeepsWhatIsTyped(Desk d) {
        string file = $"{d.Part<TextBox>("DistributionBox").Text} {d.Part<TextBox>("WslPathBox").Text}";
        Assert.Equal($"{StandInComputer.Distribution} {StandInComputer.Rules}", file);
        d.Click("OpenQuestionButton");
        Assert.Equal(StandInComputer.Question, d.Part<TextBox>("QuestionBox").Text);
    }

    // What the person reads in the bar, and what a screen reader got last.
    private static string Words(Desk d, List<string> said) => $"{d.Read("WorkTitle")} | {d.Read("WorkDetail")} | {said.LastOrDefault()}";

    // The title and the text below it, and both again for a screen reader.
    private static void Says(string title, string detail, string words) {
        string wanted = $"{title} | {detail} | {title}. {detail}";
        Assert.True(words == wanted, $"These are not the right words.\nWanted: {wanted}\nActual: {words}");
    }
}
