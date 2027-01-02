using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Forge.WslReader;
using Xunit;
using Ours = Forge.Core.ReaderMessages;

namespace Forge.Core.Tests;

// Forge and its reader for WSL each have the two messages for themselves, and what one of them writes, the other one must read. The names with
// "Ours" are those of Forge. The names without it are those of the reader.
public class ReaderWireTests {
    private static readonly FileReference Notes = ProjectFiles.Source("Ubuntu", "/shop/Notes.md");
    private static readonly FileIdentity Identity = new(1000, 27, 2080, 4711);
    private static readonly Ours.FileIdentity Known = new(1000, 27, 2080, 4711);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_GoesFromTheReaderToForge(bool isKnown) {
        byte[] sent = [];
        WslFiles wsl = new((_, message, _) => {
            sent = message;
            return Task.FromResult(Messages.Write(new ReadAnswer(ReadCode.Read, Identity, Encoding.UTF8.GetBytes("One\nTwo\n"))));
        });
        SourceSnapshot file = await wsl.ReadAsync(Notes, isKnown ? Known : null, CancellationToken.None);
        Assert.Equal((true, "One|Two"), (file.IsFromWslReader, string.Join("|", file.Lines)));
        Assert.Equal(Known, file.InWsl);
        ReadRequest? asked = Messages.ToRequest(sent);
        Assert.Equal("/shop/Notes.md", asked?.Path);
        Assert.Equal(isKnown ? Identity : (FileIdentity?)null, asked?.Known);
    }

    [Theory]
    [InlineData(nameof(ReadCode.NotVerified), false, ProjectProblem.WslFileNotVerified)]
    [InlineData(nameof(ReadCode.Changed), false, ProjectProblem.FileInUse)]
    [InlineData(nameof(ReadCode.Changed), true, ProjectProblem.SourceChanged)]
    [InlineData(nameof(ReadCode.TooLarge), false, ProjectProblem.FileTooLarge)]
    [InlineData(nameof(ReadCode.NotSupported), false, ProjectProblem.WslReaderNotReady)]
    public async Task Reason_GoesFromTheReaderToForge(string reason, bool isKnown, ProjectProblem problem) {
        byte[] answer = Messages.Write(new ReadAnswer(Enum.Parse<ReadCode>(reason), default, []));
        Assert.Equal(reason, Ours.Messages.ToAnswer(answer)?.Code.ToString());
        WslFiles wsl = new((_, _, _) => Task.FromResult(answer));
        ProjectRefusal refusal = await Assert.ThrowsAsync<ProjectRefusal>(() => wsl.ReadAsync(Notes, isKnown ? Known : null, CancellationToken.None));
        Assert.Equal(problem, refusal.Problem);
    }

    [Fact]
    public void Limits_AreTheSameOnBothSides() {
        Assert.Equal(Enum.GetValues<ReadCode>().Select(one => $"{one} {(byte)one}"), Enum.GetValues<Ours.ReadCode>().Select(one => $"{one} {(byte)one}"));
        Assert.Equal((Messages.Head, Messages.MostPath, Messages.MostText), (Ours.Messages.Head, Ours.Messages.MostPath, Ours.Messages.MostText));
        Assert.Equal((Messages.MostRequest, Messages.MostAnswer), (Ours.Messages.MostRequest, Ours.Messages.MostAnswer));
    }

    // Forge needs nothing from the file of the reader, and its own copy of the identity gives no numbers as text either.
    [Fact]
    public void Forge_HasItsOwnMessages() {
        Assert.DoesNotContain("Forge.WslReader", typeof(ProjectSession).Assembly.GetReferencedAssemblies().Select(one => one.Name ?? ""));
        Assert.Equal(nameof(Ours.FileIdentity), Known.ToString());
    }
}
