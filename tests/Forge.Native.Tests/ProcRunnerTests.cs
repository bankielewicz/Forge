using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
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
    }
}
