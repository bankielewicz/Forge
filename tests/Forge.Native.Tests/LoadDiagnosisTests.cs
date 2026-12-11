using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Forge.Native.Tests {
    // LoadDiagnosis gives one cause for a failed load (plan claim 2, LC-2.1, 2.2, 2.5, 2.6). The logs in logs\ are
    // trimmed copies of Bryan's computer, 2026-12-10 (the error lines and the warning of the fit, nothing else):
    // qwen-km-oom (Forge's Server page), inkling-cuda-oom-gpu-had-room and missing-file (llama-server run directly).
    // The facts of that day were measured in the minute of the Inkling failure: nvidia-smi 10146 MiB free of 12227,
    // commit 1.9 GB free of 124.4 GB (1946 of 127386 MiB), vmmemWSL 62.0 GB and sqlservr 28.2 GB private. The Qwen
    // failure came approximately 20 minutes before, with no facts of its own minute: its tests use the same facts.
    public class LoadDiagnosisTests {
        static string[] Log(string name) {
            return File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "logs", name));
        }

        static LoadLog Collect(IEnumerable<string> lines) {
            var l = new LoadLog();
            foreach (var s in lines) l.Add(s);
            return l;
        }

        static MemoryFacts Facts(long gpuFree, long commitFree, int gpus = 1) {
            var f = new MemoryFacts();
            f.GpuFreeMiB = gpuFree; f.GpuTotalMiB = 12227; f.GpuCount = gpus;
            f.CommitFreeMiB = commitFree; f.CommitLimitMiB = 127386;
            f.RamFreeMiB = 30720; f.RamTotalMiB = 97587;
            f.LargestPrograms = new[] { "vmmemWSL 62.0 GB", "sqlservr 28.2 GB" };
            return f;
        }

        const string CommitRemedy = "Stop a program that holds memory, make the page file larger, or set Load mode to mmap (it needs less commit memory, but reads a prompt at less than half the speed). Then press Start again.";
        const string InklingLine = "0.00.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 8469.32 MiB on device 0: cudaMalloc failed: out of memory";

        // LC-2.1: the GPU had room for the allocation, and the commit memory was under the floor: likely the commit.
        [Fact]
        public void Inkling_GpuHadRoom_CommitShort_IsLikelyTheCommit() {
            var r = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(10146, 1946));
            Assert.Equal(LoadCause.CommitMemoryShort, r.Cause);
            Assert.Equal("Likely cause: Windows had too little commit memory left. The load asked for 8.3 GB on the GPU, and the GPU had 9.9 GB free. Windows had 1.9 GB of commit memory free of 124.4 GB. The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.", r.Text);
            Assert.Equal(CommitRemedy, r.Remedy);
            Assert.Equal(InklingLine, r.Line);
        }

        // The first error line of this log is the warning of the fit; with the level letters, a warning is not an
        // error line. The last error line ("exiting due to model loading error") is no cause.
        [Fact]
        public void Qwen_TheSameFacts_IsLikelyTheCommit() {
            var r = LoadDiagnosis.Classify(Collect(Log("qwen-km-oom.log")), 1, Facts(10146, 1946));
            Assert.Equal(LoadCause.CommitMemoryShort, r.Cause);
            Assert.StartsWith("Likely cause: Windows had too little commit memory left. The load asked for 6.8 GB on the GPU, and the GPU had 9.9 GB free.", r.Text);
            Assert.Contains("allocating 6937.78 MiB on device 0: cudaMalloc failed", r.Line);
        }

        // Less free GPU memory than the load asked for: the GPU was full.
        [Fact]
        public void Inkling_LessGpuMemory_IsGpuMemoryFull() {
            var r = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(5000, 30720));
            Assert.Equal(LoadCause.GpuMemoryFull, r.Cause);
            Assert.Equal("The GPU had too little free memory. The load asked for 8.3 GB on the GPU, and the GPU had 4.9 GB free. Windows had 30.0 GB of commit memory free of 124.4 GB.", r.Text);
            Assert.Equal("Put fewer layers on the GPU, make the context smaller, or stop a program that uses the GPU. Then press Start again.", r.Remedy);
        }

        // Room on the GPU and enough commit memory: the cause is not known, and the text gives the numbers.
        [Fact]
        public void Inkling_GpuHadRoom_CommitSufficient_IsUnknownWithTheNumbers() {
            var r = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(10146, 30720));
            Assert.Equal(LoadCause.Unknown, r.Cause);
            Assert.Equal("The GPU could not allocate 8.3 GB. The GPU had 9.9 GB free. Windows had 30.0 GB of commit memory free of 124.4 GB.", r.Text);
            Assert.Equal("The log has the details.", r.Remedy);
            Assert.Equal(InklingLine, r.Line);
        }

        // Exactly at the floor is not under it (an allocation smaller than the floor, so that only the floor decides).
        [Fact]
        public void CommitAtTheFloor_IsNotShort() {
            var small = new List<string> { "0.00.968.863 E ggml_backend_cuda_buffer_type_alloc_buffer: allocating 2000.00 MiB on device 0: cudaMalloc failed: out of memory" };
            var r = LoadDiagnosis.Classify(Collect(small), 1, Facts(10146, LaunchLimits.CommitFloorMiB));
            Assert.Equal(LoadCause.Unknown, r.Cause);
            var s = LoadDiagnosis.Classify(Collect(small), 1, Facts(10146, LaunchLimits.CommitFloorMiB - 1));
            Assert.Equal(LoadCause.CommitMemoryShort, s.Cause);
        }

        // Section 7 of the brief (2026-12-10): GPU memory counts against the commit memory (with mmap the commit of a load
        // was the GPU part plus about 1.7 GB). So the commit memory is short also above the floor, when it is under the
        // size of the allocation that failed (8469.32 MiB here); at that size or more the cause is not known.
        [Fact]
        public void CommitUnderTheAllocation_AboveTheFloor_IsLikelyTheCommit() {
            var r = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(10146, 8000));
            Assert.Equal(LoadCause.CommitMemoryShort, r.Cause);
            Assert.StartsWith("Likely cause: Windows had too little commit memory left. The load asked for 8.3 GB on the GPU, and the GPU had 9.9 GB free. Windows had 7.8 GB of commit memory free", r.Text);
            Assert.Equal(LoadCause.CommitMemoryShort, LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(10146, 8469)).Cause);
            Assert.Equal(LoadCause.Unknown, LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(10146, 8470)).Cause);
        }

        // The same line is printed for each buffer of the GPU: the buffers that this load had taken before do not
        // count as room.
        [Fact]
        public void TheGpuBuffersBefore_AreNoRoom() {
            var lines = new List<string> {
                "0.00.700.000 I load_tensors:        CUDA0 model buffer size =  3000.00 MiB",
                InklingLine,
            };
            var r = LoadDiagnosis.Classify(Collect(lines), 1, Facts(10146, 1946));
            Assert.Equal(LoadCause.GpuMemoryFull, r.Cause);
            Assert.StartsWith("The GPU had too little free memory. The load asked for 8.3 GB on the GPU, and the GPU had 7.0 GB free (9.9 GB before the start, less 2.9 GB that this load had taken).", r.Text);
        }

        // A fact that is not known, or several cards (the order of nvidia-smi and of CUDA can differ): Unknown, with
        // the numbers that are known.
        [Fact]
        public void GpuNotKnown_OrSeveralCards_IsUnknown() {
            foreach (var f in new[] { Facts(-1, 1946), Facts(10146, 1946, 2) }) {
                var r = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, f);
                Assert.Equal(LoadCause.Unknown, r.Cause);
                Assert.Equal("The GPU could not allocate 8.3 GB. The free memory of that GPU is not known. Windows had 1.9 GB of commit memory free of 124.4 GB.", r.Text);
            }
            var n = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, null);
            Assert.Equal(LoadCause.Unknown, n.Cause);
            Assert.Equal("The GPU could not allocate 8.3 GB. The free memory of that GPU is not known.", n.Text);
            var c = LoadDiagnosis.Classify(Collect(Log("inkling-cuda-oom-gpu-had-room.log")), 1, Facts(10146, -1));
            Assert.Equal(LoadCause.Unknown, c.Cause);
            Assert.Equal("The GPU could not allocate 8.3 GB. The GPU had 9.9 GB free.", c.Text);
        }

        // LC-2.1: the log of the file that is gone names the picture file, the first file that failed
        // (ggml/src/gguf.cpp:1017).
        [Fact]
        public void MissingFile_NamesThePictureFile() {
            var r = LoadDiagnosis.Classify(Collect(Log("missing-file.log")), 1, Facts(11035, 30720));
            Assert.Equal(LoadCause.FileMissing, r.Cause);
            Assert.Equal(@"A file of the model is not on the disk: C:\Models\unsloth\Qwen4-35B-A3B-GGUF\mmproj-BF16.gguf", r.Text);
            Assert.Equal("Press Rescan and select the model again. For a picture file, put it back or turn Images off.", r.Remedy);
        }

        [Theory]
        [InlineData(@"C:\Users\O'Neil\m.gguf")]
        [InlineData(@"C:\Users\O'Neil\Sam's model.gguf")]
        [InlineData(@"C:\Models\Dogs' (small)\m.gguf")]
        public void MissingFile_ApostrophesInThePath_KeepTheWholePath(string path) {
            var line = $"E gguf_init_from_file: failed to open GGUF file '{path}' (No such file or directory)";
            var r = LoadDiagnosis.Classify(Collect(new[] { line }), 1, null);
            Assert.Equal(LoadCause.FileMissing, r.Cause);
            Assert.Equal("A file of the model is not on the disk: " + path, r.Text);
            Assert.Equal(line, r.Line);
        }

        [Fact]
        public void UnknownArchitecture_LeadingApostrophe_IsNotAnEmptyName() {
            var line = "E llama_model_load: error loading model: unknown model architecture: ''qwen9'";
            var r = LoadDiagnosis.Classify(Collect(new[] { line }), 1, null);
            Assert.Equal(LoadCause.LlamaTooOld, r.Cause);
        }

        // The two texts of Add-ServerLog of Forge.ps1, with the same words (src/llama.cpp:374 with
        // src/llama-model.cpp:436).
        [Fact]
        public void UnknownArchitecture_TheTwoTextsOfToday() {
            var a = LoadDiagnosis.Classify(new[] { "0.00.900.100 E llama_model_load: error loading model: unknown model architecture: ''" }, 0, 1, null);
            Assert.Equal(LoadCause.NotAModel, a.Cause);
            Assert.Equal("This file is not a model (for example an \"imatrix\" data file).", a.Text);
            Assert.Equal("Select a different file.", a.Remedy);
            var b = LoadDiagnosis.Classify(new[] { "0.00.900.100 E llama_model_load: error loading model: unknown model architecture: 'qwen9'" }, 0, 1, null);
            Assert.Equal(LoadCause.LlamaTooOld, b.Cause);
            Assert.Equal("This llama.cpp is too old for this model, or the file is not a model.", b.Text);
            Assert.Equal("Update llama.cpp, or select a different file.", b.Remedy);
        }

        // LC-2.6: no line and exit code 0xC0000135 (STATUS_DLL_NOT_FOUND).
        [Fact]
        public void NoLine_DllNotFound_IsDllMissing() {
            var r = LoadDiagnosis.Classify(new LoadLog(), LoadDiagnosis.DllNotFound, null);
            Assert.Equal(LoadCause.DllMissing, r.Cause);
            Assert.Equal("A DLL of llama.cpp is missing (exit code 0xC0000135).", r.Text);
            Assert.Equal("Build llama.cpp again, or download the llama.cpp programs again on the Setup page.", r.Remedy);
            Assert.Equal("", r.Line);
        }

        // No line and another exit code: the text of today.
        [Fact]
        public void NoLine_OtherCode_IsTheExitCode() {
            var r = LoadDiagnosis.Classify(new LoadLog(), 1, Facts(10146, 1946));
            Assert.Equal(LoadCause.Unknown, r.Cause);
            Assert.Equal("Exited with code 1", r.Text);
            Assert.Equal("", r.Remedy);
        }

        // LC-2.4 (the C# part): a first error line that the table does not know is the text, as it is. Forge.ps1
        // masks it before it shows it.
        [Fact]
        public void AnUnknownFirstLine_IsTheText() {
            var line = "0.00.100.000 E srv  load_model: something new went wrong";
            var r = LoadDiagnosis.Classify(Collect(new[] { line, "0.00.200.000 E srv  server_run_i: exiting due to model loading error" }), 1, null);
            Assert.Equal(LoadCause.Unknown, r.Cause);
            Assert.Equal(line, r.Text);
            Assert.Equal(line, r.Line);
            Assert.Equal("The log has the details.", r.Remedy);
        }

        // A log with no level letters (an older build, or a server with no log prefix): the words of today's rule
        // decide what an error line is; the warning of the fit then comes first, and the first line that the table
        // knows still decides.
        [Fact]
        public void NoLevelLetters_TheFirstKnownLineDecides() {
            var bare = Log("qwen-km-oom.log").Select(s => s.Substring(s.IndexOf(' ', s.IndexOf(' ') + 1) + 1)).ToList();
            Assert.StartsWith("common_fit_params: failed to fit params", bare[0]);
            var log = Collect(bare);
            Assert.Equal(bare[0], log.ErrorLines[0]);
            var r = LoadDiagnosis.Classify(log, 1, Facts(10146, 1946));
            Assert.Equal(LoadCause.CommitMemoryShort, r.Cause);
        }

        // LC-2.2: the first error line stays when 200 lines follow; at most Keep lines are kept.
        [Fact]
        public void TheFirstLineStays_When200LinesFollow() {
            var lines = new List<string>(Log("missing-file.log"));
            for (int i = 0; i < 200; i++) lines.Add("0.01.000.000 E srv  some error line " + i);
            var log = Collect(lines);
            Assert.Equal(LoadLog.Keep, log.ErrorLines.Count);
            Assert.Contains("mmproj-BF16.gguf", log.ErrorLines[0]);
            Assert.Equal(LoadCause.FileMissing, LoadDiagnosis.Classify(log, 1, null).Cause);
        }

        // The collector: only E lines when the log has level letters; a line with no prefix after such lines (the
        // continuation of a message, common/log.cpp:125) is no error line; the GPU buffers count only before the first
        // error line; Reset forgets all.
        [Fact]
        public void TheCollector_LevelsContinuationBuffersReset() {
            var log = new LoadLog();
            log.Add(null);
            log.Add("");
            log.Add("0.00.100.000 I load_tensors:        CUDA0 model buffer size =  1000.50 MiB");
            log.Add("0.00.100.001 W common_fit_params: failed to fit params to free device memory: n_gpu_layers already set by user to 99, abort");
            log.Add("an error line with no prefix: a continuation");
            log.Add("0.00.100.002 D a failed debug line");
            log.Add("E srv  load_model: an error with a prefix and no time");
            log.Add("0.00.100.003 I llama_kv_cache:      CUDA0 KV buffer size =   500.00 MiB");
            Assert.Equal(new[] { "E srv  load_model: an error with a prefix and no time" }, log.ErrorLines.ToArray());
            Assert.Equal(1000.5, log.GpuMiBBefore);
            log.Reset();
            Assert.Empty(log.ErrorLines);
            Assert.Equal(0.0, log.GpuMiBBefore);
            log.Add("not enough memory for the model");
            Assert.Single(log.ErrorLines);
        }

        [Fact]
        public void MemoryFacts_NotKnownIsMinusOne() {
            var f = new MemoryFacts();
            Assert.Equal(-1, f.GpuFreeMiB);
            Assert.Equal(-1, f.GpuTotalMiB);
            Assert.Equal(-1, f.GpuCount);
            Assert.Equal(-1, f.CommitFreeMiB);
            Assert.Equal(-1, f.CommitLimitMiB);
            Assert.Equal(-1, f.RamFreeMiB);
            Assert.Equal(-1, f.RamTotalMiB);
            Assert.Empty(f.LargestPrograms);
            Assert.Equal(4096, LaunchLimits.CommitFloorMiB);
        }

        // The GB of Forge: 1 GB = 1024 MiB, one decimal, a point in every culture.
        [Fact]
        public void Gb_OneDecimal_InvariantCulture() {
            var keep = System.Globalization.CultureInfo.CurrentCulture;
            try {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                Assert.Equal("9.7 GB", LoadDiagnosis.Gb(9929));
                Assert.Equal("0.0 GB", LoadDiagnosis.Gb(0));
            } finally { System.Globalization.CultureInfo.CurrentCulture = keep; }
        }
    }
}
