using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// Windows can open a file of WSL and still not say who owns it. The person can then let the small reader of Forge in WSL read this one file.
// It starts only after a yes, and each later check of the file goes the same way. These tests came before the product had that reader.
// So they look its steps up when they run. Without them a person has only the way through Windows, and the tests take that one.
public class WslReadTests {
    private const string Linux = "/shop/Notes.md", Local = @"\\wsl.localhost\Ubuntu\shop\Notes.md", Dollar = @"\\WSL$\Ubuntu\shop\Notes.md";
    private const string Windows = @"C:\Shop\Notes.md", Question = "What is second?", Call = "Ubuntu /shop/Notes.md", Again = Call + " again";
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private static readonly FileReference WslNotes = ProjectFiles.Source("Ubuntu", Linux), WindowsNotes = ProjectFiles.Source(Windows);
    private readonly PretendFiles _windows = new();
    private readonly PretendReader _reader = new();
    private readonly PretendLlama _llama = new() { Reply = PretendLlama.Cited("Two.", 2, 2) };
    private readonly ProjectSession _session;

    public WslReadTests() {
        const string text = "One\nTwo\nThree\n";
        _windows.Add(WslNotes, text);
        _windows.Add(WindowsNotes, text);
        _reader.Put("Ubuntu", Linux, text);
        _session = new ProjectSession(_reader.With(_windows), new ModelServer(_llama.Connect, Long, Long), Long);
    }

    [Theory]
    [InlineData("Ubuntu", Linux)]
    [InlineData(null, Local)]
    [InlineData(null, Dollar)]
    public async Task File_ThatWindowsCannotVerifyIsReadInWslAfterAYes(string? distribution, string path) {
        HideOwner();
        Assert.Equal(ProjectProblem.FileNotVerified, await ReadWithWindows(distribution, path));
        Assert.Equal(("no file", 0), (Chosen, _reader.Calls.Count));
        ProjectProblem? problem = await ReadWithWsl(distribution, path);
        Assert.Equal("Notes.md of Ubuntu, 3 lines", Chosen);
        Assert.Null(problem);
        Assert.Equal(new[] { Call }, _reader.Calls);
    }

    // The choice, the review, two checks before the question goes out and one after the reply. Windows opens nothing for any of them.
    [Fact]
    public async Task File_ReadInWslIsCheckedThereAtEachLaterStep() {
        HideOwner();
        await ReadWithWsl("Ubuntu", Linux);
        int steps = _windows.Steps.Count;
        Assert.Equal("Two.", await Answer());
        Assert.Equal(new[] { Call, Again, Again, Again, Again }, _reader.Calls);
        Assert.Equal((steps, 1), (_windows.Steps.Count, _llama.Sends));
    }

    [Fact]
    public async Task WindowsFile_NeedsNoReader() {
        Assert.Null(await ReadWithWindows(null, Windows));
        Assert.Equal("Two.", await Answer());
        Assert.Equal(("Notes.md of Windows, 3 lines", 5, 0), (Chosen, Reads(WindowsNotes), _reader.Calls.Count));
    }

    [Theory]
    [InlineData("Ubuntu", Linux)]
    [InlineData(null, Local)]
    [InlineData(null, Dollar)]
    public async Task WslFile_ThatWindowsVerifiesStaysWithWindows(string? distribution, string path) {
        Assert.Null(await ReadWithWindows(distribution, path));
        Assert.Equal("Two.", await Answer());
        Assert.Equal(("Notes.md of Ubuntu, 3 lines", 5, 0), (Chosen, Reads(WslNotes), _reader.Calls.Count));
    }

    // The person asks for the reader and then says no. The file from before and the question stay, and the work goes on with them.
    [Theory]
    [InlineData("Ubuntu", Linux)]
    [InlineData(null, Local)]
    [InlineData(null, Dollar)]
    public async Task Reader_StartsNothingWithoutAYes(string? distribution, string path) {
        Assert.Null(await ReadWithWindows(null, Windows));
        _session.SetQuestion(Question);
        SourceSnapshot? before = _session.State.Source;
        int steps = _windows.Steps.Count;
        Assert.Null(AskForReader(distribution, path));
        Assert.Same(before, _session.State.Source);
        Assert.Equal((Question, steps, 0, ProjectWork.None), (_session.State.Question, _windows.Steps.Count, _reader.Calls.Count, _session.State.Work));
        Assert.Equal("Two.", await Answer());
        Assert.Equal(("Notes.md of Windows, 3 lines", 0), (Chosen, _reader.Calls.Count));
    }

    private static bool HasReader => typeof(ProjectSession).GetMethod("ReviewWslRead") is not null;

    private string Chosen => _session.State.Source is { } file ? $"{file.Name} of {file.Reference.Distribution ?? "Windows"}, {file.Lines.Length} lines" : "no file";

    private Task<ProjectProblem?> ReadWithWindows(string? distribution, string path) =>
        distribution is null ? _session.ChooseFileAsync(path) : _session.ChooseWslFileAsync(distribution, path);

    // The session names the one file that the reader would read. That is all that happens before the yes.
    private ProjectProblem? AskForReader(string? distribution, string path) {
        if (!HasReader) return null;
        dynamic session = _session;
        return session.ReviewWslRead(distribution, path);
    }

    private async Task<ProjectProblem?> ReadWithWsl(string? distribution, string path) {
        if (!HasReader) return await ReadWithWindows(distribution, path);
        Assert.Null(AskForReader(distribution, path));
        dynamic session = _session;
        return await session.ReadWithWslAsync(session.State.ToRead);
    }

    // The way from a chosen file to the answer. A step that is refused leaves no answer.
    private async Task<string> Answer() {
        _session.SetQuestion(Question);
        await _session.CheckServerAsync();
        await _session.ReviewAsync();
        await _session.SendAsync(_session.State.ToSend);
        return _session.State.Answer?.Text ?? "no answer";
    }

    // Windows opens the file of WSL, but it names no owner.
    private void HideOwner() {
        PretendFile file = _windows[WslNotes.OpenPath];
        file.Facts = file.Facts with { Owner = "" };
    }

    private int Reads(FileReference file) => _windows.Steps.Count(step => step == "read " + file.OpenPath);
}
