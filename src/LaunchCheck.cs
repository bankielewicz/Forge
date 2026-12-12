// The problems of a start, from facts (plan claim 3). No window code: Forge.ps1 fills LaunchFacts from the window
// and the disk, and shows the answer. The refusals have the texts and the order that the three starters of
// Forge.ps1 had before (25a830f). Only a fact refuses; an estimate or a number of an earlier load warns (G-18).
// A starter asks in steps, because some of its own work runs between them and stays in Forge.ps1: "work" (Start:
// before it writes a key file or the settings; the tests: before Set-ServerExe), "model" (Start: after the key;
// the tests: after Set-ServerExe), "memory" (last, after the port is asked).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

public enum Severity { Refuse, Warn }

public class LaunchProblem {
    public string Id = "";
    public Severity Severity;
    public string[] Lines = new string[0];   // Start writes each line to the log; a test shows them as one text
    public string State = "";                // Start: the text of the state Failed, or "" for no change
    public string Text { get { return string.Join(" ", Lines); } }
}

public class LaunchFacts {
    public string For = "Start";             // "Start", "SetupTest" or "SpeedTest"
    public bool SpeedTestRuns, SetupTestRuns, DownloadRuns, UpdateRuns, WorkRuns, RestoreNeeded, ServerRuns;
    public bool PortValid = true, ProgramThere = true, ProgramWhole = true, KeyInOptions;
    public bool ModelGiven;                  // the Setup flow gave the model (a test with no server question)
    public bool ModelSelected = true, ModelThere = true, ContextValid = true;
    public string RestoreText = "", DamagedText = "", ServerExe = "", ModelsDir = "", ModelPath = "", PictureFile = "";
    public bool PictureThere = true;         // PictureFile: the picture file when Images is on, else ""
    public string[] TuneErrors = new string[0], MissingParts = new string[0];
    public MemoryFacts Memory;               // step "memory" only
    public string LastLoadCommits = "";      // the commit memory of the last load in each load mode: "none=26624;mmap=11878"
    public string LoadMode = "";             // the load mode of this start: "default", "none", "mmap"...; "": not known
}

public static class LaunchCheck {
    static LaunchProblem Refuse(string id, string state, params string[] lines) {
        var p = new LaunchProblem(); p.Id = id; p.Severity = Severity.Refuse; p.State = state; p.Lines = lines; return p;
    }

