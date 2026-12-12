// What a load log of llama.cpp says about the placement of a model (plan claim 1). No window code: Forge.ps1 gives
// the lines, and reads the values. Each rule matches the text of the message, never the name of the function
// (build 13039 prints common_params_fit_impl, older builds llama_params_fit_impl). A number is -1 when the log
// does not have its line.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

// The last placement line of one GPU: "- CUDA0 (NVIDIA ...): 41 layers (29 overflowing), 9929 MiB used, 1105 MiB
// free". Overflowing layers keep their expert weights off the GPU; -1 when the line has no such count (a dense line).
public class FitDevice {
    public string Name;
    public int Layers = -1;
    public int Overflowing = -1;
    public long UsedMiB = -1;
    public long FreeMiB = -1;
}

public class FitReport {
    public int GpuLayers = -1, Layers = -1;       // "offloaded 41/41 layers to GPU" of a server load
    public long ProjectedMiB = -1, FreeMiB = -1;  // the first "projected to use N MiB of device memory vs. M MiB of free device memory"
    public bool FitsWhole;                        // "no changes needed": the model fits on the GPU as a whole
    public string FitRefusal;                     // "failed to fit params to free device memory: <reason>", or null
    public double GpuBufferMiB;                   // the sum of the "buffer size" lines of a GPU; 0 when none
    public List<FitDevice> Devices = new List<FitDevice>();  // one for each GPU, in the order of their first line
    public int ExpertLayersOnCpu = -1;            // the sum of Overflowing of the GPUs that print it
    public long UsedMiB = -1, FreeAfterMiB = -1;  // the sums of the placement lines

    // common/fit.cpp:437
    static readonly Regex Projected = new Regex(@"projected to use (\d+) MiB of device memory vs\. (\d+) MiB of free device memory");
    // common/fit.cpp:441 (one GPU) and 454 (several); not 411, which is the memory of the system
    static readonly Regex Whole = new Regex(@"MiB of free device memory, no changes needed|targets for free memory can be met on all devices, no changes needed");
    // common/fit.cpp:828 (dense layers only), 965 and 973 (with the overflowing layers)
    static readonly Regex Place = new Regex(@"\s-\s+(.+?):\s+(\d+) layers(?: \(\s*(\d+) overflowing\))?,\s+(-?\d+) MiB used,\s+(-?\d+) MiB free");
    // common/fit.cpp:996
    static readonly Regex Refused = new Regex(@"failed to fit params to free device memory: (.*?)\s*$");
    // src/llama-model.cpp:2148
    static readonly Regex Offloaded = new Regex(@"offloaded (\d+)/(\d+) layers to GPU");
    // src/llama-model.cpp:2154, src/llama-kv-cache.cpp:280, src/llama-context.cpp:907: the rule of Read-LoadMemory of
    // Forge.ps1 before it called this (its -match ignores the case of the letters)
    static readonly Regex Buffer = new Regex(@"\b(CUDA\d+|Vulkan\d+|ROCm\d+|SYCL\d+)\s+[A-Za-z0-9_ ]*?buffer size\s*=\s*([\d.]+)\s*MiB", RegexOptions.IgnoreCase);

    // the MiB of one "buffer size" line of a GPU, else 0 (LoadLog counts them too)
    public static double GpuBufferLineMiB(string line) {
        if (string.IsNullOrEmpty(line)) return 0;
        Match m = Buffer.Match(line);
        double v;
        if (m.Success && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
        return 0;
    }

    public static FitReport Parse(IList<string> lines) {
        var r = new FitReport();
        if (lines == null) return r;
        var byName = new Dictionary<string, FitDevice>();
        foreach (var line in lines) {
            if (string.IsNullOrEmpty(line)) continue;
            Match m;
            if (r.ProjectedMiB < 0 && (m = Projected.Match(line)).Success) {
                r.ProjectedMiB = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                r.FreeMiB = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            if (Whole.IsMatch(line)) r.FitsWhole = true;
            if ((m = Place.Match(line)).Success) {
                string name = m.Groups[1].Value.Trim();
                FitDevice d;
                if (!byName.TryGetValue(name, out d)) { d = new FitDevice(); d.Name = name; byName[name] = d; r.Devices.Add(d); }
                // the last line of a GPU replaces the earlier ones
                d.Layers = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                d.Overflowing = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : -1;
                d.UsedMiB = long.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                d.FreeMiB = long.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);
            }
            if ((m = Refused.Match(line)).Success) r.FitRefusal = m.Groups[1].Value;
            if ((m = Offloaded.Match(line)).Success) {
                r.GpuLayers = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                r.Layers = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            r.GpuBufferMiB += GpuBufferLineMiB(line);
        }
        if (r.Devices.Count == 0) return r;
        r.UsedMiB = 0; r.FreeAfterMiB = 0;
        foreach (var d in r.Devices) {
            if (d.Overflowing >= 0) r.ExpertLayersOnCpu = Math.Max(r.ExpertLayersOnCpu, 0) + d.Overflowing;
            r.UsedMiB += d.UsedMiB;
            r.FreeAfterMiB += d.FreeMiB;
        }
        return r;
    }
}
