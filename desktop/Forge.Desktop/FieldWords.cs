using System.Globalization;
using Forge.Core;

namespace Forge.Desktop;

// The words around the three size fields: the names, the hints, the rules and the reason why a text does not count.
internal static class FieldWords {
    public static string Name(SpaceField field) => field switch {
        SpaceField.FileSize => "File size",
        SpaceField.AlreadyPresent => "Already here",
        _ => "Free space"
    };

    public static string Hint(SpaceField field) => field switch {
        SpaceField.FileSize => "A number alone is GiB.",
        SpaceField.AlreadyPresent => "Type 0 for a new file.",
        _ => "The space that is free now."
    };

    public static string Reason(SpaceError error, CultureInfo culture) => error.Problem switch {
        SpaceProblem.Missing => error.Field switch {
            SpaceField.FileSize => $"Type the file size, for example {Example(culture)}\x00A0GiB.",
            SpaceField.AlreadyPresent => "Type 0 for a new file, or the size that is already here.",
            _ => "Type the free space, for example 120\x00A0GiB."
        },
        SpaceProblem.TooLong => $"Use at most {SizeText.MaxTextLength} characters.",
        SpaceProblem.UnsupportedUnit => "Use B, KiB, MiB or GiB, spelled like this.",
        SpaceProblem.TooPrecise => $"Use whole numbers for B, and at most {SizeText.MaxFractionDigits} digits after the decimal sign for the other units.",
        SpaceProblem.BelowMinimum => "The file size must be more than 0.",
        SpaceProblem.AboveMaximum => $"This is too large. The limit is {SizeWords.Exact(long.MaxValue, culture)}.",
        _ => $"Type digits, such as {Example(culture)} or 700\x00A0MiB. Use no signs and no grouping marks."
    };

    public static string Rules(CultureInfo culture) =>
        "A number alone counts as GiB. You can add B, KiB, MiB or GiB, spelled like this. " +
        $"Use {DecimalSigns(culture)} as the decimal sign, with digits on both sides, and no grouping marks. " +
        "B takes whole numbers only. Forge rounds a part of a byte up for the file, and down for the other two sizes. " +
        "It adds 2% to the bytes that are left, as space to keep free at the start.";

    private static string DecimalSigns(CultureInfo culture) => culture.NumberFormat.NumberDecimalSeparator switch {
        "." => "a period",
        "," => "a period or a comma",
        string own => $"a period or {own}"
    };

    private static string Example(CultureInfo culture) => 4.7m.ToString(culture);
}
