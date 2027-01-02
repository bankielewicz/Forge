using System;
using System.Linq;
using System.Windows.Media;

namespace Forge.Desktop;

// Math on opaque sRGB colors. No ratio is rounded before it is compared.
internal static class ColorMath {
    // Exactly # and six hex digits. Spaces around them do not matter.
    public static Color? Read(string text) {
        string code = text.Trim();
        if (code.Length != 7 || code[0] != '#' || !code.Skip(1).All(char.IsAsciiHexDigit)) return null;
        byte[] parts = Convert.FromHexString(code.AsSpan(1));
        return Color.FromRgb(parts[0], parts[1], parts[2]);
    }

    public static string Write(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    // The contrast ratio of WCAG 2, from 1 for equal colors to 21 for black on white.
    public static double Contrast(Color one, Color other) {
        double a = Luminance(one), b = Luminance(other);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    // Black or white, whichever reads better on this color.
    public static Color InkOn(Color color) => Contrast(color, Colors.White) > Contrast(color, Colors.Black) ? Colors.White : Colors.Black;

    public static Color Mix(Color from, Color to, double share) {
        byte Part(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
        return Color.FromRgb(Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B));
    }

    private static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte part) {
        double value = part / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
