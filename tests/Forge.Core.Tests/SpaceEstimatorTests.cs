using System.Collections.Generic;
using Xunit;

namespace Forge.Core.Tests;

public class SpaceEstimatorTests {
    // Each row: the bytes of the file, the bytes present and the free bytes, then what the answer says about the part and the space.
    [Theory]
    [InlineData(4294967296, 3221225472, 8589934592, "Smaller, credit 3221225472 if it matches, left 1073741824", "needs 1095216661, fits, short 0, after 7516192768")]
    [InlineData(40, 35, 5, "Smaller, credit 35 if it matches, left 5", "needs 6, does not fit, short 1, after 0")]
    [InlineData(40, 35, 6, "Smaller, credit 35 if it matches, left 5", "needs 6, fits, short 0, after 1")]
    [InlineData(100, 0, 101, "Fresh, credit 0, left 100", "needs 102, does not fit, short 1, after 1")]
    [InlineData(100, 0, 102, "Fresh, credit 0, left 100", "needs 102, fits, short 0, after 2")]
    public void Estimate_CountsTheBytesLeftAndTheMargin(long file, long present, long free, string part, string space) {
        Check(file, present, free, part, space);
    }

    // A full part costs no more bytes, but nothing is proved about it. A part that is too large is another file:
    // it stays, it gets no credit, and its bytes do not count as free space.
    [Theory]
    [InlineData(40, 40, 0, "FullSizeUnchecked, credit 40 if it matches, left 0", "needs 0, fits, short 0, after 0")]
    [InlineData(40, 41, 40, "TooLarge, credit 0, left 40", "needs 41, does not fit, short 1, after 0")]
    [InlineData(40, 41, 41, "TooLarge, credit 0, left 40", "needs 41, fits, short 0, after 1")]
    public void Estimate_TakesNoPartAsProof(long file, long present, long free, string part, string space) {
        Check(file, present, free, part, space);
    }

    // No free bytes is an answer too. With less room than the bytes left there is no number for the space after the download.
    [Theory]
    [InlineData(1, 0, 0, "Fresh, credit 0, left 1", "needs 2, does not fit, short 2, after none")]
    [InlineData(1, 0, 1, "Fresh, credit 0, left 1", "needs 2, does not fit, short 1, after 0")]
    [InlineData(40, 0, 39, "Fresh, credit 0, left 40", "needs 41, does not fit, short 2, after none")]
    public void Estimate_ClaimsNoNegativeSpace(long file, long present, long free, string part, string space) {
        Check(file, present, free, part, space);
    }

    // The margin of the largest files is more than Int64 can hold.
    [Theory]
    [InlineData(long.MaxValue, 0, long.MaxValue, "Fresh, credit 0, left 9223372036854775807", "needs 9407839477591871324, does not fit, short 184467440737095517, after 0")]
    [InlineData(9042521604759584124, 0, long.MaxValue, "Fresh, credit 0, left 9042521604759584124", "needs 9223372036854775807, fits, short 0, after 180850432095191683")]
    [InlineData(9042521604759584125, 0, long.MaxValue, "Fresh, credit 0, left 9042521604759584125", "needs 9223372036854775808, does not fit, short 1, after 180850432095191682")]
    [InlineData(long.MaxValue, 9223372036854775806, 2, "Smaller, credit 9223372036854775806 if it matches, left 1", "needs 2, fits, short 0, after 1")]
    [InlineData(long.MaxValue, long.MaxValue, 0, "FullSizeUnchecked, credit 9223372036854775807 if it matches, left 0", "needs 0, fits, short 0, after 0")]
    [InlineData(9223372036854775806, long.MaxValue, long.MaxValue, "TooLarge, credit 0, left 9223372036854775806", "needs 9407839477591871323, does not fit, short 184467440737095516, after 1")]
    public void Estimate_IsExactAtTheEndOfInt64(long file, long present, long free, string part, string space) {
        Check(file, present, free, part, space);
    }

    [Fact]
    public void Estimate_NeedsTheSmallestWholeNumberWithTwoPercentMore() {
        var wrong = new List<long>();
        for (long left = 1; left <= 5000; left++) {
            if (SpaceEstimator.Estimate(left, 0, 0) is not SpaceAnswer.Estimated { Estimate: var e }
                || e.RequiredFreeBytes * 100 < left * 102
                || (e.RequiredFreeBytes - 1) * 100 >= left * 102) {
                wrong.Add(left);
            }
        }
        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData(0, 0, 0, "FileSize BelowMinimum")]
    [InlineData(1, -1, 0, "AlreadyPresent BelowMinimum")]
    [InlineData(1, 0, -1, "FreeSpace BelowMinimum")]
    [InlineData(long.MinValue, long.MinValue, long.MinValue, "FileSize BelowMinimum, AlreadyPresent BelowMinimum, FreeSpace BelowMinimum")]
    public void Estimate_NamesEachNumberThatItCannotUse(long file, long present, long free, string expected) {
        Assert.Equal(expected, Shown.Of(SpaceEstimator.Estimate(file, present, free)));
    }

    private static void Check(long file, long present, long free, string part, string space) {
        Assert.Equal($"{file}/{present}/{free} {part}; {space}", Shown.Of(SpaceEstimator.Estimate(file, present, free)));
    }
}
