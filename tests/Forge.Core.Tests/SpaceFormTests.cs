using System.Globalization;
using Xunit;

namespace Forge.Core.Tests;

public class SpaceFormTests {
    private const string Good = "4294967296/3221225472/8589934592 Smaller, credit 3221225472 if it matches, left 1073741824; needs 1095216661, fits, short 0, after 7516192768";

    [Fact]
    public void Answer_EstimatesFromThreeTypedSizes() {
        Assert.Equal(Good, Answer("4", "3 GiB", "8192 MiB"));
    }

    [Theory]
    [InlineData("", "-1", "5 GB", "FileSize Missing, AlreadyPresent Malformed, FreeSpace UnsupportedUnit")]
    [InlineData("4", "", "8", "AlreadyPresent Missing")]
    [InlineData("0", "0", "8", "FileSize BelowMinimum")]
    public void Answer_NamesEveryFieldToTypeAgain(string file, string present, string free, string expected) {
        Assert.Equal(expected, Answer(file, present, free));
    }

    [Fact]
    public void Answer_ToABadEditHoldsNoEarlierNumbers() {
        string first = Answer("4", "3", "8"), edited = Answer("4", "3", "8,"), again = Answer("4", "3", "8");
        Assert.Equal($"{Good} | FreeSpace Malformed | {Good}", $"{first} | {edited} | {again}");
    }

    // 1.0001 KiB is a little more than 1024 bytes, so with 1 KiB present one whole byte is left.
    [Fact]
    public void Answer_CountsAFractionOfAByteAsAByteLeft() {
        Assert.Equal("1025/1024/2 Smaller, credit 1024 if it matches, left 1; needs 2, fits, short 0, after 1", Answer("1.0001 KiB", "1 KiB", "2 B"));
    }

    private static string Answer(string? file, string? present, string? free) {
        return Shown.Of(SpaceForm.Answer(file, present, free, CultureInfo.InvariantCulture.NumberFormat));
    }
}
