using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Forge.Core.Tests;

// A started program that a test plays. Its streams give what the test wants, and it ends when the test or Forge ends it. No real one starts.
internal sealed class PretendProgram : IStartedProgram {
    private readonly TaskCompletionSource<int> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PretendProgram(byte[] output, byte[]? errors = null, bool isBroken = false) =>
        (Output, Errors) = (new PretendPipe(output, _end.Task, isBroken), new PretendPipe(errors ?? [], _end.Task, false));

    public Stream Input { get; init; } = new MemoryStream();
    public Stream Output { get; }
    public Stream Errors { get; }
    public int Kills { get; private set; }
    public bool IsDisposed { get; private set; }

    // What comes of a kill. Without it, the program ends at once.
    public Action? Killed { get; set; }

    public void End(int code) => _end.TrySetResult(code);

    public Task<int> EndAsync() => _end.Task;

    public void Kill() {
        Kills++;
        if (Killed is { } instead) instead();
        else End(-1);
    }

    public void Dispose() => IsDisposed = true;
}

// What comes out of a program. It gives its bytes and then waits for the end of the program. A broken one gives an error in place of the end.
internal sealed class PretendPipe(byte[] bytes, Task end, bool isBroken) : Stream {
    private int _at;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken cancel = default) {
        if (_at == bytes.Length) {
            if (isBroken) throw new IOException("The pipe is broken.");
            await end;
            return 0;
        }
        int count = Math.Min(Math.Min(into.Length, bytes.Length - _at), 10000);
        bytes.AsMemory(_at, count).CopyTo(into);
        _at += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
