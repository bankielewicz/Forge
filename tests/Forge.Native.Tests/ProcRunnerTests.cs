using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Native.Tests {
    public class ProcRunnerTests {
        static List<string> RunToEnd(LlamaProcRunner r) {
            Assert.True(r.P.WaitForExit(30000));
            r.WaitOutput(10000);
            return r.Lines.ToList();
        }

        [Fact]
        public void LinesOfOutputAndErrorArrive_AndALastLineWithNoEnd() {
            var r = new LlamaProcRunner();
            r.Start(Child.Pwsh, Child.Cmd("[Console]::Out.Write('one' + [char]10 + 'two'); [Console]::Error.Write('bad' + [char]10)"), Child.Temp, "");
            var lines = RunToEnd(r);
            Assert.Contains("one", lines);
            Assert.Contains("two", lines);
            Assert.Contains("bad", lines);
            Assert.Equal(0, r.ExitCode);
            Assert.False(r.Running);
        }

        [Fact]
        public void SplitOnCr_ALoneCarriageReturnEndsALine() {
            var r = new LlamaProcRunner();
            r.Start(Child.Pwsh, Child.Cmd("[Console]::Out.Write('a' + [char]13 + 'b' + [char]13 + [char]10 + 'c' + [char]10)"), Child.Temp, "");
            Assert.Equal(new[] { "a", "b", "c" }, RunToEnd(r));
        }

        [Fact]
        public void NoSplitOnCr_OnlyALineFeedEndsALine() {
            var r = new LlamaProcRunner { SplitOnCr = false };
            r.Start(Child.Pwsh, Child.Cmd("[Console]::Out.Write('a' + [char]13 + 'b' + [char]13 + [char]10 + 'c' + [char]10)"), Child.Temp, "");
            Assert.Equal(new[] { "a\rb", "c" }, RunToEnd(r));
        }

        [Fact]
        public void Environment_SetRemoveAndTheKey() {
            Environment.SetEnvironmentVariable("FORGE_TEST_GONE", "here");
            try {
                var env = new Hashtable { { "FORGE_TEST_GONE", null }, { "FORGE_TEST_SET", "b2" } };
                var r = new LlamaProcRunner();
                r.Start(Child.Pwsh, Child.Cmd("'[' + $env:FORGE_TEST_GONE + '][' + $env:FORGE_TEST_SET + '][' + $env:LLAMA_API_KEY + ']'"), Child.Temp, "fake-key-123", env);
                Assert.Contains("[][b2][fake-key-123]", RunToEnd(r));
            } finally { Environment.SetEnvironmentVariable("FORGE_TEST_GONE", null); }
        }

        [Fact]
        public void NoKey_GivesNoKeyVariable() {
            // the child says only whether the name is set, never a value: a real key must not reach a log. The
            // name is removed through the table, so a key in the environment of the test cannot count.
            var env = new Hashtable { { "LLAMA_API_KEY", null } };
            var r = new LlamaProcRunner();
            r.Start(Child.Pwsh, Child.Cmd("if ($env:LLAMA_API_KEY) { 'key: set' } else { 'key: none' }"), Child.Temp, null, env);
            Assert.Contains("key: none", RunToEnd(r));
            var r2 = new LlamaProcRunner();
            r2.Start(Child.Pwsh, Child.Cmd("if ($env:LLAMA_API_KEY) { 'key: set' } else { 'key: none' }"), Child.Temp, "", env);
            Assert.Contains("key: none", RunToEnd(r2));
        }

        [Fact]
        public void ExitCode_OfTheChild() {
            var r = new LlamaProcRunner();
            Assert.Equal(0, r.ExitCode);
            Assert.False(r.Running);
            r.Start(Child.Pwsh, Child.Cmd("exit 3"), Child.Temp, "");
            RunToEnd(r);
            Assert.Equal(3, r.ExitCode);
        }

        [Fact]
        public void Stop_EndsTheChild() {
            var r = new LlamaProcRunner();
            r.Start(Child.Pwsh, Child.Cmd("Start-Sleep -Seconds 60"), Child.Temp, "");
            Assert.True(r.Running);
            r.Stop();
            Assert.True(r.P.WaitForExit(10000));
            Assert.False(r.Running);
            r.Stop();
        }

        [Fact]
        public void Protected_StopDoesNothing() {
            var r = new LlamaProcRunner();
            r.Start(Child.Pwsh, Child.Cmd("Start-Sleep -Seconds 60"), Child.Temp, "");
            try {
                r.Protected = true;
                r.Stop();
                Assert.False(r.P.WaitForExit(1500));
                Assert.True(r.Running);
            } finally { r.Protected = false; r.Stop(); }
            Assert.True(r.P.WaitForExit(10000));
        }

        [Fact]
        public void BeforeAStart_StopAndWaitOutputDoNothing() {
            var r = new LlamaProcRunner();
            r.Stop();
            r.WaitOutput(10);
            Assert.Empty(r.Lines);
        }

        [Fact]
        public void OnStart_GivesTheJobError() {
            var r = new LlamaProcRunner { OnStart = p => "not in the job (a test)" };
            r.Start(Child.Pwsh, Child.Cmd("exit 0"), Child.Temp, "");
            Assert.Equal("not in the job (a test)", r.JobError);
            RunToEnd(r);
            r.OnStart = p => throw new InvalidOperationException("the hook failed");
            r.Start(Child.Pwsh, Child.Cmd("exit 0"), Child.Temp, "");
            Assert.Equal("the hook failed", r.JobError);
            RunToEnd(r);
            r.OnStart = p => null;
            r.Start(Child.Pwsh, Child.Cmd("exit 0"), Child.Temp, "");
            Assert.Equal("", r.JobError);
            RunToEnd(r);
        }

        [Fact]
        public void OnStart_GetsTheStartedProcess() {
            int seen = 0;
            var r = new LlamaProcRunner { OnStart = p => { seen = p.Id; return ""; } };
            r.Start(Child.Pwsh, Child.Cmd("exit 0"), Child.Temp, "");
            Assert.Equal(r.P.Id, seen);
            RunToEnd(r);
        }

        static readonly string[] Events = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "data", "train-events.txt"));
        const string Checksum = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        static void Start(LlamaProcRunner r, string command, string directory = null) {
            var env = new Hashtable { { "LLAMA_API_KEY", null }, { "HF_TOKEN", null }, { "HUGGING_FACE_HUB_TOKEN", null } };
            r.Start(Child.Pwsh, Child.Cmd(command), directory ?? Child.Temp, null, env);
        }

        static string Write(string stream, string text) {
            string literal = text.Replace("'", "''").Replace("\r", "' + [char]13 + '").Replace("\n", "' + [char]10 + '");
            return "[Console]::" + stream + ".Write('" + literal + "'); ";
        }

        // The same tests run on the old runner. Lines alone cannot tell the two streams apart.
        static readonly FieldInfo TaggedLines = typeof(LlamaProcRunner).GetField("TaggedLines");

        static IEnumerable Tag(LlamaProcRunner r) {
            if (TaggedLines == null) return null;
            var queue = (IEnumerable)Activator.CreateInstance(TaggedLines.FieldType);
            TaggedLines.SetValue(r, queue);
            return queue;
        }

        static (string Text, bool StandardError)[] Read(LlamaProcRunner r, IEnumerable queue) {
            if (queue == null) return r.Lines.Select(text => (text, false)).ToArray();
            Assert.Empty(r.Lines);
            return queue.Cast<dynamic>().Select(line => ((string)line.Text, (bool)line.StandardError)).ToArray();
        }

        static bool Complete(LlamaProcRunner r, int ms) {
            var method = typeof(LlamaProcRunner).GetMethod("TryWaitOutput", new[] { typeof(int) });
            Assert.NotNull(method);
            return (bool)method.Invoke(r, new object[] { ms });
        }

        static void WaitForExit(LlamaProcRunner r) {
            Assert.True(r.P.WaitForExit(30000));
            r.WaitOutput(10000);
            Assert.Equal(0, r.ExitCode);
            Assert.False(r.Running);
        }

        static (string Text, bool StandardError)[] Capture(string command, bool split = true) {
            var r = new LlamaProcRunner { SplitOnCr = split };
            var queue = Tag(r);
            try {
                Start(r, command);
                WaitForExit(r);
                if (queue != null) Assert.True(Complete(r, 0));
                return Read(r, queue);
            } finally { Child.Kill(r.P); r.P?.Dispose(); }
        }

        static void CheckStreams((string Text, bool StandardError)[] lines, string[] output, string[] error) {
            Assert.Equal(output, lines.Where(x => !x.StandardError).Select(x => x.Text));
            Assert.Equal(error, lines.Where(x => x.StandardError).Select(x => x.Text));
        }

        [Fact]
        public void DoneOnStandardError_CannotCountAsSuccess() {
            var line = Assert.Single(Capture(Write("Error", Events[4])));
            Assert.Equal(Events[4], line.Text);
            Assert.Equal("done", TrainProgress.Parse(line.Text).Event);
            var last = TrainProgress.Parse(line.Text, line.StandardError);
            Assert.Equal("not known", TrainProgress.End(0, last).State);
            Assert.Null(last);
            Assert.True(line.StandardError);
        }

        static IEnumerable<string> Checksums((string Text, bool StandardError)[] lines) {
            return lines.Where(x => !x.StandardError && Regex.IsMatch(x.Text, "^[0-9a-fA-F]{64}$")).Select(x => x.Text);
        }

        [Fact]
        public void ChecksumOnlyOnStandardError_GivesNoOutputChecksum() {
            var lines = Capture(Write("Out", "checking\r\n") + Write("Error", Checksum + "\r\n"));
            Assert.Contains(lines, x => x.Text == Checksum);
            Assert.Empty(Checksums(lines));
            CheckStreams(lines, new[] { "checking" }, new[] { Checksum });
        }

        [Fact]
        public void ChecksumWithNoLineEnd_OnStandardOutputCountsOnce() {
            var lines = Capture(Write("Error", "checking\n") + Write("Out", Checksum));
            Assert.Equal(Checksum, Assert.Single(Checksums(lines)));
            CheckStreams(lines, new[] { Checksum }, new[] { "checking" });
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TaggedLines_KeepEachStreamInOrderWithBothTails(bool split) {
            string pair = char.ConvertFromUtf32(0x1F680);
            var lines = Capture("[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); " +
                Write("Out", Events[1] + "\r\nwarning\n\none\rtwo\r\n") +
                Write("Error", "first\rsecond\r\n\n" + Events[5] + "\n") +
                Write("Out", Events[2] + "\nlast " + pair) + Write("Error", pair + "\n" + Events[4]), split);
            var parsed = lines.Select(x => TrainProgress.Parse(x.Text, x.StandardError)).Where(x => x != null).ToList();
            Assert.Equal(new[] { "phase", "step" }, parsed.Select(x => x.Event));
            Assert.Equal("train", parsed[0].Phase);
            Assert.Equal(21, parsed[1].Step);
            CheckStreams(lines,
                split ? new[] { Events[1], "warning", "", "one", "two", Events[2], "last " + pair }
                      : new[] { Events[1], "warning", "", "one\rtwo", Events[2], "last " + pair },
                split ? new[] { "first", "second", "", Events[5], pair, Events[4] }
                      : new[] { "first\rsecond", "", Events[5], pair, Events[4] });
        }

        [Fact]
        public void Burst_KeepsEveryNumberOnceInEachStream() {
            var lines = Capture("for ($i = 0; $i -lt 1024; $i++) { [Console]::Out.WriteLine('out-' + $i); [Console]::Error.WriteLine('err-' + $i) }");
            var numbers = Enumerable.Range(0, 1024);
            CheckStreams(lines, numbers.Select(i => "out-" + i).ToArray(), numbers.Select(i => "err-" + i).ToArray());
        }

        [Fact]
        public void DefaultQueue_CombinesBothStreamsAndTheirLastLines() {
            var r = new LlamaProcRunner();
            try {
                Start(r, Write("Out", "alpha\r\nbeta") + Write("Error", "gamma\ndelta"));
                WaitForExit(r);
                Assert.Equal(new[] { "alpha", "beta", "delta", "gamma" }, r.Lines.OrderBy(x => x, StringComparer.Ordinal));
            } finally { Child.Kill(r.P); r.P?.Dispose(); }
        }

        [Fact]
        public void BeforeStart_OutputIsIncompleteAndWaitOutputStillReturnsVoid() {
            var r = new LlamaProcRunner();
            r.WaitOutput(0);
            Assert.Equal(typeof(void), typeof(LlamaProcRunner).GetMethod("WaitOutput", new[] { typeof(int) }).ReturnType);
            Assert.False(Complete(r, 0));
            Assert.False(Complete(r, 10));
        }

        // A private event lets this child finish only after the check. Its own wait is bounded too.
        static string WaitForSignal(string name) {
            return "$gate = [Threading.EventWaitHandle]::OpenExisting('" + name + "'); " +
                "[Console]::Out.WriteLine('ready'); if (!$gate.WaitOne(30000)) { exit 9 }; ";
        }

        [Fact]
        public void ActiveChild_ShortWaitIsIncompleteUntilBothStreamsEnd() {
            var r = new LlamaProcRunner();
            string name = "forge-" + Guid.NewGuid().ToString("N");
            using (var gate = new EventWaitHandle(false, EventResetMode.ManualReset, name)) {
                try {
                    Start(r, WaitForSignal(name) + Write("Error", "end"));
                    Assert.True(Wait.Until(() => r.Lines.Contains("ready"), 30000));
                    Assert.True(r.Running);
                    Assert.False(Complete(r, 20));
                    Assert.False(Complete(r, 0));
                    // Clean reader ends and a live process can also occur together.
                    var closed = new LlamaProcRunner { P = r.P };
                    using (var stdout = new EndReader("out"))
                    using (var stderr = new EndReader("err")) {
                        ReadOutput(closed, stdout, stderr);
                        Assert.True(Complete(closed, 10000));
                        Assert.True(closed.Running);
                        Assert.Equal(new[] { "err", "out" }, closed.Lines.OrderBy(x => x, StringComparer.Ordinal));
                    }
                    Assert.True(r.Running);
                    var later = Tag(r);
                    gate.Set();
                    Assert.True(Complete(r, 30000));
                    Assert.Contains("end", r.Lines);
                    Assert.Empty(later);
                    WaitForExit(r);
                    Assert.True(Complete(r, 0));
                    Assert.False(Complete(r, -1));
                } finally { gate.Set(); Child.Kill(r.P); r.P?.Dispose(); }
            }
        }

        [Fact]
        public void TaggedStart_KeepsItsQueueAndSplitRuleThenAllowsAnOrdinaryStart() {
            var r = new LlamaProcRunner();
            var first = Tag(r);
            Assert.NotNull(first);
            string name = "forge-" + Guid.NewGuid().ToString("N");
            using (var gate = new EventWaitHandle(false, EventResetMode.ManualReset, name)) {
                try {
                    Start(r, WaitForSignal(name) + Write("Out", "one\rtwo") + Write("Error", "three\rfour"));
                    Assert.True(Wait.Until(() => Read(r, first).Any(x => x.Text == "ready"), 30000));
                    var other = Tag(r);
                    r.SplitOnCr = false;
                    gate.Set();
                    WaitForExit(r);
                    CheckStreams(Read(r, first), new[] { "ready", "one", "two" }, new[] { "three", "four" });
                    Assert.Empty(other);
                    Assert.True(Complete(r, 0));
                    var saved = first.Cast<object>().ToArray();
                    r.P.Dispose();

                    TaggedLines.SetValue(r, null);
                    Start(r, Write("Out", "five\rsix") + Write("Error", "seven"));
                    WaitForExit(r);
                    Assert.True(Complete(r, 0));
                    Assert.Equal(new[] { "five\rsix", "seven" }, r.Lines.OrderBy(x => x, StringComparer.Ordinal));
                    Assert.Empty(other);
                    Assert.Equal(saved, first.Cast<object>());
                } finally { gate.Set(); Child.Kill(r.P); r.P?.Dispose(); }
            }
        }

        [Fact]
        public void FailedSecondStart_CannotReuseTheFirstCompletion() {
            var r = new LlamaProcRunner();
            try {
                Start(r, "exit 0");
                WaitForExit(r);
                Assert.True(Complete(r, 0));
                r.P.Dispose();
                string absent = Path.Combine(Child.Temp, "forge-absent-" + Guid.NewGuid().ToString("N"));
                Assert.Throws<System.ComponentModel.Win32Exception>(() => Start(r, "exit 0", absent));
                r.WaitOutput(0);
                Assert.False(Complete(r, 0));
                Assert.False(Complete(r, 10));
            } finally { Child.Kill(r.P); r.P?.Dispose(); }
        }

        // Withhold the end of the stream, or fail on the read that would have returned it.
        sealed class EndReader : StreamReader {
            readonly ManualResetEventSlim release;
            readonly bool fail;
            public volatile bool AtEnd;
            public volatile bool Failed;

            public EndReader(string text, ManualResetEventSlim release = null, bool fail = false)
                : base(new MemoryStream(Encoding.UTF8.GetBytes(text))) {
                this.release = release;
                this.fail = fail;
            }

            public override int Read() {
                int c = base.Read();
                if (c >= 0) return c;
                AtEnd = true;
                if (release != null && !release.Wait(30000)) throw new TimeoutException();
                if (fail) {
                    Failed = true;
                    throw new IOException("The test reader failed.");
                }
                return -1;
            }
        }

        // Use the real pair of pumps with controlled readers. The process alone cannot prove EOF.
        static Task[] ReadOutput(LlamaProcRunner r, StreamReader stdout, StreamReader stderr) {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var method = typeof(LlamaProcRunner).GetMethod("ReadOutput", flags);
            Assert.NotNull(method);
            method.Invoke(r, new object[] { stdout, stderr, r.SplitOnCr, r.Lines, TaggedLines.GetValue(r) });
            return (Task[])typeof(LlamaProcRunner).GetField("readers", flags).GetValue(r);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReadFailure_CannotCertifyDoneEvenWhenBothPumpsFinish(bool errorStream) {
            var r = new LlamaProcRunner();
            var queue = Tag(r);
            using (var stdout = new EndReader(Events[4], fail: !errorStream))
            using (var stderr = new EndReader("note", fail: errorStream)) {
                var readers = ReadOutput(r, stdout, stderr);
                Assert.True(Wait.Until(() => readers.All(t => t.IsCompleted)));
                Assert.Equal(!errorStream, stdout.Failed);
                Assert.Equal(errorStream, stderr.Failed);
                Assert.False(Complete(r, 0));
                Assert.False(Complete(r, 100));
                var lines = Read(r, queue);
                CheckStreams(lines, new[] { Events[4] }, new[] { "note" });
                var line = Assert.Single(lines, x => !x.StandardError);
                Assert.Equal("done", TrainProgress.Parse(line.Text, line.StandardError).Event);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ExitedProcess_WaitsForEitherReaderAndBothFinalLines(bool holdError) {
            var root = new LlamaProcRunner();
            var r = new LlamaProcRunner();
            var queue = Tag(r);
            using (var release = new ManualResetEventSlim())
            using (var stdout = new EndReader("tail", holdError ? null : release))
            using (var stderr = new EndReader("last error", holdError ? release : null)) {
                try {
                    Start(root, "exit 0");
                    r.P = root.P;
                    var readers = ReadOutput(r, stdout, stderr);
                    WaitForExit(root);
                    Assert.True(Wait.Until(() => stdout.AtEnd && stderr.AtEnd && readers[holdError ? 0 : 1].IsCompleted));
                    Assert.False(r.Running);
                    Assert.False(readers[holdError ? 1 : 0].IsCompleted);
                    Assert.False(Complete(r, 0));
                    Assert.False(Complete(r, 20));
                    var first = Assert.Single(Read(r, queue));
                    Assert.Equal(!holdError, first.StandardError);
                    Assert.Equal(holdError ? "tail" : "last error", first.Text);
                    release.Set();
                    Assert.True(Complete(r, 10000));
                    CheckStreams(Read(r, queue), new[] { "tail" }, new[] { "last error" });
                    Assert.True(Complete(r, 0));
                } finally {
                    release.Set();
                    r.WaitOutput(10000);
                    Child.Kill(root.P);
                    root.P?.Dispose();
                }
            }
        }
    }
}
