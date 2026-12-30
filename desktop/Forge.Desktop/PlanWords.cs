using System;
using System.Collections.Generic;
using System.Globalization;
using Forge.Core;

namespace Forge.Desktop;

// How a plan stands. Each state has its own mark.
internal enum PlanState { Open, Fits, Stops, Check }

internal sealed record PlanRow(string Label, string Value);

// What the window says about one estimate, in every layout. All numbers come from the estimate.
internal sealed record PlanWords {
    public static readonly PlanWords None = new();

    private PlanWords() { }

    public PlanState State { get; private init; }
    public string Title { get; private init; } = "";
    public string Detail { get; private init; } = "";
    public string Sentence { get; private init; } = "";
    public string Amount { get; private init; } = "";
    public string Caption { get; private init; } = "";
    public double Share { get; private init; }
    public string Rail { get; private init; } = "";
    public string Match { get; private init; } = "";
    public string Reason { get; private init; } = "";
    public string FileCount { get; private init; } = "";
    public string HereCount { get; private init; } = "";
    public string FreeCount { get; private init; } = "";
    public IReadOnlyList<PlanRow> Rows { get; private init; } = Array.Empty<PlanRow>();

    public static PlanWords For(SpaceEstimate plan, CultureInfo culture) {
        (string amount, bool isExact) = SizeWords.Readable(plan.RemainingBytes, up: true, culture);
        string caption = isExact ? "left to download" : "left to download, rounded up";
        (PlanState state, string title, string detail) = Verdict(plan, culture);
        string free = plan.FreeAfterBytes is { } after ? Exact(after) : "Not possible";
        return new() {
            State = state, Title = title, Detail = detail, Amount = amount, Caption = caption,
            Sentence = state == PlanState.Check ? $"{title}. {detail}" : $"{title}. {amount} {caption}. {detail}",
            Share = ShareOf(plan),
            Rail = RailOf(plan), Match = MatchOf(plan, culture), Reason = ReasonOf(plan.Part),
            FileCount = $"Counts as {Exact(plan.FileBytes)}.",
            HereCount = $"Counts as {Exact(plan.PresentBytes)}.",
            FreeCount = $"Counts as {Exact(plan.FreeBytes)}.",
            Rows = new PlanRow[] {
                new("File", Exact(plan.FileBytes)),
                new("Already here", Exact(plan.PresentBytes)),
                new("Counted from it", Exact(plan.CreditedBytes)),
                new("Left to download", Exact(plan.RemainingBytes)),
                new("2% allowance", Exact(plan.RequiredFreeBytes - plan.RemainingBytes)),
                new("Needed to start", Exact(plan.RequiredFreeBytes)),
                new("Free now", Exact(plan.FreeBytes)),
                new("Short by", Exact(plan.ShortfallBytes)),
                new("Free after the download", free)
            }
        };

        string Exact(Int128 bytes) => SizeWords.Exact(bytes, culture);
    }

    private static (PlanState, string, string) Verdict(SpaceEstimate plan, CultureInfo culture) {
        // There is no such number when the file itself does not fit.
        (string free, bool isExact) = plan.FreeAfterBytes is { } after ? SizeWords.Readable(after, up: false, culture) : ("", true);
        string stays = $"{(isExact ? "" : "At least ")}{free} stays free";
        if (plan.Part == PartState.FullSizeUnchecked) return (PlanState.Check, "Nothing left to download", $"The file must still be checked. {stays}.");
        if (plan.Fits) return (PlanState.Fits, "Enough space", $"{stays} after the download.");
        string exact = SizeWords.Exact(plan.ShortfallBytes, culture), shortBy = SizeWords.Readable(plan.ShortfallBytes, up: true, culture).Text;
        string alone = free.Length == 0 ? "" : $" The file alone would leave {(isExact ? "" : "at least ")}{free} free.";
        return (PlanState.Stops, "Not enough space",
            $"{(shortBy == exact ? exact : $"{shortBy} ({exact})")} more must be free. This includes the 2% allowance.{alone}");
    }

    // How much of the rail is filled. A part always shows a little of both colors: one byte alone is much less than a pixel,
    // and a rail without a gap would say that nothing is missing.
    private static double ShareOf(SpaceEstimate plan) => plan.Part switch {
        PartState.Smaller => Math.Clamp((double)plan.CreditedBytes / plan.FileBytes, 0.01, 0.99),
        PartState.FullSizeUnchecked => 1,
        _ => 0
    };

    // The percent is cut and not rounded, so 100% always means the full size.
    private static string RailOf(SpaceEstimate plan) {
        Int128 percent = (Int128)plan.CreditedBytes * 100 / plan.FileBytes;
        return plan.Part switch {
            PartState.Fresh => "Nothing is here yet",
            PartState.FullSizeUnchecked => "100% is here, if it matches",
            PartState.TooLarge => "The larger part already here is not counted",
            _ => $"{(percent == 0 ? "Less than 1%" : $"{percent}%")} is already here, if it matches"
        };
    }

    private static string MatchOf(SpaceEstimate plan, CultureInfo culture) {
        (string here, bool isExact) = SizeWords.Readable(plan.PresentBytes, up: false, culture);
        return plan.Part switch {
            PartState.Fresh => "This plans a full new download.",
            PartState.FullSizeUnchecked => "The part already here has the full size, but its content is not checked. Check it before you use it.",
            PartState.TooLarge => "The part already here is larger than the file, so it does not count. This plans a full new download and keeps the existing bytes.",
            _ => $"This assumes that the {(isExact ? here : SizeWords.Exact(plan.PresentBytes, culture))} already here is part of the same file."
        };
    }

    private static string ReasonOf(PartState part) => part switch {
        PartState.Fresh => "Nothing is counted, because nothing is here.",
        PartState.FullSizeUnchecked => "Counted by its size alone. The file must still be checked.",
        PartState.TooLarge => "Not counted, because the part is larger than the file. The existing bytes stay.",
        _ => "Counted because the part is smaller than the file. It is only assumed to match."
    };
}
