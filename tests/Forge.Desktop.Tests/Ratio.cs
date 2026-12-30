using System;
using System.Windows.Media;

namespace Forge.Desktop.Tests;

// The contrast ratio of WCAG 2.2, written again for the tests, so that they do not trust the math of the app.
internal static class Ratio {
    public static double Of(Color one, Color other) {
        double a = Light(one), b = Light(other);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Light(Color color) => 0.2126 * Part(color.R) + 0.7152 * Part(color.G) + 0.0722 * Part(color.B);

    private static double Part(byte value) {
        double part = value / 255.0;
        return part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
    }
}
