using System;
using System.Collections.Immutable;

namespace Forge.Core;

/// <summary>What the bytes present can be for the file, by their number only. No value says that they are right.</summary>
public enum PartState {
    /// <summary>No bytes are present.</summary>
    Fresh,
    /// <summary>Fewer bytes than the file has. They count only if they are the start of this file.</summary>
    Smaller,
    /// <summary>As many bytes as the file has. They need a check before use.</summary>
    FullSizeUnchecked,
    /// <summary>More bytes than the file has, so they are another file. They stay, and the whole file is still needed.</summary>
    TooLarge
}

/// <summary>An estimate for one file from typed numbers. It is no permission to download and no proof of what is on the disk.</summary>
public sealed record SpaceEstimate {
    internal SpaceEstimate(long fileBytes, long presentBytes, long freeBytes) {
        FileBytes = fileBytes;
        PresentBytes = presentBytes;
        FreeBytes = freeBytes;
        Part = presentBytes == 0 ? PartState.Fresh
            : presentBytes < fileBytes ? PartState.Smaller
            : presentBytes == fileBytes ? PartState.FullSizeUnchecked
            : PartState.TooLarge;
        CreditedBytes = presentBytes <= fileBytes ? presentBytes : 0;
        RemainingBytes = fileBytes - CreditedBytes;
        // Whole numbers only: 99 more before the division by 100 rounds up, and Int128 holds every product.
        RequiredFreeBytes = ((Int128)RemainingBytes * 102 + 99) / 100;
        ShortfallBytes = Int128.Max(RequiredFreeBytes - freeBytes, 0);
        FreeAfterBytes = freeBytes >= RemainingBytes ? freeBytes - RemainingBytes : null;
    }

    public long FileBytes { get; }

    public long PresentBytes { get; }

    public long FreeBytes { get; }

    public PartState Part { get; }

    /// <summary>The bytes present that the estimate counts as done.</summary>
    public long CreditedBytes { get; }

    /// <summary>True when the estimate holds only if the bytes present belong to this file. Nothing here has checked that.</summary>
    public bool CreditIsAssumed => CreditedBytes > 0;

    public long RemainingBytes { get; }

    /// <summary>The bytes left and 2 percent more, rounded up to a whole byte. It can be more than Int64 holds.</summary>
    public Int128 RequiredFreeBytes { get; }

    public bool Fits => ShortfallBytes == 0;

    /// <summary>The free bytes that are missing, with the 2 percent. Zero when the file fits.</summary>
    public Int128 ShortfallBytes { get; }

    /// <summary>The free bytes after the download, without the 2 percent. Null when the bytes left are more than the free bytes.</summary>
    public long? FreeAfterBytes { get; }
}

/// <summary>Estimates the space for one file from whole bytes.</summary>
public static class SpaceEstimator {
    public static SpaceAnswer Estimate(long fileBytes, long presentBytes, long freeBytes) {
        ImmutableArray<SpaceError>.Builder errors = ImmutableArray.CreateBuilder<SpaceError>();
        if (fileBytes <= 0) {
            errors.Add(new SpaceError(SpaceField.FileSize, SpaceProblem.BelowMinimum));
        }
        if (presentBytes < 0) {
            errors.Add(new SpaceError(SpaceField.AlreadyPresent, SpaceProblem.BelowMinimum));
        }
        if (freeBytes < 0) {
            errors.Add(new SpaceError(SpaceField.FreeSpace, SpaceProblem.BelowMinimum));
        }
        if (errors.Count > 0) {
            return new SpaceAnswer.Rejected(errors.ToImmutable());
        }
        return new SpaceAnswer.Estimated(new SpaceEstimate(fileBytes, presentBytes, freeBytes));
    }
}
