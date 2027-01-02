using System;
using System.Windows;
using System.Windows.Media;

namespace Forge.Desktop;

internal enum Theme { Foundry, Daylight, Bench }

// What a person can choose: one of three themes, and the accent of the main action.
internal readonly record struct Look(Theme Theme, Color Accent) {
    public static readonly Look First = new(Theme.Foundry, Color.FromRgb(0xFF, 0x8A, 0x3D));
}

// The colors of the window by their role. Each row holds the color in the three themes, and the system color
// that takes its place in Windows high contrast.
internal static class Palette {
    private static readonly (string Role, string Foundry, string Daylight, string Bench, Func<SystemLook, Color> Contrast)[] Roles = {
        ("Canvas", "#111317", "#F7F5EE", "#06121E", system => system.Window),
        ("Panel", "#1B1E24", "#FFFEFA", "#0A2031", system => system.Window),
        ("Field", "#14171C", "#FFFFFF", "#071827", system => system.Window),
        ("Ink", "#FAFAFA", "#201E1B", "#F3F9FF", system => system.WindowText),
        ("Quiet", "#C2C7D1", "#474641", "#C6DCEA", system => system.WindowText),
        ("Link", "#FFAE75", "#913808", "#78E8F4", system => system.HotTrack),
        ("Focus", "#9FD4FF", "#005D89", "#87EFF7", system => system.Highlight),
        ("Edge", "#868E9C", "#7D786D", "#6E93A9", system => system.WindowText),
        ("Line", "#343943", "#DDD8CB", "#1D3E54", system => system.WindowText),
        ("Pick", "#2C313B", "#EFE7D8", "#143A52", system => system.Highlight),
        ("PickInk", "#FAFAFA", "#201E1B", "#F3F9FF", system => system.HighlightText),
        ("PickMark", "#FFAE75", "#913808", "#78E8F4", system => system.HighlightText),
        ("Good", "#7FDDA6", "#1F6A3B", "#86E8B4", system => system.WindowText),
        ("Bad", "#FFB0A3", "#A32A1A", "#FFB4A6", system => system.WindowText),
        ("Rail", "#3A404B", "#E1DACB", "#1B3F55", system => system.Window),
        ("RailFill", "#FFAE75", "#913808", "#78E8F4", system => system.Highlight),
        ("PlateTop", "#2B3039", "#F4F0E6", "#123248", system => system.Window),
        ("PlateLeft", "#1F232A", "#DED7C8", "#0C2537", system => system.Window),
        ("PlateRight", "#181B21", "#CDC5B4", "#091C2B", system => system.Window),
        ("PlateEdge", "#4A515E", "#D3CAB8", "#2F6580", system => system.WindowText),
        ("Copper", "#D9854C", "#B7642F", "#D28A57", system => system.WindowText),
        ("CopperShade", "#A85F31", "#8A4419", "#9C5F35", system => system.WindowText),
        ("Trace", "#C97A45", "#C27A48", "#5FB9CB", system => system.WindowText),
        ("GridLine", "#242830", "#EDE8DC", "#0E2A3E", system => system.Window),
        ("Guide", "Transparent", "Transparent", "#3A8FA6", system => system.Window)
    };

    // All brushes of the window, with names like InkBrush.
    public static ResourceDictionary Brushes(Look look, SystemLook system) {
        var brushes = new ResourceDictionary();
        Color Add(string role, Color color) {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            brushes[role + "Brush"] = brush;
            return color;
        }

        foreach ((string role, string foundry, string daylight, string bench, Func<SystemLook, Color> contrast) in Roles) {
            string own = look.Theme switch { Theme.Daylight => daylight, Theme.Bench => bench, _ => foundry };
            Add(role, system.IsHighContrast ? contrast(system) : (Color)ColorConverter.ConvertFromString(own));
        }
        if (system.IsHighContrast) {
            Add("AccentInk", system.HighlightText);
            Add("AccentRim", system.WindowText);
            foreach (string state in new[] { "Accent", "AccentHover", "AccentPress" }) Add(state, system.Highlight);
            return brushes;
        }

        Color accent = Add("Accent", look.Accent), ink = Add("AccentInk", Ink(accent));
        // Hover and press move away from the label color, so the label only gets clearer.
        // An accent next to black or white has no room on that side and moves the other way.
        Color aim = ColorMath.InkOn(ink);
        if (ColorMath.Contrast(accent, aim) < 1.5) aim = ink;
        Add("AccentHover", ColorMath.Mix(accent, aim, 0.12));
        Add("AccentPress", ColorMath.Mix(accent, aim, 0.24));
        bool stands = ColorMath.Contrast(accent, Of("Canvas")) >= 3 && ColorMath.Contrast(accent, Of("Panel")) >= 3;
        Add("AccentRim", stands ? accent : Of("Edge"));
        return brushes;

        Color Of(string role) => ((SolidColorBrush)brushes[role + "Brush"]).Color;
    }

    // The first accent has its own warm ink.
    private static Color Ink(Color accent) => accent == Look.First.Accent ? Color.FromRgb(0x1A, 0x12, 0x06) : ColorMath.InkOn(accent);
}
