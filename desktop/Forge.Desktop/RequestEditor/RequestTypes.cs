using System;
using System.Linq;

namespace Forge.Desktop;

internal enum RequestPart { File, Server, Question, Profile }

// What the person asks the window to do. The editor itself does none of it.
internal enum RequestIntent { Browse, UseFile, ReadWithWsl, CheckServer, Review }

// The file as the person typed or picked it. Without a distribution the path is one for Windows, and it can still lead to a file of WSL.
internal sealed record FileChoice(string? Distribution, string Path) {
    private static readonly string[] WslStarts = { @"\\wsl.localhost\", @"\\wsl$\" };

    // For the words of the window only. The project reads the path itself.
    public bool IsWsl => Distribution is not null || WslStarts.Any(start => Path.StartsWith(start, StringComparison.OrdinalIgnoreCase));
}
