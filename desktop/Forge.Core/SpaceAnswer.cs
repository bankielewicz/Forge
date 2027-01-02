using System.Collections.Immutable;

namespace Forge.Core;

/// <summary>One of the three quantities that a person types.</summary>
public enum SpaceField {
    FileSize,
    AlreadyPresent,
    FreeSpace
}

/// <summary>Why a quantity cannot be used. No reason has the value 0, so a reason that was never set does not look like one.</summary>
public enum SpaceProblem {
    Missing = 1,
    TooLong,
    Malformed,
    UnsupportedUnit,
    TooPrecise,
    BelowMinimum,
    AboveMaximum
}

/// <summary>A field and a reason. The typed text is not in it, so it is safe to show.</summary>
public sealed record SpaceError(SpaceField Field, SpaceProblem Problem);

/// <summary>An estimate, or the reasons why there is none. No answer has both.</summary>
public abstract class SpaceAnswer {
    private SpaceAnswer() { }

    public sealed class Estimated : SpaceAnswer {
        internal Estimated(SpaceEstimate estimate) {
            Estimate = estimate;
        }

        public SpaceEstimate Estimate { get; }
    }

    public sealed class Rejected : SpaceAnswer {
        internal Rejected(ImmutableArray<SpaceError> errors) {
            Errors = errors;
        }

        public ImmutableArray<SpaceError> Errors { get; }
    }
}
