using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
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

        // Classification has no clock or shared slot. A success still opens a real directory.
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        delegate string Read(string path, Func<string, FileAttributes> attributes, out bool hasId, out bool unavailable);
        static readonly Read ReadDirectory = typeof(LlamaGui.MoveProof).GetMethod("ReadDirectory", Hidden).CreateDelegate<Read>();

        [Theory]
        [InlineData(15)]   // invalid drive
        [InlineData(21)]   // device not ready
        [InlineData(53)]   // network path not found
        [InlineData(64)]   // network name deleted
        [InlineData(67)]   // network name not found
        [InlineData(121)]  // semaphore timeout
        [InlineData(1167)] // device not connected
        [InlineData(1231)] // network unreachable
        public void DirectoryFileSystem_DisconnectedDriveOrShareStopsAtFirstError(int error) {
            string dir = NewDir();
            try {
                int reads = 0;
                string name = ReadDirectory(Path.Combine(dir, "child"), path => {
                    reads++;
                    throw new IOException("offline", unchecked((int)0x80070000) | error);
                }, out bool hasId, out bool unavailable);
                Assert.Null(name);
                Assert.False(hasId);
                Assert.Equal(1, reads);
                Assert.True(unavailable);
            } finally { Directory.Delete(dir); }
        }

        [Fact]
        public void DirectoryFileSystem_MissingRootAndMissingChildDiffer() {
            string dir = NewDir();
            try {
                string child = Path.Combine(dir, "child");
                string name = ReadDirectory(child, File.GetAttributes, out bool hasId, out bool unavailable);
                Assert.True(name == "NTFS" || name == "ReFS");
                Assert.True(hasId);
                Assert.False(unavailable);
                Assert.Empty(Directory.GetFileSystemEntries(dir));

                string last = null;
                name = ReadDirectory(child, path => {
                    last = path;
                    throw new DirectoryNotFoundException();
                }, out hasId, out unavailable);
                Assert.Null(name);
                Assert.False(hasId);
                Assert.Equal(Path.GetPathRoot(dir), last);
                Assert.True(unavailable);
            } finally { Directory.Delete(dir); }
        }

        [Fact]
        public void DirectoryFileSystem_AccessAndUnknownErrorsNeverUseTheParent() {
            string dir = NewDir();
            try {
                string child = Path.Combine(dir, "child");
                foreach (Exception error in new Exception[] { new UnauthorizedAccessException(), new IOException(),
                    new IOException("denied", unchecked((int)0x80070005)), new DriveNotFoundException() }) {
                    int reads = 0;
                    string name = ReadDirectory(child, path => {
                        reads++;
                        if (path == child) throw error;
                        return File.GetAttributes(path);
                    }, out bool hasId, out bool unavailable);
                    Assert.Null(name);
                    Assert.False(hasId);
                    Assert.Equal(1, reads);
                    Assert.Equal(error is DriveNotFoundException, unavailable);
                }
                CheckVolume(dir);
            } finally { Directory.Delete(dir); }
        }

        static void CheckVolume(string path) {
            string name = ReadDirectory(path, File.GetAttributes, out bool hasId, out bool unavailable);
            Assert.True(name == "NTFS" || name == "ReFS", "the test folder is on a supported volume");
            Assert.True(hasId, "the open directory supplied a file ID");
            Assert.False(unavailable);
        }

        static void RefuseVolume(string path) {
            Assert.Null(ReadDirectory(path, File.GetAttributes, out bool hasId, out bool unavailable));
            Assert.False(hasId);
            Assert.False(unavailable, "the path itself must be refused on a reachable volume");
        }

        // Only the wrapper tests use the shared reader. Never clear its slot from a test.
        delegate string Probe(string path, Func<string, FileAttributes> attributes, out bool hasId, out bool unavailable,
            out string retry);
        static readonly Probe ProbeDirectory = typeof(LlamaGui.MoveProof).GetMethod("ProbeDirectory", Hidden).CreateDelegate<Probe>();
        static readonly System.Reflection.FieldInfo Slot = typeof(LlamaGui.MoveProof).GetField("probing", Hidden);

        static void WaitForReader() {
            Assert.True(SpinWait.SpinUntil(() => (int)Slot.GetValue(null) == 0, TimeSpan.FromSeconds(3)),
                "the previous read did not give up its slot");
        }

        [Fact]
        public void DirectoryFileSystem_UsesADedicatedBackgroundThread() {
            string dir = NewDir();
            try {
                var caller = Thread.CurrentThread;
                Thread worker = null;
                bool background = false, pool = true;
                string seen = null;
                string name = ProbeDirectory(dir, path => {
                    worker = Thread.CurrentThread;
                    background = worker.IsBackground;
                    pool = worker.IsThreadPoolThread;
                    seen = path;
                    return File.GetAttributes(path);
                }, out bool hasId, out bool unavailable, out string retry);
                WaitForReader();
                Assert.Equal(dir, seen);
                Assert.NotSame(caller, worker);
                Assert.True(background, "the reader must not keep Forge open");
                Assert.False(pool, "the blocking drive read ran on the shared thread pool");
                Assert.Null(retry);
                Assert.False(unavailable);
                Assert.True(name == "NTFS" || name == "ReFS", "the worker did not return the real file system");
                Assert.True(hasId);
            } finally {
                WaitForReader();
                Directory.Delete(dir);
            }
        }

        [Fact]
        public void DirectoryFileSystem_StalledReaderIsBoundedAndItsLateAnswerIsDiscarded() {
            string dir = NewDir();
            using var release = new ManualResetEventSlim();
            using var entered = new ManualResetEventSlim();
            try {
                int reads = 0, extraReads = 0;
                bool refused = true;
                var elapsed = Stopwatch.StartNew();
                string late = ProbeDirectory(dir, path => {
                    Interlocked.Increment(ref reads);
                    entered.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException();
                    return File.GetAttributes(path);
                }, out bool lateId, out bool offline, out string deadline);
                long waited = elapsed.ElapsedMilliseconds;
                Assert.True(entered.Wait(TimeSpan.FromSeconds(4)), "the held attribute read did not start");
                for (int i = 0; i < 16; i++) {
                    string name = ProbeDirectory(dir, path => {
                        Interlocked.Increment(ref extraReads);
                        return File.GetAttributes(path);
                    }, out bool hasId, out bool unavailable, out string retry);
                    refused &= name == null && !hasId && !unavailable && retry == "busy";
                }
                string other = LlamaGui.MoveProof.DirectoryFileSystem(dir, out bool id, out bool lost, out string busy);
                bool legacy = LlamaGui.MoveProof.DirectoryFileSystem(dir, out bool oldId, out bool oldBusy) == null && !oldId && oldBusy;
                bool responsive = elapsed.Elapsed < TimeSpan.FromSeconds(2);
                release.Set();
                WaitForReader();

                // The late success must not hide a new failure on the same path.
                int freshReads = 0;
                string seen = null;
                string denied = ProbeDirectory(dir, path => {
                    seen = path;
                    freshReads++;
                    throw new UnauthorizedAccessException();
                }, out bool deniedId, out bool missing, out string again);
                Assert.Null(denied);
                Assert.False(deniedId);
                Assert.False(missing);
                Assert.Null(again);
                Assert.Equal(dir, seen);
                Assert.Equal(1, freshReads);
                CheckVolume(dir);
                Assert.True(responsive, "the caller and retries must return while the reader is still blocked");
                Assert.True(waited >= 200, "the caller refused before giving the held reader time to answer");
                Assert.Null(late);
                Assert.False(lateId);
                Assert.Null(other);
                Assert.False(id);
                Assert.True(legacy, "the older overload must still refuse a busy reader");
                Assert.Equal(1, reads);
                Assert.Equal(0, extraReads);
                Assert.True(deadline == "timeout" && !offline && busy == "busy" && !lost,
                    $"held '{deadline}' offline={offline}, second '{busy}' offline={lost}");
                Assert.True(refused, "each other request must report busy without starting another read");
            } finally {
                release.Set();
                WaitForReader();
                Directory.Delete(dir);
            }
        }

        [Fact]
        public void DirectoryFileSystem_AFaultReleasesTheSlotForAFreshRead() {
            string dir = NewDir();
            try {
                int attempts = 0;
                string child = Path.Combine(dir, "missing");
                string ReadName(out bool id, out bool offline, out string retry) {
                    return ProbeDirectory(child, path => {
                        if (path == child && ++attempts == 1) throw new IOException("disconnected", unchecked((int)0x8007048f));
                        return File.GetAttributes(path);
                    }, out id, out offline, out retry);
                }
                Assert.Null(ReadName(out bool id, out bool offline, out string retry));
                Assert.False(id);
                Assert.True(offline);
                Assert.Null(retry);
                string name = ReadName(out id, out offline, out retry);
                Assert.True(name == "NTFS" || name == "ReFS", "the retry did not reach the real parent");
                Assert.True(id);
                Assert.False(offline);
                Assert.Null(retry);
                Assert.Equal(2, attempts);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            } finally {
                WaitForReader();
                Directory.Delete(dir);
            }
        }

        [Fact]
        public void DirectoryFileSystem_PublicOverloadsReadTheParentAndRefuseAFile() {
            string dir = NewDir();
            try {
                string child = Path.Combine(dir, "child");
                string name = LlamaGui.MoveProof.DirectoryFileSystem(dir, out bool id);
                Assert.True(name == "NTFS" || name == "ReFS", "the public reader needs a supported volume");
                Assert.True(id);
                Assert.Equal(name, LlamaGui.MoveProof.DirectoryFileSystem(child, out id, out bool unavailable));
                Assert.True(id);
                Assert.False(unavailable);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
                File.WriteAllText(child, "keep");
                Assert.Null(LlamaGui.MoveProof.DirectoryFileSystem(child, out id, out unavailable, out string retry));
                Assert.False(id);
                Assert.False(unavailable);
                Assert.Null(retry);
                Assert.Equal("keep", File.ReadAllText(child));
            } finally {
                WaitForReader();
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void DirectoryFileSystem_UsesTheFolderAndReleasesIt() {
            string dir = NewDir();
            try {
                CheckVolume(dir);
                Directory.Delete(dir);
                Directory.CreateDirectory(dir);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            } finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void DirectoryFileSystem_MissingChildrenUseTheParentWithoutCreatingFiles() {
            string dir = NewDir();
            try {
                CheckVolume(Path.Combine(dir, "owner", "model"));
                CheckVolume(Path.Combine(dir, "_train", "datasets", "split", "parts"));
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            } finally { Directory.Delete(dir); }
        }

        [Fact]
        public void DirectoryFileSystem_HandlesALongPathWithOrWithoutMissingChildren() {
            string dir = NewDir();
            try {
                string path = dir;
                while (path.Length < 400) path = Path.Combine(path, new string('x', 100));
                Directory.CreateDirectory(path);
                CheckVolume(path);
                CheckVolume(Path.Combine(path, "missing"));
                Assert.Empty(Directory.GetFileSystemEntries(path));
            } finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void DirectoryFileSystem_DoesNotWalkPastAFile() {
            string dir = NewDir();
            try {
                string file = Path.Combine(dir, "file");
                File.WriteAllText(file, "keep");
                RefuseVolume(file);
                RefuseVolume(Path.Combine(file, "child"));
                Assert.Equal("keep", File.ReadAllText(file));
            } finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void DirectoryFileSystem_RejectsBadPathsWithoutUsingTheCurrentDrive() {
            RefuseVolume(null);
            RefuseVolume("");
            RefuseVolume("folder");
            RefuseVolume(@"\folder");
            RefuseVolume(@"C:folder");
            string dir = NewDir();
            try {
                RefuseVolume(dir + "\0tail");
                RefuseVolume(Path.Combine(dir, "bad*name"));
                RefuseVolume(Path.Combine(dir, "..", "other"));
                RefuseVolume(Path.Combine(dir, "a:stream"));
                RefuseVolume(Path.Combine(dir, new string('x', 256)));
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            } finally { Directory.Delete(dir); }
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

        static LlamaGui.MoveProof Capture(FileStream file) {
            var proof = LlamaGui.MoveProof.Capture(file.SafeFileHandle, Data.LongLength, Written.Ticks, Created.Ticks);
            Assert.NotNull(proof);
            return proof;
        }

        static LlamaGui.MoveProof Confirm(string source, string target) {
            using (var file = Hold(source)) {
                var proof = Capture(file);
                File.Move(source, target);
                Assert.True(proof.AfterMove(file.SafeFileHandle, target));
                return proof;
            }
        }

        // Model the final key check and deletion by name until the new operation is available.
        static bool Cleanup(LlamaGui.MoveProof proof, string target, Action between = null) {
            var api = typeof(LlamaGui.MoveProof);
            var remove = api.GetMethod("RemoveMovedFile");
            if (remove == null) {
                if (!File.Exists(target) || Key(target) != (Data.LongLength, Written.Ticks, Created.Ticks)) return false;
                between?.Invoke();
                try { File.Delete(target); return true; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
            if (between == null) return (bool)remove.Invoke(proof, new object[] { target });

            // Pause between the same two private steps as the public operation.
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            using (var held = (SafeFileHandle)api.GetMethod("OpenForCleanup", flags).Invoke(proof, new object[] { target })) {
                Assert.NotNull(held);
                Assert.True(proof.MatchesHandle(held));
                between();
                bool result = (bool)api.GetMethod("RequestRemoval", flags).Invoke(proof, new object[] { held, target });
                Assert.False(held.IsClosed);
                return result;
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Cleanup_LeavesAnEqualKeyReplacementEvenWithIdenticalBytes(bool identical) {
            InFolder((source, target, spare) => {
                var proof = Confirm(source, target);
                Assert.True(proof.Matches(target));
                File.Move(target, spare);
                var bytes = identical ? Data : Other;
                Put(target, bytes, Created, Written);
                Check(spare, Data, Created, Written);
                Assert.True(proof.Matches(spare));
                Assert.False(proof.Matches(target));
                bool removed = Cleanup(proof, target);
                Check(spare, Data, Created, Written);
                Assert.True(File.Exists(target), "Cleanup deleted the equal-key replacement");
                Assert.False(removed);
                Check(target, bytes, Created, Written);
            });
        }

        [Fact]
        public void Cleanup_BlocksNameReplacementUntilDisposition() {
            InFolder((source, target, spare) => {
                var proof = Confirm(source, target);
                Put(source, Other, Created, Written);
                bool swapped = false;
                bool removed = Cleanup(proof, target, () => {
                    try { File.Move(target, spare); }
                    catch (IOException error) when ((error.HResult & 0xffff) == 32) { return; }
                    catch (UnauthorizedAccessException) { return; }
                    File.Move(source, target);
                    File.SetCreationTimeUtc(target, Created);
                    Check(target, Other, Created, Written);
                    Check(spare, Data, Created, Written);
                    swapped = true;
                });
                Assert.False(swapped && !File.Exists(target), "The file put there after the check was deleted");
                Assert.False(swapped);
                Assert.True(removed);
                Assert.False(File.Exists(target));
                Check(source, Other, Created, Written);
            });
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetFileTime(SafeFileHandle file, IntPtr created, IntPtr accessed, ref long written);

        [Fact]
        public void Cleanup_RechecksDatesOnTheOpenHandle() {
            InFolder((source, target, spare) => {
                var proof = Confirm(source, target);
                Assert.False(Cleanup(proof, target, () => {
                    using (var writer = CreateFileW(target, 0x100, 7, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
                        Assert.False(writer.IsInvalid);
                        long time = Previous.ToFileTimeUtc();
                        Assert.True(SetFileTime(writer, IntPtr.Zero, IntPtr.Zero, ref time));
                    }
                    Assert.Equal((Data.LongLength, Previous.Ticks, Created.Ticks), Key(target));
                }));
                Check(target, Data, Created, Previous);
            });
        }

        [Theory]
        [InlineData("created")]
        [InlineData("written")]
        [InlineData("size")]
        [InlineData("link")]
        [InlineData("readonly")]
        [InlineData("locked")]
        public void Cleanup_LeavesChangedOrProtectedFilesAlone(string change) {
            InFolder((source, target, spare) => {
                var proof = Confirm(source, target);
                var bytes = change == "size" ? new byte[] { 1, 2 } : Data;
                var created = change == "created" ? Previous : Created;
                var written = change == "written" ? Previous : Written;
                if (change == "size") Put(target, bytes, created, written);
                if (change == "created") File.SetCreationTimeUtc(target, created);
                if (change == "written") File.SetLastWriteTimeUtc(target, written);
                if (change == "link") Assert.True(CreateHardLinkW(spare, target, IntPtr.Zero));
                Check(target, bytes, created, written);
                var attributes = File.GetAttributes(target);
                try {
                    if (change == "readonly") File.SetAttributes(target, attributes | FileAttributes.ReadOnly);
                    using (var reader = change == "locked" ? File.OpenRead(target) : null) {
                        Assert.False(Cleanup(proof, target));
                    }
                    Assert.Equal(change == "readonly" ? attributes | FileAttributes.ReadOnly : attributes, File.GetAttributes(target));
                    Check(target, bytes, created, written);
                    if (change == "link") Check(spare, bytes, created, written);
                } finally {
                    if (change == "readonly" && File.Exists(target)) File.SetAttributes(target, attributes);
                }
            });
        }

        [Theory]
        [InlineData("captured")]
        [InlineData("denied")]
        [InlineData("missing")]
        [InlineData("other")]
        [InlineData("renamed")]
        public void Cleanup_RequiresTheConfirmedDestination(string state) {
            InFolder((source, target, spare) => {
                LlamaGui.MoveProof proof;
                string path = target;
                using (var file = Hold(source)) {
                    proof = Capture(file);
                    if (state == "captured") path = source;
                    else {
                        File.Move(source, target);
                        if (state == "denied") Assert.False(proof.AfterMove(file.SafeFileHandle, spare));
                        else Assert.True(proof.AfterMove(file.SafeFileHandle, target));
                    }
                }
                if (state == "missing" || state == "renamed") File.Move(target, spare);
                if (state == "other") Put(spare, Other, Created, Written);
                if (state == "other" || state == "renamed") path = spare;
                Assert.False(Cleanup(proof, path));
                if (state == "other") Check(spare, Other, Created, Written);
                Check(state == "captured" ? source : state == "missing" || state == "renamed" ? spare : target,
                    Data, Created, Written);
            });
        }

        [Fact]
        public void Cleanup_ConsumesTheAttemptEvenIfTheFileIsBusy() {
            InFolder((source, target, spare) => {
                var proof = Confirm(source, target);
                using (File.OpenRead(target)) Assert.False(Cleanup(proof, target));
                Assert.False(Cleanup(proof, target));
                Check(target, Data, Created, Written);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Cleanup_RemovesTheLongNameAfterTheLastReaderCloses(bool pending) {
            InFolder((source, target, spare) => {
                target += new string('x', 232);
                Assert.True(target.Length > 260);
                var proof = Confirm(source, target);
                Check(target, Data, Created, Written);
                using (var reader = pending ? File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete) : null) {
                    Assert.True(Cleanup(proof, target));
                    if (pending) Assert.Equal((int)Data[0], reader.ReadByte());
                }
                Assert.False(File.Exists(target));
                Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(target)));
                Put(target, Other, Created, Written);
                Assert.False(Cleanup(proof, target));
                Check(target, Other, Created, Written);
            });
        }

        [Fact]
        public void AfterSuccess_AnotherConfirmationCannotRepairALaterChange() {
            InFolder((source, target, spare) => {
                using (var file = Hold(source)) {
                    var proof = Capture(file);
                    File.Move(source, target);
                    Assert.True(proof.AfterMove(file.SafeFileHandle, target));
                    File.SetCreationTimeUtc(target, Previous);
                    Assert.False(proof.AfterMove(file.SafeFileHandle, target));
                }
                Check(target, Data, Previous, Written);
            });
        }

        // As a later session: a new handle, and the facts that the file has now.
        static LlamaGui.MoveProof Reopen(string path) {
            using (var file = Hold(path)) {
                var key = Key(path);
                var proof = LlamaGui.MoveProof.Capture(file.SafeFileHandle, key.Item1, key.Item2, key.Item3);
                Assert.NotNull(proof);
                return proof;
            }
        }

        [Fact]
        public void FileId_TellsAnEqualReplacementApart() {
            InFolder((source, target, spare) => {
                var live = Reopen(source);
                string saved = live.FileId;
                Assert.Equal(saved, Reopen(source).FileId);

                // The first file lives on under another name, so Windows cannot give its ID to the new one.
                File.Move(source, spare);
                Put(source, Data, Created, Written);
                Check(spare, Data, Created, Written);
                Assert.Equal(Key(spare), Key(source));
                Assert.True(live.Matches(spare));
                Assert.False(live.Matches(source));
                Assert.Equal(saved, Reopen(spare).FileId);
                Assert.NotEqual(saved, Reopen(source).FileId);

                File.Copy(spare, target);
                File.SetCreationTimeUtc(target, Created);
                Check(target, Data, Created, Written);
                Assert.NotEqual(saved, Reopen(target).FileId);
                Assert.NotEqual(Reopen(source).FileId, Reopen(target).FileId);

                // The same text gives no right to the file.
                Assert.False(Reopen(spare).RemoveMovedFile(spare));
                Check(spare, Data, Created, Written);
            });
        }

        [Fact]
        public void FileId_StaysWithAFileThatGrows() {
            InFolder((source, target, spare) => {
                var live = Reopen(source);
                File.AppendAllText(source, "x");
                Assert.NotEqual(Data.LongLength, Key(source).Item1);
                Assert.False(live.Matches(source));
                Assert.Equal(live.FileId, Reopen(source).FileId);
            });
        }

        [Theory]
        [InlineData("link")]
        [InlineData("stream")]
        [InlineData("closed")]
        public void FileId_NeedsAFullCapture(string problem) {
            InFolder((source, target, spare) => {
                Reopen(source);
                string path = source;
                if (problem == "link") Assert.True(CreateHardLinkW(spare, source, IntPtr.Zero));
                if (problem == "stream") {
                    path += ":other";
                    File.WriteAllBytes(path, Data);
                    File.SetCreationTimeUtc(source, Created);
                    File.SetLastWriteTimeUtc(source, Written);
                }
                using (var file = Hold(path)) {
                    var held = file.SafeFileHandle;
                    if (problem == "closed") file.Dispose();
                    Assert.Null(LlamaGui.MoveProof.Capture(held, Data.LongLength, Written.Ticks, Created.Ticks));
                }
                Check(source, Data, Created, Written);
            });
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, byte[] value, int size);

        [Theory]
        [InlineData("")]
        [InlineData("fa-IR")]
        [InlineData("tr-TR")]
        public void FileId_IsTheSameTextInEveryCulture(string culture) {
            InFolder((source, target, spare) => {
                var raw = new byte[24];
                using (var file = Hold(source)) Assert.True(GetFileInformationByHandleEx(file.SafeFileHandle, 18, raw, raw.Length));
                // Windows gives the volume and the 16 bytes of the file ID, each with the lowest byte first.
                Array.Reverse(raw, 0, 8);
                Array.Reverse(raw, 8, 16);
                var before = CultureInfo.CurrentCulture;
                try {
                    CultureInfo.CurrentCulture = new CultureInfo(culture);
                    Assert.Equal(Convert.ToHexString(raw).ToLowerInvariant(), Reopen(source).FileId);
                } finally { CultureInfo.CurrentCulture = before; }
            });
        }
    }

    // The folder helper of the checks. The self test of Forge.ps1 compiles the same file, ForgeCheckFolder.cs. It is a part of
    // the tests and not of Forge.Native.dll, so the coverage of src\ does not count it.
    public class ForgeCheckFolderTests {
        static readonly DateTime Created = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        static readonly DateTime Written = Created.AddDays(2);
        static readonly byte[] Data = { 1, 2, 3 };

        static void InFolder(Action<string> check) {
            var dir = Directory.CreateTempSubdirectory("forge-unit-").FullName;
            try { check(dir); } finally { Directory.Delete(dir, true); }
        }

        static void Put(string path) {
            File.WriteAllBytes(path, Data);
            File.SetCreationTimeUtc(path, Created);
            File.SetLastWriteTimeUtc(path, Written);
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        // Opens a folder only to look at it, and a link as the link itself.
        static SafeFileHandle Look(string path) {
            var held = CreateFileW(path, 0x00100080, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            Assert.False(held.IsInvalid);
            return held;
        }

        [Fact]
        public void Make_HoldsTheNewFolderUntilItIsClosed() {
            InFolder(dir => {
                string path = Path.Combine(dir, "new"), other = Path.Combine(dir, "other");
                using (var made = ForgeCheckFolder.Make(path)) {
                    Assert.False(made.IsInvalid);
                    Assert.Empty(Directory.GetFileSystemEntries(path));
                    Assert.Throws<IOException>(() => Directory.Move(path, other));
                    Assert.Throws<IOException>(() => Directory.Delete(path));
                    Assert.True(Directory.Exists(path));
                }
                Directory.Move(path, other);
                Directory.Delete(other);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            });
        }

        [Fact]
        public void Make_GivesNothingForAFolderNameInUse() {
            InFolder(dir => {
                string path = Path.Combine(dir, "Same"), file = Path.Combine(path, "file");
                using (var first = ForgeCheckFolder.Make(path)) {
                    string id = ForgeCheckFolder.Id(first);
                    Assert.NotNull(id);
                    File.WriteAllBytes(file, Data);
                    Assert.Null(ForgeCheckFolder.Make(path));
                    Assert.Null(ForgeCheckFolder.Make(Path.Combine(dir, "SAME")));
                    Assert.Equal(id, ForgeCheckFolder.Id(first));
                }
                Assert.Null(ForgeCheckFolder.Make(path));      // also when nobody has the folder open
                Assert.Equal(Data, File.ReadAllBytes(file));
            });
        }

        [Fact]
        public void Make_LeavesAFileWithTheNameAsItIs() {
            InFolder(dir => {
                string path = Path.Combine(dir, "file");
                Put(path);
                Assert.Null(ForgeCheckFolder.Make(path));
                Assert.Equal((Written, Created), (File.GetLastWriteTimeUtc(path), File.GetCreationTimeUtc(path)));
                Assert.Equal(Data, File.ReadAllBytes(path));
            });
        }

        // Each name is refused before anything is made. {dir} is the folder of the test.
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("new")]
        [InlineData(@"C:\")]
        [InlineData("C:new")]
        [InlineData(@"\\?\{dir}\new")]
        [InlineData("{dir}/new")]
        [InlineData(@"{dir}\.\new")]
        [InlineData(@"{dir}\none\..\new")]
        [InlineData(@"{dir}\new.")]
        [InlineData(@"{dir}\new ")]
        [InlineData(@"{dir}\new{nul}")]
        [InlineData(@"{dir}\{long}")]
        public void Make_RefusesANameThatIsNoPlainFullPath(string name) {
            InFolder(dir => {
                name = name?.Replace("{dir}", dir).Replace("{nul}", "\0").Replace("{long}", new string('n', 1000));
                Assert.Equal("Unsafe picture test folder.", Assert.Throws<ArgumentException>(() => ForgeCheckFolder.Make(name)).Message);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            });
        }

        [Fact]
        public void Make_NeedsTheFolderAbove() {
            InFolder(dir => {
                var error = Assert.Throws<IOException>(() => ForgeCheckFolder.Make(Path.Combine(dir, "none", "new")));
                Assert.Equal("The picture test folder was not made (C000003A).", error.Message);
                Assert.Empty(Directory.GetFileSystemEntries(dir));
            });
        }

        [Fact]
        public void Id_IsTheSameThroughEachHandleAndAfterARename() {
            InFolder(dir => {
                string path = Path.Combine(dir, "one"), other = Path.Combine(dir, "other"), id;
                using (var one = ForgeCheckFolder.Make(path))
                using (var look = Look(path))
                using (var two = ForgeCheckFolder.Make(Path.Combine(dir, "two"))) {
                    id = ForgeCheckFolder.Id(one);
                    string second = ForgeCheckFolder.Id(two);
                    foreach (var text in new[] { id, second }) Assert.Matches(@"^\d+\|\d+\|\d+$", text);
                    Assert.Equal(id, ForgeCheckFolder.Id(one));
                    Assert.Equal(id, ForgeCheckFolder.Id(look));
                    Assert.NotEqual(id, second);
                }
                Directory.Move(path, other);
                using (var moved = Look(other)) Assert.Equal(id, ForgeCheckFolder.Id(moved));
            });
        }

        [Fact]
        public void Id_IsNothingForAFileOrALink() {
            InFolder(dir => {
                string path = Path.Combine(dir, "file"), target = Path.Combine(dir, "target"), link = Path.Combine(dir, "link");
                File.WriteAllBytes(path, Data);
                using (var file = File.OpenHandle(path)) Assert.Null(ForgeCheckFolder.Id(file));
                ForgeCheckFolder.Make(target).Dispose();
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "/d", "/c", "mklink", "/J", link, target }) psi.ArgumentList.Add(a);
                using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); Assert.True(p.WaitForExit(30000)); Assert.Equal(0, p.ExitCode); }
                try {
                    using (var held = Look(link)) Assert.Null(ForgeCheckFolder.Id(held));
                    using (var held = Look(target)) Assert.NotNull(ForgeCheckFolder.Id(held));
                } finally { Directory.Delete(link, false); }      // the link alone goes, and its target stays
                Assert.True(Directory.Exists(target));
            });
        }

        [Fact]
        public void AMissingClosedOrInvalidHandle_GivesNothing() {
            InFolder(dir => {
                var closed = ForgeCheckFolder.Make(Path.Combine(dir, "new"));
                closed.Dispose();
                foreach (var bad in new[] { null, closed, new SafeFileHandle(new IntPtr(-1), false) }) {
                    Assert.Null(ForgeCheckFolder.Id(bad));
                    Assert.Null(ForgeCheckFolder.Times(bad));
                    Assert.False(ForgeCheckFolder.SetTimes(bad, Written.ToFileTimeUtc(), Created.ToFileTimeUtc()));
                }
            });
        }

        [Fact]
        public void Times_ComeBackAsTheyWereSetOnTheHeldFile() {
            InFolder(dir => {
                string path = Path.Combine(dir, "file");
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
                    file.Write(Data, 0, Data.Length);
                    file.Flush(true);
                    // one and two of the smallest steps more, so a time that is cut or swapped shows
                    Assert.True(ForgeCheckFolder.SetTimes(file.SafeFileHandle, Written.ToFileTimeUtc() + 1, Created.ToFileTimeUtc() + 2));
                    Assert.Equal(new[] { Written.Ticks + 1, Created.Ticks + 2 }, ForgeCheckFolder.Times(file.SafeFileHandle));
                }
                Assert.Equal((Written.AddTicks(1), Created.AddTicks(2)), (File.GetLastWriteTimeUtc(path), File.GetCreationTimeUtc(path)));
                Assert.Equal(Data, File.ReadAllBytes(path));
            });
        }

        [Fact]
        public void SetTimes_ChangesNothingThroughAHandleThatOnlyReads() {
            InFolder(dir => {
                string path = Path.Combine(dir, "file");
                Put(path);
                using (var file = File.OpenHandle(path)) {
                    Assert.False(ForgeCheckFolder.SetTimes(file, Created.ToFileTimeUtc(), Written.ToFileTimeUtc()));
                    Assert.Equal(new[] { Written.Ticks, Created.Ticks }, ForgeCheckFolder.Times(file));
                }
            });
        }

        [Fact]
        public void TheHelper_IsNoPartOfTheLibraryOfForge() {
            Assert.Null(typeof(LlamaGui.FinalPath).Assembly.GetType("ForgeCheckFolder"));
            Assert.Same(typeof(ForgeCheckFolderTests).Assembly, typeof(ForgeCheckFolder).Assembly);
        }
    }
}
