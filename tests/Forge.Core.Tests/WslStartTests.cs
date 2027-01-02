using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Forge.Core.ReaderMessages;
using Xunit;

namespace Forge.Core.Tests;

// How Forge starts its small reader in WSL, and what it takes from it. These tests look at the start and play the program. Nothing starts.
public class WslStartTests {
    private static readonly FileReference Notes = ProjectFiles.Source("Ubuntu", "/shop/Notes.md");
    private static readonly FileIdentity Identity = new(1000, 27, 2080, 4711);

    [Theory]
    [InlineData("Ubuntu", @"C:\Forge", "/mnt/c/Forge/Forge.WslReader.dll")]
    [InlineData("Ubuntu-24.04", @"D:\My apps\Forge (1)\", "/mnt/d/My apps/Forge (1)/Forge.WslReader.dll")]
    public void Start_NamesTheDistributionAndTheReaderAndNoShell(string distribution, string folder, string reader) {
        ProcessStartInfo start = WslFiles.StartOf(distribution, folder);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "wsl.exe"), start.FileName);
        Assert.Equal(new[] { "--distribution", distribution, "--cd", "/", "--exec", "/usr/bin/dotnet", "exec", reader }, start.ArgumentList);
        Assert.Equal(("", "", false, true), (start.Arguments, start.Verb, start.UseShellExecute, start.CreateNoWindow));
        Assert.Equal((true, true, true), (start.RedirectStandardInput, start.RedirectStandardOutput, start.RedirectStandardError));
        Assert.Equal(Environment.SystemDirectory, start.WorkingDirectory);
    }

    // The program gets two names that Windows needs, and nothing of what Forge itself has around it.
    [Fact]
    public void Start_GivesNothingOfTheEnvironment() {
        ProcessStartInfo start = WslFiles.StartOf("Ubuntu", @"C:\Forge");
        // Only the number first, so that a failure writes no name from this computer.
        Assert.Equal(2, start.Environment.Count);
        Assert.Equal(new[] { "PATH", "SystemRoot" }, start.Environment.Keys.OrderBy(name => name, StringComparer.Ordinal));
        Assert.Equal(Environment.SystemDirectory, start.Environment["PATH"]);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.Windows), start.Environment["SystemRoot"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-d")]
    [InlineData("--exec")]
    public void Start_TakesNoOptionForAName(string? distribution) =>
        Assert.Equal(ProjectProblem.DistributionNotNamed, Assert.Throws<ProjectRefusal>(() => WslFiles.StartOf(distribution, @"C:\Forge")).Problem);

    // WSL shows only the drives of Windows at its usual place.
    [Theory]
    [InlineData("")]
    [InlineData("Forge")]
    [InlineData(@"C:Forge")]
    [InlineData(@"\Forge")]
    [InlineData(@"\\server\share\Forge")]
    [InlineData(@"\\?\C:\Forge")]
    [InlineData(@"\\wsl.localhost\Ubuntu\Forge")]
    public void Start_NeedsTheReaderOnADrive(string folder) =>
        Assert.Equal(ProjectProblem.WslReaderNotReady, Assert.Throws<ProjectRefusal>(() => WslFiles.StartOf("Ubuntu", folder)).Problem);

    // The distribution runs these files from the folder of Forge. So each build must put them there.
    [Fact]
    public void Reader_LiesBesideForge() {
        string reader = Path.Combine(Path.GetDirectoryName(typeof(ProjectSession).Assembly.Location) ?? "", "Forge.WslReader");
        Assert.Equal((true, true, false), (File.Exists(reader + ".dll"), File.Exists(reader + ".deps.json"), File.Exists(reader + ".exe")));
        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(reader + ".runtimeconfig.json"));
        JsonElement options = settings.RootElement.GetProperty("runtimeOptions"), framework = options.GetProperty("framework"), more = options.GetProperty("configProperties");
        Assert.Equal("net10.0", options.GetProperty("tfm").GetString());
        Assert.Equal("Microsoft.NETCore.App", framework.GetProperty("name").GetString());
        Assert.StartsWith("10.0.", framework.GetProperty("version").GetString(), StringComparison.Ordinal);
        Assert.False(more.GetProperty("System.StartupHookProvider.IsSupported").GetBoolean());
        Assert.True(more.GetProperty("System.Globalization.Invariant").GetBoolean());
    }

