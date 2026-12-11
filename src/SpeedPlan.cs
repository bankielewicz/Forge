// The sets of Find the fastest settings, one at a time (plan claim 1; LC-1.1, 1.3, 1.4). No window code: Forge.ps1
// gives the rows of the loads so far and the boxes, and gets the next set. First the placement: llama.cpp fits the
// layers (-ngl auto, --n-cpu-moe 0) with less and less GPU memory kept free (--fit-target 1024, 512, 256). Then the
// values of the boxes as one row, when they are not auto and 0. Then, on the best placement, -ub 2048 and the KV types
// q8_0. 7 loads at most.
// The margin (Bryan, 2026-12-11: "40% is approved"; section 7 of the brief): one reading is no measurement (one
// placement gave 35.5 and later 26.3 tokens each second), so a set is faster than another only when its speed is
// more than 40 percent above the other.
using System;
using System.Collections.Generic;
using System.Globalization;

public class SpeedSet {
    public string Kind;                // "fitted", "yours", "ub" or "kv"
    public string Ngl, Moe, UBatch, Kv;
    public int FitTargetMiB = -1;      // the MiB that llama.cpp keeps free; -1: no --fit-target
}

public class SpeedRow {
    public SpeedSet Set;
    public bool Loaded;
    public bool SamePlacement;         // the fit line had the MiB of an earlier set: stopped at once, no measurement
    public double Gen, GenLow, GenHigh, Prompt;   // tokens each second: the speed of the set, the lowest and highest counted reading
    public double GpuMiB;              // the GPU memory of the load (the buffer lines)
    public FitReport Fit;
}

public static class SpeedPlan {
    public const int MarginPercent = 40;
    public const int MaxLoads = 7;
    // 1024 is the default of llama.cpp (common/arg.cpp:2904 of b13039)
    static readonly int[] Targets = { 1024, 512, 256 };

    // a is faster than b only when a > b x 1.40
    public static bool Faster(double a, double b) {
        return a * 100.0 > b * (100.0 + MarginPercent);
    }

    // Each set asks 3 questions: the first is a warm-up and does not count; the speed is the median of the others.
    public static double Speed(IList<double> readings) {
        if (readings == null || readings.Count == 0) return 0;
        if (readings.Count == 1) return readings[0];
        var l = new List<double>();
        for (int i = 1; i < readings.Count; i++) l.Add(readings[i]);
        l.Sort();
        int n = l.Count;
        return n % 2 == 1 ? l[n / 2] : (l[n / 2 - 1] + l[n / 2]) / 2.0;
    }

    static SpeedSet NewSet(string kind, string ngl, string moe, string ub, string kv, int target) {
        var s = new SpeedSet(); s.Kind = kind; s.Ngl = ngl; s.Moe = moe; s.UBatch = ub; s.Kv = kv; s.FitTargetMiB = target;
        return s;
    }

    static SpeedSet Copy(SpeedSet s, string kind) { return NewSet(kind, s.Ngl, s.Moe, s.UBatch, s.Kv, s.FitTargetMiB); }

    static bool Measured(SpeedRow r) { return r != null && r.Loaded && r.Gen > 0; }

    static List<SpeedRow> OfKind(IList<SpeedRow> rows, string kind) {
        var l = new List<SpeedRow>();
        foreach (var r in rows) if (r != null && r.Set != null && r.Set.Kind == kind) l.Add(r);
        return l;
    }

    // The layer count of the box. llama.cpp reads the words "auto" and "all" only in lower case (common/arg.cpp), so
    // a box with "AUTO" or "All" means "auto" or "all" (as Get-LayersArg in Forge.ps1).
    static string LayersWord(string box) {
        string t = (box ?? "").Trim();
        string low = t.ToLowerInvariant();
        return low == "auto" || low == "all" ? low : t;
    }

    // the next set, or null when the test is complete. fitTarget: the program knows --fit-target.
    public static SpeedSet Next(IList<SpeedRow> rows, string boxNgl, string boxMoe, bool fitTarget) {
        if (rows == null) rows = new List<SpeedRow>();
        if (rows.Count >= MaxLoads) return null;
        // 1. the placement: the box of the layers gives no value to these sets
        var fitted = OfKind(rows, "fitted");
        if (fitted.Count == 0) return NewSet("fitted", "auto", "0", "512", "f16", fitTarget ? Targets[0] : -1);
        var last = fitted[fitted.Count - 1];
        // a set that did not load, or whose fit line had the MiB of an earlier set (stopped at once), is not measured
        bool stop = !fitTarget || fitted.Count >= Targets.Length || !Measured(last)
            || (last.Fit != null && last.Fit.FitsWhole)
            || (fitted.Count >= 2 && !Faster(last.Gen, fitted[fitted.Count - 2].Gen));
        if (!stop) return NewSet("fitted", "auto", "0", "512", "f16", Targets[fitted.Count]);
        // 2. the values of the boxes, one time, when they are not auto and 0
        string ngl = LayersWord(boxNgl), moe = (boxMoe ?? "").Trim();
        bool autoAndZero = (ngl == "" || ngl == "auto") && (moe == "" || moe == "0");
        if (!autoAndZero && OfKind(rows, "yours").Count == 0) return NewSet("yours", ngl == "" ? "auto" : ngl, moe == "" ? "0" : moe, "512", "f16", -1);
        // 3. on the best placement: -ub 2048, then the KV types q8_0
        var placed = new List<SpeedRow>(fitted); placed.AddRange(OfKind(rows, "yours"));
        var best = Mark(placed);
        if (best == null) return null;
        var ub = OfKind(rows, "ub");
        if (ub.Count == 0) { var s = Copy(best.Set, "ub"); s.UBatch = "2048"; return s; }
        if (OfKind(rows, "kv").Count == 0) {
            var both = new List<SpeedRow>(); both.Add(best); both.AddRange(ub);
            var s = Copy(Mark(both).Set, "kv"); s.Kv = "q8_0"; return s;
        }
        return null;
    }

