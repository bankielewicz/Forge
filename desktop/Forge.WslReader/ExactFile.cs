using System;
using System.Collections.Generic;
using System.Linq;

namespace Forge.WslReader;

// Reads one text file at one exact path. It follows no link, stays on the mount of the root folder and opens the text only when all facts fit.
// It looks at all of them again after the read. Each doubt ends the read without a text.
internal sealed class ExactFile {
    private readonly IKernel _linux;
    private readonly ReadRequest _asked;
    private readonly string[] _names;
    // A doubt about a file that Forge verified before means that it changed.
    private readonly ReadCode _doubt;
    private readonly List<int> _open = [];

    private ExactFile(IKernel linux, ReadRequest asked) {
        (_linux, _asked) = (linux, asked);
        _names = asked.Path.Split('/')[1..];
        _doubt = asked.Known is null ? ReadCode.NotVerified : ReadCode.Changed;
    }

    public static ReadAnswer Read(IKernel linux, ReadRequest asked) {
        // The root user may read each file, so the owner of a file would say nothing.
        if (!linux.IsSupported || linux.User == 0) return new ReadAnswer(ReadCode.NotSupported, default, []);
        if (!IsExact(asked.Path)) return new ReadAnswer(ReadCode.NotVerified, default, []);
        ExactFile file = new(linux, asked);
        try {
            return file.Read();
        } catch (Refusal refusal) {
            return new ReadAnswer(refusal.Code, default, []);
        } finally {
            foreach (int open in file._open) linux.Close(open);
        }
    }

    private static bool IsExact(string path) =>
        path.StartsWith('/') && path.Split('/')[1..].All(name => name is not ("" or "." or "..")) && !path.Any(char.IsControl) &&
        (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));

    private ReadAnswer Read() {
        LinuxFacts[] way = Walk(_doubt);
        int file = _open[^1];
        LinuxFacts facts = way[^1];
        Need(_asked.Known is not { } known || known == facts.File, ReadCode.Changed);
        Need(facts.IsPlain && facts.Links == 1 && facts.File.Owner == _linux.User, _doubt);
        Need(facts.Size <= Messages.MostText, ReadCode.TooLarge);

        int text = Keep(_linux.OpenText(file), _doubt);
        Need(IsStill(text, facts), _doubt);
        byte[] bytes = ReadAll(text);
        Need((ulong)bytes.Length == facts.Size && IsStill(text, facts), ReadCode.Changed);

        // The same path must still lead to the same file over the same folders.
        LinuxFacts[] again = Walk(ReadCode.Changed);
        Need(again.Select(part => part.File).SequenceEqual(way.Select(part => part.File)) && again[^1] == facts, ReadCode.Changed);
        return new ReadAnswer(ReadCode.Read, facts.File, bytes);
    }

    // Goes from the root folder to the file, one name at a time, and gives the facts of each part. The last part that it opens is the file.
    private LinuxFacts[] Walk(ReadCode reason) {
        LinuxFacts[] way = new LinuxFacts[_names.Length + 1];
        int here = Keep(_linux.OpenRoot(), reason);
        for (int i = 0; ; i++) {
            way[i] = _linux.Facts(here) ?? throw new Refusal(reason);
            Need(way[i].File.Mount == way[0].File.Mount, reason);
            if (i == _names.Length) return way;
            Need(way[i].IsFolder, reason);
            string name = _names[i];
            here = Keep(i == _names.Length - 1 ? _linux.OpenName(here, name) : _linux.OpenFolder(here, name), reason);
        }
    }

    private bool IsStill(int text, LinuxFacts facts) => _linux.Facts(text) == facts && _linux.PathOf(text) == _asked.Path;

    private byte[] ReadAll(int text) {
        byte[] bytes = new byte[Messages.MostText + 1];
        int count = 0, more;
        do {
            more = _linux.Read(text, bytes.AsSpan(count));
            Need(more >= 0, _doubt);
            count += more;
        } while (more > 0 && count < bytes.Length);
        return bytes[..count];
    }

    // All that the reader opens stays open until it ends. Linux gives the number of a file to no other one before.
    private int Keep(int open, ReadCode reason) {
        Need(open >= 0, reason);
        _open.Add(open);
        return open;
    }

    private static void Need(bool isTrue, ReadCode reason) {
        if (!isTrue) throw new Refusal(reason);
    }

    private sealed class Refusal(ReadCode code) : Exception {
        public ReadCode Code { get; } = code;
    }
}
