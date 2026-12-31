using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// Which file a project takes, and the reason for each one that it does not take. All files belong to the test.
// All sessions of the program share the limit of one read for each drive. So the test classes with real files on this drive take turns.
[Collection("Real files of one drive")]
public sealed class FileRouteTests : IDisposable {
    private readonly OwnFolder _folder = new();
    private readonly PretendLlama _llama = new();
    private readonly ProjectRoute _route;

    public FileRouteTests() {
        _folder.Write("Good.md", "One line.\n");
        _route = new ProjectRoute(_llama.Connect);
    }

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData("a name alone", "PathNotFull")]
    [InlineData("a drive without a folder", "PathNotFull")]
    [InlineData("a step up", "PathNotExact")]
    [InlineData("a dot", "PathNotExact")]
    [InlineData("two separators", "PathNotExact")]
    [InlineData("a space at the end", "PathNotExact")]
    [InlineData("a wildcard", "PathNotExact")]
    [InlineData("a stream", "PathNotExact")]
    [InlineData("a device name", "PathNotExact")]
    [InlineData("a device path", "PathNotLocal")]
    [InlineData("a raw path", "PathNotLocal")]
    [InlineData("a share", "PathNotLocal")]
    [InlineData("another type", "FileTypeNotAllowed")]
    [InlineData("nothing there", "FileNotFound")]
    [InlineData("no folder there", "FileNotFound")]
    [InlineData("a folder", "NotAPlainFile")]
    [InlineData("a second name", "FileHasOtherNames")]
    [InlineData("in use", "FileInUse")]
    [InlineData("empty", "FileEmpty")]
    [InlineData("one byte too many", "FileTooLarge")]
    [InlineData("one line too many", "TooManyLines")]
    [InlineData("another encoding", "NotUtf8")]
    [InlineData("two bytes for each letter", "NotUtf8")]
    [InlineData("a zero", "NotText")]
    public async Task Choose_NamesWhyAFileIsNotTakenAndKeepsTheOneBefore(string kind, string wanted) {
        await _route.Choose(_folder["Good.md"]);
        (string path, IDisposable? held) = Make(kind);
        string bad = await _route.Choose(path);
        held?.Dispose();
        Assert.Equal((wanted, "Good.md, 1 lines", 0), (bad, _route.File, _llama.Asked.Count));
    }

    [Theory]
    [InlineData("exactly 32 KiB", 1)]
    [InlineData("exactly 400 lines", 400)]
    [InlineData("no last line end", 2)]
    [InlineData("line ends of Windows", 2)]
    [InlineData("a mark at the start", 1)]
    [InlineData("capital letters", 1)]
    [InlineData("a plain text file", 1)]
    [InlineData("a letter outside ASCII", 1)]
    public async Task Choose_TakesASmallTextFileAsItIs(string kind, int lines) {
        string path = Allowed(kind);
        byte[] before = File.ReadAllBytes(path);
        DateTime written = File.GetLastWriteTimeUtc(path);
        string took = await _route.Choose(path);
        Assert.Equal(("done", $"{Path.GetFileName(path)}, {lines} lines"), (took, _route.File));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Theory]
    [InlineData("Ubuntu", "notes.md", "PathNotFull")]
    [InlineData("Ubuntu", "/home/me/../notes.md", "PathNotExact")]
    [InlineData("Ubuntu", "/home//notes.md", "PathNotExact")]
    [InlineData("Ubuntu", "/home/me/a:b.md", "PathNotExact")]
    [InlineData("Ubuntu", "/home/me/a\\b.md", "PathNotExact")]
    [InlineData("Ubuntu", "/home/me/notes.sh", "FileTypeNotAllowed")]
    [InlineData("", "/home/me/notes.md", "DistributionNotNamed")]
    [InlineData("..", "/home/me/notes.md", "DistributionNotNamed")]
    [InlineData("a\\b", "/home/me/notes.md", "DistributionNotNamed")]
    public async Task ChooseWsl_RefusesAPathThatIsNotExactBeforeItLooks(string distribution, string path, string wanted) {
        await _route.Choose(_folder["Good.md"]);
        Assert.Equal((wanted, "Good.md, 1 lines"), (await _route.ChooseWsl(distribution, path), _route.File));
    }

    private (string Path, IDisposable? Held) Make(string kind) {
        string folder = _folder.Path, good = _folder["Good.md"];
        switch (kind) {
            case "a name alone": return ("Good.md", null);
            case "a drive without a folder": return (folder[..2] + "Good.md", null);
            case "a step up": return (Path.Combine(folder, "..", Path.GetFileName(folder), "Good.md"), null);
            case "a dot": return (folder + "\\.\\Good.md", null);
            case "two separators": return (folder + "\\\\Good.md", null);
            case "a space at the end": return (good + " ", null);
            case "a wildcard": return (folder + "\\Goo?.md", null);
            case "a stream": return (good + ":more.md", null);
            case "a device name": return (folder + "\\NUL.md", null);
            case "a device path": return ("\\\\.\\" + good, null);
            case "a raw path": return ("\\\\?\\" + good, null);
            case "a share": return ("\\\\127.0.0.1\\c$\\Good.md", null);
            case "another type": return (_folder.Write("Good.html", "One line.\n"), null);
            case "nothing there": return (_folder["Nothing.md"], null);
            case "no folder there": return (folder + "\\Nothing\\Good.md", null);
            case "a folder": return (Directory.CreateDirectory(_folder["Folder.md"]).FullName, null);
            case "a second name":
                string other = _folder["Other.md"];
                Assert.True(CreateHardLinkW(other, _folder.Write("First.md", "One line.\n"), IntPtr.Zero));
                return (other, null);
            case "in use": return (_folder.Write("Open.md", "One line.\n"), new FileStream(_folder["Open.md"], FileMode.Open, FileAccess.Write, FileShare.ReadWrite));
            case "empty": return (_folder.Write("Empty.md", ""), null);
            case "one byte too many": return (_folder.Write("Large.md", new string('x', 32 * 1024 + 1)), null);
            case "one line too many": return (_folder.Write("Long.md", string.Concat(Enumerable.Repeat("x\n", 401))), null);
            case "another encoding": return (Bytes("Latin.md", 0x63, 0x61, 0x66, 0xE9), null);
            case "two bytes for each letter": return (Bytes("Wide.md", 0xFF, 0xFE, 0x41, 0x00), null);
            case "a zero": return (Bytes("Zero.md", 0x41, 0x00, 0x42), null);
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    private string Allowed(string kind) => kind switch {
        "exactly 32 KiB" => _folder.Write("Large.md", new string('x', 32 * 1024)),
        "exactly 400 lines" => _folder.Write("Long.md", string.Concat(Enumerable.Repeat("x\n", 400))),
        "no last line end" => _folder.Write("Two.md", "One\nTwo"),
        "line ends of Windows" => _folder.Write("Two.md", "One\r\nTwo\r\n"),
        "a mark at the start" => Bytes("Mark.md", 0xEF, 0xBB, 0xBF, 0x41),
        "capital letters" => _folder.Write("README.MD", "One\n"),
        "a plain text file" => _folder.Write("Notes.txt", "One\n"),
        "a letter outside ASCII" => _folder.Write("Pr" + (char)0xFC + "fung.md", "One " + (char)0xFC + "\n"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private string Bytes(string name, params byte[] bytes) {
        File.WriteAllBytes(_folder[name], bytes);
        return _folder[name];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newName, string existingName, IntPtr security);
}
