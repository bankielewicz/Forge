using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Forge.WslReader;
using Xunit;

namespace Forge.Core.Tests;

// The rules of the small reader in WSL for its one file. Each doubt ends the read without a text, and most of them before the file is opened.
public class ReaderFileTests {
    private const string Notes = "/home/me/Notes.md", Text = "One\nTwo\n";
    private readonly PretendKernel _linux = new();
    private readonly PretendNode _notes;

    public ReaderFileTests() => _notes = _linux.Add(Notes, Text);

    // From the root folder down to the file, its text, and the same way again.
    [Fact]
    public void File_ComesWithItsTextAndItsIdentity() {
        Assert.Equal(Text, Read());
        string[] way = { "root", "folder home", "folder me", "name Notes.md" };
        Assert.Equal(way.Append("text").Append("read").Append("read").Concat(way), _linux.Steps.Where(step => step is not ("facts" or "path" or "close")));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(32768, true)]
    [InlineData(32769, false)]
    [InlineData(5000000, false)]
    public void File_ComesWholeOrNotAtAll(int length, bool isWhole) {
        // No part of 5000 letters is like another one, so a lost, a doubled or a moved part shows.
        string text = string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + i % 23)));
        _linux.Most = 5000;
        _notes.Bytes = Encoding.ASCII.GetBytes(text);
        Assert.Equal(isWhole ? text : "TooLarge", Read());
        Assert.Equal(isWhole, IsOpened);
    }

    // A link, another mount or an unknown fact at any place of the path. Nothing below it is looked at.
    [Theory]
    [InlineData("/", "mount of the next one", "folder me")]
    [InlineData("/", "unknown", "folder home")]
    [InlineData("/home", "link", "folder me")]
    [InlineData("/home", "mount", "folder me")]
    [InlineData("/home", "unknown", "folder me")]
    [InlineData("/home/me", "link", "name Notes.md")]
    [InlineData("/home/me", "mount", "name Notes.md")]
    [InlineData("/home/me", "unknown", "name Notes.md")]
    [InlineData(Notes, "link", "text")]
    [InlineData(Notes, "mount", "text")]
    [InlineData(Notes, "unknown", "text")]
    public void Path_IsExactAtEachPlace(string path, string fault, string next) {
        PretendNode node = _linux[path];
        if (fault == "link") node.Kind = PretendNode.Link;
        if (fault == "unknown") node.IsUnknown = true;
        if (fault.StartsWith("mount", StringComparison.Ordinal)) node.Mount = 28;
        Assert.Equal("NotVerified", Read());
        Assert.DoesNotContain(next, _linux.Steps);
    }

    [Theory]
    [InlineData(PretendNode.Pipe)]
    [InlineData(PretendNode.Letters)]
    [InlineData(PretendNode.Folder)]
    [InlineData(PretendNode.Blocks)]
    [InlineData(PretendNode.Link)]
    [InlineData(PretendNode.Socket)]
    public void Thing_ThatIsNoPlainFileIsNotOpened(int kind) {
        _notes.Kind = kind;
        Assert.Equal(("NotVerified", false), (Read(), IsOpened));
    }

    [Theory]
    [InlineData(1000, 2)]
    [InlineData(1000, 0)]
    [InlineData(1001, 1)]
    [InlineData(0, 1)]
    public void File_MustBelongToTheUserUnderOneName(int owner, int links) {
        (_notes.Owner, _notes.Links) = ((uint)owner, (uint)links);
        Assert.Equal(("NotVerified", false), (Read(), IsOpened));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1000, false)]
    public void Reader_NeedsLinuxAndAUserThatIsNotRoot(int user, bool isLinux) {
        (_linux.User, _linux.IsSupported, _notes.Owner) = ((uint)user, isLinux, (uint)user);
        Assert.Equal(("NotSupported", 0), (Read(), _linux.Steps.Count));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("Notes.md")]
    [InlineData("home/me/Notes.md")]
    [InlineData("/home/me/")]
    [InlineData("/home//me/Notes.md")]
    [InlineData("/home/./me/Notes.md")]
    [InlineData("/home/me/../me/Notes.md")]
    [InlineData("/home/me/Notes.md/")]
    [InlineData("/home/me/Notes.exe")]
    [InlineData("/home/me/Notes")]
    [InlineData("/home/me/No\ntes.md")]
    [InlineData("/home/me/Notes.md\0")]
    public void Path_ThatIsNotExactIsNotTried(string path) => Assert.Equal(("NotVerified", 0), (Read(path), _linux.Steps.Count));

    [Theory]
    [InlineData("/home/me/Later.md")]
    [InlineData("/home/you/Notes.md")]
    [InlineData("/home/me/notes.md")]
    public void File_ThatIsNotThereGivesNothing(string path) => Assert.Equal(("NotVerified", false), (Read(path), IsOpened));

    [Fact]
    public void File_ThatTheUserMayNotReadGivesNothing() {
        _notes.IsClosed = true;
        Assert.Equal("NotVerified", Read());
        (_notes.IsClosed, _notes.IsBroken) = (false, true);
        Assert.Equal("NotVerified", Read());
    }

    // Something changes between the look at the file and its first byte. No byte is read then.
    [Theory]
    [InlineData("written")]
    [InlineData("owner")]
    [InlineData("another name")]
    [InlineData("unknown")]
    public void File_ThatChangesBeforeTheReadIsNotRead(string change) {
        ChangeBefore("text", 1, change);
        Assert.Equal("NotVerified", Read());
        Assert.DoesNotContain("read", _linux.Steps);
    }

    // The second "root" begins the last look at the whole path.
    [Theory]
    [InlineData("read", 1, "more")]
    [InlineData("read", 2, "more")]
    [InlineData("read", 1, "less")]
    [InlineData("read", 2, "written")]
    [InlineData("read", 2, "changed")]
    [InlineData("read", 2, "owner")]
    [InlineData("read", 2, "links")]
    [InlineData("read", 2, "another name")]
    [InlineData("read", 2, "unknown")]
    [InlineData("root", 2, "written")]
    [InlineData("root", 2, "another name")]
    [InlineData("root", 2, "another file")]
    [InlineData("root", 2, "another folder")]
    [InlineData("root", 2, "link")]
    [InlineData("root", 2, "mount")]
    [InlineData("root", 2, "gone")]
    public void File_ThatChangesLaterGivesNoText(string step, int time, string change) {
        ChangeBefore(step, time, change);
        Assert.Equal(("Changed", true), (Read(), IsOpened));
    }

    [Fact]
    public void File_MustGiveAsManyBytesAsLinuxSays() {
        _notes.Said = 0;
        Assert.Equal("Changed", Read());
    }

    // Forge sends back what it knows of the file. Another file at the same path is not opened.
    [Fact]
    public void KnownFile_IsReadOnlyWhileItIsTheSameOne() {
        FileIdentity known = _notes.Identity;
        Assert.Equal(Text, Read(known: known));
        FileIdentity[] others = { known with { Owner = 1001 }, known with { Mount = 28 }, known with { Device = 2081 }, known with { Number = 4712 } };
        Assert.Equal(new[] { "Changed", "Changed", "Changed", "Changed" }, others.Select(other => Read(known: other)));
        Assert.Equal(1, _linux.Steps.Count(step => step == "text"));
    }

    [Theory]
    [InlineData("another file")]
    [InlineData("another folder")]
    [InlineData("gone")]
    [InlineData("link")]
    [InlineData("owner")]
    [InlineData("mount")]
    [InlineData("links")]
    [InlineData("unknown")]
    [InlineData("closed")]
    public void KnownFile_ThatDoesNotFitAnyMoreHasChanged(string change) {
        FileIdentity known = _notes.Identity;
        Change(change);
        Assert.Equal(("Changed", 0), (Read(known: known), _linux.Steps.Count(step => step == "read")));
    }

    [Fact]
    public void Fault_LeavesNothingOpen() {
        _linux.Before = step => {
            if (step == "read") throw new InvalidOperationException(step);
        };
        Assert.Throws<InvalidOperationException>(() => ExactFile.Read(_linux, new ReadRequest(Notes, null)));
        Assert.Equal(0, _linux.Open);
    }

    [Fact]
    public void Facts_ComeFromTheirPlacesInTheBlock() {
        LinuxFacts? wanted = new LinuxFacts(new FileIdentity(1000, 27, (8UL << 32) + 32, 4711), 0x81A4, 1, 812, (1700000001, 11), (1700000002, 22));
        Assert.Equal(wanted, LinuxFacts.Read(Block(0x13CF, 0x81A4)));
    }

    // Linux marks each fact that it gives. The reader needs all nine.
    [Theory]
    [InlineData(0x1)]
    [InlineData(0x2)]
    [InlineData(0x4)]
    [InlineData(0x8)]
    [InlineData(0x40)]
    [InlineData(0x80)]
    [InlineData(0x100)]
    [InlineData(0x200)]
    [InlineData(0x1000)]
    public void Facts_AreWholeOrUnknown(int missing) {
        Assert.NotNull(LinuxFacts.Read(Block(0x1FFF, 0x81A4)));
        Assert.Null(LinuxFacts.Read(Block(0x1FFF & ~missing, 0x81A4)));
    }

    [Theory]
    [InlineData(0x81A4, false, true)]
    [InlineData(0x41ED, true, false)]
    [InlineData(0xA1FF, false, false)]
    [InlineData(0xC1ED, false, false)]
    [InlineData(0x61B0, false, false)]
    [InlineData(0x21B6, false, false)]
    [InlineData(0x11A4, false, false)]
    public void Facts_TellAFolderAndAPlainFile(int mode, bool isFolder, bool isPlain) {
        LinuxFacts? facts = LinuxFacts.Read(Block(0x13CF, mode));
        Assert.Equal((mode, isFolder, isPlain), (facts?.Mode ?? 0, facts is { IsFolder: true }, facts is { IsPlain: true }));
    }

    [Fact]
    public void Program_GivesOneAnswerForOneRequest() {
        using MemoryStream output = new();
        Assert.Equal(0, Program.Run(new MemoryStream(Messages.Write(new ReadRequest(Notes, null))), output, _linux));
        ReadAnswer? answer = Messages.ToAnswer(output.ToArray());
        Assert.NotNull(answer);
        Assert.Equal(Text, Encoding.UTF8.GetString(answer.Bytes));
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("no request")]
    [InlineData("two requests")]
    [InlineData("a fault")]
    public void Program_SaysNothingAfterAFault(string fault) {
        if (fault == "a fault") _linux.Before = _ => throw new InvalidOperationException(fault);
        byte[] request = Messages.Write(new ReadRequest(Notes, null));
        byte[] input = fault switch {
            "nothing" => [],
            "no request" => new byte[60],
            "two requests" => [.. request, .. request],
            _ => request
        };
        using MemoryStream output = new();
        Assert.Equal(1, Program.Run(new MemoryStream(input), output, _linux));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Program_EndsAlsoWhenLinuxHangs() {
        ManualResetEventSlim go = new();
        try {
            Assert.Equal(7, Program.RunInTime(() => 7, TimeSpan.FromMinutes(1)));
            Assert.Equal(1, Program.RunInTime(() => {
                go.Wait();
                return 0;
            }, TimeSpan.FromMilliseconds(50)));
        } finally {
            go.Set();
        }
    }

    // The numbers in the calls are the ones of Linux on x64. Each other system is refused before the first call, and so is another Linux.
    [Theory]
    [InlineData(true, Architecture.X64, true)]
    [InlineData(true, Architecture.Arm64, false)]
    [InlineData(true, Architecture.X86, false)]
    [InlineData(true, Architecture.Arm, false)]
    [InlineData(false, Architecture.X64, false)]
    [InlineData(false, Architecture.Arm64, false)]
    public void Reader_KnowsOnlyLinuxOnX64(bool isLinux, Architecture architecture, bool isSupported) =>
        Assert.Equal(isSupported, LinuxKernel.IsSupportedOn(isLinux, architecture));

    [Fact]
    public void Reader_DoesNothingOutsideOfLinux() {
        LinuxKernel here = new();
        Assert.Equal(OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64, here.IsSupported);
        if (!here.IsSupported) Assert.Equal(ReadCode.NotSupported, ExactFile.Read(here, new ReadRequest(Notes, null)).Code);
    }

    private bool IsOpened => _linux.Steps.Contains("text");

    // The text, or the name of the reason. However a read ends, it closes all that it opened and gives no other numbers than the ones of the file.
    private string Read(string path = Notes, FileIdentity? known = null) {
        ReadAnswer answer = ExactFile.Read(_linux, new ReadRequest(path, known));
        Assert.Equal(0, _linux.Open);
        if (answer.Code != ReadCode.Read) {
            Assert.Equal((default(FileIdentity), 0), (answer.File, answer.Bytes.Length));
            return answer.Code.ToString();
        }
        Assert.Equal(_linux[path].Identity, answer.File);
        return Encoding.UTF8.GetString(answer.Bytes);
    }

    private void ChangeBefore(string step, int time, string change) {
        int seen = 0;
        _linux.Before = now => {
            if (now == step && ++seen == time) Change(change);
        };
    }

    private void Change(string what) {
        PretendNode folder = _linux["/home/me"];
        switch (what) {
            case "more": _notes.Bytes = Encoding.UTF8.GetBytes(Text + "Three\n"); break;
            case "less": _notes.Bytes = Encoding.UTF8.GetBytes("One\n"); break;
            case "written": _notes.Written++; break;
            case "changed": _notes.Changed++; break;
            case "owner": _notes.Owner = 1001; break;
            case "links": _notes.Links = 2; break;
            case "link": _notes.Kind = PretendNode.Link; break;
            case "mount": _notes.Mount = 28; break;
            case "unknown": _notes.IsUnknown = true; break;
            case "closed": _notes.IsClosed = true; break;
            case "gone": folder.Names.Remove("Notes.md"); break;
            case "another file": folder.Names["Notes.md"] = _linux.New(PretendNode.Plain, Text); break;
            case "another name":
                folder.Names.Remove("Notes.md");
                folder.Names["Old.md"] = _notes;
                break;
            case "another folder":
                _linux["/home"].Names.Remove("me");
                _linux.Add(Notes, Text);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(what));
        }
    }

    // The block of 256 bytes as Linux fills it. The places that the reader does not use hold other numbers.
    private static byte[] Block(int mask, int mode) {
        byte[] block = new byte[256];
        Array.Fill(block, (byte)0xEE);
        void Small(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(at), value);
        void Large(int at, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(at), value);
        Small(0, (uint)mask);
        Small(16, 1);
        Small(20, 1000);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(28), (ushort)mode);
        Large(32, 4711);
        Large(40, 812);
        Large(96, 1700000001);
        Small(104, 11);
        Large(112, 1700000002);
        Small(120, 22);
        Small(136, 8);
        Small(140, 32);
        Large(144, 27);
        return block;
    }
}
