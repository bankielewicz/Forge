using System.Globalization;
using System.Linq;

namespace Forge.Core;

/// <summary>Answers for the three typed sizes of one file.</summary>
public static class SpaceForm {
    /// <summary>The estimate, or a reason for each field to type again. A text that cannot be read never counts as zero.</summary>
    public static SpaceAnswer Answer(string? fileSize, string? alreadyPresent, string? freeSpace, NumberFormatInfo format) {
        SizeReading file = SizeText.Read(fileSize, SpaceField.FileSize, format);
        SizeReading present = SizeText.Read(alreadyPresent, SpaceField.AlreadyPresent, format);
        SizeReading free = SizeText.Read(freeSpace, SpaceField.FreeSpace, format);
        if (file is SizeReading.Accepted f && present is SizeReading.Accepted p && free is SizeReading.Accepted a) {
            return SpaceEstimator.Estimate(f.Bytes, p.Bytes, a.Bytes);
        }
        return new SpaceAnswer.Rejected([.. new[] { file, present, free }.OfType<SizeReading.Rejected>().Select(reading => reading.Error)]);
    }
}
