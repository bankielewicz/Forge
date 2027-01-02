using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Forge.Core.Tests;

// The real calls to Windows, with files of the test only.
public sealed class NativeFilesTests : IDisposable {
    private readonly OwnFolder _folder = new();
    private readonly ProjectFiles _files = new(new NativeFiles());

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void ReadSource_RefusesAFolderThatIsALink() {
        Directory.CreateDirectory(_folder["Real"]);
        File.WriteAllText(_folder["Real\\Good.md"], "One\n");
        MakeJunction(_folder["Door"], _folder["Real"]);
        try {
            Assert.Equal("One\n", File.ReadAllText(_folder["Door\\Good.md"]));
            Assert.Equal(ProjectProblem.FolderIsLink, Refused(() => _files.ReadSource(Source(_folder["Door\\Good.md"]))));
            Assert.Equal("One", Assert.Single(_files.ReadSource(Source(_folder["Real\\Good.md"])).Lines));
            Assert.Equal(ProjectProblem.FolderIsLink, Refused(() => _files.SaveCase(Case(_folder["Door\\a.forgecase"]), "{ }")));
            Assert.Equal(new[] { "Good.md" }, Array.ConvertAll(Directory.GetFiles(_folder["Real"]), file => Path.GetFileName(file)));
        } finally {
            // Only the link itself. .NET can report an error for a link of this kind when it deletes the folder around it.
            Directory.Delete(_folder["Door"]);
        }
        Assert.Equal((false, "One\n"), (Directory.Exists(_folder["Door"]), File.ReadAllText(_folder["Real\\Good.md"])));
    }

    [Fact]
    public void ReadSource_KeepsTheNameOnTheDiskAndLetsTheFileGo() {
        string path = _folder.Write("Returns.md", "One\n");
        FileReference kept = _files.ReadSource(Source(path.Replace("Returns.md", "RETURNS.MD"))).Reference;
        Assert.Equal((_folder.Path, "Returns.md"), (kept.Folder, kept.Name));
        File.Move(path, _folder["Moved.md"]);
        Assert.Equal(ProjectProblem.FileNotFound, Refused(() => _files.ReadSource(kept)));
    }

    [Fact]
    public void ReadSource_TakesALongPath() {
        string folder = _folder[Path.Combine(new string('a', 120), new string('b', 120))];
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "Good.md");
        File.WriteAllText(path, "One\n");
        Assert.True(path.Length > 260);
        Assert.Equal((folder, "One"), (_files.ReadSource(Source(path)).Reference.Folder, Assert.Single(_files.ReadSource(Source(path)).Lines)));
    }

    [Fact]
    public void ReadSource_LetsNobodyWriteWhileItReads() {
        string path = _folder.Write("Good.md", "One\n");
        using (INativeFile file = new NativeFiles().Read(Source(path).OpenPath)) {
            Assert.Throws<IOException>(() => File.AppendAllText(path, "Two\n"));
            Assert.Equal("One\n", File.ReadAllText(path));
            Assert.Equal((4L, 1u, true, Source(path).OpenPath), (file.Facts().Size, file.Facts().Links, file.Facts().IsDisk, file.Facts().FinalPath));
        }
        File.AppendAllText(path, "Two\n");
        Assert.Equal(2, _files.ReadSource(Source(path)).Lines.Length);
    }

    [Fact]
    public void Create_LeavesNothingUntilItIsKept() {
        string path = Case(_folder["a.forgecase"]).OpenPath;
        using (INativeFile file = new NativeFiles().Create(path)) file.Write("half"u8);
        Assert.False(File.Exists(_folder["a.forgecase"]));
        using (INativeFile file = new NativeFiles().Create(path)) {
            file.Write("whole"u8);
            file.Keep();
        }
        Assert.True(File.Exists(_folder["a.forgecase"]));
        Assert.Equal("whole", File.ReadAllText(_folder["a.forgecase"]));
    }

    // The owner that .NET reads by itself is the right one here. The test compares the two and never prints them.
    [Fact]
    [SupportedOSPlatform("windows")]
    public void Read_KnowsTheOwnerOfTheOpenFile() {
        string path = _folder.Write("Returns.md", "One\n");
        var owner = (SecurityIdentifier)new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))!;
        byte[] id = new byte[owner.BinaryLength];
        owner.GetBinaryForm(id, 0);
        using INativeFile file = new NativeFiles().Read(Source(path).OpenPath);
        Assert.True(file.Facts().Owner == Convert.ToHexString(id), "Forge and .NET read different owners.");
    }

    private static FileReference Source(string path) => FileReference.Read(path, ".md");

    private static FileReference Case(string path) => FileReference.Read(path, ".forgecase");

    private static ProjectProblem Refused(Action step) => Assert.Throws<ProjectRefusal>(step).Problem;

    // A folder that leads to another folder. Windows needs no special right for it.
    private static void MakeJunction(string link, string target) {
        Directory.CreateDirectory(link);
        byte[] real = Encoding.Unicode.GetBytes("\\??\\" + target), shown = Encoding.Unicode.GetBytes(target), data = new byte[16 + real.Length + 2 + shown.Length + 2];
        BitConverter.TryWriteBytes(data.AsSpan(0), 0xA0000003);
        BitConverter.TryWriteBytes(data.AsSpan(4), (ushort)(data.Length - 8));
        BitConverter.TryWriteBytes(data.AsSpan(10), (ushort)real.Length);
        BitConverter.TryWriteBytes(data.AsSpan(12), (ushort)(real.Length + 2));
        BitConverter.TryWriteBytes(data.AsSpan(14), (ushort)shown.Length);
        real.CopyTo(data, 16);
        shown.CopyTo(data, 16 + real.Length + 2);
        using SafeFileHandle folder = CreateFileW(link, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        Assert.True(DeviceIoControl(folder, 0x000900A4, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero), $"Windows error {Marshal.GetLastPInvokeError()}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint open, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int inputLength, IntPtr output, int outputLength, out int returned, IntPtr overlapped);
}
