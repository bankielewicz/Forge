// One cause for a failed load of llama-server (plan claim 2). No window code: Forge.ps1 gives the lines, the exit
// code and the memory facts, and shows the answer after its masks. Each pattern of the table cites the line of
// llama.cpp (C:\llama.cpp-git, build 13039) that prints it, or a saved log (tests\Forge.Native.Tests\logs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

// The numbers of the plan that a measurement can change, in one place. The commit memory that one load takes is not
// measured yet (measure_first of the plan, claim 3).
public static class LaunchLimits {
    public const long CommitFloorMiB = 4096;    // under this much free commit memory, a load is likely to fail
}

// Read with CIM (Win32_OperatingSystem) and nvidia-smi by Forge.ps1. -1: the value is not known.
public class MemoryFacts {
    public long GpuFreeMiB = -1, GpuTotalMiB = -1;
    public int GpuCount = -1;                   // the NVIDIA cards that nvidia-smi lists
    public long CommitFreeMiB = -1, CommitLimitMiB = -1;
    public long RamFreeMiB = -1, RamTotalMiB = -1;
    public string[] LargestPrograms = new string[0];   // "name 62.0 GB", read only for a failure or a warning
}

public enum LoadCause { Unknown, FileMissing, GpuMemoryFull, CommitMemoryShort, NotAModel, LlamaTooOld, DllMissing }

public class LoadFailure {
    public LoadCause Cause;
    public string Text = "", Remedy = "", Line = "";   // Line: the line of the log that gave the cause, or ""
}

// The first error lines of one start, kept as they arrive, so that the lines after them do not push them out (LC-2.2).
// A log with level letters (common/log.cpp:138 to 141: "I ", "W ", "E ", "D " after the time) has its error lines
// marked "E". Then a line with no letter is the rest of a message (common/log.cpp:125), not an error line. A log
// with no letters at all uses the words of the rule of Forge.ps1 before this class.
public class LoadLog {
    public const int Keep = 20;
    public readonly List<string> ErrorLines = new List<string>();
    public double GpuMiBBefore;                 // the GPU buffers that the load had taken before its first error line
    bool levels;

    static readonly Regex Level = new Regex(@"^\s*(?:\d+\.\d+\.\d+\.\d+\s+)?([IWED]) ");
    static readonly Regex Words = new Regex(@"error|failed|unable|not enough|out of memory", RegexOptions.IgnoreCase);

    public void Add(string line) {
        if (string.IsNullOrEmpty(line)) return;
        Match m = Level.Match(line);
        bool error;
        if (m.Success) { levels = true; error = m.Groups[1].Value == "E"; }
        else error = !levels && Words.IsMatch(line);
        if (error) { if (ErrorLines.Count < Keep) ErrorLines.Add(line); }
        else if (ErrorLines.Count == 0) GpuMiBBefore += FitReport.GpuBufferLineMiB(line);
    }

    public void Reset() { ErrorLines.Clear(); GpuMiBBefore = 0; levels = false; }
}

public static class LoadDiagnosis {
    public const int DllNotFound = unchecked((int)0xC0000135);   // STATUS_DLL_NOT_FOUND

    // ggml/src/gguf.cpp:1017; the saved log missing-file
    // The last quote before the error text ends the path. The path can hold apostrophes.
    static readonly Regex FileGone = new Regex(@"failed to open GGUF file '(.+)'(?: \(|$)");
    // ggml/src/ggml-cuda/ggml-cuda.cu:1294; the saved logs qwen-km-oom and inkling-cuda-oom-gpu-had-room
    static readonly Regex CudaAlloc = new Regex(@"allocating ([\d.]+) MiB on device (\d+): cudaMalloc failed");
    // src/llama-model.cpp:436, printed by src/llama.cpp:374; the two texts of Add-ServerLog of Forge.ps1
    static readonly Regex Arch = new Regex(@"unknown model architecture: '(.*)'");

