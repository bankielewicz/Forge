// The footer of a Parquet file lists its columns. This reader answers one question: are the two chosen names text
// columns at the top level? It reads the schema and follows the frame of the rest of the footer, from the first byte
// to the last. It is no check of everything in the footer or of the rows. A footer that it cannot follow is refused,
// and a refusal is never a no.
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;

internal sealed class ParquetSchema {
    // A footer above one of these limits is refused. A step is one field, or one item of a list, a set or a map.
    const int MaxFooter = 32 * 1024 * 1024, MaxSteps = 16 * 1024 * 1024, MaxName = 64 * 1024, MaxDepth = 64;

    // The types of the Thrift compact protocol. Nobody knows where a value of another type ends.
    const int Stop = 0, True = 1, False = 2, I8 = 3, I16 = 4, I32 = 5, I64 = 6, Double = 7, Binary = 8,
              List = 9, Set = 10, Map = 11, Struct = 12, Uuid = 13;

    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    readonly byte[] footer;
    readonly CancellationToken cancel;
    int at, steps;

    // One element of the schema. Logical is the new note about its content, Start and Size are the place of its name,
    // and Length is the size of a value of type 7. These four are 0 when they are not there.
    struct Node {
        public int? Type, Repeat, Children, Converted;
        public int Logical, Start, Size, Length;
    }

    ParquetSchema(byte[] footer, CancellationToken cancel) {
        this.footer = footer;
        this.cancel = cancel;
    }

    // DatasetFile owns the stream. It closes it and gives every refusal the same plain text.
    public static bool HasTextPair(Stream input, string ask, string answer, CancellationToken cancel) {
        if (string.IsNullOrEmpty(ask) || string.IsNullOrEmpty(answer) || string.Equals(ask, answer, StringComparison.Ordinal))
            throw new ArgumentException("Choose two different columns.");

        // The file is PAR1, the rows, the footer, the size of the footer in four bytes, PAR1.
        long length = input.CanSeek ? input.Length : 0;
        if (length < 12) throw Refusal();
        byte[] head = Take(input, 0, 4, cancel);
        byte[] tail = Take(input, length - 8, 8, cancel);
        cancel.ThrowIfCancellationRequested();
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(tail);
        if (!IsMark(head, 0) || !IsMark(tail, 4) || size == 0 || size > MaxFooter || size > length - 12) throw Refusal();
        return new ParquetSchema(Take(input, length - 8 - size, (int)size, cancel), cancel).Read(ask, answer);
    }

    static InvalidDataException Refusal() {
        return new InvalidDataException("The footer gives no clear answer.");
    }

    static bool IsMark(byte[] data, int start) {
        return data[start] == 'P' && data[start + 1] == 'A' && data[start + 2] == 'R' && data[start + 3] == '1';
    }

    // Reads exactly this range. One read may give less than asked. The end of the stream is a refusal.
    static byte[] Take(Stream input, long start, int count, CancellationToken cancel) {
        var data = new byte[count];
        input.Position = start;
        int have = 0;
        while (have < count) {
            cancel.ThrowIfCancellationRequested();
            int got = input.Read(data, have, Math.Min(count - have, 65536));
            if (got <= 0) throw Refusal();
            have += got;
        }
        return data;
    }

    // FileMetaData: 1 is the version, 2 the schema, 3 the number of rows and 4 the row groups. These four must be there.
    // 5 holds notes of the writer, 6 its name and 7 the order of the columns. Each of the seven has its type and comes
    // once. The content of 4 to 7 and the later fields do not change the answer, so only their frame is checked.
    bool Read(string ask, string answer) {
        bool fits = false;
        int id = 0, seen = 0, kind;
        while ((kind = Field(ref id)) != Stop) {
            if (id < 8) Once(ref seen, id);
            switch (id) {
                case 1:
                    long version = Number(kind, I32);
                    if (version != 1 && version != 2) throw Refusal();
                    break;
                case 2:
                    fits = Schema(Structs(kind), ask, answer);
                    break;
                case 3:
                    if (Number(kind, I64) < 0) throw Refusal();
                    break;
                case 4:
                case 5:
                case 7:
                    for (int left = Structs(kind); left > 0; left--) Skip(Struct, 2, true);
                    break;
                case 6:
                    if (kind != Binary) throw Refusal();
                    Pass(Size());
                    break;
                case 8:
                case 9:
                    throw Refusal();    // the footer is encrypted or signed
                default:
                    Skip(kind, 1, false);
                    break;
            }
        }
        if ((seen & 0x1E) != 0x1E || at != footer.Length) throw Refusal();
        return fits;
    }

