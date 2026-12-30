using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Forge.Core.Tests;

public class SizeTextTests {
    private static readonly NumberFormatInfo Plain = CultureInfo.InvariantCulture.NumberFormat;

    [Theory]
    [InlineData("4", "4294967296 bytes")]
    [InlineData("4 GiB", "4294967296 bytes")]
    [InlineData("4GiB", "4294967296 bytes")]
    [InlineData(" \t4 GiB \r\n", "4294967296 bytes")]
    [InlineData("7 MiB", "7340032 bytes")]
    [InlineData("3KiB", "3072 bytes")]
    [InlineData("5 B", "5 bytes")]
    [InlineData("0007 B", "7 bytes")]
    [InlineData("1.5", "1610612736 bytes")]
    [InlineData("0.125 GiB", "134217728 bytes")]
    [InlineData("2.5 MiB", "2621440 bytes")]
    [InlineData("1.5 KiB", "1536 bytes")]
    public void Read_TakesGiBOrTheNamedUnit(string text, string expected) {
        Assert.Equal($"{expected} | {expected} | {expected}", ReadAll(text));
    }

    // Zero is a typed answer for the part and for the free space. A file has at least one byte.
    [Theory]
    [InlineData("0")]
    [InlineData("0 B")]
    [InlineData("0.000 GiB")]
    public void Read_TakesZeroForAllButTheFile(string text) {
        Assert.Equal("FileSize BelowMinimum | 0 bytes | 0 bytes", ReadAll(text));
    }

    // A fraction of a byte is one more byte of the file, and no byte of the part or of the free space.
    [Theory]
    [InlineData("0.0001 KiB", "1 bytes | 0 bytes | 0 bytes")]
    [InlineData("1.0001 KiB", "1025 bytes | 1024 bytes | 1024 bytes")]
    [InlineData("0.000000001 GiB", "2 bytes | 1 bytes | 1 bytes")]
    [InlineData("0.123456789 GiB", "132560718 bytes | 132560717 bytes | 132560717 bytes")]
    public void Read_RoundsToTheSafeSide(string text, string expected) {
        Assert.Equal(expected, ReadAll(text));
    }

    [Theory]
    [InlineData("9223372036854775807 B", "9223372036854775807 bytes | 9223372036854775807 bytes | 9223372036854775807 bytes")]
    [InlineData("8589934591.999999999 GiB", "9223372036854775807 bytes | 9223372036854775806 bytes | 9223372036854775806 bytes")]
    [InlineData("9007199254740991.9999 KiB", "FileSize AboveMaximum | 9223372036854775807 bytes | 9223372036854775807 bytes")]
    [InlineData("9223372036854775808 B", "FileSize AboveMaximum | AlreadyPresent AboveMaximum | FreeSpace AboveMaximum")]
    [InlineData("8589934592 GiB", "FileSize AboveMaximum | AlreadyPresent AboveMaximum | FreeSpace AboveMaximum")]
    [InlineData("9999999999999999999.999999999 GiB", "FileSize AboveMaximum | AlreadyPresent AboveMaximum | FreeSpace AboveMaximum")]
    [InlineData("99999999999999999999 B", "FileSize AboveMaximum | AlreadyPresent AboveMaximum | FreeSpace AboveMaximum")]
    public void Read_StopsAtTheEndOfInt64(string text, string expected) {
        Assert.Equal(expected, ReadAll(text));
    }

