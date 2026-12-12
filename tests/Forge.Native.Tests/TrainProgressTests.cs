// The six saved lines are the examples of the trainer contract, part 3.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Xunit;

namespace Forge.Native.Tests {
    public class TrainProgressTests {
        static string[] Lines() {
            return File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "data", "train-events.txt"));
        }

        const string Step = "{\"forge\":1,\"event\":\"step\",\"step\":1,\"of\":3,\"loss\":";
        const string Error = "{\"forge\":1,\"event\":\"error\",\"kind\":\"";

        [Theory]
        [InlineData("en-US")]
        [InlineData("fr-FR")]
        public void SavedLines_ReadEveryFieldInEitherCulture(string culture) {
            var before = CultureInfo.CurrentCulture;
            try {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                var lines = Lines();
                Assert.Equal(6, lines.Length);
                Assert.Equal("phase", TrainProgress.Parse(lines[0]).Event);
                Assert.Equal("load", TrainProgress.Parse(lines[0]).Phase);
                Assert.Equal("train", TrainProgress.Parse(lines[1]).Phase);
                var step = TrainProgress.Parse(lines[2]);
                Assert.Equal("step", step.Event);
                Assert.Equal(21, step.Step);
                Assert.Equal(50, step.Of);
                Assert.Equal(1.42, step.Loss);
                Assert.Equal(7780, step.GpuMiB);
                Assert.Equal(7.3, step.Seconds);
                Assert.Equal("save", TrainProgress.Parse(lines[3]).Phase);
                var done = TrainProgress.Parse(lines[4]);
                Assert.Equal("done", done.Event);
                Assert.Equal(@"C:\Models\_train\runs\gsm8k-tune\adapter", done.Adapter);
                Assert.Equal(0.88, done.Loss);
                var error = TrainProgress.Parse(lines[5]);
                Assert.Equal("error", error.Event);
                Assert.Equal("gpu-memory", error.Kind);
                Assert.Equal("CUDA out of memory. Tried to allocate 64.00 MiB.", error.Text);
                Assert.Equal(2.0, TrainProgress.Parse(Step + "2}").Loss);
                Assert.Equal(1e+16, TrainProgress.Parse(Step + "1e+16}").Loss);
            } finally {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Fact]
        public void Adapter_ReadsQuotesBackslashesAndUnicodePairs() {
            string line = "{\"forge\":1,\"event\":\"done\",\"adapter\":\"C:\\\\a\\\"b\\/\\u00e9\\ud83d\\ude80\",\"loss\":0}";
            Assert.Equal("C:\\a\"b/\u00e9\ud83d\ude80", TrainProgress.Parse(line).Adapter);
        }

        [Fact]
        public void Text_ReadsEachControlEscape() {
            string line = "{\"forge\":1,\"event\":\"done\",\"adapter\":\"C:\\\\a\\b\\f\\n\\r\\t\",\"loss\":0}";
            Assert.Equal("C:\\a\b\f\n\r\t", TrainProgress.Parse(line).Adapter);
        }

        [Fact]
        public void Step_MissingReadingsDifferFromZero() {
            var step = TrainProgress.Parse(Step + "2}");
            Assert.Equal(-1, step.GpuMiB);
            Assert.Equal(-1, step.Seconds);
            var cpu = TrainProgress.Parse(Step + "2,\"gpuMiB\":0}");
            Assert.Equal(0, cpu.GpuMiB);
            Assert.Equal(-1, cpu.Seconds);
            var timed = TrainProgress.Parse(Step + "2,\"seconds\":0.0}");
            Assert.Equal(-1, timed.GpuMiB);
            Assert.Equal(0, timed.Seconds);
        }

        [Fact]
        public void Step_ReadsTheLargestGpuValueAndKeepsAStepWithoutOne() {
            var largest = TrainProgress.Parse(Step + "2,\"gpuMiB\":9223372036854775807}");
            Assert.Equal(long.MaxValue, largest.GpuMiB);
            Assert.Null(TrainProgress.Parse(Step + "2,\"gpuMiB\":9223372036854775808}"));
            var missing = TrainProgress.Parse(Step + "2}");
            Assert.Equal("step", missing.Event);
            Assert.Equal(1, missing.Step);
            Assert.Equal(3, missing.Of);
            Assert.Equal(2, missing.Loss);
            Assert.Equal(-1, missing.GpuMiB);
        }

        [Fact]
        public void ExtraFields_IgnoreOnlySimpleValues() {
            string extra = ",\"flag\":true,\"off\":false,\"empty\":null,\"n\":2,\"note\":\"{[]}\"}";
            Assert.Equal(2, TrainProgress.Parse(Step + "2" + extra).Loss);
            Assert.Null(TrainProgress.Parse(Step + "2,\"extra\":[]}"));
            Assert.Null(TrainProgress.Parse(Step + "2,\"extra\":{}}"));
        }

        [Fact]
        public void LogLines_DoNotHideTheNextEvent() {
            Assert.Null(TrainProgress.Parse("UserWarning: PyTorch was not compiled with flash attention."));
            Assert.Null(TrainProgress.Parse(new string('x', 100000)));
            Assert.Null(TrainProgress.Parse("{" + new string(' ', 99999)));
            Assert.Null(TrainProgress.Parse("{\"bad\":\"\ud800\"}"));
            Assert.Equal("train", TrainProgress.Parse(Lines()[1]).Phase);
            Assert.Null(TrainProgress.Parse(Lines()[4], true));
            Assert.Equal("done", TrainProgress.Parse(Lines()[4], false).Event);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("[]")]
        [InlineData("[{}]")]
        [InlineData("{}")]
        [InlineData("null")]
        [InlineData("{\"event\":\"phase\",\"phase\":\"train\"}")]
        [InlineData("{\"forge\":2,\"event\":\"phase\",\"phase\":\"train\"}")]
        [InlineData("{\"forge\":\"1\",\"event\":\"phase\",\"phase\":\"train\"}")]
        [InlineData("{\"event\":\"phase\",\"forge\":1,\"phase\":\"train\"}")]
        [InlineData("{\"forge\":1,\"event\":\"phase\",\"phase\":\"train\",\"phase\":\"save\"}")]
        [InlineData("{\"forge\":1,\"event\":\"phase\",\"phase\":\"train\"} trailing")]
        [InlineData("{\"forge\":1,\"event\":\"wait\"}")]
        [InlineData("{\"forge\":1,\"event\":\"phase\"}")]
        [InlineData("{\"forge\":1,\"event\":\"phase\",\"phase\":\"test\"}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"step\":1,\"of\":3}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"of\":3,\"step\":1,\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"of\":3,\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"step\":1,\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"step\":0,\"of\":3,\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"step\":4,\"of\":3,\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"step\",\"step\":1.5,\"of\":3,\"loss\":2}")]
        [InlineData(Step + "\"2\"}")]
        [InlineData(Step + "null}")]
        [InlineData(Step + "1e400}")]
        [InlineData(Step + "NaN}")]
        [InlineData(Step + "2,\"gpuMiB\":-1}")]
        [InlineData(Step + "2,\"gpuMiB\":1.5}")]
        [InlineData(Step + "2,\"seconds\":\"7.3\"}")]
        [InlineData(Step + "2,\"seconds\":-1}")]
        [InlineData("{\"forge\":1,\"event\":\"done\",\"adapter\":\"C:\\\\a\"}")]
        [InlineData("{\"forge\":1,\"event\":\"done\",\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"done\",\"adapter\":\"\",\"loss\":2}")]
        [InlineData("{\"forge\":1,\"event\":\"error\",\"text\":\"error\"}")]
        [InlineData(Error + "disk\"}")]
        [InlineData(Error + "disk\",\"text\":false}")]
        [InlineData(Error + "disk\",\"text\":\"\\ud800\"}")]
        [InlineData(Error + "disk\",\"text\":\"a\nb\"}")]
        [InlineData(Error + "disk\",\"text\":\"a\rb\"}")]
        [InlineData(Error + "disk\",\"text\":\"a\r\nb\"}")]
        public void InvalidLine_IsLogText(string line) {
            Assert.Null(TrainProgress.Parse(line));
        }

        static void CheckDiskError(string encoded, string expected) {
            var last = TrainProgress.Parse(Error + "disk\",\"text\":\"" + encoded + "\"}");
            Assert.NotNull(last);
            Assert.Equal("error", last.Event);
            Assert.Equal("disk", last.Kind);
            Assert.Equal(expected, last.Text);
            var end = TrainProgress.End(1, last);
            Assert.Equal("failed", end.State);
            Assert.Equal("disk", end.Kind);
            Assert.Equal("The disk is full.", end.Cause);
            Assert.Equal("Free space on the disk and try again.", end.Remedy);
        }

        [Fact]
        public void RawLoneSurrogate_InErrorTextLeavesTheNextEventReadable() {
            string lone = new string((char)0xd800, 1);
            Assert.Null(TrainProgress.Parse(Error + "disk\",\"text\":\"" + lone + "\"}"));
            CheckDiskError("full", "full");
        }

        [Theory]
        [InlineData("a\\nb", "a b")]
        [InlineData("a\\rb", "a b")]
        [InlineData("a\\r\\nb", "a b")]
        [InlineData("a\\r\\n\\r\\n\\n\\rb", "a    b")]
        [InlineData(" a\\tb ", " a\tb ")]
        public void ErrorText_ReplacesEachEscapedLineEndWithOneSpace(string encoded, string expected) {
            CheckDiskError(encoded, expected);
        }

        [Fact]
        public void ErrorText_CleansLineEndsBeforeTheCut() {
            string prefix = new string('a', 298);
            CheckDiskError(prefix + "\\r\\nbc", prefix + " b");
            CheckDiskError(prefix + "b\\r\\nc", prefix + "b ");
        }

        [Fact]
        public void ErrorText_CountsAUnicodePairAsOneCharacter() {
            string start = Error + "disk\",\"text\":\"" + new string('a', 299);
            Assert.Equal(301, TrainProgress.Parse(start + "\\ud83d\\ude80\"}").Text.Length);
            CheckDiskError(new string('a', 299) + "bc", new string('a', 299) + "b");
        }

        [Fact]
        public void ErrorText_KeepsTheWholePairAtTheCut() {
            string prefix = new string('a', 299);
            CheckDiskError(prefix + "\\ud83d\\ude80more", prefix + "\ud83d\ude80");
        }

        [Fact]
        public void ErrorText_KeepsThreeHundredPairs() {
            string pairs = string.Concat(Enumerable.Repeat("\ud83d\ude80", 300));
            CheckDiskError(pairs + "more", pairs);
        }

        [Fact]
        public void ErrorText_DropsAPairBeyondTheCut() {
            string prefix = new string('a', 300);
            CheckDiskError(prefix + "\\ud83d\\ude80", prefix);
        }

        [Theory]
        [InlineData("gpu-memory", "The GPU memory was full.", "Close programs that use the GPU, or select a smaller model.")]
        [InlineData("no-gpu", "PyTorch finds no GPU.", "Check that PyTorch can use your NVIDIA GPU.")]
        [InlineData("no-rows", "The data has too few usable rows for one step.", "Check the columns or select another dataset.")]
        [InlineData("missing-file", "A file is missing.", "Download the missing model or data files again.")]
        [InlineData("disk", "The disk is full.", "Free space on the disk and try again.")]
        [InlineData("other", "The cause is not known.", "Check the last lines of the log.")]
        [InlineData("new-kind", "The cause is not known.", "Check the last lines of the log.")]
        public void Error_ShowsOneCauseAndOneRemedy(string kind, string cause, string remedy) {
            var last = TrainProgress.Parse(Error + kind + "\",\"text\":\"<untrusted>\"}");
            Assert.Equal("<untrusted>", last.Text);
            Assert.Equal(kind == "new-kind" ? "other" : kind, last.Kind);
            Assert.Equal(cause, last.Cause);
            Assert.Equal(remedy, last.Remedy);
            var end = TrainProgress.End(1, last);
            Assert.Equal("failed", end.State);
            Assert.Equal(last.Kind, end.Kind);
            Assert.Equal(cause, end.Cause);
            Assert.Equal(remedy, end.Remedy);
        }

        [Fact]
        public void GpuMemory_ThePageCanNameTheStep() {
            var end = TrainProgress.End(1, TrainProgress.Parse(Lines()[5]), 3);
            Assert.Equal("The run stopped at step 3: the GPU memory was full.", end.Cause);
            Assert.Equal("Close programs that use the GPU, or select a smaller model.", end.Remedy);
        }

        [Fact]
        public void Done_NeedsExitZeroAndTheDoneEvent() {
            var end = TrainProgress.End(0, TrainProgress.Parse(Lines()[4]));
            Assert.Equal("done", end.State);
            Assert.Null(end.Kind);
            Assert.Null(end.Cause);
            Assert.Null(end.Remedy);
        }

        [Fact]
        public void ExitTwo_WithNoEventMeansWrongArguments() {
            var end = TrainProgress.End(2, null);
            Assert.Equal("failed", end.State);
            Assert.Equal("arguments", end.Kind);
            Assert.Equal("The arguments are wrong.", end.Cause);
            Assert.Equal("Check the message from the trainer in the log.", end.Remedy);
        }

        [Theory]
        [InlineData(0, -1)]
        [InlineData(1, -1)]
        [InlineData(9, -1)]
        [InlineData(0, 2)]
        [InlineData(0, 5)]
        [InlineData(1, 3)]
        [InlineData(1, 4)]
        [InlineData(2, 5)]
        [InlineData(9, 4)]
        public void MissingOrConflictingEnd_LeavesTheCauseUnknown(int exitCode, int index) {
            var last = index < 0 ? null : TrainProgress.Parse(Lines()[index]);
            var end = TrainProgress.End(exitCode, last);
            Assert.Equal("not known", end.State);
            Assert.Null(end.Kind);
            Assert.Equal("The cause is not known.", end.Cause);
            Assert.Equal("Check the last lines of the log.", end.Remedy);
        }
    }
}