    // The index of the earlier fitted row whose placement used the same MiB, or -1. Forge.ps1 asks this when the fit
    // line of a load comes, and stops that load at once.
    public static int SamePlacement(IList<SpeedRow> rows, FitReport fit) {
        if (rows == null || fit == null || fit.UsedMiB < 0) return -1;
        for (int i = 0; i < rows.Count; i++) {
            var r = rows[i];
            if (r != null && r.Set != null && r.Set.Kind == "fitted" && r.Fit != null && r.Fit.UsedMiB == fit.UsedMiB) return i;
        }
        return -1;
    }

    // F is the set with the highest speed. A set counts as just as fast when F is not faster than it; among those the
    // mark goes to the one with the most free GPU memory (the least used), and with the same, to the faster one.
    // A GpuMiB under 0 means that the GPU memory was not read: such a set gets the mark only when no set within the
    // margin has a reading, and then the faster one.
    public static SpeedRow Mark(IList<SpeedRow> rows) {
        if (rows == null) return null;
        SpeedRow top = null;
        foreach (var r in rows) if (Measured(r) && (top == null || r.Gen > top.Gen)) top = r;
        if (top == null) return null;
        SpeedRow mark = null;
        foreach (var r in rows) {
            if (!Measured(r) || Faster(top.Gen, r.Gen)) continue;
            if (mark == null || Better(r, mark)) mark = r;
        }
        return mark;
    }

    static bool Better(SpeedRow r, SpeedRow mark) {
        bool rRead = r.GpuMiB >= 0, mRead = mark.GpuMiB >= 0;
        if (rRead != mRead) return rRead;
        if (rRead && r.GpuMiB != mark.GpuMiB) return r.GpuMiB < mark.GpuMiB;
        return r.Gen > mark.Gen;
    }

    // why the mark is not on the set with the highest speed, or null when it is; the number is the named value
    public static string MarkNote(IList<SpeedRow> rows) {
        var mark = Mark(rows);
        if (mark == null) return null;
        SpeedRow top = null;
        foreach (var r in rows) if (Measured(r) && (top == null || r.Gen > top.Gen)) top = r;
        if (top.Gen <= mark.Gen) return null;
        return "The marked set is not the one with the highest speed (" + top.Gen.ToString("0.0", CultureInfo.InvariantCulture)
            + " tokens each second): the two are within " + MarginPercent + " percent, which one load cannot tell apart, and "
            + (top.GpuMiB < 0 ? "the GPU memory of the faster set was not read." : "the marked set leaves more free GPU memory.");
    }

    // the name of a set in the table
    public static string Label(SpeedSet s) {
        if (s == null) return "";
        string t = s.Kind == "yours" || (s.Ngl != "auto" || s.Moe != "0") ? "yours: -ngl " + s.Ngl + ", moe " + s.Moe
            : "auto" + (s.FitTargetMiB >= 0 ? ", " + s.FitTargetMiB + " MiB free" : "");
        if (s.UBatch != "512") t += ", -ub " + s.UBatch;
        if (s.Kv != "f16") t += ", KV " + s.Kv;
        return t;
    }

    // what llama.cpp did with a row that loaded. The fit line counts the layers without the output layer (41), the
    // "offloaded" line with it (42): a fitted set uses the fit line.
    public static string Placement(SpeedRow r) {
        if (r == null || !r.Loaded || r.Fit == null) return "";
        var f = r.Fit;
        if (f.GpuLayers == 0) return "the CPU only: no layer is on the GPU";
        if (f.FitsWhole) return "the whole model on the GPU";
        if (f.Devices.Count > 0) {
            int layers = 0;
            foreach (var d in f.Devices) if (d.Layers > 0) layers += d.Layers;
            return layers + " layers on the GPU" + (f.ExpertLayersOnCpu > 0 ? ", the experts of " + f.ExpertLayersOnCpu + " off the GPU" : "");
        }
        if (f.GpuLayers > 0) return f.GpuLayers + " of " + f.Layers + " layers on the GPU";
        return "";
    }
}
