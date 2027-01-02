using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// "Read with WSL…" from the press to the answer: the question before the start, the words while the reader runs and when it fails, and each
// later check of the same file. The reader starts only after a yes, and a yes counts for one file and one time.
public class ProjectWslReaderTests {
    private const string Reader = "ReadWithWslButton", Yes = "SheetActionButton", No = "SheetCancelButton";
    private const string Call = "Ubuntu /shop/Rules.md", Again = Call + " again";
    private const string Ready = "Rules.md, no server, no answer", Nothing = "no file, no server, no answer", NoFile = "no file, lamp-7b, no answer";
    private const string Title = "Read this file with WSL?";
    private const string Lead = "Use only a distribution you trust. Forge may start it and run a small C# reader with .NET 10. Forge starts the reader without a shell.";
    private const string Later = "Forge reads this file again at review, before it sends your question and after the reply. It sends nothing now.";
    private const string Uses = "Forge uses the WSL reader again. This can start Ubuntu.";
    private const string NotReady = "Check the distribution name. The reader needs x64 Linux, a non-root user and .NET 10 at /usr/bin/dotnet.";
    private const string May = "The question and the text of the file may have reached the server. Sending again needs a new review.";
    private static readonly (double Width, double Height)[] Sizes = { (984, 601), (1120, 670), (1344, 861), (1920, 1080), (984, 601) };

    [Theory]
    [InlineData("", "Windows can start Ubuntu to open the file.")]
    [InlineData(@"\\wsl.localhost\Ubuntu\shop\Rules.md", "For a path in WSL, Windows can start its WSL distribution to open the file.")]
    public void Note_TellsTheTwoWaysApart(string path, string start) => Desk.Start(d => {
        d.Click("PrimaryButton");
        Fill(d, path);
        string note = $"“Use this file” asks Windows to read it. {start} Forge runs no command there. If Windows cannot verify it, you can ask WSL to read it instead. Then a small reader runs there.";
        Assert.Equal(note, d.Read("WslNote"));
    });

