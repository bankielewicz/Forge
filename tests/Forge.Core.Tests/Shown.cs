using System;
using System.Globalization;
using System.Linq;

namespace Forge.Core.Tests;

// Shows a whole answer as one line, so a failed check shows what was wanted and what came.
internal static class Shown {
    public static string Of(SpaceAnswer answer) {
        switch (answer) {
            case SpaceAnswer.Estimated { Estimate: var e }:
                string match = e.CreditIsAssumed ? " if it matches" : "";
                string fits = e.Fits ? "fits" : "does not fit";
                string after = e.FreeAfterBytes?.ToString(CultureInfo.InvariantCulture) ?? "none";
                return FormattableString.Invariant($"{e.FileBytes}/{e.PresentBytes}/{e.FreeBytes} {e.Part}, credit {e.CreditedBytes}{match}, left {e.RemainingBytes}; ")
                    + FormattableString.Invariant($"needs {e.RequiredFreeBytes}, {fits}, short {e.ShortfallBytes}, after {after}");
            case SpaceAnswer.Rejected { Errors: var errors }:
                return errors.IsEmpty ? "no estimate" : string.Join(", ", errors.Select(error => Of(error)));
            default:
                return "another answer";
        }
    }

    public static string Of(SizeReading reading) {
        return reading switch {
            SizeReading.Accepted { Bytes: var bytes } => FormattableString.Invariant($"{bytes} bytes"),
            SizeReading.Rejected { Error: var error } => Of(error),
            _ => "another reading"
        };
    }

    public static string Of(SpaceError error) {
        return $"{error.Field} {error.Problem}";
    }
}
