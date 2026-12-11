// Unit tests of src/SpeedPlan.cs: the sets of Find the fastest settings (plan claim 1, LC-1.1, 1.3, 1.4) with the
// margin that Bryan approved on 2026-12-11 ("40% is approved", section 7 of the brief). The speeds and the MiB are
// those of the table of 2026-12-10 (31.0, 35.9, 36.2 at 1024, 512, 256 MiB free; 35.5 and 26.3 for one placement).
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Forge.Native.Tests
{
    public class SpeedPlanTests
    {
        static FitReport Placed(int layers, int overflowing, long usedMiB) {
            var f = new FitReport();
            var d = new FitDevice(); d.Name = "CUDA0 (NVIDIA GeForce RTX 4070)"; d.Layers = layers; d.Overflowing = overflowing; d.UsedMiB = usedMiB; d.FreeMiB = 11035 - usedMiB;
            f.Devices.Add(d); f.ExpertLayersOnCpu = overflowing; f.UsedMiB = usedMiB; f.FreeAfterMiB = 11035 - usedMiB;
            f.GpuLayers = 42; f.Layers = 42;
            return f;
        }

        static SpeedRow Row(SpeedSet s, double gen, double gpuMiB, FitReport fit = null) {
            var r = new SpeedRow(); r.Set = s; r.Loaded = gen >= 0; r.Gen = gen < 0 ? 0 : gen; r.GpuMiB = gpuMiB; r.Fit = fit;
            return r;
        }

        static SpeedRow Failed(SpeedSet s) { var r = new SpeedRow(); r.Set = s; r.Loaded = false; return r; }

        static List<SpeedRow> Rows(params SpeedRow[] rows) { return new List<SpeedRow>(rows); }

        // ---- the margin: ONE named value, 40 percent ----
        [Fact]
        public void TheMargin_IsFortyPercent() {
            Assert.Equal(40, SpeedPlan.MarginPercent);
            Assert.Equal(7, SpeedPlan.MaxLoads);
        }

        [Fact]
        public void Faster_AtTheEdges() {
            // a factor of exactly 1.40 is not faster; a factor just above it is
            Assert.False(SpeedPlan.Faster(14.0, 10.0));
            Assert.True(SpeedPlan.Faster(14.01, 10.0));
            Assert.False(SpeedPlan.Faster(35.0, 25.0));
            Assert.True(SpeedPlan.Faster(35.1, 25.0));
            // the same placement gave 35.5 and later 26.3 (a factor of 1.35): neither is faster
            Assert.False(SpeedPlan.Faster(35.5, 26.3));
            Assert.False(SpeedPlan.Faster(26.3, 35.5));
            // a copy with 5 in place of 40 calls 36.2 faster than 31.0 (1.17)
            Assert.False(SpeedPlan.Faster(36.2, 31.0));
            Assert.False(SpeedPlan.Faster(10.0, 10.0));
        }

        // each set asks 3 questions; the first is a warm-up and does not count; the speed is the median of the others
        [Fact]
        public void Speed_DropsTheFirstReading() {
            Assert.Equal(30.0, SpeedPlan.Speed(new List<double> { 5.0, 28.0, 32.0 }), 6);
            Assert.Equal(35.5, SpeedPlan.Speed(new List<double> { 99.0, 35.5, 35.5 }), 6);
            Assert.Equal(31.0, SpeedPlan.Speed(new List<double> { 1.0, 30.0, 31.0, 40.0 }), 6);
            // with only the warm-up, the warm-up is the speed; with none, 0
            Assert.Equal(12.0, SpeedPlan.Speed(new List<double> { 12.0 }), 6);
            Assert.Equal(0.0, SpeedPlan.Speed(new List<double>()), 6);
            Assert.Equal(0.0, SpeedPlan.Speed(null), 6);
        }

        // ---- LC-1.1: the first sets have -ngl auto, --n-cpu-moe 0 and --fit-target, whatever the boxes hold ----
        [Theory]
        [InlineData("0", "95")]
        [InlineData("99", "32")]
        [InlineData("auto", "0")]
        [InlineData("", "")]
        public void TheFirstSet_IsFitted(string ngl, string moe) {
            var s = SpeedPlan.Next(Rows(), ngl, moe, true);
            Assert.Equal("fitted", s.Kind);
            Assert.Equal("auto", s.Ngl);
            Assert.Equal("0", s.Moe);
            Assert.Equal(1024, s.FitTargetMiB);
            Assert.Equal("512", s.UBatch);
            Assert.Equal("f16", s.Kv);
        }

        // ---- LC-1.3: the placement part ----
        [Fact]
        public void Placement_GoesOnWhileEachSetIsFaster() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var r1 = Row(a, 10.0, 9929, Placed(41, 29, 9929));
            var b = SpeedPlan.Next(Rows(r1), "auto", "0", true);
            Assert.Equal("fitted", b.Kind); Assert.Equal(512, b.FitTargetMiB);
            var r2 = Row(b, 14.5, 10393, Placed(41, 28, 10393));
            var c = SpeedPlan.Next(Rows(r1, r2), "auto", "0", true);
            Assert.Equal("fitted", c.Kind); Assert.Equal(256, c.FitTargetMiB);
            // after the three targets: no fourth fitted set
            var r3 = Row(c, 21.0, 10685, Placed(41, 28, 10685));
            Assert.NotEqual("fitted", SpeedPlan.Next(Rows(r1, r2, r3), "auto", "0", true).Kind);
        }

        [Fact]
        public void Placement_StopsAtASetThatIsNotFaster() {
            // 31.0 then 35.9: not faster by more than 40 percent, so 256 is not loaded (a copy that loads each target fails)
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var r1 = Row(a, 31.0, 9929, Placed(41, 29, 9929));
            var b = SpeedPlan.Next(Rows(r1), "auto", "0", true);
            var r2 = Row(b, 35.9, 10393, Placed(41, 28, 10393));
            var n = SpeedPlan.Next(Rows(r1, r2), "auto", "0", true);
            Assert.NotEqual("fitted", n.Kind);
            Assert.Equal("ub", n.Kind);
        }

        [Fact]
        public void Placement_StopsAtASetThatDoesNotLoad() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var r1 = Row(a, 31.0, 9929, Placed(41, 29, 9929));
            var b = SpeedPlan.Next(Rows(r1), "auto", "0", true);
            var n = SpeedPlan.Next(Rows(r1, Failed(b)), "auto", "0", true);
            Assert.Equal("ub", n.Kind);
            // the tuning sets go on the placement that loaded
            Assert.Equal(1024, n.FitTargetMiB);
            Assert.Equal("2048", n.UBatch);
        }

        [Fact]
        public void Placement_AModelThatFitsAsAWhole_GetsOneSet() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var whole = new FitReport(); whole.FitsWhole = true; whole.GpuLayers = 29; whole.Layers = 29;
            var n = SpeedPlan.Next(Rows(Row(a, 80.0, 9761, whole)), "auto", "0", true);
            Assert.Equal("ub", n.Kind);
        }

        [Fact]
        public void Placement_ASetWithThePlacementOfAnEarlierSet_Stops() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var r1 = Row(a, 31.0, 9929, Placed(41, 29, 9929));
            // the fit line of the second set uses the MiB of the first: the load stops at once, no measurement
            Assert.Equal(0, SpeedPlan.SamePlacement(Rows(r1), Placed(41, 29, 9929)));
            Assert.Equal(-1, SpeedPlan.SamePlacement(Rows(r1), Placed(41, 28, 10393)));
            Assert.Equal(-1, SpeedPlan.SamePlacement(Rows(r1), new FitReport()));
            Assert.Equal(-1, SpeedPlan.SamePlacement(Rows(r1), null));
            var b = SpeedPlan.Next(Rows(r1), "auto", "0", true);
            var same = Failed(b); same.SamePlacement = true; same.Fit = Placed(41, 29, 9929);
            Assert.Equal("ub", SpeedPlan.Next(Rows(r1, same), "auto", "0", true).Kind);
            // a row of the boxes does not count as an earlier placement
            var y = new SpeedSet(); y.Kind = "yours"; y.Ngl = "0"; y.Moe = "95"; y.UBatch = "512"; y.Kv = "f16"; y.FitTargetMiB = -1;
            Assert.Equal(-1, SpeedPlan.SamePlacement(Rows(Row(y, 9.8, 600, Placed(41, 29, 9929))), Placed(41, 29, 9929)));
        }

        // a llama-server with no --fit-target: one fitted set, with no target
        [Fact]
        public void Placement_WithNoFitTargetOption_OneSet() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", false);
            Assert.Equal("fitted", a.Kind); Assert.Equal(-1, a.FitTargetMiB);
            Assert.Equal("ub", SpeedPlan.Next(Rows(Row(a, 10.0, 9929, Placed(41, 29, 9929))), "auto", "0", false).Kind);
        }

        // ---- LC-1.4: the values of the boxes are one row when they are not auto and 0 ----
        [Fact]
        public void Yours_WhenTheBoxesAreNotAutoAndZero() {
            var a = SpeedPlan.Next(Rows(), "0", "95", true);
            var r1 = Row(a, 31.0, 9929, Placed(41, 29, 9929));
            var r2 = Failed(SpeedPlan.Next(Rows(r1), "0", "95", true));
            var y = SpeedPlan.Next(Rows(r1, r2), "0", "95", true);
            Assert.Equal("yours", y.Kind);
            Assert.Equal("0", y.Ngl); Assert.Equal("95", y.Moe); Assert.Equal(-1, y.FitTargetMiB);
            Assert.Equal("512", y.UBatch); Assert.Equal("f16", y.Kv);
            // one time only
            Assert.Equal("ub", SpeedPlan.Next(Rows(r1, r2, Row(y, 9.8, 600)), "0", "95", true).Kind);
            // auto and 0 (or empty): no such row
            Assert.Equal("ub", SpeedPlan.Next(Rows(r1, r2), "auto", "0", true).Kind);
            Assert.Equal("ub", SpeedPlan.Next(Rows(r1, r2), "", "", true).Kind);
            // either one not auto and 0
            Assert.Equal("yours", SpeedPlan.Next(Rows(r1, r2), "auto", "32", true).Kind);
            Assert.Equal("yours", SpeedPlan.Next(Rows(r1, r2), "99", "0", true).Kind);
            Assert.Equal("yours", SpeedPlan.Next(Rows(r1, r2), "all", "", true).Kind);
        }

        // review of pull request #3, item 2: llama.cpp reads "auto" and "all" only in lower case (common/arg.cpp).
        // A box with "AUTO" or "All" is the same as "auto" or "all", and a set never has the word in upper case.
        [Fact]
        public void TheLayerWords_InAnyCase_AreTheLowerCaseWords() {
            var a = SpeedPlan.Next(Rows(), "AUTO", "0", true);
            var r1 = Row(a, 31.0, 9929, Placed(41, 29, 9929));
            var r2 = Failed(SpeedPlan.Next(Rows(r1), "AUTO", "0", true));
            // AUTO and 0: no row of the boxes, as with auto and 0
            Assert.Equal("ub", SpeedPlan.Next(Rows(r1, r2), "AUTO", "0", true).Kind);
            Assert.Equal("ub", SpeedPlan.Next(Rows(r1, r2), " Auto ", "", true).Kind);
            // All: the row of the boxes has all
            var y = SpeedPlan.Next(Rows(r1, r2), "All", "0", true);
            Assert.Equal("yours", y.Kind);
            Assert.Equal("all", y.Ngl);
            // AUTO with expert layers on the CPU: the row has auto
            var z = SpeedPlan.Next(Rows(r1, r2), "AUTO", "32", true);
            Assert.Equal("yours", z.Kind);
            Assert.Equal("auto", z.Ngl);
            Assert.Equal("yours: -ngl auto, moe 32", SpeedPlan.Label(z));
        }

        // ---- the tuning sets on the best placement, and 7 loads at most ----
        [Fact]
        public void Tuning_UBatchThenKv_OnTheBest() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var r1 = Row(a, 31.0, 9929, Placed(41, 29, 9929));
            var r2 = Row(SpeedPlan.Next(Rows(r1), "auto", "0", true), 35.9, 10393, Placed(41, 28, 10393));
            var ub = SpeedPlan.Next(Rows(r1, r2), "auto", "0", true);
            // the mark of the two is 1024 (within 40 percent, more free memory)
            Assert.Equal("ub", ub.Kind); Assert.Equal(1024, ub.FitTargetMiB); Assert.Equal("2048", ub.UBatch); Assert.Equal("f16", ub.Kv);
            Assert.Equal("auto", ub.Ngl); Assert.Equal("0", ub.Moe);
            // the KV set: on the mark of the placement and the ub set
            var kv1 = SpeedPlan.Next(Rows(r1, r2, Row(ub, 50.0, 10000)), "auto", "0", true);
            Assert.Equal("kv", kv1.Kind); Assert.Equal("2048", kv1.UBatch); Assert.Equal("q8_0", kv1.Kv); Assert.Equal(1024, kv1.FitTargetMiB);
            var kv2 = SpeedPlan.Next(Rows(r1, r2, Failed(ub)), "auto", "0", true);
            Assert.Equal("kv", kv2.Kind); Assert.Equal("512", kv2.UBatch); Assert.Equal("q8_0", kv2.Kv);
            Assert.Null(SpeedPlan.Next(Rows(r1, r2, Failed(ub), Row(kv2, 30.0, 9000)), "auto", "0", true));
        }

        [Fact]
        public void NoPlacementLoaded_TheTestEnds() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            Assert.Null(SpeedPlan.Next(Rows(Failed(a)), "auto", "0", true));
            // the row of the boxes still loads after a fitted set that did not
            var y = SpeedPlan.Next(Rows(Failed(a)), "0", "95", true);
            Assert.Equal("yours", y.Kind);
            Assert.Null(SpeedPlan.Next(Rows(Failed(a), Failed(y)), "0", "95", true));
        }

        [Fact]
        public void SevenLoadsAtMost() {
            var rows = Rows();
            int n = 0;
            for (var s = SpeedPlan.Next(rows, "0", "95", true); s != null; s = SpeedPlan.Next(rows, "0", "95", true)) {
                rows.Add(Row(s, 20.0 + 15.0 * rows.Count, 9000 + rows.Count, Placed(41, 29 - rows.Count, 9000 + rows.Count)));
                n++;
                Assert.True(n <= SpeedPlan.MaxLoads);
            }
            Assert.True(n <= SpeedPlan.MaxLoads);
            var many = Rows();
            for (int i = 0; i < SpeedPlan.MaxLoads; i++) many.Add(Row(SpeedPlan.Next(Rows(), "auto", "0", true), 10.0, 9000));
            Assert.Null(SpeedPlan.Next(many, "0", "95", true));
        }

        // ---- the mark ----
        [Fact]
        public void Mark_WithinTheMargin_TheMostFreeGpuMemory() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var b = SpeedPlan.Next(Rows(Row(a, 31.0, 9929)), "auto", "0", true);
            var r1024 = Row(a, 31.0, 9929);
            var r512 = Row(b, 35.9, 10393);
            var c = new SpeedSet(); c.Kind = "fitted"; c.Ngl = "auto"; c.Moe = "0"; c.UBatch = "512"; c.Kv = "f16"; c.FitTargetMiB = 256;
            var r256 = Row(c, 36.2, 10685);
            // a copy that marks 36.2 before 35.9 fails: all three are within 40 percent, and 1024 leaves the most free
            Assert.Same(r1024, SpeedPlan.Mark(Rows(r1024, r512, r256)));
            Assert.Same(r512, SpeedPlan.Mark(Rows(r512, r256)));
            // a set more than 40 percent faster wins, with less free memory
            var fast = Row(c, 50.3, 10685);
            Assert.Same(fast, SpeedPlan.Mark(Rows(Row(a, 35.9, 9929), fast)));
            // exactly 1.40: within, so the most free memory
            var low = Row(a, 25.0, 9000);
            Assert.Same(low, SpeedPlan.Mark(Rows(low, Row(c, 35.0, 10000))));
            // the same free memory: the faster one
            var x = Row(a, 30.0, 9000); var y = Row(c, 33.0, 9000);
            Assert.Same(y, SpeedPlan.Mark(Rows(x, y)));
            // rows that did not load, or that have no speed, get no mark
            Assert.Null(SpeedPlan.Mark(Rows(Failed(a), Row(a, 0.0, 9000))));
            Assert.Null(SpeedPlan.Mark(Rows()));
            Assert.Null(SpeedPlan.Mark(null));
        }

        // a row whose GPU memory was not read (no buffer line) has GpuMiB -1: it does not count as the most free memory
        [Fact]
        public void Mark_AMemoryNotRead_DoesNotWin() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var known = Row(a, 31.0, 9929); var unread = Row(a, 35.9, -1);
            Assert.Same(known, SpeedPlan.Mark(Rows(known, unread)));
            Assert.Same(known, SpeedPlan.Mark(Rows(unread, known)));
            // the note does not say that the marked set leaves more free memory: the other was not read
            Assert.Equal("The marked set is not the one with the highest speed (35.9 tokens each second): the two are within 40 percent, which one load cannot tell apart, and the GPU memory of the faster set was not read.", SpeedPlan.MarkNote(Rows(known, unread)));
            // none read: the faster one
            var unread2 = Row(a, 30.0, -1);
            Assert.Same(unread, SpeedPlan.Mark(Rows(unread2, unread)));
            // a set more than 40 percent faster still wins, read or not
            var fast = Row(a, 50.0, -1);
            Assert.Same(fast, SpeedPlan.Mark(Rows(known, fast)));
            Assert.Null(SpeedPlan.MarkNote(Rows(known, fast)));
        }

        // the text of the result says why the mark is not on the set with the highest speed; the number is the named value
        [Fact]
        public void MarkNote_SaysWhy() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            var r1 = Row(a, 31.0, 9929); var r2 = Row(a, 35.9, 10393);
            Assert.Equal("The marked set is not the one with the highest speed (35.9 tokens each second): the two are within 40 percent, which one load cannot tell apart, and the marked set leaves more free GPU memory.", SpeedPlan.MarkNote(Rows(r1, r2)));
            Assert.Null(SpeedPlan.MarkNote(Rows(r2)));
            Assert.Null(SpeedPlan.MarkNote(Rows(Row(a, 31.0, 9000), Row(a, 50.0, 10000))));
            Assert.Null(SpeedPlan.MarkNote(Rows()));
        }

        // ---- LC-1.4: the table ----
        [Fact]
        public void Label_OfEachSet() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            Assert.Equal("auto, 1024 MiB free", SpeedPlan.Label(a));
            var y = SpeedPlan.Next(Rows(Failed(a)), "0", "95", true);
            Assert.Equal("yours: -ngl 0, moe 95", SpeedPlan.Label(y));
            var ub = SpeedPlan.Next(Rows(Row(a, 31.0, 9929)), "auto", "0", false);
            Assert.Equal("auto, 1024 MiB free, -ub 2048", SpeedPlan.Label(ub));
            var nf = SpeedPlan.Next(Rows(), "auto", "0", false);
            Assert.Equal("auto", SpeedPlan.Label(nf));
            Assert.Equal("auto, -ub 2048", SpeedPlan.Label(SpeedPlan.Next(Rows(Row(nf, 31.0, 9929)), "auto", "0", false)));
            var k = new SpeedSet(); k.Kind = "kv"; k.Ngl = "0"; k.Moe = "95"; k.UBatch = "2048"; k.Kv = "q8_0"; k.FitTargetMiB = -1;
            Assert.Equal("yours: -ngl 0, moe 95, -ub 2048, KV q8_0", SpeedPlan.Label(k));
            Assert.Equal("", SpeedPlan.Label(null));
        }

        [Fact]
        public void Placement_TextOfEachRow() {
            var a = SpeedPlan.Next(Rows(), "auto", "0", true);
            Assert.Equal("41 layers on the GPU, the experts of 29 off the GPU", SpeedPlan.Placement(Row(a, 31.0, 9929, Placed(41, 29, 9929))));
            Assert.Equal("41 layers on the GPU", SpeedPlan.Placement(Row(a, 31.0, 9929, Placed(41, 0, 9929))));
            var whole = new FitReport(); whole.FitsWhole = true; whole.GpuLayers = 29; whole.Layers = 29;
            Assert.Equal("the whole model on the GPU", SpeedPlan.Placement(Row(a, 80.0, 9761, whole)));
            // a row with no layer on a GPU says "the CPU only"
            var cpu = new FitReport(); cpu.GpuLayers = 0; cpu.Layers = 42;
            Assert.Equal("the CPU only: no layer is on the GPU", SpeedPlan.Placement(Row(a, 9.8, 600, cpu)));
            var some = new FitReport(); some.GpuLayers = 30; some.Layers = 42;
            Assert.Equal("30 of 42 layers on the GPU", SpeedPlan.Placement(Row(a, 20.0, 8000, some)));
            Assert.Equal("", SpeedPlan.Placement(Row(a, 20.0, 8000, new FitReport())));
            Assert.Equal("", SpeedPlan.Placement(Row(a, 20.0, 8000)));
            Assert.Equal("", SpeedPlan.Placement(Failed(a)));
            Assert.Equal("", SpeedPlan.Placement(null));
        }
    }
}