    // The question names the one distribution and the whole path as Linux writes it, whatever the person typed or picked.
    [Theory]
    [InlineData("")]
    [InlineData(@"\\wsl.localhost\Ubuntu\shop\Rules.md")]
    [InlineData(@"\\WSL$\Ubuntu\shop\Rules.md")]
    public void Question_NamesTheFileBeforeAnythingStarts(string path) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        Fill(d, path);
        List<string> said = d.Listen();
        d.Click(Reader);
        Assert.Equal(($"{Title} {Lead}", "Distribution: Ubuntu\nFile: /shop/Rules.md", No), (d.Decision, d.Facts(), d.Focus));
        Assert.Contains(Later, d.DecisionText());
        Assert.Equal(("Read with WSL", Yes), (d.NameOf(d.Part<Button>(Yes)), d.MainActions()));
        Assert.Equal(new[] { $"{Title} {Lead}" }, said);
        Assert.Equal((StandInComputer.Nothing, 0, Nothing), (pc.Uses, pc.Reader.Calls.Count, pc.Holds));
    });

    [Theory]
    [InlineData("-u", "/shop/Rules.md", "The WSL distribution has no exact name")]
    [InlineData("Ubuntu 24", "/shop/Rules.md", "The WSL distribution has no exact name")]
    [InlineData("Ubuntu", "/shop/../Rules.md", "The path is not exact")]
    [InlineData("Ubuntu", "shop/Rules.md", "The path is not complete")]
    [InlineData("Ubuntu", "/shop/Rules.pdf", "Forge does not take this type of file")]
    [InlineData(null, @"\\wsl.localhost\-u\shop\Rules.md", "The WSL distribution has no exact name")]
    public void Question_ComesOnlyForAnExactFile(string? distribution, string path, string title) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        Fill(d, path, distribution);
        d.Click(Reader);
        Assert.Equal(("none", title, Reader), (d.Decision, d.Read("WorkTitle"), d.Focus));
        Assert.Equal((StandInComputer.Nothing, 0, Nothing), (pc.Uses, pc.Reader.Calls.Count, pc.Holds));
    });

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Question_FitsEveryWindow(string layout) => Desk.Start(d => {
        string path = $"/{new string('s', 120)}/{new string('f', 120)}.md";
        d.Choose(layout);
        d.Click("PrimaryButton");
        Fill(d, path, StandInComputer.Distribution);
        DrawnParts.Fit(d, "ProjectPage", Reader, Sizes);
        d.Click(Reader);
        DrawnParts.Fit(d, "SheetPanel", Yes, Sizes, path);
        Assert.True(d.IsReachable(d.Part<Button>(No)), "Cancel is out of reach.");
        Assert.Equal($"Distribution: Ubuntu\nFile: {path}", d.Facts());
    });

    [Theory]
    [InlineData("Foundry")]
    [InlineData("Daylight")]
    [InlineData("Bench")]
    [InlineData("High contrast")]
    public void Colors_KeepTheReaderReadable(string theme) => Desk.Start(d => {
        if (theme == "High contrast") d.Pc.Turn(true);
        else d.UseColors(theme, "#FF8A3D");
        d.Settle();
        Notes(d).Code = 5;
        d.Click("PrimaryButton");
        Fill(d);
        var pale = new List<string>(d.Pale());
        d.Click(Reader);
        pale.AddRange(d.Pale());
        d.Decide();
        pale.AddRange(d.Pale());
        Assert.Empty(pale);
    });

    // One yes is one read. After it the person goes on as with a file of Windows, and each step is said once.
    [Fact]
    public void Yes_ReadsOneTime() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        Fill(d);
        List<string> said = d.Listen();
        d.Click(Reader);
        Button yes = d.Part<Button>(Yes);
        d.Decide();
        Assert.Equal((Ready, "PortBox", "(hidden)", "none"), (pc.Holds, d.Focus, d.Read("WorkTitle"), d.Decision));
        Assert.Equal(new[] { $"{Title} {Lead}", "Forge reads the file with WSL.", $"The file is ready. Rules.md, {pc.State.Source?.Lines.Length} lines." }, said);
        // The answer to the question is used up, also for a press that comes late.
        yes.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        d.Rest();
        Assert.Equal(new[] { Call }, pc.Reader.Calls);
        Assert.Empty(pc.Files.Steps);
    });

    // The yes counts for what the window showed when it asked.
    [Fact]
    public void Yes_ToAnOldQuestionStartsNothing() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        Fill(d);
        d.Click(Reader);
        pc.Project.SetQuestion("Who can approve a refund?");
        d.Decide();
        Assert.Empty(pc.Reader.Calls);
        string detail = "Approval applies once to the exact file you reviewed. Choose the file again and confirm its path.";
        Assert.Equal(("Review the file again", detail, Nothing), (d.Read("WorkTitle"), d.Read("WorkDetail"), pc.Holds));
    });

    [Theory]
    [InlineData("Cancel")]
    [InlineData("Escape")]
    public void No_KeepsTheFileOfTheReader(string way) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        PrepareWithReader(d);
        d.Click("OpenFileButton");
        object? before = pc.State.Source;
        d.Click(Reader);
        if (way == "Cancel") d.Click(No);
        else d.Hit(d.Part<Button>(No), Key.Escape);
        Assert.Same(before, pc.State.Source);
        Assert.Equal(("none", Reader, 1), (d.Decision, d.Focus, pc.Reader.Calls.Count));
        d.Click("OpenQuestionButton");
        d.AskForReview();
        Assert.Equal(new[] { Call, Again }, pc.Reader.Calls);
    });

    // The same path after an edit is a new choice. Nothing reads it until the person agrees again, and then Forge does not know the file yet.
    [Fact]
    public void Edit_AwayAndBackNeedsANewYes() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        PrepareWithReader(d);
        d.Click("OpenFileButton");
        d.Write("WslPathBox", "/shop/Other.md");
        d.Write("WslPathBox", StandInComputer.Rules);
        d.Click("OpenQuestionButton");
        d.AskForReview();
        Assert.Equal((NoFile, "none", 1), (pc.Holds, d.Decision, pc.Reader.Calls.Count));
        d.Click("OpenFileButton");
        d.Click(Reader);
        d.Decide();
        Assert.Equal(new[] { Call, Call }, pc.Reader.Calls);
    });

    [Fact]
    public void Reader_CanBeStopped() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hold hold = StartAndHold(d);
        string detail = "Forge may start the distribution. It waits up to 30 seconds for the file. Nothing is sent. Choose Stop to cancel.";
        Assert.Equal(("Forge reads the file with WSL", detail, "StopButton"), (d.Read("WorkTitle"), d.Read("WorkDetail"), d.Focus));
        Assert.True(d.Part<TextBox>("WslPathBox").IsReadOnly, "The path can change while the reader runs.");
        List<string> said = d.Listen();
        d.Click("StopButton");
        Assert.True(hold.Cancel.IsCancellationRequested, "The reader goes on after Stop.");
        d.Rest();
        string stopped = "A late result does not count. Choose the file again.";
        Assert.Equal((Nothing, "The step was stopped", stopped, "NextButton"), (pc.Holds, d.Read("WorkTitle"), d.Read("WorkDetail"), d.Focus));
        Assert.Equal(new[] { $"The step was stopped. {stopped}" }, said);
        d.Click(Reader);
        Assert.Equal(($"{Title} {Lead}", 1), (d.Decision, pc.Reader.Calls.Count));
    });

    [Fact]
    public void Reader_GoesOnAfterAChangeOfTheLayout() => Desk.Start(d => {
        using Hold hold = StartAndHold(d);
        d.Choose("Developer");
        d.Resize(Desk.Narrow, Desk.Low);
        Assert.Equal(("Forge reads the file with WSL", false), (d.Read("WorkTitle"), hold.Cancel.IsCancellationRequested));
        hold.Dispose();
        d.Rest();
        Assert.Equal((Ready, 1), (d.Computer.Holds, d.Computer.Reader.Calls.Count));
    });

    [Fact]
    public void Reader_EndsWithTheWindow() => Desk.Start(d => {
        using Hold hold = StartAndHold(d);
        d.Shell.Close();
        Assert.Equal((true, ProjectWork.None), (hold.Cancel.IsCancellationRequested, d.Computer.State.Work));
    });

    [Fact]
    public void StartPage_SaysThatForgeReads() => Desk.Start(d => {
        using Hold hold = StartAndHold(d);
        d.GoTo("HomeResult");
        Assert.Equal("Forge is reading the file.", d.Read("StatusText"));
    });

    // The yes ends the file from before. So a reader that gives none cannot bring it back, and Windows is not asked instead.
    [Theory]
    [InlineData(2, "WSL could not verify this file", "Choose a regular .txt or .md file that you own in this distribution. Use the exact path without links.")]
    [InlineData(3, "The file is in use", "A program can write to it now. Close the file there first. Choose the file again.")]
    [InlineData(4, "The file is too large", "Forge takes at most 32 KiB and cuts nothing off. Choose another file.")]
    [InlineData(5, "The reader in WSL is not ready", NotReady + " Choose the file again.")]
    public void Failure_SaysWhatToDoAndKeepsTheWork(int code, string title, string detail) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        d.Click("OpenFileButton");
        int steps = pc.Files.Steps.Count;
        Notes(d).Code = (byte)code;
        List<string> said = d.Listen();
        d.Click(Reader);
        d.Decide();
        Assert.Equal((title, detail, Reader), (d.Read("WorkTitle"), d.Read("WorkDetail"), d.Focus));
        Assert.Equal(new[] { $"{Title} {Lead}", "Forge reads the file with WSL.", $"{title}. {detail}" }, said);
        Assert.Equal((NoFile, steps, 1), (pc.Holds, pc.Files.Steps.Count, pc.Reader.Calls.Count));
        Assert.True(d.Sees("UseFileButton"), "The way through Windows is gone.");
        Assert.Equal(StandInComputer.Rules, d.Part<TextBox>("WslPathBox").Text);
        d.Click("OpenQuestionButton");
        Assert.Equal(StandInComputer.Question, d.Part<TextBox>("QuestionBox").Text);
    });

    // Windows can still hold an earlier read of the same distribution. Then no reader starts beside it.
    [Fact]
    public void Reader_WaitsForAnEarlierRead() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hang hang = new();
        d.Click("PrimaryButton");
        Fill(d);
        hang.Keep(pc.RulesFile);
        d.Click("UseFileButton");
        d.Wait(() => hang.Here.IsCompleted, "Forge does not read the file.");
        d.Click("StopButton");
        d.Click(Reader);
        d.Decide();
        string detail = "An earlier read has not ended. Forge did not start the reader. It keeps one read for each drive or distribution, and at most 4 in all. Wait a moment. Choose the file again.";
        Assert.Equal(("An earlier read still runs", detail), (d.Read("WorkTitle"), d.Read("WorkDetail")));
        Assert.Empty(pc.Reader.Calls);
    });

    // Before a send the person sees who reads the file again. A file that Windows reads keeps its own words.
    [Theory]
    [InlineData(true, Uses)]
    [InlineData(false, "Forge reads the file again. Windows can start Ubuntu for that.")]
    public void Review_NamesTheReader(bool isReader, string note) => Desk.Start(d => {
        if (isReader) PrepareWithReader(d);
        else d.Prepare();
        d.AskForReview();
        Assert.Equal(isReader, d.Facts().StartsWith("Reader: WSL · Ubuntu\nFile: Rules.md\n", StringComparison.Ordinal));
        Assert.Contains(note, d.DecisionText());
    });

    // A later check that fails ends the permission. The words lead back to the file, and only another yes starts the reader again.
    [Theory]
    [InlineData(2, 2, "WSL could not verify this file", "It must be a regular .txt or .md file that you own in this distribution. The path must be exact and have no links. Nothing was sent.", 0)]
    [InlineData(2, 3, "The file is not the same any more", "Its content or the file itself changed after Forge read it. Nothing was sent.", 0)]
    [InlineData(2, 5, "The reader in WSL is not ready", NotReady + " Nothing was sent.", 0)]
    [InlineData(3, 5, "The reader in WSL is not ready", NotReady + " " + May, 0)]
    [InlineData(5, 3, "The file is not the same any more", "Its content or the file itself changed after Forge read it. " + May, 1)]
    [InlineData(5, 5, "The reader in WSL is not ready", NotReady + " " + May, 1)]
    public void Check_ThatFailsEndsThePermission(int call, int code, string title, string detail, int sends) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        PretendText file = Notes(d);
        file.Started = _ => {
            if (pc.Reader.Calls.Count == call) file.Code = (byte)code;
            return Task.CompletedTask;
        };
        PrepareWithReader(d);
        d.AskForReview();
        if (call > 2) d.Decide();
        Assert.Equal((title, detail + " Choose the file again."), (d.Read("WorkTitle"), d.Read("WorkDetail")));
        Assert.Equal((NoFile, sends, call), (pc.Holds, pc.Llama.Sends, pc.Reader.Calls.Count));
        Assert.Equal("Choose the file", d.NameOf(d.Part<Button>("NextButton")));
        d.Click("NextButton");
        d.Click(Reader);
        Assert.Equal(($"{Title} {Lead}", call), (d.Decision, pc.Reader.Calls.Count));
    });

    // While a later check runs, the window names the reader. Stop ends the permission with it.
    [Theory]
    [InlineData(2, "A late result does not count. Nothing was sent.")]
    [InlineData(3, "A late answer does not count. " + May)]
    public void Stop_DuringACheckEndsThePermission(int call, string detail) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        using Hold hold = new(pc, call);
        PrepareWithReader(d);
        d.Click("ReviewButton");
        if (call > 2) {
            d.Rest();
            d.Click(Yes);
        }
        d.Wait(() => hold.IsHere, "The reader does not start again.");
        Assert.Contains(Uses, d.Read("WorkDetail"));
        d.Click("StopButton");
        d.Rest();
        Assert.True(hold.Cancel.IsCancellationRequested, "The reader goes on after Stop.");
        Assert.Equal(("The step was stopped", detail + " Choose the file again."), (d.Read("WorkTitle"), d.Read("WorkDetail")));
        Assert.Equal((NoFile, 0, call, "Choose the file"), (pc.Holds, pc.Llama.Sends, pc.Reader.Calls.Count, d.NameOf(d.Part<Button>("NextButton"))));
    });

    // The first answer takes five reads and the one with the other profile four more. All of them go the same way, and Windows opens the file for none.
    [Fact]
    public void SecondAnswer_UsesTheSameReader() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        PrepareWithReader(d);
        d.AskForReview();
        d.Decide();
        d.SaveCase();
        d.Click("ReviewOtherButton");
        d.Rest();
        Assert.StartsWith("Reader: WSL · Ubuntu\n", d.Facts());
        d.Decide();
        Assert.Equal((2, true), (pc.Llama.Sends, pc.State.OtherAnswer is not null));
        Assert.Equal(Enumerable.Repeat(Again, 8).Prepend(Call), pc.Reader.Calls);
        Assert.DoesNotContain(pc.Files.Steps, step => step.Contains("Rules.md"));
    });

    // Both answers need the same file by the same way. Its place and its text do not tell the two ways apart, so the words do.
    [Theory]
    [InlineData(false, "Windows read it for the first answer, and WSL read it now. Both answers need the same way.")]
    [InlineData(true, "WSL read it for the first answer, and Windows read it now. Both answers need the same way.")]
    public void SecondAnswer_NeedsTheWayOfTheFirstOne(bool isReaderFirst, string reason) => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        if (isReaderFirst) PrepareWithReader(d);
        else d.Prepare();
        d.AskForReview();
        d.Decide();
        d.SaveCase();
        d.Click("AskAgainButton");
        d.Click("OpenFileButton");
        d.Click(isReaderFirst ? "UseFileButton" : Reader);
        if (isReaderFirst) d.Rest();
        else d.Decide();
        int calls = pc.Reader.Calls.Count, steps = pc.Files.Steps.Count;
        d.Click("ReviewOtherButton");
        d.Rest();
        const string rest = "Nothing was sent. The first answer stays. The second answer needs the same file with the same content as the first one. Choose the same file again.";
        Assert.Equal(("The chosen file does not match the first answer", $"{reason} {rest}"), (d.Read("WorkTitle"), d.Read("WorkDetail")));
        Assert.Equal((calls, steps, 1), (pc.Reader.Calls.Count, pc.Files.Steps.Count, pc.Llama.Sends));
    });

    // A case keeps the place of its file but no permission. Opening it reads only the case, and the file needs a new choice with a new yes.
    [Fact]
    public void Case_GivesNoPermissionForTheReader() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        PrepareWithReader(d);
        d.AskForReview();
        d.Decide();
        d.SaveCase();
        pc.Pick(StandInComputer.Place);
        d.GoTo("CaseResult");
        d.Decide();
        Assert.Equal((Nothing, "none", 5), (pc.Holds, d.Decision, pc.Reader.Calls.Count));
        Assert.False(d.Sees(Reader), "An opened case offers the reader for a file that nobody named.");
        Fill(d);
        d.Click(Reader);
        d.Decide();
        Assert.Equal(new[] { Call, Again, Again, Again, Again, Call }, pc.Reader.Calls);
        Assert.Equal(CaseSourceState.SameContent, pc.State.CaseSource);
    });

    // What the reader in WSL finds for the one file of these tests.
    private static PretendText Notes(Desk d) => d.Computer.Reader[StandInComputer.Distribution, StandInComputer.Rules];

    // Types the file in the fields of WSL, or a whole path in the field of Windows.
    private static void Fill(Desk d, string path = "", string? distribution = null) {
        if (path.Length > 0 && distribution is null) {
            d.Write("WindowsPathBox", path);
            return;
        }
        d.Take("WslOption");
        d.Write("DistributionBox", distribution ?? StandInComputer.Distribution);
        d.Write("WslPathBox", path.Length > 0 ? path : StandInComputer.Rules);
    }

    // From the start page to a question with its server and with a file that the reader read.
    private static void PrepareWithReader(Desk d) {
        d.Click("PrimaryButton");
        Fill(d);
        d.Click(Reader);
        d.Decide();
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
    }

    // The first read, which waits in the reader.
    private static Hold StartAndHold(Desk d) {
        Hold hold = new(d.Computer, 1);
        try {
            d.Click("PrimaryButton");
            Fill(d);
            d.Click(Reader);
            d.Click(Yes);
            d.Wait(() => hold.IsHere, "The reader does not start.");
            return hold;
        } catch {
            hold.Dispose();
            throw;
        }
    }

    // Lets the reader wait at one of its starts until Forge ends it or the test is over, also by a failure.
    private sealed class Hold : IDisposable {
        private readonly TaskCompletionSource _go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _here = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Hold(StandInComputer pc, int call) => pc.Reader[StandInComputer.Distribution, StandInComputer.Rules].Started = cancel => {
            if (pc.Reader.Calls.Count != call) return Task.CompletedTask;
            Cancel = cancel;
            _here.TrySetResult();
            return _go.Task.WaitAsync(cancel);
        };

        public bool IsHere => _here.Task.IsCompleted;

        // What Forge ends the reader with. It is there as soon as the reader is.
        public CancellationToken Cancel { get; private set; }

        public void Dispose() => _go.TrySetResult();
    }
}
