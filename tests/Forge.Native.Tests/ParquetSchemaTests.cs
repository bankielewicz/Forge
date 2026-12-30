using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Native.Tests {
    // The footer of a Parquet file is data of the Thrift compact protocol. These tests write it field by field and
    // share no code with the reader. Everything is in memory. A failure gives the number of a case, never its data.
    public class ParquetSchemaTests {
        enum Kind { Stop, True, False, Byte, Short, Int, Long, Double, Binary, List, Set, Map, Struct, Uuid }

        static readonly byte[] None = new byte[0], Mark = Encoding.ASCII.GetBytes("PAR1");
        static readonly byte[] StringNote = Note(1), Ask = Column("Count"), Answer = Column("count");

        static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", ""));
        static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

        static byte[] Unsigned(ulong value) {
            var bytes = new List<byte>();
            for (; value > 127; value >>= 7) bytes.Add((byte)(value & 127 | 128));
            bytes.Add((byte)value);
            return bytes.ToArray();
        }

        static byte[] Signed(long value) => Unsigned((ulong)(value << 1 ^ value >> 63));
        static byte[] Sized(byte[] bytes) => Join(Unsigned((ulong)bytes.Length), bytes);
        static byte[] Text(string value) => Sized(Encoding.UTF8.GetBytes(value));

        static byte[] Items(Kind kind, params byte[][] items) {
            byte[] head = items.Length < 15
                ? new[] { (byte)(items.Length << 4 | (int)kind) }
                : Join(new[] { (byte)(0xF0 | (int)kind) }, Unsigned((ulong)items.Length));
            return Join(head, Join(items));
        }

        // One struct. A field gives its step from the id before, or its own id when the step is not from 1 to 15.
        static byte[] Body(params (int Id, Kind Kind, byte[] Value)[] fields) {
            var bytes = new List<byte>();
            int last = 0;
            foreach (var field in fields) {
                int step = field.Id - last;
                bool near = step >= 1 && step <= 15;
                bytes.Add((byte)((near ? step << 4 : 0) | (int)field.Kind));
                if (!near) bytes.AddRange(Signed(field.Id));
                bytes.AddRange(field.Value);
                last = field.Id;
            }
            bytes.Add(0);
            return bytes.ToArray();
        }

        // The new note is a union with one empty member: 1 is STRING.
        static byte[] Note(int member) => Body((member, Kind.Struct, Body()));

        // One element of the schema. Without other values it is an optional byte array with no note about text.
        static byte[] Element(string name, int? type = 6, int? repeat = 1, int? children = null, int? converted = null,
                              byte[] logical = null, int? length = null) {
            var fields = new List<(int Id, Kind Kind, byte[] Value)>();
            if (type != null) fields.Add((1, Kind.Int, Signed(type.Value)));
            if (length != null) fields.Add((2, Kind.Int, Signed(length.Value)));
            if (repeat != null) fields.Add((3, Kind.Int, Signed(repeat.Value)));
            if (name != null) fields.Add((4, Kind.Binary, Text(name)));
            if (children != null) fields.Add((5, Kind.Int, Signed(children.Value)));
            if (converted != null) fields.Add((6, Kind.Int, Signed(converted.Value)));
            if (logical != null) fields.Add((10, Kind.Struct, logical));
            return Body(fields.ToArray());
        }

        static byte[] Column(string name) => Element(name, converted: 0, logical: StringNote);
        static byte[] Group(string name, int children) => Element(name, null, 1, children);
        static byte[] Root(int children) => Element("schema", null, 0, children);

        // The same struct with one more field at its end. The field gives its own id, so each id fits there.
        static byte[] With(byte[] body, int id, Kind kind, byte[] value) =>
            Join(body[..^1], new[] { (byte)kind }, Signed(id), value, new byte[1]);

        // A sound value of each type, as a field holds it. A yes or a no is in the type alone.
        static byte[] Sound(Kind kind) => kind switch {
            Kind.True or Kind.False => None,
            Kind.Double => new byte[8],
            Kind.Binary => Text("x"),
            Kind.List or Kind.Set => Items(Kind.Byte, new byte[1]),
            Kind.Uuid => new byte[16],
            _ => new byte[1]    // the number 0, an empty map or an empty struct
        };

        static IEnumerable<Kind> KindsBut(Kind known) => Enum.GetValues<Kind>().Where(kind => kind != Kind.Stop && kind != known);

        static (int, Kind, byte[]) Version(int value = 1) => (1, Kind.Int, Signed(value));
        static (int, Kind, byte[]) Schema(params byte[][] elements) => (2, Kind.List, Items(Kind.Struct, elements));
        static (int, Kind, byte[]) Rows(long value = 0) => (3, Kind.Long, Signed(value));
        static (int, Kind, byte[]) Groups(params byte[][] groups) => (4, Kind.List, Items(Kind.Struct, groups));

        // A footer with the pair. More fields come after its four facts.
        static byte[] Facts(params (int, Kind, byte[])[] more) =>
            Body(new[] { Version(), Schema(Root(2), Ask, Answer), Rows(), Groups() }.Concat(more).ToArray());

        static byte[] Wrap(byte[] footer, byte[] rows = null) =>
            Join(Mark, rows ?? None, footer, BitConverter.GetBytes(footer.Length), Mark);

        static byte[] Rooted(byte[] root, params byte[][] elements) =>
            Wrap(Body(Version(), Schema(elements.Prepend(root).ToArray()), Rows(), Groups()));

        static byte[] Tree(int children, params byte[][] elements) => Rooted(Root(children), elements);
        static byte[] Table(params byte[][] columns) => Tree(columns.Length, columns);

        // The bytes come after the four facts and hold the last stop byte too.
        static byte[] Later(string hex) => Wrap(Join(Facts()[..^1], Hex(hex)));

        // A file in memory that notes what is asked of it. The zeros between its two parts take no memory.
        sealed class Source : Stream {
            readonly byte[] head, tail;
            readonly long gap;
            readonly int most;
            long at;
            public readonly List<(long Start, int Count)> Asked = new();
            public Action<int> AfterRead;
            public int EndAt = int.MaxValue;
            public long Given;
            public bool Closed, Forward;

            public Source(byte[] head, long gap = 0, byte[] tail = null, int most = int.MaxValue) {
                this.head = head;
                this.gap = gap;
                this.tail = tail ?? None;
                this.most = most;
            }

            public override int Read(byte[] buffer, int index, int count) {
                if (Closed) throw new ObjectDisposedException(nameof(Source));
                Asked.Add((at, count));
                int length = Asked.Count >= EndAt ? 0 : (int)Math.Min(Math.Min(count, most), Length - at);
                var part = buffer.AsSpan(index, length);
                part.Clear();
                Copy(head, 0, part);
                Copy(tail, head.Length + gap, part);
                at += length;
                Given += length;
                AfterRead?.Invoke(Asked.Count);
                return length;
            }

            void Copy(byte[] from, long start, Span<byte> part) {
                long first = Math.Max(at, start), last = Math.Min(at + part.Length, start + from.Length);
                if (first < last) from.AsSpan((int)(first - start), (int)(last - first)).CopyTo(part.Slice((int)(first - at)));
            }

            protected override void Dispose(bool disposing) {
                Closed = true;
                base.Dispose(disposing);
            }

            public override bool CanRead => !Closed;
            public override bool CanSeek => !Closed && !Forward;
            public override bool CanWrite => false;
            public override long Length => Forward ? throw new NotSupportedException() : head.Length + gap + tail.Length;
            public override long Position { get => at; set => at = value; }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        static async Task<(bool? Fits, Exception Error)> Check(Source input, string ask = "Count", string answer = "count",
                                                               CancellationToken cancel = default) {
            bool? fits = null;
            var error = await Record.ExceptionAsync(async () => {
                fits = await DatasetFile.HasTextPairAsync(input, cancel, ask, answer);
            });
            Assert.True(input.Closed, "The reader must close its stream.");
            return (fits, error);
        }

        // A refusal has one plain text and nothing of the file or of the first error.
        static bool IsRefusal((bool? Fits, Exception Error) result) =>
            result.Fits == null && result.Error != null && result.Error.GetType() == typeof(IOException) &&
            result.Error.InnerException == null && result.Error.Message == "The file could not be read.";

        static async Task Expect(bool want, string why, params byte[][] files) {
            for (int i = 0; i < files.Length; i++) {
                var (fits, error) = await Check(new Source(files[i]));
                Assert.True(error == null && fits == want, $"{why} Case {i}.");
            }
        }

        static async Task Refuse(string why, params byte[][] files) {
            for (int i = 0; i < files.Length; i++)
                Assert.True(IsRefusal(await Check(new Source(files[i]))), $"{why} Case {i}.");
        }

        // Checks every file and names all that gave an answer.
        static async Task RefuseEach(string why, IEnumerable<byte[]> files, string ask = "Count", string answer = "count") {
            var answered = new List<int>();
            int count = 0;
            foreach (byte[] file in files) {
                if (!IsRefusal(await Check(new Source(file), ask, answer))) answered.Add(count);
                count++;
            }
            Assert.True(answered.Count == 0, $"{why} Cases {string.Join(", ", answered)} of {count}.");
        }

        static async Task Choose(bool want, string why, byte[] file, string ask, string answer) {
            var (fits, error) = await Check(new Source(file), ask, answer);
            Assert.True(error == null && fits == want, why);
        }

        [Fact]
        public async Task KnownFile_HasThePairInBothOrdersAndNoOther() {
            // The checks of Forge.ps1 write the same 70 bytes: no row, and the text columns Count and count.
            byte[] file = Hex("50415231 1502 193C 3500 1806736368656D61 1504 00"
                + "150C 2502 1805436F756E74 2500 4C1C000000 150C 2502 1805636F756E74 2500 4C1C000000"
                + "1600 190C 00 3A000000 50415231");
            Assert.True(Convert.ToHexString(SHA256.HashData(file)) ==
                "29A6F4AA8EEB356BAD478AAA3F71C89EA2A026EF7836C077BE4BF52BC860DD8F", "The known file changed.");
            Assert.True(file.SequenceEqual(Table(Ask, Answer)), "The writer of these tests differs from the known file.");
            await Choose(true, "The pair was not found.", file, "Count", "count");
            await Choose(true, "The order of the choice must not matter.", file, "count", "Count");
            await Choose(false, "An absent answer was accepted.", file, "Count", "total");
            await Choose(false, "An absent question was accepted.", file, "total", "count");
            await Choose(false, "Another case was accepted.", file, "COUNT", "count");
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(null, true)]
        [InlineData(0, true)]
        public async Task OldNewOrBothNotes_MeanText(int? converted, bool modern) {
            byte[] logical = modern ? StringNote : null;
            foreach (int repeat in new[] { 0, 1 }) {
                await Expect(true, "A required or an optional text column was not accepted.",
                    Table(Element("Count", 6, repeat, null, converted, logical), Element("count", 6, 1 - repeat, null, converted, logical)));
            }
        }

        [Fact]
        public async Task OtherNotes_AreNotText() {
            // Old notes: 1 MAP, 4 ENUM, 19 JSON, 20 BSON. New notes: 4 ENUM, 11 UNKNOWN, 12 JSON, 13 BSON. 16 and 99 are newer.
            var notes = new (int? Converted, byte[] Logical)[] {
                (null, null), (1, null), (4, null), (19, null), (20, null), (99, null), (-1, null),
                (null, Note(4)), (null, Note(11)), (null, Note(12)), (null, Note(13)), (null, Note(16)), (null, Note(99)),
                (0, Note(4)), (0, Note(12)), (4, StringNote), (19, StringNote), (-1, StringNote)
            };
            for (int i = 0; i < notes.Length; i++) {
                byte[] other = Element("count", converted: notes[i].Converted, logical: notes[i].Logical);
                await Choose(false, $"Note {i} was taken for text.", Table(Ask, other), "Count", "count");
                await Choose(false, $"Note {i} was taken for text in the first column.", Table(other, Ask), "count", "Count");
                await Choose(true, $"Note {i} on another column changed the answer.", Table(other, Ask, Column("COUNT")), "Count", "COUNT");
            }
        }

        // Clear notes of other kinds: ENUM, JSON, a decimal, a time and a number with their facts, and one newer than the format.
        static readonly byte[][] ClearNotes = {
            Note(4), Note(12),
            Body((5, Kind.Struct, Body((1, Kind.Int, Signed(2)), (2, Kind.Int, Signed(38))))),
            Body((8, Kind.Struct, Body((1, Kind.True, None), (2, Kind.Struct, Note(2))))),
            Body((10, Kind.Struct, Body((1, Kind.Byte, Hex("20")), (2, Kind.True, None)))),
            Body((99, Kind.Struct, Body((1, Kind.Binary, Text("later")))))
        };

        // Unclear notes: no member, two members, one member twice, a STRING with content, and members that are no struct.
        static readonly byte[][] UnclearNotes = {
            Body(),
            Body((1, Kind.Struct, Body()), (12, Kind.Struct, Body())),
            Body((12, Kind.Struct, Body()), (1, Kind.Struct, Body())),
            Body((1, Kind.Struct, Body()), (1, Kind.Struct, Body())),
            Body((1, Kind.Struct, Body((1, Kind.True, None)))),
            Body((1, Kind.True, None)),
            Body((1, Kind.Int, Signed(0))),
            Body((12, Kind.Binary, Text("x")))
        };

        [Fact]
        public async Task UnclearNote_IsRefusedInAnyColumn() {
            // A clear note of another kind is a no on a chosen column and changes nothing on another one.
            foreach (byte[] note in ClearNotes) {
                byte[] clear = Element("count", logical: note);
                await Choose(false, "A clear note of another kind was not a clear no.", Table(Ask, clear), "Count", "count");
                await Choose(true, "A clear note on another column changed the answer.", Table(clear, Ask, Column("COUNT")), "Count", "COUNT");
            }
            byte[][] others = UnclearNotes.Select(note => Element("count", converted: 0, logical: note)).ToArray();
            for (int i = 0; i < others.Length; i++)
                await Refuse($"Union {i} gave an answer.", Table(Ask, others[i]));
            // The same columns beside the pair Count and COUNT, and in a file without COUNT.
            await RefuseEach("An unclear note on another column gave an answer.",
                others.Select(other => Table(other, Ask, Column("COUNT"))).Concat(others.Select(other => Table(Ask, other))), "Count", "COUNT");
        }

        // The pair beside a number and a group. That group holds a group with the columns text and count. The root is place 0,
        // and these five follow. The element at this place gets this name or this note.
        static byte[] Elsewhere(int place, byte[] name, byte[] note = null) {
            byte[] Item(int at, string usual, int? type, int? children = null) => With(
                Element(null, type, 1, children, logical: at == place ? note : null),
                4, Kind.Binary, at == place && name != null ? Sized(name) : Text(usual));
            return Rooted(Item(0, "schema", null, 4), Ask, Answer, Item(1, "number", 1), Item(2, "more", null, 1),
                Item(3, "inner", null, 2), Item(4, "text", 6), Item(5, "count", 6));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public async Task EveryElement_HasAClearNoteOrNone(int place) {
            await Expect(true, "A clear note changed the answer.",
                ClearNotes.Prepend(StringNote).Prepend(null).Select(note => Elsewhere(place, null, note)).ToArray());
            await RefuseEach("An unclear note gave an answer.", UnclearNotes.Select(note => Elsewhere(place, null, note)));
        }

        [Fact]
        public async Task OtherShapes_AreNotTextColumns() {
            byte[] text = Column("text");
            await Expect(false, "Another shape was taken for the pair.",
                Table(Ask, Element("count", 1)),
                Table(Ask, Element("count", 1, converted: 0, logical: StringNote)),
                Table(Ask, Element("count", 7, converted: 0, logical: StringNote, length: 16)),
                Table(Ask, Element("count", repeat: 2, converted: 0, logical: StringNote)),
                Table(Ask, Group("count", 0)),
                Tree(2, Ask, Group("count", 1), text),
                Tree(2, Ask, Element("count", null, 1, 1, 3, Note(3)), Element("list", null, 2, 1), text),
                Tree(2, Ask, Group("more", 1), Answer),
                Tree(2, Group("more", 2), Ask, Answer, text),
                Table(text),
                Tree(0));
        }

        [Fact]
        public async Task Names_AreComparedAsTheyAre() {
            string accent = "caf" + (char)0xE9, split = "cafe" + (char)0x301, face = char.ConvertFromUtf32(0x1F600) + " b";
            string zero = "a" + (char)0 + "b", sign = (char)0xFEFF + "count";
            byte[] file = Tree(8, Column(accent), Column(face), Column(zero), Column(" count"), Column(sign), Column("a.b"), Column(""),
                Group("a", 1), Column("c"));
            await Choose(true, "Exact names were not found.", file, accent, face);
            await Choose(true, "A name with a zero or a blank was not found.", file, zero, " count");
            await Choose(true, "A name with a sign or a dot was not found.", file, sign, "a.b");
            string[] others = {
                split, "CAF" + (char)0xC9, accent + " ", face + " ", "a", "a b", "count", "A.B", "a.c", "c", ((char)0xD83D).ToString()
            };
            for (int i = 0; i < others.Length; i++)
                await Choose(false, $"Name {i} was taken for another one.", file, accent, others[i]);
        }

        // The pair beside every valid shape. The column of type 7 gets this length.
        static byte[] Wide(int? length) {
            // A column with every field of the format, a later field and the largest id.
            byte[] full = Body((1, Kind.Int, Signed(6)), (2, Kind.Int, Signed(0)), (3, Kind.Int, Signed(0)), (4, Kind.Binary, Text("count")),
                (5, Kind.Int, Signed(0)), (6, Kind.Int, Signed(0)), (7, Kind.Int, Signed(0)), (8, Kind.Int, Signed(0)), (9, Kind.Int, Signed(-1)),
                (10, Kind.Struct, StringNote), (11, Kind.Map, Hex("00")), (32767, Kind.Binary, Text("later")));
            return Tree(15,
                Element("flag", 0), Element("small", 1, 0), Element("big", 2), Element("time", 3), Element("part", 4), Element("whole", 5),
                Element("raw"), Element("fixed", 7, length: length),
                Element("tags", null, 1, 1, 3, Note(3)), Element("list", null, 2, 1), Column("element"),
                Ask,
                Element("facts", null, 1, 1, 1, Note(2)), Element("key_value", null, 2, 2),
                Element("key", 6, 0, null, 0, StringNote), Column("value"),
                Group("more", 3), Answer, Group("Count", 1), Answer, Element("Count", 1),
                Element("many", 1, 2), Group("nothing", 0),
                full);
        }

        [Fact]
        public async Task UnrelatedColumns_MayHaveAnyValidShape() {
            await Expect(true, "Another column changed the answer.", Wide(16));
        }

        [Fact]
        public async Task KnownNumbersOfAColumn_DoNotChangeTheAnswer() {
            // A price of 38 digits has a length, a scale, a precision, an id and both notes. An id can be 0 or below 0.
            byte[] price = Body((1, Kind.Int, Signed(7)), (2, Kind.Int, Signed(16)), (3, Kind.Int, Signed(1)), (4, Kind.Binary, Text("price")),
                (6, Kind.Int, Signed(5)), (7, Kind.Int, Signed(2)), (8, Kind.Int, Signed(38)), (9, Kind.Int, Signed(0)),
                (10, Kind.Struct, Body((5, Kind.Struct, Body((1, Kind.Int, Signed(2)), (2, Kind.Int, Signed(38)))))));
            byte[] ask = With(Ask, 9, Kind.Int, Signed(0)), answer = With(Answer, 9, Kind.Int, Signed(-1));
            await Expect(true, "A known number changed the answer.",
                Table(ask, price, answer), Table(Ask, price, answer), Tree(3, ask, answer, Group("more", 1), price));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task FixedLength_MustBeAboveZero(int? length) {
            // Field 2 gives the size of each value of type 7. Such a column is no text, but without its size it is no column.
            byte[][] Beside(int? size) => new[] {
                Wide(size), Table(Ask, Answer, Element("x", 7, length: size)), Tree(3, Ask, Answer, Group("more", 1), Element("x", 7, length: size))
            };
            byte[] Chosen(int? size) => Table(Ask, Element("count", 7, converted: 0, logical: StringNote, length: size));
            foreach (int size in new[] { 1, 16, int.MaxValue }) {
                await Expect(true, $"A fixed length of {size} was refused.", Beside(size));
                await Expect(false, $"A chosen column with a fixed length of {size} was not a clear no.", Chosen(size));
            }
            await RefuseEach("A column of type 7 without a length above zero gave an answer.", Beside(length).Append(Chosen(length)));
        }

        [Theory]
        [InlineData(2)]
        [InlineData(7)]
        [InlineData(8)]
        [InlineData(9)]
        public async Task KnownNumbersOfAnElement_HaveTheirType(int id) {
            // 2 is the length, 7 the scale, 8 the precision and 9 the id: numbers of 32 bits. The root, both chosen columns,
            // a group and the column in it get the field in turn.
            IEnumerable<byte[]> Placed(Kind kind, byte[] value) => Enumerable.Range(0, 5).Select(place => {
                var elements = new[] { Root(3), Ask, Answer, Group("more", 1), Column("text") };
                elements[place] = With(elements[place], id, kind, value);
                return Rooted(elements[0], elements[1..]);
            });
            int[] numbers = id == 9 ? new[] { 0, 1, int.MaxValue, -1, int.MinValue } : new[] { 0, 1, int.MaxValue };
            await Expect(true, $"Field {id} was refused in its type.", numbers.SelectMany(number => Placed(Kind.Int, Signed(number))).ToArray());
            await Refuse($"Field {id} can come twice or have more than 32 bits.",
                Table(With(With(Ask, id, Kind.Int, Signed(1)), id, Kind.Int, Signed(1)), Answer),
                Table(With(Ask, id, Kind.Int, Hex("8080808010")), Answer));
            await RefuseEach($"Field {id} gave an answer in another type.", KindsBut(Kind.Int).SelectMany(kind => Placed(kind, Sound(kind))));
        }

        [Fact]
        public async Task ChosenNames_MustBeUniqueAtTheTop() {
            byte[] text = Column("text");
            await Refuse("A chosen name that comes twice gave an answer.",
                Table(Ask, Answer, Answer), Table(Ask, Answer, Ask), Table(Ask, Answer, Element("count", 1)),
                Tree(3, Ask, Answer, Group("Count", 1), text));
            await Expect(true, "Another name that comes twice changed the answer.", Table(text, Ask, text, Answer));
        }

        [Fact]
        public async Task Root_IsAGroupWithItsNumberOfChildren() {
            await Expect(true, "A known form of the root was refused.",
                Rooted(Root(2), Ask, Answer),
                Rooted(Element("", null, null, 2), Ask, Answer),
                Rooted(Element("m", null, 1, 2), Ask, Answer),
                Rooted(Element("m", null, 2, 2, 3, Note(3)), Ask, Answer));
            await Refuse("A broken root was accepted.",
                Rooted(Element("schema", 6, 0, 2), Ask, Answer),
                Rooted(Element("schema", null, 0), Ask, Answer),
                Rooted(Element("schema", 6, 0), Ask, Answer),
                Rooted(Element(null, null, 0, 2), Ask, Answer),
                Rooted(Element("schema", null, 3, 2), Ask, Answer),
                Tree(-1, Ask, Answer), Tree(1, Ask, Answer), Tree(3, Ask, Answer),
                Wrap(Body(Version(), Schema(), Rows(), Groups())));
        }

        [Fact]
        public async Task BrokenTree_IsRefusedInAnyColumn() {
            byte[] text = Column("text");
            await Refuse("A broken tree was accepted.",
                Tree(3, Ask, Answer, Group("x", 1)),
                Tree(3, Ask, Answer, Group("x", 2), text),
                Tree(3, Ask, Answer, Group("x", 1), text, text),
                Tree(3, Ask, Answer, Group("x", -1)),
                Tree(3, Ask, Answer, Element("x", 1, 1, 1), text),
                Table(Ask, Answer, Element("x", null)),
                Table(Ask, Answer, Element("x", 8)),
                Table(Ask, Answer, Element("x", -1)),
                Table(Ask, Answer, Element("x", 6, null)),
                Table(Ask, Answer, Element("x", 6, 3)),
                Table(Ask, Answer, Element("x", 6, -1)),
                Table(Ask, Answer, Element(null, 1)),
                Table(Ask, Answer, Body()));
        }

        [Fact]
        public async Task FourFacts_ComeOnceInTheirType() {
            var facts = new[] { Version(2), Schema(Root(2), Ask, Answer), Rows(), Groups() };
            await Expect(true, "Four facts in any order were refused.",
                Wrap(Body(facts)), Wrap(Body(Enumerable.Reverse(facts).ToArray())));
            for (int i = 0; i < facts.Length; i++) {
                var (id, kind, value) = facts[i];
                await Refuse($"Fact {id} can be absent.", Wrap(Body(facts.Where(fact => fact.Item1 != id).ToArray())));
                await Refuse($"Fact {id} can come twice.", Wrap(Body(facts.Append(facts[i]).ToArray())));
                foreach (var other in Enum.GetValues<Kind>()) {
                    if (other == Kind.Stop || other == kind) continue;
                    var changed = facts.ToArray();
                    changed[i] = (id, other, value);
                    await Refuse($"Fact {id} can have another type.", Wrap(Body(changed)));
                }
            }
        }

        [Fact]
        public async Task FieldsOfAColumn_ComeOnceInTheirType() {
            var fields = new (int, Kind, byte[])[] {
                (1, Kind.Int, Signed(6)), (3, Kind.Int, Signed(1)), (4, Kind.Binary, Text("x")), (5, Kind.Int, Signed(0)),
                (6, Kind.Int, Signed(0)), (10, Kind.Struct, StringNote)
            };
            await Expect(true, "The fields of a column in any order were refused.",
                Table(Ask, Answer, Body(fields)), Table(Ask, Answer, Body(Enumerable.Reverse(fields).ToArray())));
            for (int i = 0; i < fields.Length; i++) {
                var changed = fields.ToArray();
                changed[i] = (fields[i].Item1, Kind.Long, Signed(1));
                await Refuse($"Field {i} can come twice or have another type.",
                    Table(Ask, Answer, Body(fields.Append(fields[i]).ToArray())), Table(Ask, Answer, Body(changed)));
            }
        }

        [Fact]
        public async Task Numbers_StayInTheRangeOfTheirType() {
            byte[] Versioned(string hex) => Wrap(Body((1, Kind.Int, Hex(hex)), Schema(Root(2), Ask, Answer), Rows(), Groups()));
            byte[] Counted(string hex) => Wrap(Body(Version(), Schema(Root(2), Ask, Answer), (3, Kind.Long, Hex(hex)), Groups()));
            // Versions 1 and 2, also with bytes that add nothing. Then 0, -1, 3, a sixth byte and a bit above 32.
            await Expect(true, "A known version was refused.", new[] { "02", "04", "8200", "8280808000" }.Select(Versioned).ToArray());
            await Refuse("A bad version was accepted.",
                new[] { "00", "01", "06", "828080808000", "8280808010" }.Select(Versioned).ToArray());
            // The largest number of rows fits. Then -1, the lowest number, a bit above 64 and an eleventh byte.
            await Expect(true, "A number of rows was refused.",
                new[] { "00", "D804", "8000", "FEFFFFFFFFFFFFFFFF01" }.Select(Counted).ToArray());
            await Refuse("A bad number of rows was accepted.",
                new[] { "01", "FFFFFFFFFFFFFFFFFF01", "FEFFFFFFFFFFFFFFFF02", "8080808080808080808000" }.Select(Counted).ToArray());
        }

        [Fact]
        public async Task LaterFields_NeedACompleteFrame() {
            // Text, lists and maps that end in time, an id of 32767, and a yes and a no.
            await Expect(true, "A complete later field was refused.", new[] {
                "00", "28 03 010203 00", "69 F3 05 0101010101 00", "19 00 00", "6B 00 00", "6B 02 81 0161 01 0162 02 00",
                "05 FE FF 03 00 00", "61 00", "62 00"
            }.Select(Later).ToArray());
            // No stop byte, text above the rest, and lists and maps above the rest.
            await Refuse("A size above the rest was accepted.", new[] {
                "", "28 04 010203 00", "28 05 010203 00", "28 FFFFFFFF07 00", "28 FFFFFFFF0F 00", "28 8080808010 00",
                "19 F3 06 0101010101 00", "19 F3 FFFFFFFF0F 00", "19 E3 0101 00", "6B FFFFFFFF0F 00", "6B 02 81 0161 01 00",
                "67 00000000000000 00", "6D 00 00", "69 F3 06 0101010101 00", "69 F3 FFFFFFFF0F 00", "69 E3 0101 00"
            }.Select(Later).ToArray());
            // The ids 0, -1, -32768 and 32768, a bit above 16 and a fourth byte.
            await Refuse("A bad id was accepted.", new[] {
                "05 00 00 00", "05 01 00 00", "05 FF FF 03 00 00", "05 FE FF 03 00 15 00 00", "05 80 80 04 00 00", "05 80 80 80 00 00 00"
            }.Select(Later).ToArray());
            // The types 0, 14 and 15 as a field, in an empty list, as an item, in a map and inside a struct.
            await Refuse("An unknown type was accepted.", new[] {
                "60 00", "6E 00", "6F 00", "69 0E 00", "69 0F 00", "69 1E 00 00", "69 10 00 00", "6B 01 E3 00 00 00",
                "6B 01 30 00 00 00", "6B 01 03 00 00 00", "6C 1E 00 00"
            }.Select(Later).ToArray());
        }

        [Theory]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(7)]
        public async Task OptionalFacts_HaveTheirType(int id) {
            // 5 holds notes of the writer and 7 the order of the columns: lists of structs. 6 is the name of the writer: text.
            Kind known = id == 6 ? Kind.Binary : Kind.List;
            byte[] Noted(Kind kind, byte[] value) => Wrap(With(Facts(), id, kind, value));
            byte[] item = Body((1, Kind.Binary, Text("a")), (2, Kind.Binary, Text("b")));
            byte[][] values = id == 6
                ? new[] { Text(""), Text("writer 1.0") }
                : new[] { Hex("00"), Hex("0C"), Items(Kind.Struct, Body()), Items(Kind.Struct, Enumerable.Repeat(item, 20).ToArray()) };
            await Expect(true, $"Field {id} was refused in its type.", values.Select(value => Noted(known, value)).ToArray());
            if (id != 6) await Refuse($"A broken list in field {id} was accepted.",
                new[] { "1C", "2C 00", "1C 1E 00", "FC FFFFFFFF0F" }.Select(hex => Noted(known, Hex(hex))).ToArray());
            // The first case is a list of five bytes and the last one an empty list of bytes.
            var others = KindsBut(id == 6 ? Kind.Binary : Kind.Stop).Select(kind => Noted(kind, Sound(kind)))
                .Prepend(Later($"{id - 4}9 F3 05 0101010101 00")).Append(Noted(Kind.List, Items(Kind.Byte)));
            await RefuseEach($"Field {id} gave an answer in another type.", others);
        }

        [Theory]
        [InlineData(5)]
        [InlineData(6)]
        [InlineData(7)]
        public async Task OptionalFacts_ComeOnce(int id) {
            Kind kind = id == 6 ? Kind.Binary : Kind.List;
            byte[] value = id == 6 ? Text("writer") : Items(Kind.Struct, Body()), once = With(Facts(), id, kind, value);
            await Expect(true, $"Field {id} was refused.", Wrap(once));
            await Refuse($"Field {id} can come twice.", Wrap(With(once, id, kind, value)));
        }

        [Fact]
        public async Task KnownLists_HoldStructs() {
            byte[] Grouped(string hex) => Wrap(Body(Version(), Schema(Root(2), Ask, Answer), Rows(), (4, Kind.List, Hex(hex))));
            // Some writers give an empty list no type.
            await Expect(true, "A list of row groups was refused.", new[] { "0C", "00", "1C 00" }.Select(Grouped).ToArray());
            await Refuse("A broken list of row groups was accepted.",
                new[] { "05", "10 00", "15 00", "1C", "2C 00", "1C 1E 00" }.Select(Grouped).ToArray());
            await Refuse("A schema without elements was accepted.",
                Wrap(Body(Version(), (2, Kind.List, Hex("00")), Rows(), Groups())),
                Wrap(Body(Version(), (2, Kind.List, Items(Kind.Binary, Text("a"))), Rows(), Groups())));
        }

        [Fact]
        public async Task EveryKnownType_IsSteppedOver() {
            byte[] id = Enumerable.Range(1, 16).Select(n => (byte)n).ToArray(), half = BitConverter.GetBytes(0.5);
            // Each type as a field and as an item. A yes or a no takes a byte only as an item.
            var values = new (Kind Kind, byte[] Field, byte[] Item)[] {
                (Kind.True, None, Hex("01")), (Kind.False, None, Hex("02")), (Kind.Byte, Hex("FF"), Hex("FF")),
                (Kind.Short, Signed(-300), Signed(-300)), (Kind.Int, Signed(-70000), Signed(-70000)),
                (Kind.Long, Signed(-5000000000), Signed(-5000000000)), (Kind.Double, half, half),
                (Kind.Binary, Text("PAR1"), Text("PAR1")),
                (Kind.List, Items(Kind.True, Hex("01"), Hex("02")), Items(Kind.Struct, Body())),
                (Kind.Set, Items(Kind.Binary, Text("a"), Text("")), Items(Kind.Binary, Text("a"))),
                (Kind.Map, Hex("00"), Hex("00")),
                (Kind.Struct, Body((1, Kind.True, None), (9, Kind.Binary, Text("b"))), Body()),
                (Kind.Uuid, id, id)
            };
            foreach (var (kind, field, item) in values) {
                byte pair = (byte)((int)kind << 4 | (int)kind);
                await Expect(true, $"Type {(int)kind} was refused.", Wrap(Facts((10, kind, field), (11, Kind.List, Items(kind, item, item)),
                    (12, Kind.Set, Items(kind, item)), (13, Kind.Map, Join(new byte[] { 1, pair }, item, item)), (40, kind, field))));
            }
        }

        [Fact]
        public async Task EncryptedOrSignedFooter_IsRefused() {
            await Refuse("A footer that is encrypted or signed was accepted.",
                Wrap(Facts((8, Kind.Struct, Note(1)))), Wrap(Facts((9, Kind.Binary, Text("key")))));
        }

        [Theory]
        [InlineData(63, true)]
        [InlineData(64, false)]
        public async Task NestedGroups_HaveALimit(int groups, bool fits) {
            var elements = new List<byte[]> { Ask };
            for (int i = 0; i < groups; i++) elements.Add(Group("g", 1));
            elements.Add(Answer);
            elements.Add(Answer);
            byte[] file = Tree(3, elements.ToArray());
            if (fits) await Expect(true, "Nested groups below the limit were refused.", file);
            else await Refuse("Nested groups above the limit were accepted.", file);
        }

        [Theory]
        [InlineData(64, true)]
        [InlineData(65, false)]
        public async Task NestedValues_HaveALimit(int levels, bool fits) {
            byte[] list = Items(Kind.Byte), body = Body();
            for (int i = 1; i < levels; i++) {
                list = Items(Kind.List, list);
                body = Body((1, Kind.Struct, body));
            }
            byte[][] files = { Wrap(Facts((10, Kind.List, list))), Wrap(Facts((10, Kind.Struct, body))) };
            if (fits) await Expect(true, "Nested values below the limit were refused.", files);
            else await Refuse("Nested values above the limit were accepted.", files);
        }

        // Not UTF-8: a wrong byte, a lone second byte, a form that is too long, half of a pair, a cut character and one above the last.
        static readonly string[] BadNames = { "FF", "80", "C080", "EDA080", "E282", "F4908080" };

        [Fact]
        public async Task ColumnNames_AreUtf8WithALimit() {
            byte[] Named(string hex) => Body((1, Kind.Int, Signed(1)), (3, Kind.Int, Signed(1)), (4, Kind.Binary, Sized(Hex(hex))));
            string name = new string('x', 65536);
            await Expect(true, "A name of 64 KiB was refused.", Table(Ask, Answer, Column(name)));
            await Refuse("A name above 64 KiB was accepted.", Table(Ask, Answer, Column(name + "x")));
            foreach (string bad in BadNames)
                await Refuse("A name that is not UTF-8 was accepted.", Table(Ask, Answer, Named(bad)));
            // The same names inside a group, beside the pair and in a file without its second column.
            byte[] Inside(string hex) => Tree(3, Ask, Answer, Group("more", 1), Named(hex));
            await Expect(true, "A name in UTF-8 inside a group was refused.", Inside("C3A9"), Inside("F09F9880"));
            await RefuseEach("A name inside a group that is not UTF-8 was accepted.",
                BadNames.Select(Inside).Concat(BadNames.Select(bad => Tree(2, Ask, Group("more", 1), Named(bad)))));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public async Task EveryElement_HasANameInUtf8(int place) {
            // Roots of common writers, an empty name, an accent, a character of four bytes, a zero and 64 KiB.
            string[] names = {
                "root", "spark_schema", "", "caf" + (char)0xE9, char.ConvertFromUtf32(0x1F600), "a" + (char)0 + "b", new string('x', 65536)
            };
            await Expect(true, "A name in UTF-8 was refused.", names.Select(name => Elsewhere(place, Encoding.UTF8.GetBytes(name))).ToArray());
            await Refuse("A name above 64 KiB was accepted.", Elsewhere(place, new byte[65537]));
            await RefuseEach("A name that is not UTF-8 gave an answer.", BadNames.Select(hex => Elsewhere(place, Hex(hex))));
        }

        // The facts of one column in one row group, as common writers give them.
        static byte[] Chunk(string name, int type, long start, byte[] low, byte[] high) {
            byte[] range = Body((3, Kind.Long, Signed(1)), (5, Kind.Binary, high), (6, Kind.Binary, low),
                (7, Kind.True, None), (8, Kind.False, None));
            byte[] pages = Items(Kind.Struct,
                Body((1, Kind.Int, Signed(2)), (2, Kind.Int, Signed(0)), (3, Kind.Int, Signed(1))),
                Body((1, Kind.Int, Signed(0)), (2, Kind.Int, Signed(8)), (3, Kind.Int, Signed(4))));
            byte[] facts = Body((1, Kind.Int, Signed(type)), (2, Kind.List, Items(Kind.Int, Signed(0), Signed(3), Signed(8))),
                (3, Kind.List, Items(Kind.Binary, Text(name))), (4, Kind.Int, Signed(1)), (5, Kind.Long, Signed(1200)),
                (6, Kind.Long, Signed(90210)), (7, Kind.Long, Signed(40960)), (9, Kind.Long, Signed(start + 512)),
                (11, Kind.Long, Signed(start)), (12, Kind.Struct, range), (13, Kind.List, pages));
            return Body((2, Kind.Long, Signed(0)), (3, Kind.Struct, facts), (4, Kind.Long, Signed(start + 70000)), (5, Kind.Int, Signed(40)));
        }

        static byte[] Part(long start) => Body(
            (1, Kind.List, Items(Kind.Struct,
                Chunk("id", 2, start, Sized(BitConverter.GetBytes(0L)), Sized(BitConverter.GetBytes(1199L))),
                Chunk("Count", 6, start + 41000, Text("Can"), Text("Why")),
                Chunk("count", 6, start + 82000, Text(" "), Text("Yes")))),
            (2, Kind.Long, Signed(270630)), (3, Kind.Long, Signed(1200)),
            (4, Kind.List, Items(Kind.Struct, Body((1, Kind.Int, Signed(0)), (2, Kind.True, None), (3, Kind.False, None)))),
            (5, Kind.Long, Signed(start)), (6, Kind.Long, Signed(122880)), (7, Kind.Short, Signed(0)));

        // Two row groups, a note of the writer, its name and the order of the columns.
        static byte[] RealFooter() => Body(Version(2), Schema(Root(3), Element("id", 2), Ask, Answer), Rows(2400), Groups(Part(4), Part(130000)),
            (5, Kind.List, Items(Kind.Struct, Body((1, Kind.Binary, Text("ARROW:schema")), (2, Kind.Binary, Text(new string('x', 300)))))),
            (6, Kind.Binary, Text("parquet-cpp-arrow version 19.0.0")), (7, Kind.List, Items(Kind.Struct, Note(1), Note(1), Note(1))));

        [Theory]
        [InlineData(int.MaxValue)]
        [InlineData(7)]
        [InlineData(1)]
        public async Task RealFile_IsReadOnceWithoutItsRows(int most) {
            byte[] footer = RealFooter();
            var input = new Source(Wrap(footer, Enumerable.Repeat((byte)0xEE, 9000).ToArray()), most: most) { Position = 3 };
            long end = input.Length;
            var (fits, error) = await Check(input);
            Assert.True(error == null && fits == true, "The pair of a file with rows was not found.");
            // Each part is asked for to its end. After a short read the rest is asked for.
            var want = new List<(long, int)>();
            foreach (var (start, count) in new[] { (0L, 4), (end - 8, 8), (end - 8 - footer.Length, footer.Length) })
                for (int done = 0; done < count; done += Math.Min(most, count - done)) want.Add((start + done, count - done));
            Assert.True(input.Asked.SequenceEqual(want) && input.Given == footer.Length + 12L,
                "Other bytes than the marks and the footer were asked for.");
        }

        [Fact]
        public async Task FileAboveFourGigabytes_IsReadAtItsEnd() {
            byte[] footer = RealFooter();
            var input = new Source(Mark, 5000000000, Wrap(footer)[4..]);
            var (fits, error) = await Check(input);
            Assert.True(error == null && fits == true && input.Given == footer.Length + 12L, "The footer of a large file was not found.");
        }

        [Fact]
        public async Task EveryCutAndEveryExtraByte_IsRefused() {
            byte[] footer = RealFooter(), file = Table(Ask, Answer);
            await Expect(true, "The whole footer was refused.", Wrap(footer));
            for (int size = 0; size < footer.Length; size++) await Refuse($"A footer cut at {size} was accepted.", Wrap(footer[..size]));
            for (int size = 0; size < file.Length; size++) await Refuse($"A file cut at {size} was accepted.", file[..size]);
            await Refuse("A byte after the footer was accepted.",
                new byte[] { 0, 1, 0x15, 255 }.Select(more => Wrap(footer.Append(more).ToArray())).ToArray());
        }

        static byte[] Changed(byte[] file, int place, params byte[] bytes) {
            byte[] changed = file.ToArray();
            bytes.CopyTo(changed, place);
            return changed;
        }

        [Fact]
        public async Task MarksAndSize_MustFitTheFile() {
            byte[] file = Table(Ask, Answer);
            int end = file.Length, size = end - 12;
            await Refuse("A file without its marks was accepted.",
                Changed(file, 0, (byte)'p'), Changed(file, 3, (byte)'E'), Changed(file, end - 4, (byte)'p'), Changed(file, end - 1, (byte)'E'),
                Join(Mark, Mark));
            await Refuse("A wrong size of the footer was accepted.",
                Changed(file, end - 8, 0), Changed(file, end - 8, (byte)(size - 1)), Changed(file, end - 8, (byte)(size + 1)),
                Changed(file, end - 8, 255, 255, 255, 255), Changed(file, end - 5, 128),
                Join(Mark, new byte[4], Mark), Join(Mark, new byte[] { 1, 0, 0, 0 }, Mark), Wrap(new byte[1]));
        }

        [Fact]
        public async Task OneChangedByte_GivesAYesOnlyWhereTheFormatAllowsIt() {
            // In the known file these are the repetition and the name of the root, the repetition and the place of the new
            // note of each column, the number of rows, and the type of the empty list of row groups.
            var free = new HashSet<int> { 9, 12, 13, 14, 15, 16, 17, 24, 34, 42, 52, 58, 60 };
            byte[] file = Table(Ask, Answer);
            for (int place = 0; place < file.Length; place++) {
                foreach (int change in new[] { 1, 2, 4, 8, 16, 32, 64, 128, file[place], file[place] ^ 255 }) {
                    if (change == 0) continue;
                    var result = await Check(new Source(Changed(file, place, (byte)(file[place] ^ change))));
                    Assert.True(IsRefusal(result) || result.Error == null && (result.Fits == false || free.Contains(place)),
                        $"A change of byte {place} by {change} had a wrong result.");
                }
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public async Task FooterAboveTheLimit_IsRefusedUnread(int more) {
            // A long name of the writer fills the footer with zeros. The last zero is the stop byte.
            const int limit = 32 * 1024 * 1024;
            byte[] open = Facts()[..^1];
            int size = limit + more, text = size - open.Length - 6;
            var input = new Source(Join(Mark, open, new byte[] { 0x28 }, Unsigned((ulong)text)), text + 1L, Join(BitConverter.GetBytes(size), Mark));
            var result = await Check(input);
            if (more > 0) Assert.True(IsRefusal(result) && input.Asked.Count == 2 && input.Given == 12, "A footer above the limit was read.");
            else Assert.True(result.Error == null && result.Fits == true && input.Given == limit + 12L &&
                input.Asked.All(part => part.Count <= 65536), "A footer at the limit was refused, or was read in large blocks.");
        }

        [Theory]
        [InlineData(-1000, true)]
        [InlineData(0, false)]
        public async Task WorkAboveTheLimit_IsRefused(int more, bool fits) {
            // One later field holds a list of zeros, and each is one step. The last zero is the stop byte.
            int count = 16 * 1024 * 1024 + more;
            byte[] start = Join(Mark, Facts()[..^1], new byte[] { 0x69, 0xF3 }, Unsigned((ulong)count));
            var input = new Source(start, count + 1L, Join(BitConverter.GetBytes(start.Length - 4 + count + 1), Mark));
            var result = await Check(input);
            Assert.True(fits ? result.Error == null && result.Fits == true : IsRefusal(result), "The limit of the work is not where it should be.");
        }

        [Theory]
        [InlineData(null, "count")]
        [InlineData("Count", null)]
        [InlineData("", "count")]
        [InlineData("Count", "")]
        [InlineData("Count", "Count")]
        public async Task BadChoice_ClosesTheStreamUnread(string ask, string answer) {
            var input = new Source(Table(Ask, Answer));
            var (fits, error) = await Check(input, ask, answer);
            Assert.True(fits == null && error is ArgumentException && input.Asked.Count == 0, "A choice without two names was used.");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public async Task ReadFault_IsOnePlainError(int read) {
            byte[] file = Table(Ask, Answer);
            foreach (var fault in new Exception[] {
                new IOException("private-io"), new UnauthorizedAccessException("private-denied"), new InvalidDataException("private-stream")
            }) {
                var broken = new Source(file) { AfterRead = n => { if (n == read) throw fault; } };
                Assert.True(IsRefusal(await Check(broken)) && broken.Asked.Count == read, "A read fault gave another error or was not the end.");
            }
            var ended = new Source(file) { EndAt = read };
            Assert.True(IsRefusal(await Check(ended)) && ended.Asked.Count == read, "An early end of the file was accepted.");
        }

        [Fact]
        public async Task ForwardOnlyStream_IsRefusedUnread() {
            var input = new Source(Table(Ask, Answer)) { Forward = true };
            Assert.True(IsRefusal(await Check(input)) && input.Asked.Count == 0, "A stream that cannot seek was used.");
        }

        [Fact]
        public async Task CancelBeforeTheStart_ReadsNothing() {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var input = new Source(Table(Ask, Answer));
            var (fits, error) = await Check(input, cancel: stop.Token);
            Assert.True(fits == null && error is OperationCanceledException && input.Asked.Count == 0, "A cancelled check read the file.");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public async Task CancelInARead_WinsOverABrokenFile(int read) {
            // The first two reads take the marks. The footer needs two more and is wrong from its first byte.
            byte[] file = Wrap(Enumerable.Repeat((byte)255, 70000).ToArray());
            if (read == 1) file[0] = 0;
            if (read == 2) file[^1] = 0;
            Assert.True(IsRefusal(await Check(new Source(file))), "The broken file was accepted.");
            using var stop = new CancellationTokenSource();
            var input = new Source(file) { AfterRead = n => { if (n == read) stop.Cancel(); } };
            var (fits, error) = await Check(input, cancel: stop.Token);
            Assert.True(fits == null && error is OperationCanceledException && input.Asked.Count == read, "A cancel was lost or came late.");
        }

        [Fact]
        public async Task CancelDuringAHeldRead_KeepsTheStreamUntilTheReadEnds() {
            using var stop = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bound = TimeSpan.FromSeconds(5);
            var input = new Source(Table(Ask, Answer)) {
                AfterRead = _ => {
                    entered.TrySetResult(true);
                    if (!release.Wait(bound)) throw new IOException("The read was not released.");
                }
            };
            Task work = DatasetFile.HasTextPairAsync(input, stop.Token, "Count", "count");
            bool held;
            try {
                await entered.Task.WaitAsync(bound);
                stop.Cancel();
                held = !work.IsCompleted && !input.Closed && input.Asked.Count == 1;
            } finally { release.Set(); }
            var error = await Record.ExceptionAsync(() => work.WaitAsync(bound));
            Assert.True(held && error is OperationCanceledException && work.IsCanceled && input.Closed && input.Asked.Count == 1,
                "The stream was closed during a read, or a cancel was lost.");
        }
    }
}
