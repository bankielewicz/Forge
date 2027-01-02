using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// What the reader in WSL finds at one path.
internal sealed class PretendText {
    public required byte[] Bytes { get; set; }

    // The owner, the mount, the device and the number of the file.
    public (uint Owner, ulong Mount, ulong Device, ulong Number) Identity { get; set; } = (1000, 27, 2080, 4711);

    // 1 is a whole read. Each other code is a reason of the reader, and then it gives no text.
    public byte Code { get; set; } = 1;

    // Runs after the start and before the answer. A test can change the file here or let the reader wait.
    public Func<CancellationToken, Task>? Started { get; set; }
}

// The small reader of Forge in WSL, as a test plays it. It has files of its own, speaks the real messages and counts each start. No program
// runs. The first tests came before the product had such a reader, so this class looks for its place in the product when it runs.
internal sealed class PretendReader {
    private const int Head = 37;
    private readonly Dictionary<string, PretendText> _files = new(StringComparer.Ordinal);

    // Each start in its order, with the distribution and the path. "again" stands behind those for a file that Forge already knows.
    public List<string> Calls { get; } = new();

    // What Forge wanted to start each time.
    public List<ProcessStartInfo> Starts { get; } = new();

    public PretendText this[string distribution, string path] => _files[Place(distribution, path)];

    public PretendText Put(string distribution, string path, string text) =>
        _files[Place(distribution, path)] = new PretendText { Bytes = Encoding.UTF8.GetBytes(text) };

    // The files of Windows, and beside them this reader when the product has a place for it.
    public ProjectFiles With(PretendFiles windows) {
        Type? way = typeof(ProjectFiles).Assembly.GetType("Forge.Core.WslFiles");
        if (way is null) return new ProjectFiles(windows);
        Func<ProcessStartInfo, byte[], CancellationToken, Task<byte[]>> run = AnswerAsync;
        return (ProjectFiles)Activator.CreateInstance(typeof(ProjectFiles), windows, Activator.CreateInstance(way, run))!;
    }

    // The message for the reader: a mark, 1 when Forge already knows the file, the identity of that file, the length of the path, and the path.
    // The answer has the same head: a mark, the code, the identity of the file, the length of the text, and the text.
    private async Task<byte[]> AnswerAsync(ProcessStartInfo start, byte[] request, CancellationToken cancel) {
        int length = request.Length - Head;
        bool isWhole = length > 0 && Encoding.ASCII.GetString(request, 0, 4) == "FWQ1" && BinaryPrimitives.ReadInt32LittleEndian(request.AsSpan(33)) == length;
        Assert.True(isWhole, "The reader got no whole message.");
        bool isKnown = request[4] == 1;
        string place = Place(start.ArgumentList[1], Encoding.UTF8.GetString(request, Head, length));
        lock (Calls) {
            Calls.Add(isKnown ? place + " again" : place);
            Starts.Add(start);
        }
        PretendText? file = _files.GetValueOrDefault(place);
        if (file?.Started is { } started) await started(cancel);
        byte code = file is null ? (byte)2 : file.Code != 1 ? file.Code : isKnown && !request.AsSpan(5, 28).SequenceEqual(Identity(file)) ? (byte)3 : (byte)1;
        byte[] text = code == 1 ? file!.Bytes : [], answer = new byte[Head + text.Length];
        Encoding.ASCII.GetBytes("FWA1").CopyTo(answer, 0);
        answer[4] = code;
        if (code == 1) Identity(file!).CopyTo(answer, 5);
        BinaryPrimitives.WriteInt32LittleEndian(answer.AsSpan(33), text.Length);
        text.CopyTo(answer, Head);
        return answer;
    }

    private static byte[] Identity(PretendText file) {
        byte[] bytes = new byte[28];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, file.Identity.Owner);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(4), file.Identity.Mount);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(12), file.Identity.Device);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(20), file.Identity.Number);
        return bytes;
    }

    private static string Place(string distribution, string path) => distribution + " " + path;
}
