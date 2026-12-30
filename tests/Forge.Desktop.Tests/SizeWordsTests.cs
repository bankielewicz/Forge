using System.Globalization;
using Xunit;

namespace Forge.Desktop.Tests;

public class SizeWordsTests {
    [Theory]
    [InlineData(0, true, "0 B", true)]
    [InlineData(1, true, "1 B", true)]
    [InlineData(1023, true, "1,023 B", true)]
    [InlineData(1024, false, "1 KiB", true)]
    [InlineData(1025, true, "1.01 KiB", false)]
    [InlineData(1025, false, "1 KiB", false)]
    [InlineData(1048575, true, "1 MiB", false)]
    [InlineData(1048575, false, "1,023.99 KiB", false)]
    [InlineData(1073741823, true, "1 GiB", false)]
    [InlineData(1073741824, true, "1 GiB", true)]
    [InlineData(1073741825, true, "1.01 GiB", false)]
    [InlineData(1610612736, false, "1.5 GiB", true)]
    [InlineData(7516192767, false, "6.99 GiB", false)]
    [InlineData(long.MaxValue, true, "8,589,934,592 GiB", false)]
    [InlineData(long.MaxValue, false, "8,589,934,591.99 GiB", false)]
    public void Readable_RoundsOnlyToTheSideThatIsAsked(long bytes, bool up, string text, bool exact) {
        (string words, bool isExact) = SizeWords.Readable(bytes, up, CultureInfo.GetCultureInfo("en-US"));
        Assert.Equal((text, exact), (Desk.Plain(words), isExact));
    }
}
