using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Forge.Native.Tests {
    // LaunchCheck: the problems of a start, from facts (plan claim 3, LC-3.1 to LC-3.4). The texts and the order of
    // the refusals are those that the three starters of Forge.ps1 gave on 25a830f; the self test of Forge.ps1
    // recorded them by running each starter ("each starter refuses with the texts of today"). Only a fact refuses;
    // the commit memory only warns (G-18).
    public class LaunchCheckTests {
        const string Restore = "Not started: the last build failed and the old programs could not be put back. Press Build again on the Update tab.";
        const string Damaged = "The llama-server.exe of this computer is damaged: its headers are cut off. Build again on the Update tab, or download the programs again on the Setup page.";
        const string Exe = @"C:\l\build-win\bin\llama-server.exe";
        const string Model = @"C:\Models\Gate-Q4.gguf";

        // all conditions on: the order of today decides which one is first
        static LaunchFacts AllBad(string who) {
            var f = new LaunchFacts();
            f.For = who;
            f.SpeedTestRuns = f.SetupTestRuns = f.DownloadRuns = f.UpdateRuns = f.WorkRuns = f.RestoreNeeded = f.ServerRuns = true;
            f.PortValid = false; f.ProgramThere = false; f.ProgramWhole = false; f.KeyInOptions = true;
            f.TuneErrors = new[] { "Physical batch size: use a whole number from 1 to 1000000." };
            f.ModelSelected = false; f.ModelThere = false; f.ContextValid = false;
            f.RestoreText = Restore; f.DamagedText = Damaged; f.ServerExe = Exe; f.ModelsDir = @"C:\Models"; f.ModelPath = "";
            return f;
        }

        static LaunchProblem First(LaunchFacts f, string step) {
            return LaunchCheck.Evaluate(f, step).FirstOrDefault(p => p.Severity == Severity.Refuse);
        }

        static string Show(LaunchProblem p) { return p == null ? "(none)" : string.Join(" / ", p.Lines) + " | " + p.State; }

        // LC-3.1: Start, step "work" (before the key file and the settings are written), text by text and in order
        [Fact]
        public void Start_TheRefusalsOfToday_InTheirOrder() {
            var f = AllBad("Start");
            var want = new List<KeyValuePair<Action, string>> {
                Kv(() => f.SpeedTestRuns = false, "Not started: the speed test of the Performance page runs its own server now. Wait until it is complete, or cancel it. | "),
                Kv(() => f.SetupTestRuns = false, "Not started: the Setup test runs its own server now. Wait until the test is complete, or cancel it on the Setup page. | "),
                Kv(() => f.DownloadRuns = false, "Not started: Setup replaces the server programs now. Wait until that download is complete. | "),
                Kv(() => f.UpdateRuns = false, "Not started: an update or a build runs. See the Update tab. | "),
                Kv(() => f.RestoreNeeded = false, Restore + " | "),
                Kv(() => f.PortValid = true, "Not started: the port must be a whole number from 1 to 65535. | Not started: port not valid"),
                Kv(() => f.ProgramThere = true, "llama-server.exe not found: " + Exe + ". See the Update tab. | "),
                Kv(() => f.ProgramWhole = true, "Not started: " + Exe + " is not a whole program file. " + Damaged + " | Not started: program damaged"),
                Kv(() => f.KeyInOptions = false, "Not started: the extra options hold a key or token (--api-key, --hf-token). / Put the key in a text file and use --api-key-file <file>. For a Hugging Face token, set HF_TOKEN in Windows. | Not started: key in options"),
                Kv(() => f.TuneErrors = new string[0], "Not started: Physical batch size: use a whole number from 1 to 1000000. / Correct the value in Performance settings, or make the field empty. | Not started: a setting is not valid"),
            };
            foreach (var w in want) { Assert.Equal(w.Value, Show(First(f, "work"))); w.Key(); }
            // the work of the tests (WorkRuns), the server state and the context, still on, are no refusals of Start
            Assert.Null(First(f, "work"));
        }

        // Start, step "model" (after the key): no model, as today
        [Fact]
        public void Start_NoModel_TheTextOfToday() {
            var f = new LaunchFacts(); f.ModelSelected = false; f.ModelsDir = @"C:\Models";
            Assert.Equal(@"No model found in C:\Models | ", Show(First(f, "model")));
        }

        static KeyValuePair<Action, string> Kv(Action a, string s) { return new KeyValuePair<Action, string>(a, s); }

        // LC-3.1: the Setup test, steps "work" and "model" (Set-ServerExe runs between them in Forge.ps1)
        [Fact]
        public void SetupTest_TheRefusalsOfToday_InTheirOrder() {
            var f = AllBad("SetupTest");
            Assert.Equal("Another task runs now. Try again when it is complete. | ", Show(First(f, "work"))); f.WorkRuns = false;
            Assert.Equal(Restore + " | ", Show(First(f, "work"))); f.RestoreNeeded = false;
            Assert.Equal("Stop the server first. The test loads the model a second time, and the memory is not sufficient for two. | ", Show(First(f, "work"))); f.ServerRuns = false;
            Assert.Null(First(f, "work"));
            Assert.Equal("There is no llama-server.exe to test. | ", Show(First(f, "model"))); f.ProgramThere = true;
            Assert.Equal(Damaged + " | ", Show(First(f, "model"))); f.ProgramWhole = true;
            Assert.Equal("Select a model in the box at the top first. | ", Show(First(f, "model"))); f.ModelSelected = true; f.ModelPath = Model; f.ModelThere = true;
            // the port, the key, a setting and the context are no refusals of the Setup test today
            Assert.Null(First(f, "model"));
            Assert.Null(First(f, "work"));
        }

        // A model given by the Setup flow is tested also while a server runs (the rule of today).
        [Fact]
        public void SetupTest_AGivenModel_SkipsTheServerRule() {
            var f = new LaunchFacts(); f.For = "SetupTest"; f.ServerRuns = true; f.ModelGiven = true;
            Assert.Null(First(f, "work"));
        }

        [Fact]
        public void SpeedTest_TheRefusalsOfToday_InTheirOrder() {
            var f = AllBad("SpeedTest");
            Assert.Equal("Another task runs now. Try again when it is complete. | ", Show(First(f, "work"))); f.WorkRuns = false;
            Assert.Equal(Restore + " | ", Show(First(f, "work"))); f.RestoreNeeded = false;
            Assert.Equal("Stop the server first: the test loads the model, and the memory is not sufficient for two. | ", Show(First(f, "work"))); f.ServerRuns = false;
            Assert.Null(First(f, "work"));
            Assert.Equal("There is no llama-server.exe to test. | ", Show(First(f, "model"))); f.ProgramThere = true;
            Assert.Equal(Damaged + " | ", Show(First(f, "model"))); f.ProgramWhole = true;
            Assert.Equal("Select a model in the box at the top first. | ", Show(First(f, "model"))); f.ModelSelected = true; f.ModelPath = Model; f.ModelThere = true;
            Assert.Equal("Set the context size on this page first: the test loads at that size. | ", Show(First(f, "model"))); f.ContextValid = true;
            Assert.Equal("Correct the Performance settings first, as for Start: Physical batch size: use a whole number from 1 to 1000000. | ", Show(First(f, "model"))); f.TuneErrors = new string[0];
            Assert.Null(First(f, "model"));
        }

        // LC-3.2: the model file, a part of a split model, the picture file (Images on): a refusal with the path, for
        // each starter, after the refusal of no model. The tests show the lines as one text.
        [Fact]
        public void FilesGone_RefuseWithThePath() {
            foreach (var who in new[] { "Start", "SetupTest", "SpeedTest" }) {
                var f = new LaunchFacts(); f.For = who; f.ModelPath = Model; f.ModelThere = false;
                var p = First(f, "model");
                Assert.Equal("model file", p.Id);
                Assert.Equal(new[] { "Not started: the model file is not on the disk: " + Model, "Forge read the models folder again. Select a model." }, p.Lines);
                Assert.Equal(who == "Start" ? "Not started: file not found" : "", p.State);
                f.ModelThere = true; f.MissingParts = new[] { @"C:\Models\Big-Q4-00002-of-00002.gguf" };
                p = First(f, "model");
                Assert.Equal("Not started: a part of the model is not on the disk: C:\\Models\\Big-Q4-00002-of-00002.gguf Forge read the models folder again. Select a model.", p.Text);
                f.MissingParts = new string[0]; f.PictureFile = @"C:\Models\mmproj-BF16.gguf"; f.PictureThere = false;
                p = First(f, "model");
                Assert.Equal("Not started: the picture file is not on the disk: C:\\Models\\mmproj-BF16.gguf Forge read the models folder again. Put the file back, or turn Images off.", p.Text);
                f.PictureThere = true;
                Assert.Null(First(f, "model"));
            }
            // no model selected keeps the text of today, before the rule of the files
            var g = new LaunchFacts(); g.For = "SpeedTest"; g.ModelSelected = false; g.ModelThere = false;
            Assert.Equal("Select a model in the box at the top first.", First(g, "model").Text);
        }

        // The parts of a split model, from the name of its first part (the rule of Get-Models of Forge.ps1).
        [Fact]
        public void ModelParts_FromTheFirstPart() {
            Assert.Equal(new[] { @"C:\M\Big-Q4-00001-of-00003.gguf", @"C:\M\Big-Q4-00002-of-00003.gguf", @"C:\M\Big-Q4-00003-of-00003.gguf" }, LaunchCheck.ModelParts(@"C:\M\Big-Q4-00001-of-00003.gguf"));
            Assert.Equal(new[] { @"C:\M\x.gguf" }, LaunchCheck.ModelParts(@"C:\M\x.gguf"));
            Assert.Empty(LaunchCheck.ModelParts(""));
            Assert.Empty(LaunchCheck.ModelParts(null));
        }

        [Fact]
        public void ModelParts_FullWidthCount_ReturnsOnlyTheSelectedFile() {
            const string path = "C:\\M\\Big-Q4-00001-of-\uFF10\uFF10\uFF10\uFF10\uFF12.gguf";
            Assert.Equal(new[] { path }, LaunchCheck.ModelParts(path));
        }

        [Theory]
        [InlineData("C:\\M\\Big-Q4-\uFF10\uFF10\uFF10\uFF10\uFF11-of-00002.gguf")]
        [InlineData("C:\\M\\Big-Q4-0000\uFF11-of-00010.gguf")]
        public void ModelParts_FullWidthDigitsInPartNumber_ReturnsOnlyTheSelectedFile(string path) {
            Assert.Equal(new[] { path }, LaunchCheck.ModelParts(path));
        }

        [Theory]
        [InlineData(@"C:\M\Big-Q4-00001-of-00129.gguf")]
        [InlineData(@"C:\M\Big-Q4-00001-of-99999.gguf")]
        public void ModelParts_OverTheLimit_ReturnsOnlyTheSelectedFile(string path) {
            Assert.Equal(new[] { path }, LaunchCheck.ModelParts(path));
        }

        [Fact]
        public void ModelParts_AtTheLimit_ReturnsAllPartsInOrder() {
            var expected = Enumerable.Range(1, 128).Select(i => $@"C:\M\Big-Q4-{i:D5}-of-00128.gguf").ToArray();
            Assert.Equal(expected, LaunchCheck.ModelParts(@"C:\M\Big-Q4-00001-of-00128.gguf"));
        }

        [Fact]
        public void ModelParts_ZeroCount_ReturnsOnlyTheSelectedFile() {
            const string path = @"C:\M\Big-Q4-00001-of-00000.gguf";
            Assert.Equal(new[] { path }, LaunchCheck.ModelParts(path));
        }

        [Fact]
        public void ModelParts_PartAboveTheCount_ReturnsOnlyTheSelectedFile() {
            const string path = @"C:\M\Big-Q4-00003-of-00002.gguf";
            Assert.Equal(new[] { path }, LaunchCheck.ModelParts(path));
        }

        // Discovery gets the paths seen in one scan. ModelParts still describes what Start checks.
        [Theory]
        [InlineData(@"C:\M\Solo.gguf")]
        [InlineData(@"C:\M\Solo-of-00002.gguf")]
        [InlineData("C:\\M\\Solo-0000\uFF11-of-00002.gguf")]
        [InlineData("C:\\M\\Solo-00001-of-0000\uFF12.gguf")]
        [InlineData(@"C:\M\Solo-00001-of-00001.gguf")]
        public void HasCompleteModelParts_SingleFile_MustBePresentOnce(string path) {
            Assert.True(LaunchCheck.HasCompleteModelParts(path, new[] { path }));
            Assert.False(LaunchCheck.HasCompleteModelParts(path, Array.Empty<string>()));
            Assert.False(LaunchCheck.HasCompleteModelParts(path, new[] { path, path }));
        }

        [Fact]
        public void HasCompleteModelParts_UnorderedScan_UsesOnlyTheLiteralFamily() {
            const string first = @"C:\M [1]\a\Big [x]-00001-of-00002.gguf";
            const string second = @"C:\M [1]\a\Big [x]-00002-of-00002.gguf";
            var paths = new[] { second, @"C:\M [1]\b\Big [x]-00001-of-00002.gguf", first, @"C:\M [1]\a\Big [x]-of-00002.gguf" };
            Assert.True(LaunchCheck.HasCompleteModelParts(first, paths));
            Assert.False(LaunchCheck.HasCompleteModelParts(paths[1], paths));
        }

        [Theory]
        [InlineData(@"a\Big [x]-00001-of-00003.gguf")]
        [InlineData(@"a\Big [x]-00000-of-00003.gguf")]
        [InlineData(@"a\Big [x]-00004-of-00003.gguf")]
        [InlineData(@"a\Big [x]-00002-of-00004.gguf")]
        [InlineData(@"b\Big [x]-00002-of-00003.gguf")]
        [InlineData(@"a\Big x-00002-of-00003.gguf")]
        [InlineData(@"a\Big [x]-2-of-00003.gguf")]
        [InlineData(@"a\Big [x]-extra-00002-of-00003.gguf")]
        [InlineData("a\\Big [x]-0000\uFF12-of-00003.gguf")]
        public void HasCompleteModelParts_ThreePathsCannotReplaceTheMissingMiddle(string substitute) {
            const string first = @"C:\M\a\Big [x]-00001-of-00003.gguf";
            const string last = @"C:\M\a\Big [x]-00003-of-00003.gguf";
            Assert.False(LaunchCheck.HasCompleteModelParts(first, new[] { first, @"C:\M\" + substitute, last }));
        }

        [Theory]
        [InlineData(@"C:\M\Big-00002-of-00002.gguf")]
        [InlineData(@"C:\M\BIG-00002-OF-00002.GGUF")]
        [InlineData(@"C:\M\Big-00003-of-00002.gguf")]
        public void HasCompleteModelParts_ExtraIndexOrDuplicate_InvalidatesTheSet(string extra) {
            const string first = @"C:\M\Big-00001-of-00002.gguf";
            const string second = @"C:\M\Big-00002-of-00002.gguf";
            Assert.False(LaunchCheck.HasCompleteModelParts(first, new[] { first, second, extra }));
        }

        [Theory]
        [InlineData(@"C:\M\Big-00000-of-00001.gguf")]
        [InlineData(@"C:\M\Big-00001-of-00000.gguf")]
        [InlineData(@"C:\M\Big-00002-of-00001.gguf")]
        [InlineData(@"C:\M\Big-00002-of-00002.gguf")]
        [InlineData(@"C:\M\Big-00001-of-00003.gguf")]
        public void HasCompleteModelParts_InvalidOrLoneShard_IsNotASingleModel(string path) {
            Assert.False(LaunchCheck.HasCompleteModelParts(path, new[] { path }));
        }

        [Theory]
        [InlineData(128, true)]
        [InlineData(129, false)]
        public void HasCompleteModelParts_AllIndicesPresent_RespectsTheLimit(int total, bool complete) {
            var paths = Enumerable.Range(1, total).Select(i => $@"C:\M\Big-{i:D5}-of-{total:D5}.gguf").ToArray();
            Assert.Equal(complete, LaunchCheck.HasCompleteModelParts(paths[0], paths));
        }

        // the record of the model: the commit memory of the last load in each load mode ("none=26624;mmap=11878")
        static LaunchFacts Commit(long free, string commits, string mode = "default") {
            var f = new LaunchFacts(); f.Memory = new MemoryFacts(); f.Memory.CommitFreeMiB = free; f.Memory.CommitLimitMiB = 127386;
            f.LastLoadCommits = commits; f.LoadMode = mode;
            return f;
        }

        static LaunchProblem Warn(LaunchFacts f) { return LaunchCheck.Evaluate(f, "memory").FirstOrDefault(p => p.Severity == Severity.Warn && p.Id == "commit"); }

        // LC-3.3 and 3.4: with a record of an earlier load, the gate warns when the free commit memory is less; the
        // text names the record. Only a warning (G-18).
        [Fact]
        public void Commit_WithARecord() {
            var w = Warn(Commit(1946, "default=27853"));
            Assert.NotNull(w);
            Assert.Equal(new[] { "Windows has 1.9 GB of commit memory free. The last load of this model with the default load mode took 27.2 GB.", "Stop a program that holds memory, or make the page file larger. Load mode mmap needs less commit memory, but the default load mode is most often mmap already." }, w.Lines);
            Assert.Null(Warn(Commit(30720, "default=27853")));
            Assert.DoesNotContain(LaunchCheck.Evaluate(Commit(1946, "default=27853"), "memory"), p => p.Severity == Severity.Refuse);
            // a record under the floor: the record decides, not the floor
            Assert.Null(Warn(Commit(3000, "default=2000")));
        }

        // With no record, the gate warns only under the floor, and the text names the floor. The start of
        // 2026-12-10 that worked had 29082 MiB free: no warning (a rule "the size of the files" would warn there).
        [Fact]
        public void Commit_WithNoRecord_TheFloor() {
            var w = Warn(Commit(1946, ""));
            Assert.Equal("Windows has 1.9 GB of commit memory free. No load of this model is known; under 4.0 GB a load is likely to fail.", w.Lines[0]);
            Assert.Null(Warn(Commit(30720, "")));
            Assert.Null(Warn(Commit(29082, null)));
            Assert.Null(Warn(Commit(LaunchLimits.CommitFloorMiB, "")));
            Assert.NotNull(Warn(Commit(LaunchLimits.CommitFloorMiB - 1, "")));
        }

        // The free memory not known: no warning. The largest programs show when Forge gives them. Load mode mmap has
        // the same rules, and its remedy does not name mmap.
        [Fact]
        public void Commit_NotKnown_Programs_Mmap() {
            Assert.Null(Warn(Commit(-1, "default=27853")));
            var n = new LaunchFacts(); n.LastLoadCommits = "default=27853";
            Assert.Empty(LaunchCheck.Evaluate(n, "memory"));
            var f = Commit(1946, "mmap=27853", "mmap"); f.Memory.LargestPrograms = new[] { "vmmemWSL 62.0 GB", "sqlservr 28.2 GB" };
            var w = Warn(f);
            Assert.Equal(new[] { "Windows has 1.9 GB of commit memory free. The last load of this model with load mode mmap took 27.2 GB.", "The largest programs: vmmemWSL 62.0 GB, sqlservr 28.2 GB.", "Stop a program that holds memory, or make the page file larger." }, w.Lines);
            Assert.Equal(Severity.Warn, w.Severity);
        }

        // Bryan, 2026-12-10 (section 7 of the brief): the number of a load holds only for its load mode (26.2 to 26.6 GB
        // with none, 11.6 GB with mmap for one model). With a number of another mode only, the floor decides, as with no
        // record, and the text says which mode has no load known.
        [Fact]
        public void Commit_TheRecordOfAnotherMode_TheFloorDecides() {
            // a load with none took 27.2 GB; a start with mmap and 20 GB free: no warning
            Assert.Null(Warn(Commit(20480, "none=27853", "mmap")));
            var w = Warn(Commit(1946, "none=27853", "mmap"));
            Assert.Equal("Windows has 1.9 GB of commit memory free. No load of this model with load mode mmap is known; under 4.0 GB a load is likely to fail.", w.Lines[0]);
            // a load with mmap took 11.6 GB; a start with none is not compared with it
            Assert.Null(Warn(Commit(20480, "mmap=11878", "none")));
            // the same mode: the number decides
            Assert.Equal("Windows has 11.0 GB of commit memory free. The last load of this model with load mode mmap took 11.6 GB.", Warn(Commit(11264, "mmap=11878", "mmap")).Lines[0]);
            // the words of a mode in another case are the same mode
            Assert.NotNull(Warn(Commit(11264, "MMAP=11878", "mmap")));
        }

        // Bryan, 2026-12-11 (section 7 of the brief): one number for each load mode. The gate uses the number of the mode
        // of this start, and the numbers of the other modes do not count. A user who loads with none (26 GB), tries mmap
        // one time and goes back to none still gets the warning with 20 GB free.
        [Fact]
        public void Commit_OneNumberForEachMode() {
            string both = "none=26624;mmap=11878";
            Assert.Equal("Windows has 20.0 GB of commit memory free. The last load of this model with load mode none took 26.0 GB.", Warn(Commit(20480, both, "none")).Lines[0]);
            Assert.Null(Warn(Commit(20480, both, "mmap")));
            Assert.Equal("Windows has 11.0 GB of commit memory free. The last load of this model with load mode mmap took 11.6 GB.", Warn(Commit(11264, both, "mmap")).Lines[0]);
            // the order of the pairs does not count
            Assert.Equal("Windows has 20.0 GB of commit memory free. The last load of this model with load mode none took 26.0 GB.", Warn(Commit(20480, "mmap=11878;none=26624", "none")).Lines[0]);
            // a mode with no number of its own: the floor, and the text names the mode
            Assert.Null(Warn(Commit(20480, both, "default")));
            Assert.Equal("Windows has 1.9 GB of commit memory free. No load of this model with the default load mode is known; under 4.0 GB a load is likely to fail.", Warn(Commit(1946, both, "default")).Lines[0]);
        }

        // A note of the lead on 6c540e9 (LC-3.4): the default of llama-server is "mmap, unless a device does not support it",
        // so in the default mode the remedy does not promise the gain of mmap. Another mode that is not mmap keeps it.
        [Fact]
        public void Commit_TheRemedyOfEachMode() {
            string fixOther = "Stop a program that holds memory, make the page file larger, or set Load mode to mmap (it needs less commit memory, but reads a prompt at less than half the speed).";
            string fixDefault = "Stop a program that holds memory, or make the page file larger. Load mode mmap needs less commit memory, but the default load mode is most often mmap already.";
            Assert.Equal(fixDefault, Warn(Commit(1946, "", "default")).Lines[1]);
            Assert.Equal(fixDefault, Warn(Commit(1946, "", "DEFAULT")).Lines[1]);
            Assert.Equal(fixOther, Warn(Commit(1946, "", "none")).Lines[1]);
            Assert.Equal(fixOther, Warn(Commit(1946, "", "dio")).Lines[1]);
            Assert.Equal("Stop a program that holds memory, or make the page file larger.", Warn(Commit(1946, "", "mmap")).Lines[1]);
        }

        // A pair with no mode, or with a number that is not digits over 0, is no number: it matches no start.
        [Fact]
        public void Commit_APairThatIsNotWhole_IsNotUsed() {
            Assert.Null(Warn(Commit(20480, "=27853", "default")));
            Assert.Equal("Windows has 1.9 GB of commit memory free. No load of this model is known; under 4.0 GB a load is likely to fail.", Warn(Commit(1946, "=27853;none=12 GB;mmap;dio=-3;mlock=0", "none")).Lines[0]);
            Assert.Null(Warn(Commit(20480, "none=abc;none;mmap=27853", "none")));
            // one whole pair among others that are not
            Assert.NotNull(Warn(Commit(20480, "none;mmap=;none=26624", "none")));
        }

        // A start with no mode ("") matches no number, and the text says "this load mode".
        [Fact]
        public void Commit_AModeNotKnown_UsesNoNumber() {
            Assert.Null(Warn(Commit(20480, "default=27853", "")));
            Assert.Equal("Windows has 1.9 GB of commit memory free. No load of this model with this load mode is known; under 4.0 GB a load is likely to fail.", Warn(Commit(1946, "default=27853", "")).Lines[0]);
        }

        // LC-1.6: at Ready the State card gives the GPU memory that the server took (the free memory of the GPU before the
        // start minus at Ready). Under 85 percent of TestGpuMiB of the record (the set at the speed test), it says that
        // less of the model is on the GPU, with the two numbers. With no number (no NVIDIA card): no text; no record: the
        // number only.
        [Fact]
        public void GpuTook_TheNumberAndTheWarning() {
            Assert.Null(LaunchCheck.GpuTook(-1, 9929));
            Assert.Null(LaunchCheck.GpuTook(-1, -1));
            Assert.Equal("The server took 9.7 GB of GPU memory.", LaunchCheck.GpuTook(9929, -1));
            Assert.Equal("The server took 9.7 GB of GPU memory.", LaunchCheck.GpuTook(9929, 0));
            Assert.Equal("The server took 6.8 GB of GPU memory. Less of the model is on the GPU than at the speed test: 6.8 GB now, 9.7 GB then. Another program can hold GPU memory, or the settings changed.", LaunchCheck.GpuTook(7000, 9929));
            // the edge: exactly 85 percent is no warning; just under it is
            Assert.Equal("The server took 8.3 GB of GPU memory.", LaunchCheck.GpuTook(8500, 10000));
            Assert.Contains("Less of the model", LaunchCheck.GpuTook(8499, 10000));
            Assert.Equal("The server took 0.0 GB of GPU memory.", LaunchCheck.GpuTook(0, -1));
        }

        [Fact]
        public void AnUnknownStep_GivesNothing() {
            Assert.Empty(LaunchCheck.Evaluate(AllBad("Start"), "other"));
            Assert.Empty(LaunchCheck.Evaluate(null, "work"));
        }
    }
}
