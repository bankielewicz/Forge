using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32.SafeHandles;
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

    public class MoveProofTests {
        static readonly DateTime Created = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        static readonly DateTime Written = Created.AddDays(2);
        static readonly DateTime Previous = Created.AddDays(-5);
        static readonly byte[] Data = { 1, 2, 3 };
        static readonly byte[] Other = { 9, 8, 7 };

        static void InFolder(Action<string, string, string> check) {
            var dir = Directory.CreateTempSubdirectory("forge-move-").FullName;
            try {
                string source = Path.Combine(dir, "source");
                Put(source, Data, Created, Written);
                check(source, Path.Combine(dir, "target"), Path.Combine(dir, "spare"));
            } finally { Directory.Delete(dir, true); }
        }

        static (long, long, long) Key(string path) {
            var info = new FileInfo(path);
            return (info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
        }

        static void Check(string path, byte[] bytes, DateTime created, DateTime written) {
            Assert.Equal((bytes.LongLength, written.Ticks, created.Ticks), Key(path));
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
                var actual = new byte[bytes.Length];
                file.ReadExactly(actual);
                Assert.Equal(bytes, actual);
            }
        }

        static void Put(string path, byte[] bytes, DateTime created, DateTime written) {
            File.WriteAllBytes(path, bytes);
            File.SetCreationTimeUtc(path, created);
            File.SetLastWriteTimeUtc(path, written);
            Check(path, bytes, created, written);
        }

        static FileStream Hold(string path) {
            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
        }

        // Without the helper the old check compares the three fields at the name.
        class Proof {
            static readonly Type Api = typeof(LlamaGui.FinalPath).Assembly.GetType("LlamaGui.MoveProof");
            readonly object proof;

            public Proof(FileStream file, DateTime? expected = null) {
                long created = (expected ?? Created).Ticks;
                if (Api == null) {
                    if (Key(file.Name) == (Data.LongLength, Written.Ticks, created)) proof = file.Name;
                } else {
                    proof = Api.GetMethod("Capture").Invoke(null,
                        new object[] { file.SafeFileHandle, Data.LongLength, Written.Ticks, created });
                }
            }

            public bool Valid => proof != null;

            public bool Matches(string path) {
                if (Api == null) return File.Exists(path) && Key(path) == (Data.LongLength, Written.Ticks, Created.Ticks);
                return (bool)Api.GetMethod("Matches").Invoke(proof, new object[] { path });
            }

            public bool After(SafeFileHandle held, string path) {
                if (Api == null) return Matches(path);
                return (bool)Api.GetMethod("AfterMove").Invoke(proof, new object[] { held, path });
            }
        }

        static Proof Move(string source, string target, bool force) {
            Proof proof;
            using (var file = Hold(source)) {
                proof = new Proof(file);
                Assert.True(proof.Valid);
                File.Move(source, target);
                var natural = Key(target);
                Assert.Equal(Data.LongLength, natural.Item1);
                Assert.Equal(Written.Ticks, natural.Item2);
                if (force) {
                    File.SetCreationTimeUtc(target, Previous);
                    Assert.Equal((Data.LongLength, Written.Ticks, Previous.Ticks), Key(target));
                }
                Assert.True(proof.After(file.SafeFileHandle, target),
                    $"Before simulation original={natural.Item3 == Created.Ticks}, prior={natural.Item3 == Previous.Ticks}, forced={force}");
                Assert.False(file.SafeFileHandle.IsClosed);
                Assert.Equal((Data.LongLength, Written.Ticks, Created.Ticks), Key(target));
            }
            Check(target, Data, Created, Written);
            Assert.True(proof.Matches(target));
            return proof;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReusedName_PreservesTheOriginalDatesInBothDirections(bool force) {
            InFolder((source, target, spare) => {
                Put(target, Other, Previous, Previous.AddDays(1));
                File.Move(target, spare);
                var proof = Move(source, target, force);
                Move(target, source, force);
                Assert.True(proof.Matches(source));
                Move(source, target, force);
                Check(spare, Other, Previous, Previous.AddDays(1));
            });
        }

        [Fact]
        public void FreshLongName_AllowsTheMoveAndAReadOnlyCheck() {
            InFolder((source, target, spare) => {
                target += new string('x', 232);
                Assert.True(target.Length > 260);
                var proof = Move(source, target, false);
                Assert.False(proof.Matches(source));
                Assert.False(proof.Matches(Path.GetDirectoryName(source)));
                File.SetCreationTimeUtc(target, Previous);
                Assert.False(proof.Matches(target));
                Check(target, Data, Previous, Written);
                File.SetCreationTimeUtc(target, Created);
                File.SetLastWriteTimeUtc(target, Previous);
                Assert.False(proof.Matches(target));
                Check(target, Data, Created, Previous);
                File.SetLastWriteTimeUtc(target, Written);
                File.AppendAllText(target, "x");
                File.SetLastWriteTimeUtc(target, Written);
                Assert.Equal((4L, Written.Ticks, Created.Ticks), Key(target));
                Assert.False(proof.Matches(target));
            });
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public void ForeignFileAtEitherName_IsNeverAcceptedOrRetimed(bool oldName, bool sameDate) {
            InFolder((source, target, spare) => {
                var date = sameDate ? Created : Previous;
                Put(spare, Other, date, Written);
                string foreign = oldName ? source : target;
                using (var file = Hold(source)) {
                    var proof = new Proof(file);
                    Assert.True(proof.Valid);
                    File.Move(source, target);
                    if (!oldName) File.Move(target, target + ".kept");
                    File.Move(spare, foreign);
                    File.SetCreationTimeUtc(foreign, date);
                    Check(foreign, Other, date, Written);
                    Assert.False(proof.After(file.SafeFileHandle, foreign));
                }
                Check(foreign, Other, date, Written);
                Check(oldName ? target : target + ".kept", Data, Created, Written);
            });
        }

        [Fact]
        public void AfterClose_EqualDatesDoNotProveOwnership() {
            InFolder((source, target, spare) => {
                var proof = Move(source, target, false);
                Put(spare, Other, Created, Written);
                File.Move(target, source);
                File.Move(spare, target);
                File.SetCreationTimeUtc(target, Created);
                Check(target, Other, Created, Written);
                Assert.False(proof.Matches(target));
                Check(target, Other, Created, Written);
                Check(source, Data, Created, Written);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ChangedWriteTime_BlocksProofEvenWithTheSameSize(bool changeCreation) {
            InFolder((source, target, spare) => {
                using (var file = Hold(source)) {
                    var proof = new Proof(file);
                    Assert.True(proof.Valid);
                    File.Move(source, target);
                    File.SetLastWriteTimeUtc(target, Previous);
                    if (changeCreation) File.SetCreationTimeUtc(target, Previous);
                    Assert.Equal((Data.LongLength, Previous.Ticks, (changeCreation ? Previous : Created).Ticks), Key(target));
                    Assert.False(proof.After(file.SafeFileHandle, target));
                }
                Check(target, Data, changeCreation ? Previous : Created, Previous);
            });
        }

        [Fact]
        public void Capture_RequiresAnOpenSourceAndExactDates() {
            InFolder((source, target, spare) => {
                Assert.Throws<FileNotFoundException>(() => Hold(target));
                using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None)) {
                    Assert.Throws<IOException>(() => Hold(source));
                }
                using (var file = Hold(source)) {
                    Assert.False(new Proof(file, Previous).Valid);
                    Assert.True(new Proof(file).Valid);
                }
                Check(source, Data, Created, Written);
                Put(target, new byte[] { 1 }, Created, Written);
                using (var file = Hold(target)) Assert.False(new Proof(file).Valid);
                File.SetLastWriteTimeUtc(source, Previous);
                using (var file = Hold(source)) Assert.False(new Proof(file).Valid);
            });
        }

        [Fact]
        public void NoRename_DoesNotPermitRepairOrASecondAttempt() {
            InFolder((source, target, spare) => {
                using (var file = Hold(source)) {
                    var proof = new Proof(file);
                    Assert.True(proof.Valid);
                    File.SetCreationTimeUtc(source, Previous);
                    Assert.False(proof.After(file.SafeFileHandle, source));
                    Assert.Equal((Data.LongLength, Written.Ticks, Previous.Ticks), Key(source));
                    File.Move(source, target);
                    File.SetCreationTimeUtc(target, Created);
                    Assert.False(proof.After(file.SafeFileHandle, target));
                }
                Check(target, Data, Created, Written);
            });
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ClosedOrWrongHandle_CannotConfirmAMove(bool closed) {
            InFolder((source, target, spare) => {
                Put(spare, Other, Created, Written);
                using (var file = Hold(source))
                using (var wrong = Hold(spare)) {
                    var proof = new Proof(file);
                    Assert.True(proof.Valid);
                    var held = file.SafeFileHandle;
                    File.Move(source, target);
                    if (closed) file.Dispose();
                    Assert.False(proof.After(closed ? held : wrong.SafeFileHandle, target));
                }
                Check(target, Data, Created, Written);
                Check(spare, Other, Created, Written);
            });
        }

        [Fact]
        public void LengthAlone_BlocksTheMoveProof() {
            InFolder((source, target, spare) => {
                using (var file = File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete)) {
                    var proof = new Proof(file);
                    Assert.True(proof.Valid);
                    File.Move(source, target);
                    file.SetLength(2);
                    file.Flush();
                    File.SetLastWriteTimeUtc(target, Written);
                    Assert.Equal((2L, Written.Ticks, Created.Ticks), Key(target));
                    Assert.False(proof.After(file.SafeFileHandle, target));
                }
                Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(target));
            });
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

        [Fact]
        public void ExtraLink_PreventsCorrectionThroughEitherName() {
            InFolder((source, target, spare) => {
                using (var file = Hold(source)) {
                    var proof = new Proof(file);
                    Assert.True(proof.Valid);
                    File.Move(source, target);
                    Assert.True(CreateHardLinkW(spare, target, IntPtr.Zero));
                    File.SetCreationTimeUtc(target, Previous);
                    Assert.False(proof.After(file.SafeFileHandle, target));
                    Assert.False(proof.Matches(spare));
                }
                Check(target, Data, Previous, Written);
                Check(spare, Data, Previous, Written);
            });
        }
    }
}
