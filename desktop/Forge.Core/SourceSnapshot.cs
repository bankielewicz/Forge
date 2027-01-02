using System;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using Forge.Core.ReaderMessages;

namespace Forge.Core;

/// <summary>One text file as it was at one moment. A model reads these numbered lines, and a person checks the same ones.</summary>
public sealed class SourceSnapshot {
    private readonly string _identity;

    internal SourceSnapshot(FileReference reference, string identity, byte[] bytes, FileIdentity? inWsl = null) {
        string text = ProjectText.Decode(bytes);
        if (!ProjectText.IsPlain(text)) throw new ProjectRefusal(ProjectProblem.NotText);
        if (string.IsNullOrWhiteSpace(text)) throw new ProjectRefusal(ProjectProblem.FileEmpty);
        string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
        Lines = (lines[^1].Length == 0 ? lines[..^1] : lines).ToImmutableArray();
        if (Lines.Length > ProjectLimits.SourceLines) throw new ProjectRefusal(ProjectProblem.TooManyLines);
        (Reference, _identity, Bytes, Sha256, InWsl) = (reference, identity, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), inWsl);
    }

    public FileReference Reference { get; }

    public string Name => Reference.Name;

    public ImmutableArray<string> Lines { get; }

    public int Bytes { get; }

    public string Sha256 { get; }

    /// <summary>The small reader of Forge in WSL read it after a yes of the person. Each later look at the file goes the same way.</summary>
    public bool IsFromWslReader => InWsl is not null;

    // The file as Linux knows it. This stays in memory.
    internal FileIdentity? InWsl { get; }

    // The same file on the disk, read the same way, with the same bytes.
    internal bool IsSame(SourceSnapshot other) => _identity == other._identity && InWsl == other.InWsl && Sha256 == other.Sha256;

    internal Passage PassageOf(int first, int last) {
        int from = Math.Max(1, first - ProjectLimits.LinesAround), to = Math.Min(Lines.Length, last + ProjectLimits.LinesAround);
        return new Passage(Enumerable.Range(from, to - from + 1).Select(number => new PassageLine(number, Lines[number - 1], number >= first && number <= last)).ToImmutableArray());
    }
}

/// <summary>The exact lines that an answer names, with the lines around them. It does not say whether the answer is right.</summary>
public sealed class Passage {
    internal Passage(ImmutableArray<PassageLine> lines) => Lines = lines;

    public ImmutableArray<PassageLine> Lines { get; }
}

public sealed class PassageLine {
    internal PassageLine(int number, string text, bool isCited) => (Number, Text, IsCited) = (number, text, isCited);

    public int Number { get; }

    public string Text { get; }

    public bool IsCited { get; }
}
