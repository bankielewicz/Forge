using System;
using System.Buffers.Binary;

namespace Forge.WslReader;

// What Linux says about one open file. Two of these are equal only when no fact changed. The time of the last look is not in it.
internal readonly record struct LinuxFacts(FileIdentity File, int Mode, uint Links, ulong Size, (long, uint) Changed, (long, uint) Written) {
    // The length of the block that statx fills.
    public const int Length = 256;

    // What statx must give: kind, mode, links, owner, both times, number, size and mount. It marks what it gave, and without one of them nothing
    // is known about the file.
    public const uint Needed = 0x13CF;

    private const int Kind = 0xF000;

    public bool IsFolder => (Mode & Kind) == 0x4000;

    public bool IsPlain => (Mode & Kind) == 0x8000;

    public override string ToString() => nameof(LinuxFacts);

    public static LinuxFacts? Read(ReadOnlySpan<byte> block) {
        if ((Small(block, 0) & Needed) != Needed) return null;
        FileIdentity file = new(Small(block, 20), Large(block, 144), (ulong)Small(block, 136) << 32 | Small(block, 140), Large(block, 32));
        int mode = BinaryPrimitives.ReadUInt16LittleEndian(block[28..]);
        return new LinuxFacts(file, mode, Small(block, 16), Large(block, 40), Time(block, 96), Time(block, 112));
    }

    private static uint Small(ReadOnlySpan<byte> block, int at) => BinaryPrimitives.ReadUInt32LittleEndian(block[at..]);

    private static ulong Large(ReadOnlySpan<byte> block, int at) => BinaryPrimitives.ReadUInt64LittleEndian(block[at..]);

    private static (long, uint) Time(ReadOnlySpan<byte> block, int at) => (BinaryPrimitives.ReadInt64LittleEndian(block[at..]), Small(block, at + 8));
}
