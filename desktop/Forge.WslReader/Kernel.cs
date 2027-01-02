using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Forge.WslReader;

// The few calls of Linux that a read needs. A number below zero means that Linux refused the call.
internal interface IKernel {
    // The reader works only on Linux on x64.
    bool IsSupported { get; }

    uint User { get; }

    // These name a thing and give no way to its content. They follow no link.
    int OpenRoot();
    int OpenFolder(int folder, string name);
    int OpenName(int folder, string name);

    // Opens the content of the file that is open already, and never of another one with the same name.
    int OpenText(int file);

    LinuxFacts? Facts(int file);

    // The path of an open file now. Linux knows it also after somebody gave the file another name.
    string? PathOf(int file);

    int Read(int file, Span<byte> bytes);
    void Close(int file);
}

// The numbers here are the ones of Linux on x64. Another Linux has other ones, so it is refused before the first call.
internal sealed class LinuxKernel : IKernel {
    // For statx: the open file itself, and no mount that appears only when somebody looks.
    private const int OpenFile = 0x1000, NoNewMount = 0x800;
    // To open a name: only the name and never a link, and for a folder nothing else than a folder.
    private const int ForName = 0x200000 | 0x20000 | 0x80000, ForFolder = ForName | 0x10000;
    // To open the text: only to read it, without a wait.
    private const int ForText = 0x800 | 0x100 | 0x80000;
    private const int Here = -100, MostPath = 8192;
    private static readonly UTF8Encoding Exact = new(false, true);

    public bool IsSupported => IsSupportedOn(OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture);

    internal static bool IsSupportedOn(bool isLinux, Architecture architecture) => isLinux && architecture == Architecture.X64;

    public uint User => CallUser();

    public int OpenRoot() => CallOpen(Here, "/", ForFolder);

    public int OpenFolder(int folder, string name) => CallOpen(folder, name, ForFolder);

    public int OpenName(int folder, string name) => CallOpen(folder, name, ForName);

    public int OpenText(int file) => CallOpen(Here, PlaceOf(file), ForText);

    public LinuxFacts? Facts(int file) {
        byte[] block = new byte[LinuxFacts.Length];
        return CallFacts(file, "", OpenFile | NoNewMount, LinuxFacts.Needed, block) == 0 ? LinuxFacts.Read(block) : null;
    }

    public string? PathOf(int file) {
        byte[] path = new byte[MostPath];
        int length = (int)CallPath(PlaceOf(file), path, path.Length);
        // A full block can hold only a part of the path.
        if (length <= 0 || length == path.Length) return null;
        try {
            return Exact.GetString(path, 0, length);
        } catch (DecoderFallbackException) {
            return null;
        }
    }

    public int Read(int file, Span<byte> bytes) => (int)CallRead(file, ref MemoryMarshal.GetReference(bytes), bytes.Length);

    public void Close(int file) => CallClose(file);

    // The place where Linux names this open file. It leads to this file also when its name belongs to another one now.
    private static string PlaceOf(int file) => "/proc/self/fd/" + file.ToString(CultureInfo.InvariantCulture);

    [DllImport("libc", EntryPoint = "geteuid"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CallUser();

    [DllImport("libc", EntryPoint = "openat"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CallOpen(int folder, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("libc", EntryPoint = "statx"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CallFacts(int file, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, uint needed, [Out] byte[] block);

    [DllImport("libc", EntryPoint = "readlink"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CallPath([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] path, nint most);

    [DllImport("libc", EntryPoint = "read"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CallRead(int file, ref byte first, nint most);

    [DllImport("libc", EntryPoint = "close"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CallClose(int file);
}
