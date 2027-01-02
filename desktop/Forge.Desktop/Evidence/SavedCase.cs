using Forge.Core;

namespace Forge.Desktop;

// What a finished save wrote, and where. The state of the project keeps neither of them.
internal sealed record SavedCase(CaseDraft Draft, string Path);
