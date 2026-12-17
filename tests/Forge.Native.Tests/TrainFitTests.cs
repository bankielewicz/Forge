// TR-3.1. The estimate uses the parameter count of the source model.
using Xunit;

namespace Forge.Native.Tests {
    public class TrainFitTests {
        const long QwenParameters = 7615616512L;

        [Fact]
        public void QwenAtFourBits_TrainsHereWithQuickTry() {
            var result = TrainFit.Check(parameters: QwenParameters, bits: 4, tokens: TrainPlan.QuickTry.Tokens,
                                        gpuTotalMiB: 12227, nvidia: true);
            Assert.Equal(7715, result.NeedMiB);
            Assert.Equal("trains here", result.State);
        }

        [Fact]
        public void SameModelAtSixteenBits_NeedsMoreThanTheGpuHas() {
            var result = TrainFit.Check(QwenParameters, 16, 512, 12227, true);
            Assert.Equal(16793, result.NeedMiB);
            Assert.Equal("too large to train", result.State);
        }

        // 11024 MiB leaves 10000 after the desktop. At 16 bits each 524288 parameters add one MiB.
        [Theory]
        [InlineData(3529506816L, 9000, "trains here")]
        [InlineData(3530031104L, 9001, "tight")]
        [InlineData(4053794816L, 10000, "tight")]
        [InlineData(4054319104L, 10001, "too large to train")]
        public void UsableMemory_AtEachLimitAndOneMiBOver(long parameters, long need, string state) {
            var result = TrainFit.Check(parameters, 16, 512, 11024, true);
            Assert.Equal(need, result.NeedMiB);
            Assert.Equal(state, result.State);
        }

        [Fact]
        public void LongerExamples_NeedMoreMemoryOnTheSameGpu() {
            var standard = TrainFit.Check(QwenParameters, 4, TrainPlan.Standard.Tokens, 10000, true);
            var thorough = TrainFit.Check(QwenParameters, 4, TrainPlan.Thorough.Tokens, 10000, true);
            Assert.Equal(8483, standard.NeedMiB);
            Assert.Equal("tight", standard.State);
            Assert.Equal(10019, thorough.NeedMiB);
            Assert.Equal("too large to train", thorough.State);
        }

        [Fact]
        public void Fractions_DropThePartOfAMiBForWeightsAndTokensSeparately() {
            // 0.75 MiB of weights and 769.5 MiB for tokens.
            var result = TrainFit.Check(1048576, 4, 513, 8192, true);
            Assert.Equal(2269, result.NeedMiB);
        }

        [Theory]
        [InlineData(QwenParameters)]
        [InlineData(0)]
        public void NoNvidiaGpu_GivesNoEstimate(long parameters) {
            var result = TrainFit.Check(parameters, 4, 512, 12227, false);
            Assert.Equal("no NVIDIA GPU", result.State);
            Assert.Equal(0, result.NeedMiB);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(long.MinValue)]
        public void MissingGpuMemory_LeavesTheEstimateUnknown(long gpuTotalMiB) {
            var result = TrainFit.Check(QwenParameters, 4, 512, gpuTotalMiB, true);
            Assert.Equal("not known", result.State);
            Assert.Equal(0, result.NeedMiB);
        }

        [Fact]
        public void NoNvidiaGpu_TakesPrecedenceOverMissingMemory() {
            var result = TrainFit.Check(QwenParameters, 4, 512, 0, false);
            Assert.Equal("no NVIDIA GPU", result.State);
            Assert.Equal(0, result.NeedMiB);
        }

        [Fact]
        public void PositiveMemory_BelowTheDesktopReserveStillGivesAnEstimate() {
            var result = TrainFit.Check(QwenParameters, 4, 512, 1, true);
            Assert.Equal("too large to train", result.State);
            Assert.Equal(7715, result.NeedMiB);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void MissingParameterCount_LeavesTheEstimateUnknown(long parameters) {
            var result = TrainFit.Check(parameters, 4, 512, 12227, true);
            Assert.Equal("not known", result.State);
            Assert.Equal(0, result.NeedMiB);
        }
    }
}