    // the GB of Forge: 1 GB = 1024 MiB, one decimal
    public static string Gb(double mib) {
        return (mib / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    }

    public static LoadFailure Classify(LoadLog log, int exitCode, MemoryFacts facts) {
        return Classify(log.ErrorLines, log.GpuMiBBefore, exitCode, facts);
    }

    // The first line that the table knows decides; when it knows none, the first line is the text, as it is.
    public static LoadFailure Classify(IList<string> errorLines, double gpuMiBBefore, int exitCode, MemoryFacts facts) {
        var r = new LoadFailure();
        if (errorLines != null) {
            foreach (var line in errorLines) {
                if (string.IsNullOrEmpty(line)) continue;
                Match m;
                if ((m = FileGone.Match(line)).Success) {
                    r.Cause = LoadCause.FileMissing; r.Line = line;
                    r.Text = "A file of the model is not on the disk: " + m.Groups[1].Value;
                    r.Remedy = "Press Rescan and select the model again. For a picture file, put it back or turn Images off.";
                    return r;
                }
                if ((m = CudaAlloc.Match(line)).Success) {
                    Alloc(r, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), gpuMiBBefore, facts);
                    r.Line = line;
                    return r;
                }
                if ((m = Arch.Match(line)).Success) {
                    r.Line = line;
                    if (m.Groups[1].Value.Length == 0) {
                        r.Cause = LoadCause.NotAModel;
                        r.Text = "This file is not a model (for example an \"imatrix\" data file).";
                        r.Remedy = "Select a different file.";
                    } else {
                        r.Cause = LoadCause.LlamaTooOld;
                        r.Text = "This llama.cpp is too old for this model, or the file is not a model.";
                        r.Remedy = "Update llama.cpp, or select a different file.";
                    }
                    return r;
                }
            }
            foreach (var line in errorLines) {
                if (string.IsNullOrEmpty(line)) continue;
                r.Cause = LoadCause.Unknown; r.Text = line; r.Line = line; r.Remedy = "The log has the details.";
                return r;
            }
        }
        if (exitCode == DllNotFound) {
            r.Cause = LoadCause.DllMissing;
            r.Text = "A DLL of llama.cpp is missing (exit code 0xC0000135).";
            r.Remedy = "Build llama.cpp again, or download the llama.cpp programs again on the Setup page.";
            return r;
        }
        r.Cause = LoadCause.Unknown;
        r.Text = "Exited with code " + exitCode.ToString(CultureInfo.InvariantCulture);
        return r;
    }

    // A failed allocation on the GPU. The GPU had room when its free memory before the start, less what this load had
    // taken before the failure, was enough. Then a short commit memory is the likely cause (inferred from two
    // measurements of 2026-12-10, not proven: the evidence of the plan). With one fact not known, the cause is not
    // known either, and the text gives the numbers that are.
    static void Alloc(LoadFailure r, double needMiB, double gpuMiBBefore, MemoryFacts f) {
        bool gpuKnown = f != null && f.GpuFreeMiB >= 0 && f.GpuCount == 1;
        string commit = (f != null && f.CommitFreeMiB >= 0 && f.CommitLimitMiB >= 0)
            ? " Windows had " + Gb(f.CommitFreeMiB) + " of commit memory free of " + Gb(f.CommitLimitMiB) + "." : "";
        if (!gpuKnown) {
            r.Cause = LoadCause.Unknown;
            r.Text = "The GPU could not allocate " + Gb(needMiB) + ". The free memory of that GPU is not known." + commit;
            r.Remedy = "The log has the details.";
            return;
        }
        double room = f.GpuFreeMiB - gpuMiBBefore;
        string had = "the GPU had " + Gb(room) + " free" + (gpuMiBBefore > 0 ? " (" + Gb(f.GpuFreeMiB) + " before the start, less " + Gb(gpuMiBBefore) + " that this load had taken)" : "") + ".";
        if (needMiB > room) {
            r.Cause = LoadCause.GpuMemoryFull;
            r.Text = "The GPU had too little free memory. The load asked for " + Gb(needMiB) + " on the GPU, and " + had + commit;
            r.Remedy = "Put fewer layers on the GPU, make the context smaller, or stop a program that uses the GPU. Then press Start again.";
            return;
        }
        // GPU memory counts against the commit memory (section 7 of the brief, measured 2026-12-10): under the floor,
        // or under the size of the allocation that failed, the commit memory is the likely cause
        if (f.CommitFreeMiB >= 0 && (f.CommitFreeMiB < LaunchLimits.CommitFloorMiB || f.CommitFreeMiB < needMiB)) {
            r.Cause = LoadCause.CommitMemoryShort;
            string top = f.LargestPrograms != null && f.LargestPrograms.Length > 0 ? " The largest programs: " + string.Join(", ", f.LargestPrograms) + "." : "";
            r.Text = "Likely cause: Windows had too little commit memory left. The load asked for " + Gb(needMiB) + " on the GPU, and " + had + commit + top;
            r.Remedy = "Stop a program that holds memory, make the page file larger, or set Load mode to mmap (it needs less commit memory, but reads a prompt at less than half the speed). Then press Start again.";
            return;
        }
        r.Cause = LoadCause.Unknown;
        r.Text = "The GPU could not allocate " + Gb(needMiB) + ". The GPU had " + Gb(room) + " free." + commit;
        r.Remedy = "The log has the details.";
    }
}