    // The path of the file goes only into the message. Nothing that a list of programs shows has it.
    [Fact]
    public async Task Path_GoesOnlyIntoTheMessage() {
        ProcessStartInfo? start = null;
        byte[] message = [];
        WslFiles wsl = new((seen, request, _) => {
            (start, message) = (seen, request);
            return Task.FromResult(Messages.Write(new ReadAnswer(ReadCode.Read, Identity, Encoding.UTF8.GetBytes("One"))));
        });
        SourceSnapshot file = await wsl.ReadAsync(Notes, Identity, CancellationToken.None);
        Assert.Equal((true, "One"), (file.IsFromWslReader, string.Join("|", file.Lines)));
        ReadRequest? asked = Messages.ToRequest(message);
        Assert.Equal("/shop/Notes.md", asked?.Path);
        Assert.Equal(Identity, asked?.Known);
        Assert.NotNull(start);
        Assert.DoesNotContain("Notes", string.Join(" ", start.ArgumentList.Concat(start.Environment.Values).Append(start.FileName)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2, false, ProjectProblem.WslFileNotVerified)]
    [InlineData(2, true, ProjectProblem.WslFileNotVerified)]
    [InlineData(3, false, ProjectProblem.FileInUse)]
    [InlineData(3, true, ProjectProblem.SourceChanged)]
    [InlineData(4, false, ProjectProblem.FileTooLarge)]
    [InlineData(5, false, ProjectProblem.WslReaderNotReady)]
    public async Task Reason_OfTheReaderHasItsProblem(int code, bool isKnown, ProjectProblem problem) {
        byte[] answer = Messages.Write(new ReadAnswer((ReadCode)code, default, []));
        Assert.Equal(problem, await ProblemOf(() => Task.FromResult(answer), isKnown ? Identity : null));
    }

    // What WSL itself writes, for example that it has no such distribution, is no answer of the reader.
    [Theory]
    [InlineData("nothing")]
    [InlineData("words")]
    [InlineData("cut")]
    [InlineData("more")]
    [InlineData("a request")]
    public async Task Answer_ThatIsNotWholeIsNoFile(string fault) {
        byte[] whole = Messages.Write(new ReadAnswer(ReadCode.Read, Identity, Encoding.UTF8.GetBytes("One")));
        Assert.NotEmpty(whole);
        byte[] answer = fault switch {
            "nothing" => [],
            "words" => Encoding.Unicode.GetBytes("There is no distribution with the supplied name."),
            "cut" => whole[..^1],
            "more" => [.. whole, 10],
            _ => Messages.Write(new ReadRequest("/shop/Notes.md", Identity))
        };
        Assert.Equal(ProjectProblem.WslReaderNotReady, await ProblemOf(() => Task.FromResult(answer)));
    }

    // Windows has no such program, a pipe breaks, or something ends the read that nobody asked for. None of these texts goes on.
    [Fact]
    public async Task Fault_OfTheStartIsOneProblem() {
        foreach (Exception fault in new Exception[] { new Win32Exception(2), new IOException("secret"), new InvalidOperationException("secret"), new OperationCanceledException() }) {
            Assert.Equal(ProjectProblem.WslReaderNotReady, await ProblemOf(() => Task.FromException<byte[]>(fault)));
            Assert.Equal(ProjectProblem.WslReaderNotReady, await ProblemOf(() => throw fault));
        }
    }

    [Fact]
    public async Task Stop_IsNoProblemOfTheReader() {
        using CancellationTokenSource stop = new();
        stop.Cancel();
        WslFiles wsl = new((_, _, cancel) => Task.FromCanceled<byte[]>(cancel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wsl.ReadAsync(Notes, null, stop.Token));
    }

    [Fact]
    public async Task Program_GetsTheMessageAndGivesItsAnswer() {
        MemoryStream input = new();
        PretendProgram program = new([1, 2, 3], new byte[500]) { Input = input };
        Task<byte[]> run = WslProgram.RunAsync(() => program, [7, 8], CancellationToken.None);
        Assert.False(run.IsCompleted);
        program.End(0);
        Assert.Equal("010203", Convert.ToHexString(await run));
        Assert.Equal(("0708", false), (Convert.ToHexString(input.ToArray()), input.CanWrite));
        Assert.Equal((0, true), (program.Kills, program.IsDisposed));
    }

    // An answer, and what WSL says beside it, have a limit. Over it Forge ends the program and does not read on.
    [Theory]
    [InlineData(32805, 65536, true)]
    [InlineData(32806, 0, false)]
    [InlineData(3, 65537, false)]
    public async Task Program_MayNotSayTooMuch(int answer, int errors, bool isTaken) {
        PretendProgram program = new(new byte[answer], new byte[errors]);
        if (isTaken) program.End(0);
        Task<byte[]> run = WslProgram.RunAsync(() => program, [7], CancellationToken.None);
        if (isTaken) Assert.Equal(answer, (await run).Length);
        else Assert.Equal(ProjectProblem.WslReaderNotReady, await RefusalOf(run));
        Assert.Equal((isTaken ? 0 : 1, true), (program.Kills, program.IsDisposed));
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("input")]
    [InlineData("output")]
    public async Task Program_MustEndWell(string fault) {
        MemoryStream input = new();
        if (fault == "input") input.Dispose();
        PretendProgram program = new([1, 2, 3], isBroken: fault == "output") { Input = input };
        program.End(fault == "exit" ? 1 : 0);
        Assert.Equal(ProjectProblem.WslReaderNotReady, await RefusalOf(WslProgram.RunAsync(() => program, [7], CancellationToken.None)));
        Assert.True(program.IsDisposed);
    }

    // Forge ends only the program that it started, and it waits for its real end. An error of the kill changes nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_EndsTheProgramAndWaitsForIt(bool isRefused) {
        PretendProgram program = new([1, 2, 3]) {
            Killed = () => {
                if (isRefused) throw new Win32Exception(5);
            }
        };
        using CancellationTokenSource stop = new();
        Task<byte[]> run = WslProgram.RunAsync(() => program, [7], stop.Token);
        Assert.Equal((0, false), (program.Kills, run.IsCompleted));
        stop.Cancel();
        Assert.Equal((1, false, false), (program.Kills, run.IsCompleted, program.IsDisposed));
        program.End(0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal((1, true), (program.Kills, program.IsDisposed));
    }

    [Fact]
    public async Task Stop_BeforeTheStartStartsNothing() {
        int starts = 0;
        using CancellationTokenSource stop = new();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WslProgram.RunAsync(() => {
            starts++;
            return new PretendProgram([]);
        }, [7], stop.Token));
        Assert.Equal(0, starts);
    }

    private static async Task<ProjectProblem> RefusalOf(Task run) => (await Assert.ThrowsAsync<ProjectRefusal>(() => run)).Problem;

    private static Task<ProjectProblem> ProblemOf(Func<Task<byte[]>> run, FileIdentity? known = null) => RefusalOf(new WslFiles((_, _, _) => run()).ReadAsync(Notes, known, CancellationToken.None));
}
