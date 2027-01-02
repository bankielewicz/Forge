using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Forge.Core.ReaderMessages;

namespace Forge.Core;

// The rules for the one file that a person chose. Each doubt ends the step with a reason. No link is followed and nothing is guessed.
internal sealed class ProjectFiles(INativeFiles windows, WslFiles? wsl = null) {
    private const FileAttributes OnlyOnline = FileAttributes.Offline | (FileAttributes)0x440000;
    private static readonly string[] SourceTypes = { ".txt", ".md" }, CaseTypes = { ".forgecase" };

    // The drives and the distributions with a read that has not ended yet.
    private readonly HashSet<string> _reading = new(StringComparer.OrdinalIgnoreCase);

    public static FileReference Source(string? path) => FileReference.Read(path, SourceTypes);

    public static FileReference Source(string? distribution, string? path) => FileReference.ReadWsl(distribution, path, SourceTypes);

    // A case is a file of Windows, because only there Forge can make a new file without a partial one.
    public static FileReference Case(string? path) => FileReference.Read(path, CaseTypes) is { Distribution: null } place ? place : throw new ProjectRefusal(ProjectProblem.PathNotLocal);

    // These read away from the thread of the window. Nobody can end a call of Windows from outside, so a read can stay behind when its step is
    // over. That is why a drive has one read at a time, and all drives together have a few. One more is refused at once and waits in no line.
    public Task<SourceSnapshot> ReadSourceAsync(FileReference asked) => StartAsync(asked, () => Task.FromResult(ReadSource(asked)));

    // The same for a file that the small reader reads in WSL. A file that Forge knows already must still be the same one.
    public Task<SourceSnapshot> ReadWslSourceAsync(FileReference asked, FileIdentity? known, CancellationToken cancel) =>
        wsl is { } reader ? StartAsync(asked, () => reader.ReadAsync(asked, known, cancel)) : throw new ProjectRefusal(ProjectProblem.WslReaderNotReady);

    public Task<ProjectCase> ReadCaseAsync(FileReference asked) => StartAsync(asked, () => Task.FromResult(ReadCase(asked)));

    public SourceSnapshot ReadSource(FileReference asked) {
        (FileReference place, string identity, byte[] bytes) = Read(asked, ProjectLimits.SourceBytes);
        return new SourceSnapshot(place, identity, bytes);
    }

    public ProjectCase ReadCase(FileReference asked) => ProjectCase.Read(Read(asked, ProjectLimits.CaseBytes).Bytes);

    public void SaveCase(FileReference place, string text) => Named(place, ProjectProblem.FolderNotFound, ProjectProblem.CaseNotSaved, () => {
        CheckFolders(place, ProjectProblem.FolderNotFound);
        byte[] bytes = Encoding.UTF8.GetBytes(text), written = new byte[bytes.Length + 1];
        using INativeFile file = windows.Create(place.OpenPath);
        if (place.At(file.Facts().FinalPath) is null) throw new ProjectRefusal(ProjectProblem.PathNotExact);
        file.Write(bytes);
        if (ReadAll(file, written) != bytes.Length || !written.AsSpan(0, bytes.Length).SequenceEqual(bytes)) throw new ProjectRefusal(ProjectProblem.CaseNotSaved);
        file.Keep();
        return true;
    });