    public static List<LaunchProblem> Evaluate(LaunchFacts f, string step) {
        var r = new List<LaunchProblem>();
        if (f == null) return r;
        bool start = f.For == "Start";
        if (step == "work") {
            if (start) {
                if (f.SpeedTestRuns) r.Add(Refuse("speed test", "", "Not started: the speed test of the Performance page runs its own server now. Wait until it is complete, or cancel it."));
                if (f.SetupTestRuns) r.Add(Refuse("setup test", "", "Not started: the Setup test runs its own server now. Wait until the test is complete, or cancel it on the Setup page."));
                if (f.DownloadRuns) r.Add(Refuse("download", "", "Not started: Setup replaces the server programs now. Wait until that download is complete."));
                if (f.UpdateRuns) r.Add(Refuse("work", "", "Not started: an update or a build runs. See the Update tab."));
                if (f.RestoreNeeded) r.Add(Refuse("restore", "", f.RestoreText));
                if (!f.PortValid) r.Add(Refuse("port", "Not started: port not valid", "Not started: the port must be a whole number from 1 to 65535."));
                if (!f.ProgramThere) r.Add(Refuse("program", "", "llama-server.exe not found: " + f.ServerExe + ". See the Update tab."));
                else if (!f.ProgramWhole) r.Add(Refuse("damaged", "Not started: program damaged", "Not started: " + f.ServerExe + " is not a whole program file. " + f.DamagedText));
                if (f.KeyInOptions) r.Add(Refuse("key in options", "Not started: key in options", "Not started: the extra options hold a key or token (--api-key, --hf-token).", "Put the key in a text file and use --api-key-file <file>. For a Hugging Face token, set HF_TOKEN in Windows."));
                if (f.TuneErrors != null && f.TuneErrors.Length > 0) {
                    var lines = new List<string>();
                    foreach (var e in f.TuneErrors) lines.Add("Not started: " + e);
                    lines.Add("Correct the value in Performance settings, or make the field empty.");
                    r.Add(Refuse("setting", "Not started: a setting is not valid", lines.ToArray()));
                }
            } else {
                if (f.WorkRuns) r.Add(Refuse("work", "", "Another task runs now. Try again when it is complete."));
                if (f.RestoreNeeded) r.Add(Refuse("restore", "", f.RestoreText));
                if (f.ServerRuns && !f.ModelGiven) r.Add(Refuse("server runs", "", f.For == "SetupTest"
                    ? "Stop the server first. The test loads the model a second time, and the memory is not sufficient for two."
                    : "Stop the server first: the test loads the model, and the memory is not sufficient for two."));
            }
        } else if (step == "model") {
            if (!start) {
                if (!f.ProgramThere) r.Add(Refuse("program", "", "There is no llama-server.exe to test."));
                else if (!f.ProgramWhole) r.Add(Refuse("damaged", "", f.DamagedText));
            }
            if (!f.ModelSelected) r.Add(start ? Refuse("no model", "", "No model found in " + f.ModelsDir) : Refuse("no model", "", "Select a model in the box at the top first."));
            else {
                // LC-3.2: each file of the start is on the disk
                string state = start ? "Not started: file not found" : "";
                const string again = "Forge read the models folder again. Select a model.";
                if (!f.ModelThere) r.Add(Refuse("model file", state, "Not started: the model file is not on the disk: " + f.ModelPath, again));
                else if (f.MissingParts != null && f.MissingParts.Length > 0) r.Add(Refuse("model part", state, "Not started: a part of the model is not on the disk: " + f.MissingParts[0], again));
                if (!string.IsNullOrEmpty(f.PictureFile) && !f.PictureThere) r.Add(Refuse("picture file", state, "Not started: the picture file is not on the disk: " + f.PictureFile, "Forge read the models folder again. Put the file back, or turn Images off."));
            }
            if (f.For == "SpeedTest") {
                if (!f.ContextValid) r.Add(Refuse("context", "", "Set the context size on this page first: the test loads at that size."));
                if (f.TuneErrors != null && f.TuneErrors.Length > 0) r.Add(Refuse("setting", "", "Correct the Performance settings first, as for Start: " + f.TuneErrors[0]));
            }
        } else if (step == "memory") {
            var w = CommitWarning(f);
            if (w != null) r.Add(w);
        }
        return r;
    }

