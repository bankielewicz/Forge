using System;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace Forge.Native.Tests {
    public class KillJobTests {
        [Fact]
        public void ANewJob_KillsOnClose() {
            var j = new LlamaKillJob();
            try {
                Assert.True(j.KillOnClose);
                Assert.Equal("", j.Error);
            } finally { j.Close(); }
        }

        [Fact]
        public void AChildInTheJob_EndsWhenTheJobCloses() {
            var j = new LlamaKillJob();
            var p = Child.Sleeper();
            try {
                Assert.Equal("", j.Hook(p));
                Assert.True(j.Contains(p));
                Assert.False(p.WaitForExit(500));
                j.Close();
                Assert.True(p.WaitForExit(10000), "the child ended with the job");
            } finally { Child.Kill(p); j.Close(); }
        }

        [Fact]
        public void AChildNotInTheJob_IsNotContained_AndLives() {
            var j = new LlamaKillJob();
            var p = Child.Sleeper();
            try {
                Assert.False(j.Contains(p));
                j.Close();
                Assert.False(p.WaitForExit(1000));
            } finally { Child.Kill(p); }
        }

        [Fact]
        public void AProcessThatEnded_IsNoError() {
            var j = new LlamaKillJob();
            var psi = new ProcessStartInfo(Child.Pwsh) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in Child.Cmd("exit 0")) psi.ArgumentList.Add(a);
            var p = Process.Start(psi);
            try {
                Assert.True(p.WaitForExit(30000));
                Assert.Equal("", j.Add(p));
            } finally { j.Close(); }
        }

        [Fact]
        public void AProcessThatNeverStarted_SaysWhy() {
            var j = new LlamaKillJob();
            try {
                var p = new Process();
                Assert.StartsWith("not in the job: ", j.Add(p));
                Assert.False(j.Contains(p));
            } finally { j.Close(); }
        }

        [Fact]
        // nit 8 of the review of pull request #2: after Close, Add says that the job is closed ("" would mean "added")
        public void AfterClose_NothingIsAdded_AndAddSaysSo() {
            var j = new LlamaKillJob();
            j.Close();
            j.Close();
            var p = Child.Sleeper();
            try {
                Assert.Equal("the job is closed", j.Add(p));
                Assert.False(j.Contains(p));
            } finally { Child.Kill(p); }
        }
    }

    public class FinalPathTests {
        static string NewDir() {
            var d = Path.Combine(Path.GetTempPath(), "forge-unit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        [Fact]
        public void AFolder_GivesItsRealPath_InItsRealCase_WithNoPrefix() {
            var d = NewDir();
            try {
                var got = LlamaGui.FinalPath.Get(d.ToUpperInvariant());
                Assert.NotNull(got);
                Assert.False(got.StartsWith(@"\\?\"));
                Assert.True(Directory.Exists(got));
                Assert.Equal(Path.GetFileName(d), Path.GetFileName(got));
                Assert.Equal(got, LlamaGui.FinalPath.Get(got));
            } finally { Directory.Delete(d, true); }
        }

        [Fact]
        public void AMissingFolder_GivesNull() {
            Assert.Null(LlamaGui.FinalPath.Get(Path.Combine(Path.GetTempPath(), "forge-unit-none-" + Guid.NewGuid().ToString("N"))));
        }

        [Fact]
        public void AJunction_GivesItsTarget() {
            var d = NewDir();
            try {
                var target = Path.Combine(d, "target");
                Directory.CreateDirectory(target);
                var link = Path.Combine(d, "link");
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "/d", "/c", "mklink", "/J", link, target }) psi.ArgumentList.Add(a);
                using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); Assert.True(p.WaitForExit(30000)); Assert.Equal(0, p.ExitCode); }
                var got = LlamaGui.FinalPath.Get(link);
                Assert.Equal(LlamaGui.FinalPath.Get(target), got);
                Assert.EndsWith(@"\target", got);
            } finally {
                // the junction first: it goes as a link, and its target stays for the delete below
                var link = Path.Combine(d, "link");
                if (Directory.Exists(link)) Directory.Delete(link, false);
                Directory.Delete(d, true);
            }
        }

        [Fact]
        public void ALongPath_OverTheFirstBuffer() {
            var d = NewDir();
            try {
                var p = d;
                while (p.Length < 1300) p = Path.Combine(p, new string('n', 100));
                Directory.CreateDirectory(p);
                var got = LlamaGui.FinalPath.Get(@"\\?\" + p);
                Assert.NotNull(got);
                Assert.True(got.Length > 1024);
                Assert.EndsWith(new string('n', 100), got);
                Assert.False(got.StartsWith(@"\\?\"));
            } finally { Directory.Delete(@"\\?\" + d, true); }
        }
    }
}
