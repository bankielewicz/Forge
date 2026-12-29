// The folder helper of the checks. The self test of Forge.ps1 compiles this file in memory, and the xUnit tests beside it
// compile it too, so it uses nothing of xUnit. It is no part of Forge.Native.dll, and a normal start of Forge does not load it.
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class ForgeCheckFolder {
    [StructLayout(LayoutKind.Sequential)] struct Text { public ushort Length, Room; public IntPtr Chars; }
    [StructLayout(LayoutKind.Sequential)] struct Target { public int Length; public IntPtr Parent, Name; public uint Flags; public IntPtr Security, Quality; }
    [StructLayout(LayoutKind.Sequential)] struct Answer { public IntPtr Status; public UIntPtr Done; }
    [StructLayout(LayoutKind.Sequential)] struct Key { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)] struct Kind { public uint Attributes, Tag; }
    [StructLayout(LayoutKind.Sequential)] struct Dates { public long Created, Used, Written, Changed; public uint Attributes; }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    static extern int NtCreateFile(out SafeFileHandle file, uint access, ref Target target, out Answer answer, IntPtr size,
        uint attributes, uint share, uint disposition, uint options, IntPtr extra, uint extraLength);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool ReadKey(SafeFileHandle file, int what, out Key value, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool ReadKind(SafeFileHandle file, int what, out Kind value, int size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    static extern bool ReadDates(SafeFileHandle file, int what, out Dates value, int size);
    [DllImport("kernel32.dll")]
    static extern bool SetFileTime(SafeFileHandle file, ref long created, IntPtr used, ref long written);

    // The new folder, or null when the name is in use. Any other answer is an error.
    public static SafeFileHandle Make(string path) {
        if (string.IsNullOrEmpty(path) || path.Length < 4 || path.Length > 1000 || path[1] != ':' || path[2] != '\\' ||
            path.IndexOf('\0') >= 0 || path != Path.GetFullPath(path)) throw new ArgumentException("Unsafe picture test folder.");
        string full = @"\??\" + path;
        IntPtr chars = IntPtr.Zero, name = IntPtr.Zero;
        try {
            chars = Marshal.StringToHGlobalUni(full);
            var text = new Text { Length = (ushort)(full.Length * 2), Room = (ushort)(full.Length * 2 + 2), Chars = chars };
            name = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Text)));
            Marshal.StructureToPtr(text, name, false);
            var target = new Target { Length = Marshal.SizeOf(typeof(Target)), Name = name, Flags = 0x40 }; // ignore letter case
            const uint removeAndLook = 0x00110080, shareReadWrite = 3, create = 2;
            const uint folderNoLink = 0x00200021; // FILE_DIRECTORY_FILE, synchronous, FILE_OPEN_REPARSE_POINT
            SafeFileHandle file;
            Answer answer;
            int status = NtCreateFile(out file, removeAndLook, ref target, out answer, IntPtr.Zero, 0x80, shareReadWrite, create,
                folderNoLink, IntPtr.Zero, 0);
            if (status == 0 && answer.Done == (UIntPtr)2 && file != null && !file.IsInvalid) return file; // 2: FILE_CREATED
            if (file != null) file.Dispose();
            if (status == unchecked((int)0xC0000035)) return null; // the name is in use
            throw new IOException("The picture test folder was not made (" + status.ToString("X8") + ").");
        } finally {
            if (name != IntPtr.Zero) Marshal.FreeHGlobal(name);
            if (chars != IntPtr.Zero) Marshal.FreeHGlobal(chars);
        }
    }

    // The drive and file ID of an open plain folder, else null.
    public static string Id(SafeFileHandle file) {
        Key key;
        Kind kind;
        if (file == null || file.IsClosed || file.IsInvalid || !ReadKind(file, 9, out kind, Marshal.SizeOf(typeof(Kind))) ||
            (kind.Attributes & 0x410) != 0x10 || !ReadKey(file, 18, out key, Marshal.SizeOf(typeof(Key))) ||
            (key.Low == 0 && key.High == 0)) return null;
        return key.Volume + "|" + key.Low + "|" + key.High;
    }

    // The last write and the creation of an open file in UTC ticks of .NET, else null. .NET 6 asks for them only by name.
    public static long[] Times(SafeFileHandle file) {
        Dates dates;
        if (file == null || file.IsClosed || file.IsInvalid || !ReadDates(file, 0, out dates, Marshal.SizeOf(typeof(Dates)))) return null;
        long start = DateTime.FromFileTimeUtc(0).Ticks;
        return new[] { dates.Written + start, dates.Created + start };
    }

    // Sets both on an open file, in the units of Windows.
    public static bool SetTimes(SafeFileHandle file, long written, long created) {
        return file != null && !file.IsClosed && !file.IsInvalid && SetFileTime(file, ref created, IntPtr.Zero, ref written);
    }
}
