namespace Forge.Desktop;

internal enum RequestPart { File, Server, Question, Profile }

// What the person asks the window to do. The editor itself does none of it.
internal enum RequestIntent { Browse, UseFile, CheckServer, Review }

// The file as the person typed it. Without a distribution it is a file of Windows.
internal sealed record FileChoice(string? Distribution, string Path);
