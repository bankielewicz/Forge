using System;
using System.Globalization;

namespace Forge.Desktop;

// Sizes as text. The number and its unit stay on one line.
internal static class SizeWords {
    private static readonly string[] Units = { "B", "KiB", "MiB", "GiB" };

    public static string Exact(Int128 bytes, CultureInfo culture) => $"{bytes.ToString("N0", culture)}\x00A0{Units[0]}";

    // The largest fitting unit with at most two decimals. The caller chooses the side to round to,
    // so a text never promises more space than there is.
    public static (string Text, bool IsExact) Readable(Int128 bytes, bool up, CultureInfo culture) {
        int unit = 0;
        Int128 size = 1;
        while (unit < Units.Length - 1 && bytes >= size * 1024) {
            size *= 1024;
            unit++;
        }
        (Int128 hundredths, Int128 rest) = Int128.DivRem(bytes * 100, size);
        if (up && rest > 0) hundredths++;
        if (hundredths == 102400 && unit < Units.Length - 1) {
            hundredths = 100;
            unit++;
        }
        return ($"{((decimal)hundredths / 100).ToString("#,0.##", culture)}\x00A0{Units[unit]}", rest == 0);
    }
}