    private Task<T> StartAsync<T>(FileReference asked, Func<Task<T>> read) {
        lock (_reading) {
            if (_reading.Count == ProjectLimits.FileReads || !_reading.Add(asked.Drive)) throw new ProjectRefusal(ProjectProblem.EarlierReadRuns);
        }
        Task<T> run = Task.Run(async () => {
            try {
                return await read();
            } finally {
                lock (_reading) _reading.Remove(asked.Drive);
            }
        });
        // Nobody waits any more for a read that stayed behind. So its error is looked at here, and it is no lost one.
        _ = run.ContinueWith(ended => ended.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return run;
    }

    private (FileReference Place, string Identity, byte[] Bytes) Read(FileReference asked, int most) => Named(asked, ProjectProblem.FileNotFound, ProjectProblem.FileNotVerified, () => {
        CheckFolders(asked, ProjectProblem.FileNotFound);
        NativeFacts seen;
        using (INativeFile look = windows.Look(asked.OpenPath)) seen = Checked(look.Facts());
        using INativeFile file = windows.Read(asked.OpenPath);
        NativeFacts before = Checked(file.Facts());
        FileReference place = asked.At(before.FinalPath) ?? throw new ProjectRefusal(ProjectProblem.PathNotExact);
        if (before.Identity != seen.Identity || before.Owner.Length == 0) throw new ProjectRefusal(ProjectProblem.FileNotVerified);
        if (before.Size > most) throw new ProjectRefusal(ProjectProblem.FileTooLarge);
        byte[] bytes = new byte[most + 1];
        int count = ReadAll(file, bytes);
        if (count != before.Size || file.Facts() != before) throw new ProjectRefusal(ProjectProblem.FileInUse);
        return (place, before.Identity + " " + before.Owner, bytes[..count]);
    });

    private void CheckFolders(FileReference place, ProjectProblem missing) {
        string[] folders = place.Folders();
        if (place.Distribution is null) {
            DriveType drive = windows.DriveOf(folders[0][4..]);
            if (drive == DriveType.Network) throw new ProjectRefusal(ProjectProblem.PathNotLocal);
            if (drive is DriveType.NoRootDirectory or DriveType.Unknown) throw new ProjectRefusal(drive == DriveType.Unknown ? ProjectProblem.FileNotVerified : missing);
        }
        foreach (string folder in folders) {
            using INativeFile look = windows.Look(folder);
            NativeFacts facts = look.Facts();
            if (IsLink(facts)) throw new ProjectRefusal(ProjectProblem.FolderIsLink);
            if ((facts.Attributes & FileAttributes.Directory) == 0) throw new ProjectRefusal(missing);
        }
    }

    private static NativeFacts Checked(NativeFacts facts) {
        if ((facts.Attributes & FileAttributes.Directory) != 0 || !facts.IsDisk || IsLink(facts)) throw new ProjectRefusal(ProjectProblem.NotAPlainFile);
        if ((facts.Attributes & OnlyOnline) != 0) throw new ProjectRefusal(ProjectProblem.FileNotOnComputer);
        if (facts.Links > 1) throw new ProjectRefusal(ProjectProblem.FileHasOtherNames);
        return facts.Identity.Length > 0 && facts.FinalPath.Length > 0 ? facts : throw new ProjectRefusal(ProjectProblem.FileNotVerified);
    }

    // A cloud folder puts a mark of its own on its files and folders. All other marks are links or no plain files.
    private static bool IsLink(NativeFacts facts) => (facts.Attributes & FileAttributes.ReparsePoint) != 0 && (facts.Tag & 0xFFFF0FFF) != 0x9000001A;

    private static int ReadAll(INativeFile file, byte[] into) {
        int count = 0;
        for (int got; count < into.Length && (got = file.Read(into.AsSpan(count), count)) > 0;) count += got;
        return count;
    }

    // Gives an error of Windows its reason.
    private static T Named<T>(FileReference place, ProjectProblem missing, ProjectProblem other, Func<T> step) {
        try {
            return step();
        } catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException) {
            throw new ProjectRefusal(((error as Win32Exception)?.NativeErrorCode ?? error.HResult & 0xFFFF) switch {
                2 or 3 => missing,
                5 => ProjectProblem.FileNotAllowed,
                32 or 33 => ProjectProblem.FileInUse,
                53 or 67 when place.Distribution is not null => ProjectProblem.DistributionNotFound,
                80 or 183 => ProjectProblem.CaseExists,
                _ => other
            });
        }
    }
}
