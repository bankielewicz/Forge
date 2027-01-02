using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Forge.Core;

/// <summary>The exact place of one file, as text. It opens nothing and permits nothing.</summary>
public sealed class FileReference {
    private const string WslRoot = @"\\?\UNC\wsl.localhost\";
    private static readonly string[] WslStarts = { @"\\wsl.localhost\", @"\\wsl$\" };
    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };

    // The first folder for Windows, with a separator at its end, and the names below it.
    private readonly string _root;
    private readonly string[] _names;

    static FileReference() {
        foreach (char digit in "0123456789" + (char)0xB9 + (char)0xB2 + (char)0xB3) {
            Devices.Add("COM" + digit);
            Devices.Add("LPT" + digit);
        }
    }

    private FileReference(string? distribution, string root, string[] names) => (Distribution, _root, _names) = (distribution, root, names);

    /// <summary>The WSL distribution, or null for a file of Windows.</summary>
    public string? Distribution { get; }

    /// <summary>The folder as its own system writes it, such as C:\Shop or /home/me.</summary>
    public string Folder => Distribution is null ? _root[4..] + string.Join('\\', _names[..^1]) : "/" + string.Join('/', _names[..^1]);

    public string Name => _names[^1];

    // The drive, or the WSL distribution, which is like a drive of its own. When it does not answer, all its files wait.
    internal string Drive => Distribution ?? _root;

    // The path for Windows. Its start keeps Windows from changing the rest.
    internal string OpenPath => _root + string.Join('\\', _names);

    // The path of a WSL file inside its distribution.
    internal string LinuxPath => "/" + string.Join('/', _names);

    // The folders above the file, from the first one down, as paths for Windows.
    internal string[] Folders() => Enumerable.Range(0, _names.Length).Select(count => _root + string.Join('\\', _names[..count])).ToArray();

    /// <summary>A full path of Windows, or a path of WSL as the file window of Windows gives it.</summary>
    internal static FileReference Read(string? text, params string[] types) {
        string path = text ?? "";
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) {
            string start = WslStarts.FirstOrDefault(known => path.StartsWith(known, StringComparison.OrdinalIgnoreCase)) ?? throw new ProjectRefusal(ProjectProblem.PathNotLocal);
            string rest = path[start.Length..];
            int end = rest.IndexOf('\\');
            return end < 0 ? throw new ProjectRefusal(ProjectProblem.PathNotFull) : ReadWsl(rest[..end], rest[end..].Replace('\\', '/'), types);
        }
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) throw new ProjectRefusal(ProjectProblem.PathNotFull);
        if (path[2] == '/') throw new ProjectRefusal(ProjectProblem.PathNotExact);
        return Take(null, path, @"\\?\" + path[..3], path[3..].Split('\\'), types);
    }

    internal static FileReference ReadWsl(string? distribution, string? path, params string[] types) {
        string name = distribution ?? "", native = path ?? "";
        if (name.Length is 0 or > 100 || name.Trim('.').Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) throw new ProjectRefusal(ProjectProblem.DistributionNotNamed);
        if (!native.StartsWith('/')) throw new ProjectRefusal(ProjectProblem.PathNotFull);
        return Take(name, native, WslRoot + name + '\\', native[1..].Split('/'), types);
    }

    // The same place as Windows writes it for the open file, or nothing when that is another place. Windows takes the name of a distribution
    // in any letter case, and the name that the person gave stays. All letters of Linux after it must fit exactly.
    internal FileReference? At(string finalPath) {
        if (finalPath.Length != OpenPath.Length) return null;
        if (Distribution is null) {
            return finalPath.Equals(OpenPath, StringComparison.OrdinalIgnoreCase) ? new FileReference(null, finalPath[.._root.Length], finalPath[_root.Length..].Split('\\')) : null;
        }
        int end = WslRoot.Length + Distribution.Length;
        return finalPath.StartsWith(WslRoot, StringComparison.Ordinal)
            && Ascii.EqualsIgnoreCase(finalPath.AsSpan(WslRoot.Length, Distribution.Length), Distribution.AsSpan())
            && finalPath.AsSpan(end).SequenceEqual(OpenPath.AsSpan(end)) ? this : null;
    }

    internal bool IsSamePlace(FileReference other) => At(other.OpenPath) is not null;

    private static FileReference Take(string? distribution, string path, string root, string[] names, string[] types) {
        if (path.Length > ProjectLimits.PathCharacters || !names.All(IsExact)) throw new ProjectRefusal(ProjectProblem.PathNotExact);
        return types.Contains(Path.GetExtension(names[^1]), StringComparer.OrdinalIgnoreCase) ? new FileReference(distribution, root, names) : throw new ProjectRefusal(ProjectProblem.FileTypeNotAllowed);
    }

    // A name that Windows takes as it is: no step up, no stream, no device and nothing that Windows would leave out.
    private static bool IsExact(string name) =>
        name.Length > 0 && name[^1] is not ('.' or ' ') && !name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) && !ProjectText.HasHalfLetters(name) && !Devices.Contains(name.Split('.')[0].TrimEnd(' '));
}
