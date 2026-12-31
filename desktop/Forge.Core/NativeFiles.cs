using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Forge.Core;

// What Windows says about one open file or folder.
internal sealed record NativeFacts(FileAttributes Attributes, uint Tag, bool IsDisk, long Size, uint Links, long Written, string Identity, string FinalPath, string Owner);

// The few calls that a project needs. No open follows a link at the end of its path. Each one fails with a Win32Exception.
internal interface INativeFiles {
    DriveType DriveOf(string root);

    // The facts of a file or folder alone. This waits for no pipe and gets nothing from a cloud.
    INativeFile Look(string path);

    // For reading. No other program can write to the file before it is closed. Only these facts name the owner.
    INativeFile Read(string path);

    // A new file. It goes away when it is closed, until Keep.
    INativeFile Create(string path);
}

internal interface INativeFile : IDisposable {
    NativeFacts Facts();

    int Read(Span<byte> into, long from);

    void Write(ReadOnlySpan<byte> bytes);

    void Keep();
}

internal sealed class NativeFiles : INativeFiles {
    private const uint FactsOnly = 0x80, Reading = 0x80000000, Writing = 0x40000000, Deleting = 0x10000;
    private const uint OthersRead = 1, OthersAll = 7, New = 1, Existing = 3, NoLink = 0x00200000, FoldersToo = 0x02000000;

    public DriveType DriveOf(string root) => new DriveInfo(root).DriveType;

    public INativeFile Look(string path) => new NativeFile(Open(path, FactsOnly, OthersAll, Existing, NoLink | FoldersToo), knowsOwner: false);

    public INativeFile Read(string path) => new NativeFile(Open(path, Reading, OthersRead, Existing, NoLink), knowsOwner: true);

    public INativeFile Create(string path) {
        NativeFile file = new(Open(path, Reading | Writing | Deleting, 0, New, NoLink | FoldersToo), knowsOwner: false);
        file.GoAway(true);
        return file;
    }

    private static SafeFileHandle Open(string path, uint access, uint others, uint which, uint flags) {
        SafeFileHandle handle = CreateFileW(path, access, others, IntPtr.Zero, which, flags, IntPtr.Zero);
        return handle.IsInvalid ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : handle;
    }

    private sealed class NativeFile(SafeFileHandle handle, bool knowsOwner) : INativeFile {
        private const int DispositionInfo = 4, TagInfo = 9, IdInfo = 18, FileObject = 1, OwnerOnly = 1;

        public NativeFacts Facts() {
            if (!GetFileInformationByHandle(handle, out Basics basics)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            var attributes = (FileAttributes)basics.Attributes;
            uint tag = 0;
            if ((attributes & FileAttributes.ReparsePoint) != 0) tag = GetFileInformationByHandleEx(handle, TagInfo, out TagFacts known, 8) ? known.Tag : uint.MaxValue;
            return new NativeFacts(attributes, tag, GetFileType(handle) == 1, Long(basics.SizeHigh, basics.SizeLow), basics.Links,
                Long(basics.WrittenHigh, basics.WrittenLow), Identity(basics), FinalPath(), knowsOwner ? Owner() : "");
        }

        public int Read(Span<byte> into, long from) => RandomAccess.Read(handle, into, from);

        public void Write(ReadOnlySpan<byte> bytes) {
            RandomAccess.Write(handle, bytes, 0);
            RandomAccess.FlushToDisk(handle);
        }

        public void Keep() => GoAway(false);

        public void GoAway(bool atTheEnd) {
            byte answer = atTheEnd ? (byte)1 : (byte)0;
            if (!SetFileInformationByHandle(handle, DispositionInfo, in answer, 1)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        public void Dispose() => handle.Dispose();

        // Some file systems know only one of the two numbers, and a file system that knows neither cannot tell two files apart.
        private string Identity(in Basics basics) {
            long index = Long(basics.IndexHigh, basics.IndexLow);
            if (!GetFileInformationByHandleEx(handle, IdInfo, out IdFacts id, 24)) id = default;
            return index == 0 && id.Low == 0 && id.High == 0 ? "" : FormattableString.Invariant($"{basics.Volume:x8} {index:x16} {id.Volume:x16} {id.High:x16}{id.Low:x16}");
        }

        private string FinalPath() {
            char[] path = new char[2 * ProjectLimits.PathCharacters];
            uint length = GetFinalPathNameByHandleW(handle, path, (uint)path.Length, 0);
            return length < path.Length ? new string(path, 0, (int)length) : "";
        }

        // The owner as Windows reports it for the open file, only to compare it. For a file of WSL this need not be the user of Linux.
        private string Owner() {
            int error = GetSecurityInfo(handle, FileObject, OwnerOnly, out IntPtr owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out IntPtr all);
            if (error != 0) throw new Win32Exception(error);
            try {
                if (owner == IntPtr.Zero) return "";
                byte[] id = new byte[GetLengthSid(owner)];
                Marshal.Copy(owner, id, 0, id.Length);
                return Convert.ToHexString(id);
            } finally {
                Marshal.FreeHGlobal(all);
            }
        }

        private static long Long(uint high, uint low) => (long)high << 32 | low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Basics {
        public uint Attributes, CreatedLow, CreatedHigh, UsedLow, UsedHigh, WrittenLow, WrittenHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TagFacts {
        public uint Attributes, Tag;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IdFacts {
        public ulong Volume, Low, High;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint others, IntPtr security, uint which, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Basics basics);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out TagFacts facts, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out IdFacts facts, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, in byte value, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint size, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle file);

    [DllImport("advapi32.dll")]
    private static extern int GetSecurityInfo(SafeFileHandle file, int kind, int parts, out IntPtr owner, IntPtr group, IntPtr rights, IntPtr audit, out IntPtr all);

    [DllImport("advapi32.dll")]
    private static extern int GetLengthSid(IntPtr id);
}
