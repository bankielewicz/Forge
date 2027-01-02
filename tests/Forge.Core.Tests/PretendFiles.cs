using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// What the test wants Windows to say about one file.
internal sealed class PretendFile {
    public required NativeFacts Facts { get; set; }
    public byte[] Bytes { get; set; } = [];

    // The Windows error of each open, or 0.
    public int Error { get; set; }

    // Runs before a "look", before a "read" and before the "bytes" go out.
    public Action<string>? When { get; set; }
}

// Keeps Windows in a file until the test lets go.
internal sealed class Hang : IDisposable {
    private readonly ManualResetEventSlim _go = new();
    private readonly TaskCompletionSource _here = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Ends when Windows hangs in the file.
    public Task Here => _here.Task;

    // With a text, the call of Windows ends in an error of the program.
    public void Keep(PretendFile file, string? error = null) => file.When = _ => {
        _here.TrySetResult();
        _go.Wait();
        if (error is not null) throw new InvalidOperationException(error);
    };

    public void Dispose() => _go.Set();
}

// Files that exist only in the test. They keep the steps and count the open handles. A read that stayed behind can use them beside the test.
internal sealed class PretendFiles : INativeFiles {
    private readonly Dictionary<string, PretendFile> _files = new(StringComparer.Ordinal);
    private int _open;

    public DriveType Drive { get; set; } = DriveType.Fixed;
    public List<string> Steps { get; } = new();
    public int Open => Volatile.Read(ref _open);

    // Changes a file that a save has just made.
    public Action<PretendFile>? Made { get; set; }

    public PretendFile this[string path] {
        get {
            Assert.True(_files.TryGetValue(path, out PretendFile? file), "The test has no file at " + path);
            return file!;
        }
    }

    public bool Has(string path) => _files.ContainsKey(path);

    public PretendFile Add(FileReference place, string text) {
        AddFolders(place);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return _files[place.OpenPath] = new PretendFile { Bytes = bytes, Facts = Plain(place.OpenPath) with { Size = bytes.Length } };
    }

    public void AddFolders(FileReference place) {
        foreach (string folder in place.Folders()) _files[folder] = new PretendFile { Facts = Plain(folder) with { Attributes = FileAttributes.Directory } };
    }

    public DriveType DriveOf(string root) => Drive;

    public INativeFile Look(string path) => Take("look", path);

    public INativeFile Read(string path) => Take("read", path);

    public INativeFile Create(string path) {
        Did("create", path);
        if (_files.ContainsKey(path)) throw new Win32Exception(80);
        PretendFile file = new() { Facts = Plain(path) };
        Made?.Invoke(file);
        if (file.Error != 0) throw new Win32Exception(file.Error);
        _files.Add(path, file);
        return new Handle(this, file, path, isNew: true);
    }

    private Handle Take(string step, string path) {
        Did(step, path);
        if (!_files.TryGetValue(path, out PretendFile? file)) throw new Win32Exception(2);
        file.When?.Invoke(step);
        return file.Error == 0 ? new Handle(this, file, path, isNew: false) : throw new Win32Exception(file.Error);
    }

    private void Did(string step, string path) {
        lock (Steps) Steps.Add(step + " " + path);
    }

    private static NativeFacts Plain(string path) => new(FileAttributes.Normal, 0, true, 0, 1, 100, "volume 1, file " + path, path, "owner 1");

    private sealed class Handle : INativeFile {
        private readonly PretendFiles _all;
        private readonly PretendFile _file;
        private readonly string _path;
        private bool _goesAway;

        public Handle(PretendFiles all, PretendFile file, string path, bool isNew) {
            (_all, _file, _path, _goesAway) = (all, file, path, isNew);
            Interlocked.Increment(ref _all._open);
        }

        public NativeFacts Facts() => _file.Facts;

        public int Read(Span<byte> into, long from) {
            ReadOnlySpan<byte> left = _file.Bytes.AsSpan((int)Math.Min(from, _file.Bytes.Length));
            left = left[..Math.Min(left.Length, into.Length)];
            left.CopyTo(into);
            _file.When?.Invoke("bytes");
            return left.Length;
        }

        public void Write(ReadOnlySpan<byte> bytes) {
            _file.Bytes = bytes.ToArray();
            _file.Facts = _file.Facts with { Size = bytes.Length };
            _file.When?.Invoke("written");
        }

        public void Keep() => _goesAway = false;

        public void Dispose() {
            Interlocked.Decrement(ref _all._open);
            if (_goesAway) _all._files.Remove(_path);
        }
    }
}
