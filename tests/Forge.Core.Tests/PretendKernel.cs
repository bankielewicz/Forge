using System;
using System.Collections.Generic;
using System.Text;
using Forge.WslReader;

namespace Forge.Core.Tests;

// One thing in a Linux that a test plays. The numbers of the kinds are the ones of Linux.
internal sealed class PretendNode {
    public const int Pipe = 1, Letters = 2, Folder = 4, Blocks = 6, Plain = 8, Link = 10, Socket = 12;

    public Dictionary<string, PretendNode> Names { get; } = new(StringComparer.Ordinal);
    public int Kind { get; set; } = Plain;
    public uint Owner { get; set; } = 1000;
    public ulong Mount { get; set; } = 27;
    public ulong Device { get; set; } = 2080;
    public ulong Number { get; set; }
    public uint Links { get; set; } = 1;
    public long Changed { get; set; } = 100;
    public long Written { get; set; } = 90;
    public byte[] Bytes { get; set; } = [];

    // The size that Linux says, when it is not the one of the bytes.
    public ulong? Said { get; set; }

    // Linux leaves out one of the facts that the reader needs.
    public bool IsUnknown { get; set; }

    // The user may not open the content, or a read of it ends in an error.
    public bool IsClosed { get; set; }
    public bool IsBroken { get; set; }

    public FileIdentity Identity => new(Owner, Mount, Device, Number);
}

// A small Linux that a test plays: folders, files and their facts. It counts what is open, and a test can change things right before a call.
internal sealed class PretendKernel : IKernel {
    private readonly Dictionary<int, Opened> _open = new();
    private int _next = 3;
    private ulong _numbers = 100;

    private sealed class Opened(PretendNode node) {
        public PretendNode Node { get; } = node;
        public int At { get; set; }
    }

    public PretendKernel() => Root = New(PretendNode.Folder);

    public bool IsSupported { get; set; } = true;
    public uint User { get; set; } = 1000;
    public PretendNode Root { get; }
    public int Open => _open.Count;

    // The most bytes that one call gives.
    public int Most { get; set; } = int.MaxValue;

    // All calls in their order, and what runs right before each of them.
    public List<string> Steps { get; } = new();
    public Action<string>? Before { get; set; }

    public PretendNode this[string path] {
        get {
            PretendNode at = Root;
            foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) at = at.Names[name];
            return at;
        }
    }

    public PretendNode New(int kind, string text = "") => new() { Kind = kind, Number = ++_numbers, Bytes = Encoding.UTF8.GetBytes(text) };

    // A file with the folders above it. What is there already stays.
    public PretendNode Add(string path, string text) {
        string[] names = path[1..].Split('/');
        PretendNode folder = Root;
        foreach (string name in names[..^1]) {
            if (!folder.Names.ContainsKey(name)) folder.Names[name] = New(PretendNode.Folder);
            folder = folder.Names[name];
        }
        return folder.Names[names[^1]] = New(PretendNode.Plain, text);
    }

    public int OpenRoot() {
        Say("root");
        return Keep(Root);
    }

    public int OpenFolder(int folder, string name) {
        Say("folder " + name);
        PretendNode? node = _open[folder].Node.Names.GetValueOrDefault(name);
        return node is null || node.Kind != PretendNode.Folder ? -1 : Keep(node);
    }

    public int OpenName(int folder, string name) {
        Say("name " + name);
        PretendNode? node = _open[folder].Node.Names.GetValueOrDefault(name);
        return node is null ? -1 : Keep(node);
    }

    public int OpenText(int file) {
        Say("text");
        PretendNode node = _open[file].Node;
        return node.IsClosed ? -1 : Keep(node);
    }

    public LinuxFacts? Facts(int file) {
        Say("facts");
        PretendNode node = _open[file].Node;
        if (node.IsUnknown) return null;
        return new LinuxFacts(node.Identity, node.Kind << 12 | 0x1A4, node.Links, node.Said ?? (ulong)node.Bytes.Length, (node.Changed, 0), (node.Written, 0));
    }

    public string? PathOf(int file) {
        Say("path");
        return Find(Root, "", _open[file].Node) ?? "/gone.md (deleted)";
    }

    public int Read(int file, Span<byte> bytes) {
        Say("read");
        Opened one = _open[file];
        if (one.Node.IsBroken) return -1;
        int count = Math.Min(Math.Min(bytes.Length, Most), one.Node.Bytes.Length - one.At);
        if (count <= 0) return 0;
        one.Node.Bytes.AsSpan(one.At, count).CopyTo(bytes);
        one.At += count;
        return count;
    }

    public void Close(int file) {
        Say("close");
        if (!_open.Remove(file)) throw new InvalidOperationException("The reader closed something that is not open.");
    }

    private void Say(string step) {
        Before?.Invoke(step);
        Steps.Add(step);
    }

    private int Keep(PretendNode node) {
        _open[_next] = new Opened(node);
        return _next++;
    }

    private static string? Find(PretendNode folder, string path, PretendNode wanted) {
        foreach ((string name, PretendNode node) in folder.Names) {
            if (node == wanted) return path + "/" + name;
            if (Find(node, path + "/" + name, wanted) is { } found) return found;
        }
        return null;
    }
}
