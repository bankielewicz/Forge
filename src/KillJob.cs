// The server and the test server end with Forge, however Forge ends (Quit, the console of Start-Forge.cmd
// closed, a kill): right after its start each joins a Windows job that kills it when the last handle of the job
// closes, and Windows closes that handle when Forge ends. A server started outside Forge (adopted) is never in
// it. When Forge compiles its C# itself (no DLL), this file is compiled alone and last: Bitdefender refused it in
// one block with LlamaNative.cs, and then nothing of Forge loaded. If Windows refuses it, Forge starts as before
// (Initialize-KillJob in Forge.ps1).
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

public class LlamaKillJob {
    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits { public long PerProcessUserTimeLimit; public long PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize; public UIntPtr MaximumWorkingSetSize; public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass; public uint SchedulingClass; }
    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits { public BasicLimits Basic; public IoCounters Io; public UIntPtr ProcessMemoryLimit; public UIntPtr JobMemoryLimit; public UIntPtr PeakProcessMemoryUsed; public UIntPtr PeakJobMemoryUsed; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);

    // a plain IntPtr with no finalizer: the handle closes only when Forge ends, or by Close
    IntPtr h;
    bool closed;
    public bool KillOnClose;
    public string Error = "";

    public LlamaKillJob() {
        // no security attributes: the children (whose output is redirected) do not inherit the handle
        h = CreateJobObject(IntPtr.Zero, null);
        if (h == IntPtr.Zero) { Error = "no job object (Windows error " + Marshal.GetLastWin32Error() + ")"; return; }
        var info = new ExtendedLimits();
        info.Basic.LimitFlags = 0x2000;    // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (SetInformationJobObject(h, 9, ref info, Marshal.SizeOf(typeof(ExtendedLimits)))) KillOnClose = true;
        else Error = "the job object takes no kill on close (Windows error " + Marshal.GetLastWin32Error() + ")";
    }

    // the hook of LlamaProcRunner
    public Func<Process, string> Hook { get { return Add; } }

    // "" when the process is in the job now, else why not. A process that ended already is no error. After Close the
    // job takes no process, and says so ("" would mean "added": nit 8 of the review of pull request #2).
    public string Add(Process p) {
        if (closed) return "the job is closed";
        if (h == IntPtr.Zero || !KillOnClose) return Error;
        try {
            if (AssignProcessToJobObject(h, p.Handle)) return "";
            int err = Marshal.GetLastWin32Error();
            if (p.HasExited) return "";
            return "not in the job (Windows error " + err + ")";
        } catch (Exception e) {
            try { if (p.HasExited) return ""; } catch { }
            return "not in the job: " + e.Message;
        }
    }

    public bool Contains(Process p) {
        bool r = false;
        if (h == IntPtr.Zero) return false;
        try { IsProcessInJob(p.Handle, h, out r); } catch { }
        return r;
    }

    public void Close() { closed = true; if (h != IntPtr.Zero) { CloseHandle(h); h = IntPtr.Zero; } }
}