    // The schema is a tree in one list. A group comes before its children and gives their number. The first element is
    // the root, and only its own children are columns that the user can choose.
    bool Schema(int count, string ask, string answer) {
        if (count == 0) throw Refusal();
        Node root = Element();
        if (root.Type != null || root.Children == null) throw Refusal();
        var open = new int[MaxDepth];    // the children that each open group still needs
        int level = 0;
        open[0] = root.Children.Value;
        bool? first = null, second = null;
        while (--count > 0) {
            Node node = Element();
            while (open[level] == 0) {
                if (--level < 0) throw Refusal();
            }
            open[level]--;
            bool group = node.Type == null;
            if (node.Repeat == null || (group ? node.Children == null : node.Children > 0)) throw Refusal();
            if (level == 0) {
                string name = Utf8.GetString(footer, node.Start, node.Size);
                if (string.Equals(name, ask, StringComparison.Ordinal)) Choose(ref first, node);
                else if (string.Equals(name, answer, StringComparison.Ordinal)) Choose(ref second, node);
            }
            if (group) {
                if (++level == MaxDepth) throw Refusal();
                open[level] = node.Children.Value;
            }
        }
        while (level >= 0) {
            if (open[level--] != 0) throw Refusal();
        }
        return first == true && second == true;
    }

    // Text is a byte array (type 6) that is not repeated (repetition 2). It has the old note UTF8 (0), the new note
    // STRING (1) or both, and no other note. A second column with the name is no answer.
    static void Choose(ref bool? fits, Node node) {
        if (fits != null) throw Refusal();
        bool old = node.Converted == 0, modern = node.Logical == 1;
        fits = node.Type == 6 && node.Repeat != 2 && (old || modern)
            && (old || node.Converted == null) && (modern || node.Logical == 0);
    }

    // SchemaElement: 1 is the type, 2 the length of type 7, 3 the repetition, 4 the name, 5 the number of children, 6
    // the old note, 7 the scale, 8 the precision, 9 the id and 10 the new note. Each has its type and comes once. In
    // any element, the root too, these are a refusal: a type, a length, a repetition or a number of children outside
    // the format, a name that is not UTF-8, and a new note that is not clear.
    Node Element() {
        var node = new Node();
        int id = 0, seen = 0, kind;
        while ((kind = Field(ref id)) != Stop) {
            if (id < 11) Once(ref seen, id);
            switch (id) {
                case 1: node.Type = (int)Number(kind, I32); break;
                case 2: node.Length = (int)Number(kind, I32); break;
                case 3: node.Repeat = (int)Number(kind, I32); break;
                case 4:
                    if (kind != Binary) throw Refusal();
                    node.Size = Size();
                    if (node.Size > MaxName) throw Refusal();
                    node.Start = at;
                    Pass(node.Size);
                    CheckName(node);
                    break;
                case 5: node.Children = (int)Number(kind, I32); break;
                case 6: node.Converted = (int)Number(kind, I32); break;
                case 7:
                case 8:
                case 9: Number(kind, I32); break;    // these numbers do not change the answer
                case 10:
                    if (kind != Struct) throw Refusal();
                    node.Logical = Union();
                    break;
                default: Skip(kind, 1, false); break;
            }
        }
        bool named = (seen & (1 << 4)) != 0;
        if (!named || node.Type < 0 || node.Type > 7 || node.Repeat < 0 || node.Repeat > 2 || node.Children < 0) throw Refusal();
        if (node.Type == 7 && node.Length < 1) throw Refusal();
        return node;
    }

    // The new note is a union, so it has one member, and that is a struct. STRING is member 1 and is empty. What another
    // member holds is not judged. Returns the member.
    int Union() {
        int id = 0, member = 0, kind;
        while ((kind = Field(ref id)) != Stop) {
            int start = at;
            Skip(kind, 2, false);
            if (member != 0 || kind != Struct || (id == 1 && at != start + 1)) throw Refusal();
            member = id;
        }
        if (member == 0) throw Refusal();
        return member;
    }