    // LC-3.3: with the commit memory of an earlier load of this model, a warning when less is free; with none, a
    // warning only under the floor. The text says where the number comes from (LC-3.4). Never a refusal.
    static LaunchProblem CommitWarning(LaunchFacts f) {
        if (f.Memory == null || f.Memory.CommitFreeMiB < 0) return null;
        long free = f.Memory.CommitFreeMiB;
        string first;
        // the number of a load holds only for its load mode (Bryan, 2026-12-10: 26.2 to 26.6 GB with none, 11.6 GB with
        // mmap for one model), and the record keeps one number for each mode (Bryan, 2026-12-11). The gate uses the
        // number of the mode of this start; with none, the floor decides. A pair with no mode, or with a number that is
        // not digits over 0, is no number. A start whose mode is not known ("") matches no number.
        long rec = -1; bool known = false;
        foreach (string pair in (f.LastLoadCommits ?? "").Split(';')) {
            int k = pair.IndexOf('=');
            if (k <= 0) continue;
            long v;
            if (!long.TryParse(pair.Substring(k + 1), NumberStyles.None, CultureInfo.InvariantCulture, out v) || v <= 0) continue;
            known = true;
            if (!string.IsNullOrEmpty(f.LoadMode) && string.Equals(pair.Substring(0, k), f.LoadMode, StringComparison.OrdinalIgnoreCase)) rec = v;
        }
        bool sameMode = rec > 0;
        string mode = string.IsNullOrEmpty(f.LoadMode) ? "this load mode"
            : string.Equals(f.LoadMode, "default", StringComparison.OrdinalIgnoreCase) ? "the default load mode" : "load mode " + f.LoadMode;
        if (sameMode) {
            if (free >= rec) return null;
            first = "Windows has " + LoadDiagnosis.Gb(free) + " of commit memory free. The last load of this model with " + mode + " took " + LoadDiagnosis.Gb(rec) + ".";
        } else {
            if (free >= LaunchLimits.CommitFloorMiB) return null;
            first = "Windows has " + LoadDiagnosis.Gb(free) + " of commit memory free. No load of this model" + (known ? " with " + mode : "") + " is known; under " + LoadDiagnosis.Gb(LaunchLimits.CommitFloorMiB) + " a load is likely to fail.";
        }
        var lines = new List<string>();
        lines.Add(first);
        if (f.Memory.LargestPrograms != null && f.Memory.LargestPrograms.Length > 0) lines.Add("The largest programs: " + string.Join(", ", f.Memory.LargestPrograms) + ".");
        // the default of llama-server is "mmap, unless a device does not support it" (common/arg.cpp of b13039): in the
        // default mode the line does not promise the gain of mmap (a note of the lead on 6c540e9, LC-3.4)
        lines.Add(string.Equals(f.LoadMode, "mmap", StringComparison.OrdinalIgnoreCase)
            ? "Stop a program that holds memory, or make the page file larger."
            : string.Equals(f.LoadMode, "default", StringComparison.OrdinalIgnoreCase)
            ? "Stop a program that holds memory, or make the page file larger. Load mode mmap needs less commit memory, but the default load mode is most often mmap already."
            : "Stop a program that holds memory, make the page file larger, or set Load mode to mmap (it needs less commit memory, but reads a prompt at less than half the speed).");
        var p = new LaunchProblem(); p.Id = "commit"; p.Severity = Severity.Warn; p.Lines = lines.ToArray();
        return p;
    }

    // Forge checks each path on the UI thread. Let llama.cpp check larger sets when it loads the model.
    const int MaxPartsToCheck = 128;
    static readonly Regex Split = new Regex(@"^(.*)-([0-9]{5})-of-([0-9]{5})\.gguf$");

    // List the parts of a split model when the count is in range. Otherwise keep the selected file.
    public static string[] ModelParts(string modelPath) {
        if (string.IsNullOrEmpty(modelPath)) return new string[0];
        Match m = Split.Match(modelPath);
        if (!m.Success) return new[] { modelPath };
        int n = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        if (n == 0 || n > MaxPartsToCheck) return new[] { modelPath };
        // Both numbers have five digits, so their text sorts in number order.
        if (string.CompareOrdinal(m.Groups[2].Value, m.Groups[3].Value) > 0) return new[] { modelPath };
        var r = new string[n];
        for (int i = 0; i < n; i++) r[i] = m.Groups[1].Value + "-" + (i + 1).ToString("00000", CultureInfo.InvariantCulture) + "-of-" + m.Groups[3].Value + ".gguf";
        return r;
    }

    // LC-1.6: the text of the State card at Ready. tookMiB: the free GPU memory before the start minus at Ready (under 0:
    // not known, no text). testMiB: TestGpuMiB of the record of the model, the GPU memory of the set at the speed test
    // (0 or less: none, and then no warning, since tookMiB is not under 0). Under 85 percent of it, less of the model
    // is on the GPU than at the test.
    public static string GpuTook(long tookMiB, long testMiB) {
        if (tookMiB < 0) return null;
        string t = "The server took " + LoadDiagnosis.Gb(tookMiB) + " of GPU memory.";
        if (tookMiB * 100 < testMiB * 85)
            t += " Less of the model is on the GPU than at the speed test: " + LoadDiagnosis.Gb(tookMiB) + " now, " + LoadDiagnosis.Gb(testMiB) + " then. Another program can hold GPU memory, or the settings changed.";
        return t;
    }
}
