using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Forge.Core.ReaderMessages;

namespace Forge.Core;

// The way to a file of WSL that Windows cannot verify. The small reader of Forge runs in the distribution that the person named, reads this one
// file and ends. The function gets what to start and the message for it, and gives the answer.
internal sealed class WslFiles(Func<ProcessStartInfo, byte[], CancellationToken, Task<byte[]>> run) {
    private const string Reader = "Forge.WslReader";

    public async Task<SourceSnapshot> ReadAsync(FileReference asked, FileIdentity? known, CancellationToken cancel) {
        ReadAnswer? answer;
        try {
            // Only the reader that lies beside this library counts, and never one in the current folder.
            string folder = Path.GetDirectoryName(typeof(WslFiles).Assembly.Location) ?? "";
            ProcessStartInfo start = StartOf(asked.Distribution, folder);
            if (!File.Exists(Path.Combine(folder, Reader + ".dll")) || !File.Exists(Path.Combine(folder, Reader + ".runtimeconfig.json"))) throw NotReady();
            answer = Messages.ToAnswer(await run(start, Messages.Write(new ReadRequest(asked.LinuxPath, known)), cancel));
        } catch (Exception fault) when (fault is not ProjectRefusal && !(fault is OperationCanceledException && cancel.IsCancellationRequested)) {
            // The words of a fault can hold a path, so they go nowhere.
            throw NotReady();
        }
        if (answer is { Code: ReadCode.Read }) return new SourceSnapshot(asked, $"WSL {asked.Distribution} {asked.LinuxPath}", answer.Bytes, answer.File);
        throw new ProjectRefusal(answer?.Code switch {
            ReadCode.NotVerified => ProjectProblem.WslFileNotVerified,
            ReadCode.Changed => known is null ? ProjectProblem.FileInUse : ProjectProblem.SourceChanged,
            ReadCode.TooLarge => ProjectProblem.FileTooLarge,
            _ => ProjectProblem.WslReaderNotReady
        });
    }

    // What Forge starts for a distribution and the folder with the reader. No shell reads it, the file is not in it, and nothing of the
    // environment of Forge goes along.
    internal static ProcessStartInfo StartOf(string? distribution, string folder) {
        if (string.IsNullOrEmpty(distribution) || distribution[0] == '-') throw new ProjectRefusal(ProjectProblem.DistributionNotNamed);
        string system = Environment.SystemDirectory;
        ProcessStartInfo start = new(Path.Combine(system, "wsl.exe")) {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = system,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        string[] words = ["--distribution", distribution, "--cd", "/", "--exec", "/usr/bin/dotnet", "exec", $"{InLinux(folder)}/{Reader}.dll"];
        foreach (string word in words) start.ArgumentList.Add(word);
        start.Environment.Clear();
        start.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment["PATH"] = system;
        return start;
    }

    // Where Linux finds a folder of a drive of Windows. Another place for the drives is not searched.
    private static string InLinux(string folder) {
        bool isOnDrive = folder.Length > 2 && char.IsAsciiLetter(folder[0]) && folder[1] == ':' && folder[2] == '\\';
        return isOnDrive ? "/mnt/" + char.ToLowerInvariant(folder[0]) + folder[2..].TrimEnd('\\').Replace('\\', '/') : throw NotReady();
    }

    private static ProjectRefusal NotReady() => new(ProjectProblem.WslReaderNotReady);
}
