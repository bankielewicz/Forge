using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Forge.Core.Tests;

// One connection in memory. It keeps each whole request as it came over the wire and gives the next answer to it.
// A null instead of an answer ends the connection.
internal sealed class PretendWire(params string?[] answers) : Stream {
    private readonly object _lock = new();
    private readonly Queue<string?> _answers = new(answers);
    private readonly StringBuilder _request = new();
    private TaskCompletionSource _more = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private byte[] _answer = [];
    private int _sent;
    private bool _ended;

    public List<string> Requests { get; } = new();

    public static string Answer(string body, string head = "200 OK") => $"HTTP/1.1 {head}\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancel = default) {
        lock (_lock) {
            _request.Append(Encoding.UTF8.GetString(bytes.Span));
            string request = _request.ToString();
            int end = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0 && request.Length - end - 4 == LengthOf(request[..end])) {
                Requests.Add(request);
                _request.Clear();
                _answers.TryDequeue(out string? answer);
                (_answer, _sent, _ended) = (Encoding.UTF8.GetBytes(answer ?? ""), 0, answer is null);
                _more.TrySetResult();
            }
        }
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken cancel = default) {
        for (;;) {
            Task more;
            lock (_lock) {
                int count = Math.Min(into.Length, _answer.Length - _sent);
                if (_answer.Length > _sent) {
                    _answer.AsMemory(_sent, count).CopyTo(into);
                    _sent += count;
                    return count;
                }
                if (_ended) return 0;
                if (_more.Task.IsCompleted) _more = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                more = _more.Task;
            }
            await more.WaitAsync(cancel);
        }
    }

    // The tests send letters of one byte only, so characters count as bytes.
    private static int LengthOf(string head) {
        foreach (string line in head.Split("\r\n")) {
            if (line.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase)) return int.Parse(line[16..]);
        }
        return 0;
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancel) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
