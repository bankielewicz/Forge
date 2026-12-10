using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Forge.Native.Tests {
    // FitReport reads the placement lines of a load log (plan claim 1, LC-1.2). The four logs in logs\ are trimmed
    // copies of llama-fit-params (build 13039) on Bryan's computer, 2026-12-10, with 11035 MiB of GPU memory free:
    // Qwen4-35B-A3B Q4_K_S at -c 64768 and --fit-target 1024, 512 and 256; Inkling-2-Mini at -c 8192. The other
    // lines are built from the format strings of llama.cpp (common/fit.cpp, src/llama-model.cpp, src/llama-kv-cache.cpp,
    // src/llama-context.cpp in C:\llama.cpp-git at e07f2c6cb), cited at each test.
    public class FitReportTests {
        static string[] Log(string name) {
            return File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "logs", name));
        }

        static void Placement(FitReport r, int layers, int overflowing, long used, long free) {
            Assert.Single(r.Devices);
            var d = r.Devices[0];
            Assert.Equal("CUDA0 (NVIDIA GeForce RTX 5070)", d.Name);
            Assert.Equal(layers, d.Layers);
            Assert.Equal(overflowing, d.Overflowing);
            Assert.Equal(used, d.UsedMiB);
            Assert.Equal(free, d.FreeMiB);
            Assert.Equal(overflowing, r.ExpertLayersOnCpu);
            Assert.Equal(used, r.UsedMiB);
            Assert.Equal(free, r.FreeAfterMiB);
        }

        // The last placement line of a GPU decides: the earlier line "41 layers, 4929 MiB used, 6105 MiB free" has
        // the dense layers only.
        [Fact]
        public void Qwen_Target1024_ReadsTheLastPlacementLine() {
            var r = FitReport.Parse(Log("qwen-fit-target-1024.log"));
            Placement(r, 41, 29, 9929, 1105);
            Assert.Equal(22926, r.ProjectedMiB);
            Assert.Equal(11035, r.FreeMiB);
            Assert.False(r.FitsWhole);
            Assert.Null(r.FitRefusal);
        }

        [Fact]
        public void Qwen_Target512() {
            var r = FitReport.Parse(Log("qwen-fit-target-512.log"));
            Placement(r, 41, 28, 10393, 641);
            Assert.Equal(22926, r.ProjectedMiB);
            Assert.Equal(11035, r.FreeMiB);
        }

        [Fact]
        public void Qwen_Target256() {
            var r = FitReport.Parse(Log("qwen-fit-target-256.log"));
            Placement(r, 41, 28, 10685, 349);
            Assert.Equal(22926, r.ProjectedMiB);
            Assert.Equal(11035, r.FreeMiB);
        }

        // "will leave 1273 >= 1024 MiB of free device memory, no changes needed": the model fits as a whole. The fit
        // log gives no count of layers; the "offloaded" line of a server load does.
        [Fact]
        public void Inkling_NoChangesNeeded_FitsWhole() {
            var r = FitReport.Parse(Log("inkling-fit-target-1024.log"));
            Assert.True(r.FitsWhole);
            Assert.Equal(9761, r.ProjectedMiB);
            Assert.Equal(11035, r.FreeMiB);
            Assert.Empty(r.Devices);
            Assert.Equal(-1, r.ExpertLayersOnCpu);
            Assert.Equal(-1, r.Layers);
            Assert.Null(r.FitRefusal);
        }

        // Older builds print llama_params_fit_impl (tools/fit-params/README.md): the text counts, not the name of the
        // function. A line can come with no time in front and with a CR at its end.
        [Fact]
        public void OtherFunctionName_NoTime_CrAtTheEnd() {
            var r = FitReport.Parse(new[] {
                "llama_params_fit_impl: projected to use 22926 MiB of device memory vs. 11035 MiB of free device memory\r",
                "llama_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 5070): 41 layers,   4929 MiB used,   6105 MiB free\r",
                "llama_params_fit_impl:   - CUDA0 (NVIDIA GeForce RTX 5070): 41 layers (29 overflowing),   9929 MiB used,   1105 MiB free\r",
            });
            Placement(r, 41, 29, 9929, 1105);
            Assert.Equal(22926, r.ProjectedMiB);
            Assert.Equal(11035, r.FreeMiB);
        }

        // Only the first "projected" line counts.
        [Fact]
        public void TheFirstProjectedLineCounts() {
            var r = FitReport.Parse(new[] {
                "common_params_fit_impl: projected to use 22926 MiB of device memory vs. 11035 MiB of free device memory",
                "common_params_fit_impl: projected to use 4489 MiB of device memory vs. 11035 MiB of free device memory",
            });
            Assert.Equal(22926, r.ProjectedMiB);
            Assert.Equal(11035, r.FreeMiB);
        }

        // With no GPU the fit prints the host memory (common/fit.cpp:408 and 411). That is no GPU placement.
        [Fact]
        public void HostMemoryLines_AreNotTheGpu() {
            var r = FitReport.Parse(new[] {
                "common_params_fit_impl: projected to use 30000 MiB of host memory vs. 65000 MiB of total host memory",
                "common_params_fit_impl: will leave 35000 >= 1024 MiB of system memory, no changes needed",
            });
            Assert.Equal(-1, r.ProjectedMiB);
            Assert.Equal(-1, r.FreeMiB);
            Assert.False(r.FitsWhole);
        }

        // Two GPUs: one entry for each, the last line of each (common/fit.cpp:965 and 973). The line of the free
        // memory of each device (common/fit.cpp:432, "total ... vs. target of") is no placement. "targets for free
        // memory can be met on all devices, no changes needed" (common/fit.cpp:454) is a whole fit.
        [Fact]
        public void TwoGpus_OneEntryEach_InTheirOrder() {
            var r = FitReport.Parse(new[] {
                "common_params_fit_impl:   - CUDA0 (RTX A): 12199 total,   9000 used,   3000 free vs. target of   1024",
                "common_params_fit_impl:   - CUDA0 (RTX A): 30 layers,   5000 MiB used,   6000 MiB free",
                "common_params_fit_impl:   - CUDA1 (RTX B): 11 layers,   2000 MiB used,   9000 MiB free",
                "common_params_fit_impl:   - CUDA0 (RTX A): 30 layers (10 overflowing),  10000 MiB used,   1100 MiB free",
                "common_params_fit_impl:   - CUDA1 (RTX B): 11 layers ( 2 overflowing),   7000 MiB used,   1500 MiB free",
            });
            Assert.Equal(2, r.Devices.Count);
            Assert.Equal("CUDA0 (RTX A)", r.Devices[0].Name);
            Assert.Equal(10, r.Devices[0].Overflowing);
            Assert.Equal("CUDA1 (RTX B)", r.Devices[1].Name);
            Assert.Equal(2, r.Devices[1].Overflowing);
            Assert.Equal(7000, r.Devices[1].UsedMiB);
            Assert.Equal(12, r.ExpertLayersOnCpu);
            Assert.Equal(17000, r.UsedMiB);
            Assert.Equal(2600, r.FreeAfterMiB);
            Assert.False(r.FitsWhole);

            var w = FitReport.Parse(new[] { "common_params_fit_impl: targets for free memory can be met on all devices, no changes needed" });
            Assert.True(w.FitsWhole);
        }

        // A model with no expert layers ends at the dense line (common/fit.cpp:828, then the return at 831): the line
        // has no count of overflowing layers. A free margin under 0 is read too.
        [Fact]
        public void DenseModel_TheLastLineHasNoOverflow() {
            var r = FitReport.Parse(new[] { "common_params_fit_impl:   - CUDA0 (RTX A): 33 layers,   7000 MiB used,    -12 MiB free" });
            Assert.Single(r.Devices);
            Assert.Equal(33, r.Devices[0].Layers);
            Assert.Equal(-1, r.Devices[0].Overflowing);
            Assert.Equal(-1, r.ExpertLayersOnCpu);
            Assert.Equal(7000, r.UsedMiB);
            Assert.Equal(-12, r.FreeAfterMiB);
        }

        // A fit that stopped (common/fit.cpp:996, with the reason of common/fit.cpp:551).
        [Fact]
        public void AFitThatStopped_GivesTheReason() {
            var r = FitReport.Parse(new[] { "common_fit_params: failed to fit params to free device memory: n_gpu_layers already set by user to 99, abort" });
            Assert.Equal("n_gpu_layers already set by user to 99, abort", r.FitRefusal);
            Assert.Empty(r.Devices);
        }

        // The lines of a server load, built from the format strings: "%s: offloaded %d/%d layers to GPU"
        // (src/llama-model.cpp:2148), "%s: %12s model buffer size = %8.2f MiB" (src/llama-model.cpp:2154),
        // "%s: %10s KV buffer size = %8.2f MiB" (src/llama-kv-cache.cpp:280) and "%s: %10s compute buffer size =
        // %8.2f MiB" (src/llama-context.cpp:907). Only the buffers of a GPU count. No saved server log yet.
        [Fact]
        public void ServerLoad_OffloadedLayers_AndTheGpuBuffers() {
            var r = FitReport.Parse(new[] {
                "load_tensors: offloaded 41/41 layers to GPU",
                "load_tensors:        CUDA0 model buffer size =  9000.50 MiB",
                "load_tensors:   CPU_Mapped model buffer size = 20000.00 MiB",
                "llama_kv_cache:      CUDA0 KV buffer size =  1500.00 MiB",
                "sched_reserve:      CUDA0 compute buffer size =   499.50 MiB",
                "sched_reserve:  CUDA_Host compute buffer size =    80.00 MiB",
            });
            Assert.Equal(41, r.GpuLayers);
            Assert.Equal(41, r.Layers);
            Assert.Equal(11000.0, r.GpuBufferMiB);
        }

        // The rule of Read-LoadMemory of Forge.ps1, which now calls this: any GPU backend, any case of the letters;
        // the debug and warning lines of a compute buffer (src/llama-context.cpp:633 and 636: "is", "of", no "=") and
        // the buffers of the CPU do not count.
        [Fact]
        public void GpuBuffers_TheRuleOfReadLoadMemory() {
            var r = FitReport.Parse(new[] {
                "load_tensors:      Vulkan0 model buffer size =  1234.25 MiB\r",
                "llama_context:      cuda1 compute buffer size =    10.50 MiB",
                "sched_reserve:      CUDA0 compute buffer size is   499.5000 MiB, matches expectation of 499.5000 MiB",
                "sched_reserve:      CUDA0 compute buffer size of   499.5000 MiB, does not match expectation of 400.0000 MiB",
                "load_tensors:          CPU model buffer size =   100.00 MiB",
                "load_tensors:        ROCm0 model buffer size =     1.00 MiB",
                "load_tensors:        SYCL0 model buffer size =     2.00 MiB",
                "not a buffer line",
            });
            Assert.Equal(1247.75, r.GpuBufferMiB);
            Assert.Equal(-1, r.GpuLayers);
        }

        [Fact]
        public void NoLines_AndNullLines_GiveNoValues() {
            foreach (var r in new[] { FitReport.Parse(null), FitReport.Parse(new string[0]), FitReport.Parse(new string[] { null, "" }) }) {
                Assert.Equal(-1, r.GpuLayers);
                Assert.Equal(-1, r.Layers);
                Assert.Equal(-1, r.ProjectedMiB);
                Assert.Equal(-1, r.FreeMiB);
                Assert.Equal(-1, r.ExpertLayersOnCpu);
                Assert.Equal(-1, r.UsedMiB);
                Assert.Equal(-1, r.FreeAfterMiB);
                Assert.Equal(0.0, r.GpuBufferMiB);
                Assert.False(r.FitsWhole);
                Assert.Null(r.FitRefusal);
                Assert.Empty(r.Devices);
            }
        }
    }
}