    // Counts the characters of a name and keeps nothing. Other bytes than UTF-8 are a refusal.
    void CheckName(Node node) {
        try {
            Utf8.GetCharCount(footer, node.Start, node.Size);
        } catch (DecoderFallbackException) {
            throw Refusal();
        }
    }

    // A known field that comes twice has no clear value.
    static void Once(ref int seen, int id) {
        if ((seen & (1 << id)) != 0) throw Refusal();
        seen |= 1 << id;
    }

    // Returns the type of the next field, or Stop at the end of the struct. The id is a step from the id before, or a
    // number of its own.
    int Field(ref int id) {
        Step();
        int head = Next();
        if (head == Stop) return Stop;
        int kind = head & 15, delta = head >> 4;
        id = delta > 0 ? id + delta : (int)Signed(16);
        if (kind == Stop || id < 1 || id > short.MaxValue) throw Refusal();
        return kind;
    }

    // Goes past one value. A yes or a no takes a byte only as an item.
    void Skip(int kind, int depth, bool item) {
        if (item) Step();
        if (depth > MaxDepth) throw Refusal();
        switch (kind) {
            case True:
            case False:
                if (item) Pass(1);
                break;
            case I8: Pass(1); break;
            case I16: Varint(16); break;
            case I32: Varint(32); break;
            case I64: Varint(64); break;
            case Double: Pass(8); break;
            case Binary: Pass(Size()); break;
            case List:
            case Set:
                int left = Items(out int part);
                while (left-- > 0) Skip(part, depth + 1, true);
                break;
            case Map:
                int pairs = Size();
                if (pairs == 0) break;
                int parts = Next();
                while (pairs-- > 0) {
                    Skip(parts >> 4, depth + 1, true);
                    Skip(parts & 15, depth + 1, true);
                }
                break;
            case Struct:
                int id = 0;
                while ((kind = Field(ref id)) != Stop) Skip(kind, depth + 1, false);
                break;
            case Uuid: Pass(16); break;
            default: throw Refusal();
        }
    }

    // The number of structs in a list. Some writers give an empty list no type.
    int Structs(int kind) {
        if (kind != List) throw Refusal();
        int count = Items(out int part);
        if (part != Struct && (part != Stop || count > 0)) throw Refusal();
        return count;
    }

    int Items(out int part) {
        int head = Next();
        part = head & 15;
        if (part > Uuid) throw Refusal();
        int count = head >> 4;
        return count == 15 ? Size() : count;
    }

    // The size of a text, a list or a map. An item takes at least one byte, so a size above the rest is wrong.
    int Size() {
        ulong size = Varint(32);
        if (size > (ulong)(footer.Length - at)) throw Refusal();
        return (int)size;
    }

    // The number in a known field, which must have the type of the format.
    long Number(int kind, int wanted) {
        if (kind != wanted) throw Refusal();
        return Signed(wanted == I64 ? 64 : 32);
    }

    // Signed numbers take turns: 0, -1, 1, -2, 2.
    long Signed(int bits) {
        ulong raw = Varint(bits);
        return (long)(raw >> 1) ^ -(long)(raw & 1);
    }

    // Each byte holds seven bits. A number with more bytes or bits than its type is a refusal.
    ulong Varint(int bits) {
        ulong value = 0;
        for (int shift = 0; shift < bits; shift += 7) {
            byte part = Next();
            ulong low = part & 127u;
            if (shift + 7 > bits && low >> (bits - shift) != 0) throw Refusal();
            value |= low << shift;
            if (part < 128) return value;
        }
        throw Refusal();
    }

    void Pass(int count) {
        if (count > footer.Length - at) throw Refusal();
        at += count;
    }

    byte Next() {
        if (at == footer.Length) throw Refusal();
        return footer[at++];
    }

    // Limits the work and lets a cancel stop it.
    void Step() {
        if (steps % 1024 == 0) cancel.ThrowIfCancellationRequested();
        if (++steps > MaxSteps) throw Refusal();
    }
}
