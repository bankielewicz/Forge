using System;
using System.Buffers.Binary;
using System.Text;

// Forge and its reader are two programs, and each one compiles this file for itself. So Forge works also when the reader is missing.
#if FORGE_CORE
namespace Forge.Core.ReaderMessages;
#else
namespace Forge.WslReader;
#endif

// Which file it is: its owner, and its number on one mount of one device. These numbers stay in memory, so this type gives no text of them.
internal readonly record struct FileIdentity(uint Owner, ulong Mount, ulong Device, ulong Number) {
    public override string ToString() => nameof(FileIdentity);
}

// How a read ended. Only the first one brings a text.
internal enum ReadCode : byte { Read = 1, NotVerified, Changed, TooLarge, NotSupported }

// What Forge asks for: the text of the file at one exact path. A file that Forge knows already must still be the same one.
internal sealed class ReadRequest(string path, FileIdentity? known) {
    public string Path { get; } = path;
    public FileIdentity? Known { get; } = known;
}

internal sealed class ReadAnswer(ReadCode code, FileIdentity file, byte[] bytes) {
    public ReadCode Code { get; } = code;
    public FileIdentity File { get; } = file;
    public byte[] Bytes { get; } = bytes;
}

// The two messages between Forge and the reader. Each has a mark with its version, one byte, the identity of a file, the length of the rest,
// and the rest. A message counts only as a whole: nothing is missing and nothing follows.
internal static class Messages {
    public const int MostText = 32 * 1024;
    public const int MostPath = 4096;
    public const int Head = 37;
    public const int MostRequest = Head + MostPath;
    public const int MostAnswer = Head + MostText;

    private static readonly UTF8Encoding Exact = new(false, true);

    private static ReadOnlySpan<byte> RequestMark => "FWQ1"u8;

    private static ReadOnlySpan<byte> AnswerMark => "FWA1"u8;

    public static byte[] Write(ReadRequest request) =>
        Pack(RequestMark, request.Known is null ? (byte)0 : (byte)1, request.Known ?? default(FileIdentity), Exact.GetBytes(request.Path));

    public static byte[] Write(ReadAnswer answer) => Pack(AnswerMark, (byte)answer.Code, answer.File, answer.Bytes);

    // Gives nothing when it is not exactly one request.
    public static ReadRequest? ToRequest(ReadOnlySpan<byte> message) {
        if (!IsWhole(message, RequestMark, MostPath) || message.Length == Head || message[4] > 1) return null;
        FileIdentity file = FileOf(message);
        bool isKnown = message[4] == 1;
        // Only zeros stand for a file that Forge does not know yet.
        if (isKnown == (file == default(FileIdentity))) return null;
        try {
            return new ReadRequest(Exact.GetString(message[Head..]), isKnown ? file : null);
        } catch (DecoderFallbackException) {
            return null;
        }
    }

    // Gives nothing when it is not exactly one answer. A text comes only with the identity of its file, and a reason comes alone.
    public static ReadAnswer? ToAnswer(ReadOnlySpan<byte> message) {
        if (!IsWhole(message, AnswerMark, MostText)) return null;
        ReadAnswer answer = new((ReadCode)message[4], FileOf(message), message[Head..].ToArray());
        bool isText = answer.Code == ReadCode.Read, hasFile = answer.File != default(FileIdentity);
        return Enum.IsDefined(answer.Code) && isText == hasFile && (isText || answer.Bytes.Length == 0) ? answer : null;
    }

    private static byte[] Pack(ReadOnlySpan<byte> mark, byte code, FileIdentity file, byte[] rest) {
        byte[] message = new byte[Head + rest.Length];
        mark.CopyTo(message);
        message[4] = code;
        BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(5), file.Owner);
        BinaryPrimitives.WriteUInt64LittleEndian(message.AsSpan(9), file.Mount);
        BinaryPrimitives.WriteUInt64LittleEndian(message.AsSpan(17), file.Device);
        BinaryPrimitives.WriteUInt64LittleEndian(message.AsSpan(25), file.Number);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(33), rest.Length);
        rest.CopyTo(message, Head);
        return message;
    }

    private static bool IsWhole(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mark, int most) =>
        message.Length >= Head && message.Length <= Head + most && message.StartsWith(mark) &&
        BinaryPrimitives.ReadInt32LittleEndian(message[33..]) == message.Length - Head;

    private static FileIdentity FileOf(ReadOnlySpan<byte> message) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(message[5..]), BinaryPrimitives.ReadUInt64LittleEndian(message[9..]),
        BinaryPrimitives.ReadUInt64LittleEndian(message[17..]), BinaryPrimitives.ReadUInt64LittleEndian(message[25..]));
}