    [Theory]
    [InlineData(null, SpaceProblem.Missing)]
    [InlineData("", SpaceProblem.Missing)]
    [InlineData(" \t ", SpaceProblem.Missing)]
    [InlineData("GiB", SpaceProblem.Malformed)]
    [InlineData("-5", SpaceProblem.Malformed)]
    [InlineData("+5", SpaceProblem.Malformed)]
    [InlineData("5e3", SpaceProblem.Malformed)]
    [InlineData("1E+3", SpaceProblem.Malformed)]
    [InlineData("NaN", SpaceProblem.Malformed)]
    [InlineData("Infinity", SpaceProblem.Malformed)]
    [InlineData("\x221E", SpaceProblem.Malformed)]
    [InlineData("0x10", SpaceProblem.Malformed)]
    [InlineData("5.", SpaceProblem.Malformed)]
    [InlineData(".5", SpaceProblem.Malformed)]
    [InlineData("1.2.3", SpaceProblem.Malformed)]
    [InlineData("1,5", SpaceProblem.Malformed)]
    [InlineData("1 024", SpaceProblem.Malformed)]
    [InlineData("5  GiB", SpaceProblem.Malformed)]
    [InlineData("5\tGiB", SpaceProblem.Malformed)]
    [InlineData("5 GiB 6", SpaceProblem.Malformed)]
    [InlineData("\x0665", SpaceProblem.Malformed)]
    [InlineData("5 GB", SpaceProblem.UnsupportedUnit)]
    [InlineData("5 TiB", SpaceProblem.UnsupportedUnit)]
    [InlineData("5 gib", SpaceProblem.UnsupportedUnit)]
    [InlineData("5 bytes", SpaceProblem.UnsupportedUnit)]
    [InlineData("1.5 B", SpaceProblem.TooPrecise)]
    [InlineData("1.0000000000", SpaceProblem.TooPrecise)]
    public void Read_NamesTheFieldAndTheReason(string? text, SpaceProblem problem) {
        Assert.Equal($"FileSize {problem} | AlreadyPresent {problem} | FreeSpace {problem}", ReadAll(text));
    }

    [Fact]
    public void Read_TakesTheNamedLengthAndNotOneCharacterMore() {
        Assert.Equal(64, SizeText.MaxTextLength);
        Assert.Equal("5 bytes | 5 bytes | 5 bytes", ReadAll("5 B".PadRight(64)));
        Assert.Equal("FileSize TooLong | AlreadyPresent TooLong | FreeSpace TooLong", ReadAll("5 B".PadRight(65)));
    }

    // A period always works. The other separator comes from the given format. No separator makes groups of digits.
    [Theory]
    [InlineData("de-DE", "1,5 KiB", "1536 bytes")]
    [InlineData("de-DE", "1.5 KiB", "1536 bytes")]
    [InlineData("de-DE", "1.234", "1324997410 bytes")]
    [InlineData("de-DE", "1.234,5", "FreeSpace Malformed")]
    [InlineData("de-DE", "1,234.5", "FreeSpace Malformed")]
    [InlineData("en-US", "1,234", "FreeSpace Malformed")]
    [InlineData("en-US", "1234.5 KiB", "1264128 bytes")]
    [InlineData("fr-FR", "1234,5 KiB", "1264128 bytes")]
    [InlineData("fr-FR", "1 234,5 KiB", "FreeSpace Malformed")]
    [InlineData("fr-FR", "1\x202F234,5 KiB", "FreeSpace Malformed")]
    public void Read_TakesTheSeparatorOfTheGivenCulture(string culture, string text, string expected) {
        NumberFormatInfo format = CultureInfo.GetCultureInfo(culture).NumberFormat;
        Assert.Equal(expected, Shown.Of(SizeText.Read(text, SpaceField.FreeSpace, format)));
    }

    [Fact]
    public void Read_TakesASeparatorThatIsNoCommaOrPeriod() {
        var format = new NumberFormatInfo { NumberDecimalSeparator = "\x066B" };
        Assert.Equal("1536 bytes", Shown.Of(SizeText.Read("1\x066B5 KiB", SpaceField.FreeSpace, format)));
    }

