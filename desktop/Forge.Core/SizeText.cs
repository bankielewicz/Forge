using System;
using System.Globalization;
using System.Linq;

namespace Forge.Core;

/// <summary>What one typed size says: whole bytes, or the reason why there are none.</summary>
public abstract class SizeReading {
    private SizeReading() { }

    public sealed class Accepted : SizeReading {
        internal Accepted(long bytes) {
            Bytes = bytes;
        }

        public long Bytes { get; }
    }

    public sealed class Rejected : SizeReading {
        internal Rejected(SpaceError error) {
            Error = error;
        }

        public SpaceError Error { get; }
    }
}

/// <summary>Reads one typed size, such as 4, 1.5 GiB or 700 B. A number with no unit is in GiB.</summary>
/// <remarks>
/// A text has at most 64 characters, with the blanks around it. It has digits, then maybe a separator with 1 to 9 more digits,
/// then maybe one space and B, KiB, MiB or GiB, spelled like this. B takes whole digits only. The separator is a period or the one
/// of the given format. A sign, an exponent, groups of digits and every other unit are errors.
/// A fraction of a byte is one more byte of the file, and no byte of the part or of the free space, so no estimate is too small.
/// </remarks>
public static class SizeText {
    public const int MaxTextLength = 64;
    public const int MaxFractionDigits = 9;

    // Int64.MaxValue has 19 digits, so a number with more digits is too large in every unit.
    private const int MaxWholeDigits = 19;

    /// <summary>The format is always given, because the machine that runs this can have another culture than the text.</summary>
    public static SizeReading Read(string? text, SpaceField field, NumberFormatInfo format) {
        ArgumentNullException.ThrowIfNull(format);
        if (text?.Length > MaxTextLength) {
            return Reject(field, SpaceProblem.TooLong);
        }
        string typed = text?.Trim() ?? "";
        if (typed.Length == 0) {
            return Reject(field, SpaceProblem.Missing);
        }
        int at = 0;
        string whole = TakeDigits(typed, ref at);
        string fraction = TakeSeparator(typed, ref at, format) ? TakeDigits(typed, ref at) : "";
        if (whole.Length == 0) {
            return Reject(field, SpaceProblem.Malformed);
        }
        string unit = typed[at..];
        if (unit.StartsWith(' ')) {
            unit = unit[1..];
        }
        long unitBytes = unit switch { "" or "GiB" => 1L << 30, "MiB" => 1L << 20, "KiB" => 1L << 10, "B" => 1, _ => 0 };
        if (unitBytes == 0) {
            return Reject(field, unit.All(char.IsLetter) ? SpaceProblem.UnsupportedUnit : SpaceProblem.Malformed);
        }
        if (fraction.Length > (unitBytes == 1 ? 0 : MaxFractionDigits)) {
            return Reject(field, SpaceProblem.TooPrecise);
        }
        whole = whole.TrimStart('0');
        if (whole.Length > MaxWholeDigits) {
            return Reject(field, SpaceProblem.AboveMaximum);
        }
        return ToBytes(field, whole, fraction, unitBytes);
    }

    // At most 28 digits times 2 to the power of 30, so Int128 holds every step.
    private static SizeReading ToBytes(SpaceField field, string whole, string fraction, long unitBytes) {
        Int128 number = 0, scale = 1;
        foreach (char digit in whole) {
            number = number * 10 + (digit - '0');
        }
        foreach (char digit in fraction) {
            number = number * 10 + (digit - '0');
            scale *= 10;
        }
        Int128 product = number * unitBytes;
        Int128 bytes = field == SpaceField.FileSize ? (product + scale - 1) / scale : product / scale;
        if (bytes > long.MaxValue) {
            return Reject(field, SpaceProblem.AboveMaximum);
        }
        if (bytes == 0 && field == SpaceField.FileSize) {
            return Reject(field, SpaceProblem.BelowMinimum);
        }
        return new SizeReading.Accepted((long)bytes);
    }

    private static string TakeDigits(string text, ref int at) {
        int start = at;
        while (at < text.Length && char.IsAsciiDigit(text[at])) {
            at++;
        }
        return text[start..at];
    }

    // The separator of the format goes first, because a longer one can start with a period. It needs a digit after it,
    // because it can also be a blank, and a blank can come before the unit.
    private static bool TakeSeparator(string text, ref int at, NumberFormatInfo format) {
        foreach (string separator in new[] { format.NumberDecimalSeparator, "." }) {
            int next = at + separator.Length;
            if (string.CompareOrdinal(text, at, separator, 0, separator.Length) == 0 && next < text.Length && char.IsAsciiDigit(text[next])) {
                at = next;
                return true;
            }
        }
        return false;
    }

    private static SizeReading Reject(SpaceField field, SpaceProblem problem) {
        return new SizeReading.Rejected(new SpaceError(field, problem));
    }
}