    // The separator that a person sets in Windows can have more than one character, and it can start with a period.
    [Theory]
    [InlineData("1..5 KiB", "1536 bytes")]
    [InlineData("1.5 KiB", "1536 bytes")]
    [InlineData("1..5", "1610612736 bytes")]
    [InlineData("1...5 KiB", "FreeSpace Malformed")]
    [InlineData("1....5 KiB", "FreeSpace Malformed")]
    [InlineData("1..5.5 KiB", "FreeSpace Malformed")]
    [InlineData("1.5..5 KiB", "FreeSpace Malformed")]
    [InlineData("1.,5 KiB", "FreeSpace Malformed")]
    [InlineData("1,5 KiB", "FreeSpace Malformed")]
    [InlineData("1.. KiB", "FreeSpace Malformed")]
    [InlineData("..5 KiB", "FreeSpace Malformed")]
    public void Read_TakesTheWholeSeparatorOfTheFormat(string text, string expected) {
        var format = new NumberFormatInfo { NumberDecimalSeparator = ".." };
        Assert.Equal(expected, Shown.Of(SizeText.Read(text, SpaceField.FreeSpace, format)));
    }

    // The separator can also be a blank. A blank before the unit still only sets the unit apart.
    [Theory]
    [InlineData("1 GiB", "1073741824 bytes")]
    [InlineData("1 MiB", "1048576 bytes")]
    [InlineData("1 KiB", "1024 bytes")]
    [InlineData("1KiB", "1024 bytes")]
    [InlineData("700 B", "700 bytes")]
    [InlineData("1 5", "1610612736 bytes")]
    [InlineData("1 5 KiB", "1536 bytes")]
    [InlineData("1 5KiB", "1536 bytes")]
    [InlineData("1.5", "1610612736 bytes")]
    [InlineData("1.5 KiB", "1536 bytes")]
    [InlineData("1 5 B", "FreeSpace TooPrecise")]
    [InlineData("1 0000000001 GiB", "FreeSpace TooPrecise")]
    [InlineData("1 kib", "FreeSpace UnsupportedUnit")]
    [InlineData("1  KiB", "FreeSpace Malformed")]
    [InlineData("1  5 KiB", "FreeSpace Malformed")]
    [InlineData("1 5 5 KiB", "FreeSpace Malformed")]
    [InlineData("1 5.5 KiB", "FreeSpace Malformed")]
    [InlineData("1.5 5 KiB", "FreeSpace Malformed")]
    [InlineData("1. KiB", "FreeSpace Malformed")]
    [InlineData("1 .5 KiB", "FreeSpace Malformed")]
    [InlineData("1,5 KiB", "FreeSpace Malformed")]
    [InlineData(".5 KiB", "FreeSpace Malformed")]
    public void Read_TakesABlankAsTheSeparatorOnlyBeforeADigit(string text, string expected) {
        var format = new NumberFormatInfo { NumberDecimalSeparator = " " };
        Assert.Equal(expected, Shown.Of(SizeText.Read(text, SpaceField.FreeSpace, format)));
    }

    [Fact]
    public void Read_TakesANumberThatTheSameFormatWrote() {
        var format = new NumberFormatInfo { NumberDecimalSeparator = ".." };
        string written = 1.5.ToString(format);
        Assert.Equal(("1..5", "1536 bytes"), (written, Shown.Of(SizeText.Read(written + " KiB", SpaceField.FreeSpace, format))));
    }

    [Fact]
    public void Read_DoesNotAskTheCultureOfTheMachine() {
        CultureInfo before = CultureInfo.CurrentCulture;
        try {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("FileSize Malformed | AlreadyPresent Malformed | FreeSpace Malformed", ReadAll("1,5 KiB"));
            Assert.Throws<ArgumentNullException>(() => SizeText.Read("1", SpaceField.FreeSpace, null!));
        } finally {
            CultureInfo.CurrentCulture = before;
        }
    }

    // The same text as the size of the file, as the bytes present and as the free space.
    private static string ReadAll(string? text) {
        return string.Join(" | ", Enum.GetValues<SpaceField>().Select(field => Shown.Of(SizeText.Read(text, field, Plain))));
    }
}
