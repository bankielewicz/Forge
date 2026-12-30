// Exercise the stream reader with the trainer's JSON Lines cases. Never put rows in test output.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Native.Tests {
    public class DatasetFileTests {
        const string Head = "\ufeff{\"text\":\"first\"}\r\n\u001c\r";
        const string Depth = "Line 3 has more than 64 levels of objects and lists.";
        const string Integer = "Line 3 has a whole number with more than 4,300 digits.";
        const string Pair = "Line 3 has an incomplete Unicode escape pair. Replace it with the full character.";
        const string Syntax = "Invalid JSON on line 3.";
        const string ObjectOnly = "Expected a JSON object on line 3.";
        const string Blanks = "\t\v\f\u001c\u001d\u001e\u001f \u0085\u00a0\u1680\u2000\u200a\u2028\u2029\u202f\u205f\u3000";

        // Exactly the bytes of the two test-owned choices in the PowerShell catalog checks.
        const string Prefix = "\ufeff" + """{"Ticket":"b2-q7","ticket":"b2-a7","mix":"b2-t7"}""" + "\r\n\u001c\n"
            + """{"Ticket":" ","ticket":"b2-b7","mix":[{"role":"human","content":"b2-u7"},{"from":"gpt","value":"b2-r7"}]}""" + "\r";
        const string Suffix = "\n{\"ignored\":\"b2-tail7\"}\n";

        static readonly string[] Short = {
            """{"text":"\ud83d\ude00","unused":["\u0000"]}""",
            """{"text":"\\ud83d","unused":"\"}][{\\","copy":"ok"}""",
            """{"text":"first","\u0074ext":"last","Text":"other"}""",
            """{"text":"ok","unused":-42,"n":1.5e-3}""",
            """{"text":"\ud83d"}""",
            """{"text":"ok","unused":{"bad":["\ude00"]}}""",
            """{"text":"ok","unused":{"\ud83d":0}}""",
            """{"text":"ok","unused":["\ud83d"],"unused":1}""",
            """{"text":"ok","unused":"\ud83dX\ude00"}""",
            """{"text":"ok","unused":NaN}""",
            """{"text":"ok","unused":Infinity}""",
            """{"text":"ok","unused":-Infinity}""",
            """{"text":"ok",}""",
            """["text"]""",
            """{"text":"ok"} {"text":"more"}""",
            """{"text":"ok","unused":{"x":"\udc00","x":0}}"""
        };

        static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

        static string[] LongCases() {
            string digits = new string('7', 4301);
            string[] middle = {
                new string('[', 63) + "0" + new string(']', 63),
                new string('[', 64) + "0" + new string(']', 64),
                "-" + digits[..^1], "-" + digits, "\"" + digits + "\"", "-" + digits + ".0", "-" + digits + "e0"
            };
            return middle.Select(value => "{\"text\":\"ok\",\"unused\":" + value + ",\"unused\":0}").ToArray();
        }

        static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
        static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        // A forward-only source can split any character, fail at EOF or cancel during a read.
        sealed class Input : Stream {
            readonly byte[] data;
            readonly int chunk;
            int offset;
            public IOException Fault;
            public Action AfterRead;
            public bool Closed, ReadPastEnd;
            public int Reads;
            public int BytesRead => offset;

            public Input(byte[] data, int chunk = int.MaxValue) {
                this.data = data;
                this.chunk = chunk;
            }

            public override int Read(byte[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

            public override int Read(Span<byte> buffer) {
                if (Closed) throw new ObjectDisposedException(nameof(Input));
                Reads++;
                if (offset == data.Length && Fault != null) {
                    ReadPastEnd = true;
                    throw Fault;
                }
                int length = Math.Min(Math.Min(chunk, buffer.Length), data.Length - offset);
                data.AsSpan(offset, length).CopyTo(buffer);
                offset += length;
                AfterRead?.Invoke();
                return length;
            }

            protected override void Dispose(bool disposing) {
                Closed = true;
                base.Dispose(disposing);
            }

            public override bool CanRead => !Closed;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        static DatasetFile Read(Input input, int count, Action<int, JsonElement> visit = null) {
            DatasetFile result = null;
            var error = Record.Exception(() => { result = DatasetFile.Read(input, count, CancellationToken.None, visit); });
            Assert.True(input.Closed, "The reader must close its stream.");
            Assert.True(error == null, "The reader refused a valid input.");
            Assert.NotNull(result);
            return result;
        }

        static void CheckPrefix(DatasetFile result, int rows, string expected) {
            byte[] prefix = Bytes(expected);
            Assert.Equal(rows, result.Rows);
            Assert.Equal(prefix.LongLength, result.BytesChecked);
            Assert.True(Digest(prefix).Equals(result.Sha256, StringComparison.Ordinal), "Wrong raw prefix digest.");
        }

        static void Reject(byte[] data, int count, string reason, int chunk = int.MaxValue) {
            var input = new Input(data, chunk);
            var error = Record.Exception(() => { DatasetFile.Read(input, count, CancellationToken.None, null); });
            Assert.True(input.Closed, "The reader must close a refused input.");
            Assert.True(error is InvalidDataException && error.Message == reason && error.InnerException == null,
                "Expected only the safe reason and physical line. " + reason);
        }

        static void RejectThird(string line, string reason) => Reject(Bytes(Head + line), 2, reason);

        static void Fields(JsonElement value, params string[] names) {
            Assert.True(value.ValueKind == JsonValueKind.Object &&
                value.EnumerateObject().Select(p => p.Name).SequenceEqual(names, StringComparer.Ordinal),
                "Unexpected field order, spelling or multiplicity.");
        }

        // Clone only these two objects beyond the lifetime of the visit.
        static JsonElement Third(string line) {
            var seen = new List<(int Line, JsonElement Row)>();
            var result = Read(new Input(Bytes(Head + line)), 2, (number, row) => seen.Add((number, row.Clone())));
            CheckPrefix(result, 2, Head + line);
            Assert.Equal(new[] { 1, 3 }, seen.Select(item => item.Line));
            Fields(seen[0].Row, "text");
            Assert.True(seen[0].Row.GetProperty("text").GetString() == "first", "First object changed.");
            return seen[1].Row;
        }

        [Fact]
        public void SharedLines_HaveTheTrainerCountsLengthsAndDigests() {
            var longCases = LongCases();
            byte[] literal = Bytes(string.Join("\n", Short) + "\n");
            byte[] generated = Bytes(string.Join("\n", longCases) + "\n");
            Assert.Equal((16, 554), (Short.Length, literal.Length));
            Assert.Equal((7, 22015), (longCases.Length, generated.Length));
            Assert.Equal("caf76633e38f61e2b0f3a3dbbe6037920fdcee59969e467e114c08792453debf", Digest(literal));
            Assert.Equal("fb8050d2a4d398943c850e05b875c7545eeab4240301a45a25eb305ec139d2ed", Digest(generated));
        }

        [Fact]
        public void LiteralObjects_DecodeValuesAndKeepTheFirstPositionOfTheLastValue() {
            var first = Third(Short[0]);
            Fields(first, "text", "unused");
            var unused = first.GetProperty("unused");
            Assert.True(first.GetProperty("text").GetString() == "\U0001f600" &&
                unused.GetArrayLength() == 1 && unused[0].GetString() == "\0", "Unicode values changed.");

            var second = Third(Short[1]);
            Fields(second, "text", "unused", "copy");
            Assert.True(second.GetProperty("text").GetString() == @"\ud83d" &&
                second.GetProperty("unused").GetString() == "\"}][{\\" &&
                second.GetProperty("copy").GetString() == "ok", "Quoted delimiters or escapes changed.");

            var third = Third(Short[2]);
            Fields(third, "text", "Text");
            Assert.True(third.GetProperty("text").GetString() == "last" &&
                third.GetProperty("Text").GetString() == "other", "Decoded or case-sensitive keys collided.");

            var fourth = Third(Short[3]);
            Fields(fourth, "text", "unused", "n");
            Assert.True(fourth.GetProperty("text").GetString() == "ok" && fourth.GetProperty("unused").GetInt32() == -42 &&
                fourth.GetProperty("n").GetDouble() == 0.0015, "Number values changed.");
        }

        [Fact]
        public void InvalidLiteralObjects_ReportTheFirstBadLineAndSafeReason() {
            string[] reasons = { Pair, Pair, Pair, Pair, Pair, Syntax, Syntax, Syntax, Syntax, ObjectOnly, Syntax, Pair };
            Assert.Equal(Short.Length - 4, reasons.Length);
            for (int i = 0; i < reasons.Length; i++) RejectThird(Short[i + 4], reasons[i]);
        }

        [Fact]
        public void LongObjects_CheckDepthAndDigitsBeforeRemovingDuplicates() {
            var lines = LongCases();
            for (int i = 0; i < lines.Length; i++) {
                if (i == 1) RejectThird(lines[i], Depth);
                else if (i == 3) RejectThird(lines[i], Integer);
                else {
                    var row = Third(lines[i]);
                    Fields(row, "text", "unused");
                    Assert.True(row.GetProperty("text").GetString() == "ok" && row.GetProperty("unused").GetInt32() == 0,
                        "The last integer value did not replace its predecessor.");
                }
            }
        }

        [Fact]
        public void Depth_CountsAllContainersAndIgnoresQuotedDelimiters() {
            string quoted = "\"\\" + Repeat("[{", 100) + "\\\"" + Repeat("}]", 100) + "\\";
            // The serializer can use a Unicode escape for a quote. Also exercise literal backslash escapes.
            string escaped = "\"" + quoted.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            foreach (string encoded in new[] { JsonSerializer.Serialize(quoted), escaped }) {
                string line = Repeat("{\"x\":", 64) + encoded + new string('}', 64);
                var node = Third(line);
                for (int i = 0; i < 64; i++) {
                    Fields(node, "x");
                    node = node.GetProperty("x");
                }
                Assert.True(node.GetString() == quoted, "Escaped text changed.");
                RejectThird("{\"x\":" + line + "}", Depth);
            }
            foreach (int levels in new[] { 32, 1200 })
                RejectThird(Repeat("{\"x\":[", levels) + "{}" + Repeat("]}", levels), Depth);
        }

        [Fact]
        public void WholeNumbers_ExcludeTheSignAndKeepAllDigits() {
            foreach (string sign in new[] { "", "-" }) {
                string token = sign + new string('7', 4300);
                var row = Third("{\"text\":" + token + "}");
                var number = row.GetProperty("text");
                Assert.True(number.ValueKind == JsonValueKind.Number && number.GetRawText() == token,
                    "The integer lost precision or changed type.");
                Assert.False(DatasetFile.Example(row, "text", "text", null, null).HasValue);
                RejectThird("{\"unused\":[" + token + "7]}", Integer);
            }
        }

        [Fact]
        public void QuotedDigitsFractionsAndExponents_DoNotUseTheWholeNumberLimit() {
            string digits = new string('9', 4301);
            var row = Third("{\"text\":\"" + digits + "\",\"a\":0." + digits + ",\"b\":1e-" + digits +
                ",\"c\":" + digits + ".0,\"d\":" + digits + "E0}");
            Fields(row, "text", "a", "b", "c", "d");
            Assert.True(row.GetProperty("text").GetString() == digits, "A long string changed.");
            foreach (string name in new[] { "a", "b", "c", "d" }) {
                var number = row.GetProperty(name);
                Assert.True(number.ValueKind == JsonValueKind.Number && number.GetRawText().IndexOfAny(new[] { '.', 'e', 'E' }) >= 0,
                    "A floating-point token lost its fraction or exponent.");
            }
            Assert.Equal(1.0, row.GetProperty("a").GetDouble());
            Assert.Equal(0.0, row.GetProperty("b").GetDouble());
            Assert.True(double.IsPositiveInfinity(row.GetProperty("c").GetDouble()));
            Assert.True(double.IsPositiveInfinity(row.GetProperty("d").GetDouble()));
        }

        [Fact]
        public void EscapePairs_AreCheckedInKeysListsAndOverwrittenValues() {
            foreach (string escape in new[] { @"\ud800", @"\uDBFF", @"\udc00", @"\uDFFF" }) {
                RejectThird("{\"" + escape + "\":0}", Pair);
                RejectThird("{\"x\":[[\"" + escape + "\"]]}", Pair);
                RejectThird("{\"chat\":[{\"" + escape + "\":\"ok\"}]}", Pair);
            }
            foreach (string line in new[] {
                """{"x":"\ud800","\u0078":"ok"}""",
                """{"a":{"v":[["\udc00"]]},"\u0061":{}}""",
                """{"messages":[{"role":"\ud800","\u0072ole":"user"}]}""",
                """{"messages":[{"\udfff":1}],"messages":[]}""",
                """{"x":[{"v":"\ud800","v":"ok"}]}""",
                """{"x":"\ud800\\udc00"}""", """["\udc00"]"""
            }) RejectThird(line, Pair);

            var row = Third("""{"\ud800\udc00":"\udbff\udfff","x":"\\udc00"}""");
            Fields(row, "\U00010000", "x");
            Assert.True(row.GetProperty("\U00010000").GetString() == "\U0010ffff" &&
                row.GetProperty("x").GetString() == @"\udc00", "Paired or literal escapes changed.");
        }

        [Fact]
        public void StrictJson_RejectsExtensionsBeforeCheckingTheRootKind() {
            foreach (string token in new[] { "NaN", "Infinity", "-Infinity" })
                RejectThird("{\"x\":" + token + ",\"x\":0}", Syntax);
            foreach (string line in new[] {
                """{"a":1,}""", "{} // x", "{}{}", """{"x":01}""", "{\"x\":\"\t\"}",
                """{"x":"\uDDD"}""", """{"x":+1}""", "/* x */ {}", """{"a":1.}"""
            }) RejectThird(line, Syntax);
            foreach (string line in new[] { "[]", "true", "42", "null", "\"s\"" }) RejectThird(line, ObjectOnly);
        }

        [Fact]
        public void Errors_PreserveTrainerPrecedenceWithinAndBetweenLines() {
            string deep = new string('[', 65);
            Reject(Bytes(Head + deep).Append((byte)0xff).ToArray(), 2, "Invalid UTF-8 on line 3.");
            RejectThird("!" + deep, Depth);
            RejectThird("""{"x":"\ud800",}""", Syntax);
            RejectThird("""{"x":{"v":"\ud800"},}""", Pair);
            RejectThird("{\"x\":\"\\ud800\",\"n\":" + new string('9', 4301) + "}", Integer);
            var lines = LongCases();
            foreach (var (line, reason) in new[] { (lines[1], Depth), (lines[3], Integer), (Short[4], Pair) }) {
                var data = Bytes("\r\n\n{}\r\r" + line + "\n").Append((byte)0xff).ToArray();
                Reject(data, 3, reason.Replace("Line 3", "Line 5"));
            }
        }

        [Fact]
        public void StrictUtf8_RejectsInvalidSequencesWithoutGuessingAnEncoding() {
            foreach (byte[] tail in new[] {
                new byte[] { 0xfe }, new byte[] { 0xc0, 0x80 }, new byte[] { 0xed, 0xa0, 0x80 }, new byte[] { 0xf0, 0x9f, 0x98 }
            }) {
                var data = Bytes("\r\n{}\r \n{\"x\":\"").Concat(tail).ToArray();
                Reject(data, 2, "Invalid UTF-8 on line 4.", 1);
            }
            Reject(new byte[] { 0xff, 0xfe, 0x7b, 0, 0x7d, 0 }, 1, "Invalid UTF-8 on line 1.");
            foreach (string line in new[] { "\ufeff\ufeff{}", "{\0}\0", "\u001c{}", "{}\u00a0" })
                Reject(Bytes(line), 1, "Invalid JSON on line 1.");
            Reject(Bytes("\ufeff{}\r\ufeff{}"), 2, "Invalid JSON on line 2.", 1);
            Reject(Bytes("{}\n\n{"), 2, Syntax);
            Reject(Bytes("{}\r\n\n\rx\n"), 2, "Invalid JSON on line 4.", 1);
        }

        [Fact]
        public void OneByteReads_KeepTheBomBlanksAndUnterminatedLastLineInTheDigest() {
            string value = " \u00e9\ufeff\u0085\u2028\u2029\U0001f600 ";
            string text = "\ufeff\r" + Blanks + "\r\n\n \t{\"text\":\"" + value + "\"} \t";
            var lines = new List<int>();
            string actual = null;
            var result = Read(new Input(Bytes(text), 1), 9, (line, row) => {
                lines.Add(line);
                actual = row.GetProperty("text").GetString();
            });
            CheckPrefix(result, 1, text);
            Assert.Equal(new[] { 4 }, lines);
            Assert.True(actual == value, "UTF-8 or embedded separators changed.");
            Reject(Bytes(text + "\r["), 9, "Invalid JSON on line 5.", 1);
            foreach (string empty in new[] { "", "\ufeff", "\ufeff \n\r\n", Blanks })
                CheckPrefix(Read(new Input(Bytes(empty), 1), 1), 0, empty);
        }

        [Fact]
        public void LongLine_HasNoAdditionalByteLimitAndEndsAtTheRealSeparator() {
            string value = "  " + Repeat("abcd\u00e9", 50000) + new string('x', 8 * 1024 * 1024) + "  ";
            string text = "{\"text\":\"" + value + "\"}\r{}";
            bool same = false;
            var result = Read(new Input(Bytes(text), 65535), 200, (line, row) => {
                if (line == 1) same = row.GetProperty("text").GetString() == value;
            });
            Assert.True(same, "The long row changed.");
            CheckPrefix(result, 2, text);
        }

        [Fact]
        public void Quota_EndsAtTheFirstTerminatorEvenWithBadBytesInTheBuffer() {
            foreach (string end in new[] { "\n", "\r", "\r\n" }) {
                var data = Bytes("{}" + end + "{\"unused\":\"").Append((byte)0xff).Concat(Bytes("\"}")).ToArray();
                foreach (int chunk in new[] { 1, 3, data.Length }) {
                    var result = Read(new Input(data, chunk), 1);
                    CheckPrefix(result, 1, "{}" + end[0]);
                    Reject(data, 2, "Invalid UTF-8 on line 2.", chunk);
                }
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(200)]
        [InlineData(2000)]
        [InlineData(20000)]
        public void Quota_CountsObjectsWithoutReplacingUnusableExamples(int count) {
            string prefix = Repeat("{}\n", count - 1) + "\n{}\n";
            var result = Read(new Input(Bytes(prefix + "{\"text\":\"next\"}\n")), count);
            CheckPrefix(result, count, prefix);
            Assert.Empty(result.Columns);
            CheckPrefix(Read(new Input(Bytes(prefix).Append((byte)0xff).ToArray()), count), count, prefix);
        }

        [Fact]
        public void Maximum_UsesObjectCountRatherThanPhysicalLines() {
            string before = Repeat("{}\n", 19999) + "\n";
            string bad = """{"text":"ok",}""";
            Reject(Bytes(before + bad), 20000, "Invalid JSON on line 20001.");
            string prefix = before + "{\"text\":\"last\"}\r";
            foreach (string suffix in new[] { bad, "\n" + bad, "\n{}", "" }) {
                int last = 0;
                JsonElement finalRow = default;
                var input = new Input(Bytes(prefix + suffix).Append((byte)0xff).ToArray());
                var result = Read(input, 30000, (line, row) => {
                    last = line;
                    if (line == 20001) finalRow = row.Clone();
                });
                CheckPrefix(result, 20000, prefix);
                Assert.Equal(20001, last);
                Fields(finalRow, "text");
                Assert.True(finalRow.GetProperty("text").GetString() == "last", "The final object changed.");
            }
            string full = Repeat("{}\n", 20000);
            CheckPrefix(Read(new Input(Bytes(full + "{}")), 20001), 20000, full);
        }

        [Fact]
        public void FinalCarriageReturn_NeverNeedsALookaheadRead() {
            foreach (int count in new[] { 1, 20000 }) {
                string text = Repeat("{}\n", count - 1) + "{}\r";
                var input = new Input(Bytes(text), 3000) { Fault = new IOException("Unexpected read.") };
                var result = Read(input, count == 1 ? 1 : 30000);
                CheckPrefix(result, count, text);
                Assert.False(input.ReadPastEnd);
                if (count == 1) {
                    Assert.Equal(3L, result.BytesChecked);
                    Assert.Equal("f545623b541a21d6b8b415ee1793b91001a50ca985d26fad253c3c68aba5ffe9", result.Sha256);
                }
            }
        }

        [Fact]
        public void ReadFaultBeforeQuota_PropagatesAndClosesTheStream() {
            var input = new Input(Bytes("{}\n{")) { Fault = new IOException("Read failed.") };
            var error = Record.Exception(() => { DatasetFile.Read(input, 2, CancellationToken.None, null); });
            Assert.True(input.Closed);
            Assert.Same(input.Fault, error);
        }

        [Fact]
        public void Cancellation_StopsBeforeOpeningAnotherBlockOrVisitingAnotherRow() {
            using var before = new CancellationTokenSource();
            before.Cancel();
            var first = new Input(Bytes("{}"));
            var early = Record.Exception(() => { DatasetFile.Read(first, 1, before.Token, null); });
            Assert.True(early is OperationCanceledException && first.Closed && first.Reads == 0);

            using var during = new CancellationTokenSource();
            var partial = new Input(Bytes("{\"x\":123}\n"), 2) { AfterRead = during.Cancel };
            var incomplete = Record.Exception(() => { DatasetFile.Read(partial, 1, during.Token, null); });
            Assert.True(incomplete is OperationCanceledException && partial.Closed && partial.Reads == 1);

            using var afterRead = new CancellationTokenSource();
            var complete = new Input(Bytes("{}\n")) { AfterRead = afterRead.Cancel };
            int delivered = 0;
            var cancelled = Record.Exception(() => {
                DatasetFile.Read(complete, 1, afterRead.Token, (_, _) => delivered++);
            });
            Assert.True(cancelled is OperationCanceledException && complete.Closed && complete.Reads == 1 &&
                complete.BytesRead == 3 && delivered == 0, "Cancellation must precede delivery of a fully buffered row.");

            using var between = new CancellationTokenSource();
            var buffered = new Input(Bytes("{}\n{}\n"));
            int visits = 0;
            var stopped = Record.Exception(() => {
                DatasetFile.Read(buffered, 2, between.Token, (_, _) => {
                    visits++;
                    between.Cancel();
                });
            });
            Assert.True(stopped is OperationCanceledException && buffered.Closed && visits == 1);
        }

        static void Messages(JsonElement? example, params (string Role, string Text)[] expected) {
            Assert.True(example.HasValue && example.Value.ValueKind == JsonValueKind.Array, "Expected usable messages.");
            var messages = example.Value;
            Assert.Equal(expected.Length, messages.GetArrayLength());
            for (int i = 0; i < expected.Length; i++) {
                var item = messages[i];
                Fields(item, "role", "content");
                Assert.True(item.GetProperty("role").GetString() == expected[i].Role &&
                    item.GetProperty("content").GetString() == expected[i].Text, "Unexpected message role or content.");
            }
        }

        [Fact]
        public void CatalogSource_ReportsExactFieldsBlankAndMixedEvidenceAndUsableRows() {
            var data = Bytes(Prefix + Suffix);
            Assert.Equal(186, data.Length);
            var rows = new List<(int Line, JsonElement Row)>();
            var result = Read(new Input(data, 1), 2, (line, row) => rows.Add((line, row.Clone())));
            CheckPrefix(result, 2, Prefix);
            Assert.Equal(162L, result.BytesChecked);
            Assert.Equal("e2500650716b37fb0a662a7e3fcad278f5c03bdb0b3313e97e53b07fb5c825f8", result.Sha256);
            Assert.Equal(new[] { 1, 3 }, rows.Select(item => item.Line));
            var columns = result.Columns.Select(c => (c.Name, c.Type, c.HasText, c.HasBlank, c.HasChat));
            Assert.True(columns.SequenceEqual(new[] {
                ("Ticket", "string", true, true, false),
                ("ticket", "string", true, false, false),
                ("mix", "mixed", true, false, true)
            }), "The source facts differ from the catalog fixture.");

            var a = rows[0].Row;
            var b = rows[1].Row;
            Fields(a, "Ticket", "ticket", "mix");
            Fields(b, "Ticket", "ticket", "mix");
            Messages(DatasetFile.Example(a, "pairs", null, "Ticket", "ticket"), ("user", "b2-q7"), ("assistant", "b2-a7"));
            Messages(DatasetFile.Example(a, "pairs", null, "ticket", "Ticket"), ("user", "b2-a7"), ("assistant", "b2-q7"));
            Assert.False(DatasetFile.Example(a, "pairs", null, "TICKET", "ticket").HasValue);
            Assert.False(DatasetFile.Example(b, "pairs", null, "Ticket", "ticket").HasValue);
            Assert.True(DatasetFile.Example(a, "text", "mix", null, null)?.GetString() == "b2-t7", "Text selection changed.");
            Assert.False(DatasetFile.Example(b, "text", "mix", null, null).HasValue);
            Assert.False(DatasetFile.Example(a, "chat", "mix", null, null).HasValue);
            Messages(DatasetFile.Example(b, "chat", "mix", null, null), ("user", "b2-u7"), ("assistant", "b2-r7"));
        }

        [Fact]
        public void Evidence_UsesFirstSeenOrderAndOnlyTheSurvivingValuesInEachObject() {
            string first = """{"z":"old","a":"  ","\u007a":7}""";
            string second = """{"A":"answer","a":"question","b":[]}""";
            var result = Read(new Input(Bytes(first + "\n" + second)), 2);
            var columns = result.Columns.Select(c => (c.Name, c.Type, c.HasText, c.HasBlank, c.HasChat));
            Assert.True(columns.SequenceEqual(new[] {
                ("z", "other", false, false, false),
                ("a", "string", true, true, false),
                ("A", "string", true, false, false),
                ("b", "list", false, false, false)
            }), "An overwritten value contributed evidence or the column order changed.");
        }

        [Fact]
        public void FreshRead_DistinguishesEqualLengthChangesOnlyInsideTheCheckedPrefix() {
            var original = Read(new Input(Bytes(Prefix + Suffix)), 2);
            foreach (string changed in new[] {
                Prefix.Replace("b2-q7", "b2-z7"), Prefix.Replace("Ticket", "TICKET"), Prefix.Replace("\"b2-t7\"", "[false]")
            }) {
                var data = Bytes(changed + Suffix);
                Assert.Equal(186, data.Length);
                var current = Read(new Input(data), 2);
                CheckPrefix(current, 2, changed);
                Assert.NotEqual(original.Sha256, current.Sha256);
            }
            var tail = Read(new Input(Bytes(Prefix + Suffix.Replace("tail7", "tail8"))), 2);
            CheckPrefix(tail, 2, Prefix);
            Assert.Equal(original.Sha256, tail.Sha256);
        }

        [Fact]
        public void Pair_RequiresTwoUsableStringsFromOneObject() {
            foreach (string line in new[] {
                """{"a":"one"}""", """{"b":"two"}""", """{"a":"one","b":"\u001c"}""",
                """{"a":false,"b":"two"}""", """{"a":"one","b":["two"]}""", """{"a":null,"b":"two"}"""
            }) Assert.False(DatasetFile.Example(Third(line), "pairs", null, "a", "b").HasValue);
            var row = Third("""{"b":" two ","a":"one","extra":"unused"}""");
            Messages(DatasetFile.Example(row, "pairs", null, "a", "b"), ("user", "one"), ("assistant", " two "));
        }

        [Fact]
        public void Text_UsesPythonBlankRulesAndKeepsTheOriginalString() {
            string blank = "{\"text\":" + JsonSerializer.Serialize(Blanks) + "}";
            var result = Read(new Input(Bytes(blank)), 1);
            var column = Assert.Single(result.Columns);
            Assert.True(column.HasBlank && !column.HasText && !column.HasChat);
            Assert.False(DatasetFile.Example(Third(blank), "text", "text", null, null).HasValue);
            var row = Third("""{"text":" \u0000 "}""");
            Assert.True(DatasetFile.Example(row, "text", "text", null, null)?.GetString() == " \0 ",
                "A nonblank string was discarded or trimmed.");
            Assert.False(DatasetFile.Example(row, "text", "Text", null, null).HasValue);
        }

        [Fact]
        public void Chat_DecodedDuplicatesKeepOrderAndFallbackIsPerMessage() {
            var row = Third("""{"chat":[{"role":"gpt","content":"old","\u0072ole":"human","Content":"other","\u0063ontent":" first "},"""
                + """{"role":"user","content":"\u001c","from":"gpt","value":"next\u0000"}]}""");
            var first = row.GetProperty("chat")[0];
            Fields(first, "role", "content", "Content");
            Assert.True(first.GetProperty("role").GetString() == "human" && first.GetProperty("content").GetString() == " first " &&
                first.GetProperty("Content").GetString() == "other", "A nested duplicate or case variant changed.");
            Messages(DatasetFile.Example(row, "chat", "chat", null, null), ("user", " first "), ("assistant", "next\0"));
            var both = Third("""{"chat":[{"role":"system","content":"s"},{"role":"user","content":"u","from":"gpt","value":"v"},"""
                + """{"role":"unknown","content":"a","from":"assistant","value":"r"}]}""");
            Messages(DatasetFile.Example(both, "chat", "chat", null, null), ("system", "s"), ("user", "u"), ("assistant", "r"));
        }

        [Fact]
        public void Chat_RequiresBothRolesAndEveryItemToBeUsable() {
            const string user = """{"role":"user","content":"q"}""";
            const string reply = """{"from":"gpt","value":"r"}""";
            foreach (string items in new[] {
                "", user, reply, user + "," + user,
                user + "," + reply + ",null",
                user + "," + reply + """,{"role":"system","content":"\u001f"}""",
                user + """,{"role":"Assistant","content":"a"}""",
                user + """,{"role":"assistant","value":"a"}""",
                user + """,{"from":"gpt","value":42}"""
            }) {
                string line = "{\"chat\":[" + items + "]}";
                var result = Read(new Input(Bytes(line)), 1);
                Assert.False(Assert.Single(result.Columns).HasChat);
                Assert.False(DatasetFile.Example(Third(line), "chat", "chat", null, null).HasValue);
            }
        }

        [Fact]
        public void OverwrittenNestedValues_AreCheckedWhenTheirContainingObjectCloses() {
            string tail = ",\"x\":0,\"n\":" + new string('9', 4301) + "}";
            RejectThird("""{"x":{"v":"\ud800"}""" + tail, Pair);
            RejectThird("""{"x":["\ud800"]""" + tail, Integer);
        }

        [Theory]
        [InlineData(200)]
        [InlineData(2000)]
        public void ShorterQuotas_StillValidateTheLastObjectAfterABlank(int count) {
            string input = Repeat("{}\r\n", count - 1) + "\u001c\n{\"private\":}";
            Reject(Bytes(input), count, $"Invalid JSON on line {count + 1}.");
        }

        const string Conversation = """{"messages":[{"from":"gpt","value":"first"},{"role":"human","content":"second"},{"from":"human","value":"third"}]}""";

        [Fact]
        public void Chat_RequiresBothRolesButAllowsAssistantFirstAndConsecutiveUsers() {
            var result = Read(new Input(Bytes(Conversation)), 1);
            var column = Assert.Single(result.Columns);
            Assert.True(column.Name == "messages" && column.Type == "list" && column.HasChat &&
                !column.HasText && !column.HasBlank, "The conversation was not recognized.");
            Messages(DatasetFile.Example(Third(Conversation), "chat", "messages", null, null),
                ("assistant", "first"), ("user", "second"), ("user", "third"));
        }

        // Exercise the same stream owner as the background preview. Never print a source or a decoded value.
        static async Task<DatasetFile> Preview(string text, int count, string kind = null, string column = null,
                                                string ask = null, string answer = null) {
            var input = new Input(Bytes(text), 37);
            DatasetFile result = null;
            var error = await Record.ExceptionAsync(async () => {
                result = await DatasetFile.ReadAsync(input, count, CancellationToken.None, kind, column, ask, answer, null);
            });
            Assert.True(input.Closed && error == null && result != null, "Background preview failed or retained its input.");
            return result;
        }

        [Fact]
        public async Task SavedSelection_RechecksTheOriginalRawPrefixAndBothExactNames() {
            var result = await Preview(Prefix + Suffix, 2, "pairs", null, "ticket", "Ticket");
            CheckPrefix(result, 2, Prefix);
            Assert.Equal(162L, result.BytesChecked);
            Assert.Equal("e2500650716b37fb0a662a7e3fcad278f5c03bdb0b3313e97e53b07fb5c825f8", result.Sha256);
            Assert.True(result.Columns.Select(c => (c.Name, c.Type, c.HasText, c.HasBlank, c.HasChat)).SequenceEqual(new[] {
                ("Ticket", "string", true, true, false),
                ("ticket", "string", true, false, false),
                ("mix", "mixed", true, false, true)
            }), "Evidence changed on the background path.");
            Assert.True(result.Preview.Length == 2 && result.Preview.All(s => !s.Contains("b2-tail7")) &&
                result.SampleLine == 1 && result.Sample.SequenceEqual(new[] { "b2-a7", "b2-q7" }), "Wrong pair or prefix.");
            var wrong = await Preview(Prefix + Suffix, 2, "pairs", null, "TICKET", "ticket");
            Assert.True(wrong.Sample.Length == 0 && wrong.Rows == 2, "A different spelling supplied a pair.");
            var text = await Preview(Prefix + Suffix, 2, "text", "mix");
            var list = await Preview(Prefix + Suffix, 2, "chat", "mix");
            Assert.True(text.SampleLine == 1 && text.Sample.SequenceEqual(new[] { "b2-t7" }) &&
                list.SampleLine == 3 && list.Sample.SequenceEqual(new[] { "b2-u7", "b2-r7" }), "Mixed selection changed.");
            var chat = await Preview(Conversation, 20000, "chat", "messages");
            Assert.True(chat.SampleLine == 1 && chat.Sample.SequenceEqual(new[] { "first", "second", "third" }) &&
                chat.SampleRoles.SequenceEqual(new[] { "assistant", "user", "user" }), "Conversation roles or order changed.");
        }

        [Fact]
        public async Task Preview_ClipsByScalarAndKeepsControlsOutOfDisplayedText() {
            string face = "\U0001f600";
            string longText = new string('a', 199) + face + "hidden";
            string input = "{\"text\":\"" + longText + "\"}\n" +
                """{"text":"second\u0000\u001b\r\n\t\u0085third"}""" + "\n" +
                "{\"text\":\"" + Repeat(face, 250) + "\"}\r\n{\"text\":\"fourth\"}";
            var result = await Preview(input, 20000, "text", "text");
            CheckPrefix(result, 4, input);
            bool safe = result.Preview.Concat(result.Sample).All(s =>
                !s.Any(char.IsControl) && s.EnumerateRunes().All(r => r != Rune.ReplacementChar) && !s.Contains("hidden") && !s.Contains("fourth") &&
                s.EnumerateRunes().Count() <= 200);
            Assert.True(safe && result.Preview.Length == 3 && result.Preview[0].Contains("aaaa") &&
                result.Preview[1].Contains("second") && result.Preview[1].Contains("third") &&
                result.Preview[2].Contains(face) && result.SampleLine == 1 &&
                result.Sample.SequenceEqual(new[] { new string('a', 199) + face }), "Unsafe or incomplete preview.");
        }

        [Fact]
        public async Task SelectedPreview_SanitizesBothMessagesWithoutChangingTheDecodedValues() {
            string line = """{"ask":"left\u001b\u0000middle","answer":"right\u0085\r\nend"}""";
            var result = await Preview(line, 20000, "pairs", null, "ask", "answer");
            CheckPrefix(result, 1, line);
            Assert.True(result.Sample.Length == 2 && result.Sample.All(s => !s.Any(char.IsControl)) &&
                result.Sample[0].StartsWith("left", StringComparison.Ordinal) && result.Sample[0].EndsWith("middle", StringComparison.Ordinal) &&
                result.Sample[1].StartsWith("right", StringComparison.Ordinal) && result.Sample[1].EndsWith("end", StringComparison.Ordinal),
                "An example contains a control character or lost its visible text.");
            Messages(DatasetFile.Example(Third(line), "pairs", null, "ask", "answer"),
                ("user", "left\u001b\0middle"), ("assistant", "right\u0085\r\nend"));
        }

        [Fact]
        public async Task Draft_UsesABoundedPreviewThenFindsTheFirstRealPairOnAFreshRead() {
            string early = """{"q":"one","a":" "}""" + "\n" + """{"a":"two"}""" + "\n" +
                """{"q":"three","a":"lost","\u0061":false}""" + "\r\n";
            string input = early + Repeat("{\"unused\":\"private-row\"}\n", 19995) +
                "\n{\"q\":\"first\",\"a\":\"match\"}\n{\"q\":\"last\",\"a\":\"other\"}";
            // A visit borrows one decoded row. Finishing a preview must not keep its backing document alive.
            JsonElement borrowed = default;
            var stream = new Input(Bytes(input));
            DatasetFile initial = null;
            var error = await Record.ExceptionAsync(async () => {
                initial = await DatasetFile.ReadAsync(stream, 20000, CancellationToken.None, null, null, null, null,
                    (line, row) => { if (line == 10000) borrowed = row; });
            });
            Assert.True(error == null && initial != null && stream.Closed, "The unselected read failed or retained its stream.");
            var expired = Record.Exception(() => { _ = borrowed.GetRawText(); });
            Assert.True(expired is ObjectDisposedException, "The middle row remained live after the visit.");
            CheckPrefix(initial, 20000, input);
            Assert.True(initial.Preview.Length == 3 && initial.Preview[0].Contains("one") &&
                initial.Preview[1].Contains("two") && initial.Preview[2].Contains("three") &&
                initial.Preview.All(s => !s.Contains("lost") && !s.Contains("private-row") && !s.Contains("match")) &&
                initial.Sample.Length == 0, "An unselected preview retained extra or superseded values.");
            var shortRead = await Preview(input, 2000, "pairs", null, "q", "a");
            Assert.True(shortRead.Sample.Length == 0 && shortRead.Rows == 2000, "Unrelated objects formed one pair.");
            var selected = await Preview(input, 20000, "pairs", null, "q", "a");
            CheckPrefix(selected, 20000, input);
            Assert.True(selected.SampleLine == 20000 && selected.Sample.SequenceEqual(new[] { "first", "match" }) &&
                selected.Preview.SequenceEqual(initial.Preview), "The first usable pair was lost or the preview changed.");
        }

        [Fact]
        public async Task Preview_LateSyntaxFailurePublishesNothingAndDoesNotEchoTheRow() {
            var input = new Input(Bytes(Head + "{\"private-tail\":}"), 1);
            DatasetFile result = null;
            var error = await Record.ExceptionAsync(async () => {
                result = await DatasetFile.ReadAsync(input, 20000, CancellationToken.None, "text", "text", null, null, null);
            });
            Assert.True(input.Closed && result == null && error is InvalidDataException &&
                error.Message == Syntax && error.InnerException == null, "Expected only the safe physical line error.");
        }

        [Fact]
        public async Task SplitMember_HashesAllRawBytesThroughEofAndClosesTheHandle() {
            byte[] bytes = Bytes(Prefix + Suffix).Append((byte)0xff).ToArray();
            var input = new Input(bytes, 3);
            string digest = null;
            var error = await Record.ExceptionAsync(async () => {
                digest = await DatasetFile.HashAsync(input, CancellationToken.None);
            });
            Assert.True(error == null && input.Closed && input.BytesRead == bytes.Length && digest == Digest(bytes),
                "Expected the full member digest and a closed stream.");
        }

        static Task StartRead(Input input, bool member, CancellationToken token) {
            if (member) return DatasetFile.HashAsync(input, token);
            return DatasetFile.ReadAsync(input, 1, token, null, null, null, null, null);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task BackgroundRead_FailureClosesTheStreamAndHidesPrivateIoDetails(bool member) {
            var input = new Input(Bytes("{")) { Fault = new IOException("private-io") };
            var error = await Record.ExceptionAsync(() => StartRead(input, member, CancellationToken.None));
            Assert.True(input.ReadPastEnd && input.Closed && error is IOException &&
                !string.IsNullOrWhiteSpace(error.Message) && !error.Message.Contains("private-io") &&
                error.InnerException == null, "Unsafe or missing read error.");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task BackgroundRead_PreCancelledOwnerClosesWithoutReading(bool member) {
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var input = new Input(Bytes("{}\n"));
            var error = await Record.ExceptionAsync(() => StartRead(input, member, stop.Token));
            Assert.True(error is OperationCanceledException && input.Closed && input.Reads == 0,
                "A pre-cancelled operation leaked or read from the stream.");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task BackgroundRead_CancelDuringReadDefersReleaseUntilTheWorkerLeaves(bool member) {
            using var stop = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var input = new Input(Bytes("{}\r\n"));
            var bound = TimeSpan.FromSeconds(5);
            input.AfterRead = () => {
                entered.TrySetResult(true);
                if (!release.Wait(bound)) throw new IOException("Reader did not return control.");
            };
            Task work = StartRead(input, member, stop.Token);
            bool held;
            try {
                await entered.Task.WaitAsync(bound);
                stop.Cancel();
                held = !work.IsCompleted && !input.Closed && input.Reads == 1;
            } finally { release.Set(); }
            var error = await Record.ExceptionAsync(() => work.WaitAsync(bound));
            Assert.True(held && error is OperationCanceledException && work.IsCanceled && input.Closed &&
                input.Reads == 1 && input.BytesRead == 4, "Cancellation released early or required a UI callback.");
        }

        [Fact]
        public async Task Preview_CancellationInTheFinalVisitCannotPublishASuccess() {
            using var stop = new CancellationTokenSource();
            int visits = 0;
            var input = new Input(Bytes("{}\r"));
            var work = DatasetFile.ReadAsync(input, 1, stop.Token, null, null, null, null, (line, row) => {
                visits++;
                stop.Cancel();
            });
            var error = await Record.ExceptionAsync(() => work);
            Assert.True(error is OperationCanceledException && work.IsCanceled && visits == 1 &&
                input.Closed && input.Reads == 1, "A final cancelled visit published a result or leaked the stream.");
        }

        [Fact]
        public void OversizedInteger_BeatsAnIncompleteFractionExponentOrBadSuffixAtAValue() {
            string digits = new string('9', 4301);
            foreach (string suffix in new[] { "", ".", "e", "E+", "e-", "e+x", "!" }) {
                string token = digits + suffix;
                RejectThird("{\"n\": " + token + "}", Integer);
                RejectThird("{\"x\":[1," + token + "]}", Integer);
                RejectThird("{\"x\":[{\"v\":0}, \t-" + token + "]}", Integer);
            }
        }

        [Fact]
        public void LongSecondValue_PreservesEarlierSyntaxAndDictionaryErrors() {
            string digits = new string('7', 4301);
            RejectThird("{\"x\":[{} " + digits + "]}", Syntax);
            RejectThird("{\"x\":[1; " + digits + "]}", Syntax);
            RejectThird("{\"n\": 0" + digits + "}", Syntax);
            RejectThird("{\"x\":[1, -0" + digits + "]}", Syntax);
            string padding = new string(' ', 4301);
            RejectThird("{\"x\":[1" + padding, Syntax);
            RejectThird("{\"x\":[1," + padding, Syntax);

            // The dictionary closes before the comma. A string in a list waits for the outer dictionary.
            RejectThird("""{"x":[{"v":"\ud800"}, """ + digits + "]}", Pair);
            RejectThird("""{"x":[["\ud800"], """ + digits + "]}", Integer);
        }

        [Fact]
        public void NestedDuplicates_KeepCaseOrderAndLongNumbersInLaterArrayPositions() {
            string boundary = "-" + new string('8', 4300);
            string digits = new string('6', 4301);
            string[] floats = { digits + ".25", digits + "e+3", "-" + digits + "E-4400" };
            var row = Third("""{"items":[{"n":false,"N":true,"\u006e":[null, """ + boundary + "]}," +
                string.Join(", ", floats) + "]}");
            Fields(row, "items");
            var items = row.GetProperty("items");
            Assert.True(items.ValueKind == JsonValueKind.Array && items.GetArrayLength() == 4, "Missing array values.");
            Fields(items[0], "n", "N");
            var values = items[0].GetProperty("n");
            Assert.True(items[0].GetProperty("N").ValueKind == JsonValueKind.True &&
                values.ValueKind == JsonValueKind.Array && values.GetArrayLength() == 2 &&
                values[0].ValueKind == JsonValueKind.Null && values[1].ValueKind == JsonValueKind.Number &&
                values[1].GetRawText() == boundary, "A nested replacement lost the case variant, type or integer digits.");
            for (int i = 0; i < floats.Length; i++) {
                var value = items[i + 1];
                Assert.True(value.ValueKind == JsonValueKind.Number && value.GetRawText() == floats[i],
                    "A long fraction or signed exponent changed during duplicate removal.");
            }
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task BackgroundRead_HidesDeniedAccessAndUntrustedStreamReasons(bool member, bool denied) {
            Exception failure = denied ? new UnauthorizedAccessException("private-denied") : new InvalidDataException("private-stream");
            var input = new Input(Bytes("{}\n")) { AfterRead = () => throw failure };
            var error = await Record.ExceptionAsync(() => StartRead(input, member, CancellationToken.None));
            Assert.True(input.Closed && input.Reads == 1 && error is IOException && error.InnerException == null &&
                error.Message == "The file could not be read.", "A stream fault escaped as a private or parser error.");
        }

        [Fact]
        public void VisitorFailure_PreservesTheExceptionAndReleasesTheRowAndStream() {
            var input = new Input(Bytes("{}\n{}\n"));
            var failure = new JsonException("private-consumer");
            JsonElement borrowed = default;
            int visits = 0;
            var error = Record.Exception(() => {
                DatasetFile.Read(input, 2, CancellationToken.None, (_, row) => {
                    visits++;
                    borrowed = row;
                    throw failure;
                });
            });
            Assert.True(ReferenceEquals(error, failure) && visits == 1 && input.Closed,
                "The reader replaced the consumer failure or kept reading.");
            var expired = Record.Exception(() => { _ = borrowed.GetRawText(); });
            Assert.True(expired is ObjectDisposedException, "A failed visit retained its borrowed row.");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task InvalidQuota_ClosesBothInputsWithoutReading(int count) {
            var direct = new Input(Bytes("{}"));
            var error = Record.Exception(() => { DatasetFile.Read(direct, count, CancellationToken.None, null); });
            Assert.True(error is ArgumentOutOfRangeException { ParamName: "count" } && direct.Closed && direct.Reads == 0,
                "Invalid quota reached the synchronous source or left it open.");
            var background = new Input(Bytes("{}"));
            error = await Record.ExceptionAsync(() =>
                DatasetFile.ReadAsync(background, count, CancellationToken.None, null, null, null, null, null));
            Assert.True(error is ArgumentOutOfRangeException { ParamName: "count" } && background.Closed && background.Reads == 0,
                "Invalid quota reached the background source or left it open.");
        }

        [Fact]
        public void FieldChoices_RequirePassableNamesAndTwoDistinctOrdinalPairFields() {
            var row = Third("""{"":"one"," \u001c":"two","a\u0000b":"three","Q":"ask","q":"reply"}""");
            Fields(row, "", " \u001c", "a\0b", "Q", "q");
            foreach (string name in new[] { "", " \u001c", "a\0b" }) {
                Assert.False(TrainPlan.CanPassName(name));
                Assert.False(DatasetFile.Example(row, "text", name, null, null).HasValue);
                Assert.False(DatasetFile.Example(row, "pairs", null, name, "q").HasValue);
                Assert.False(DatasetFile.Example(row, "pairs", null, "Q", name).HasValue);
            }
            Assert.True(TrainPlan.CanPassName("Q") && TrainPlan.CanPassName("q"));
            Assert.False(DatasetFile.Example(row, "pairs", null, "Q", "Q").HasValue);
            Messages(DatasetFile.Example(row, "pairs", null, "Q", "q"), ("user", "ask"), ("assistant", "reply"));
        }

        [Fact]
        public void ChatSelection_RequiresAnObjectTheExactKindAndAnAvailableField() {
            var row = Third(Conversation);
            Assert.False(DatasetFile.Example(row.GetProperty("messages"), "chat", "messages", null, null).HasValue);
            Assert.False(DatasetFile.Example(row, "Chat", "messages", null, null).HasValue);
            Assert.False(DatasetFile.Example(row, "unknown", "messages", null, null).HasValue);
            Assert.False(DatasetFile.Example(row, "chat", "Messages", null, null).HasValue);
            var unnamed = Third(Conversation.Replace("\"messages\"", "\"\""));
            Assert.False(DatasetFile.Example(unnamed, "chat", "", null, null).HasValue);
        }

        [Fact]
        public async Task ChatPreview_DiscardsACompleteLookingPrefixWhenTheFinalMessageFails() {
            const string bad = """{"messages":[{"role":"user","content":"start"},{"role":"assistant","content":"reply"},"""
                + """{"from":"human","value":"more"},{"from":"gpt","value":"\u001c"}]}""";
            Assert.False(DatasetFile.Example(Third(bad), "chat", "messages", null, null).HasValue);
            var refused = await Preview(bad, 1, "chat", "messages");
            CheckPrefix(refused, 1, bad);
            Assert.True(refused.Columns.Length == 1 && refused.Columns[0].Name == "messages" &&
                !refused.Columns[0].HasChat && refused.SampleLine == 0 && refused.Sample.Length == 0 &&
                refused.SampleRoles.Length == 0, "A partial chat supplied a preview.");

            string source = "{\"other\":true}\n" + bad + "\r\n\n" + Conversation;
            var selected = await Preview(source, 3, "chat", "messages");
            CheckPrefix(selected, 3, source);
            Assert.True(selected.Columns.Any(c => c.Name == "messages" && c.HasChat) && selected.SampleLine == 4 &&
                selected.Sample.SequenceEqual(new[] { "first", "second", "third" }) &&
                selected.SampleRoles.SequenceEqual(new[] { "assistant", "user", "user" }),
                "A missing field or discarded chat changed the next usable selection.");
        }

        [Fact]
        public async Task LongChat_ValidatesPastThePreviewAndKeepsTheFullDecodedExample() {
            string visible = new string('a', 199) + "\U0001f600";
            string text = visible + new string('b', 4301);
            // Only the fourth message supplies the assistant. The second spans many short reads.
            string line = """{"messages": [{"role": "system", "content": "guide"}, """
                + $$"""{"role": "human", "content": "{{text}}"}, """
                + """{"role": "user", "content": "again"}, {"from": "gpt", "value": "last"}]}""";
            var result = await Preview(line, 1, "chat", "messages");
            CheckPrefix(result, 1, line);
            Assert.True(result.Columns.Length == 1 && result.Columns[0].Name == "messages" &&
                result.Columns[0].Type == "list" && result.Columns[0].HasChat &&
                result.SampleLine == 1 && result.Sample.SequenceEqual(new[] { "guide", visible, "again" }) &&
                result.SampleRoles.SequenceEqual(new[] { "system", "user", "user" }), "Wrong bounded chat or roles.");
            Assert.True(result.Preview.Length == 1, "Expected one plain preview.");
            string plain = result.Preview[0];
            Assert.True(plain.EnumerateRunes().Count() == 200 && plain.Contains("guide") && plain.Contains("aaaa") &&
                !plain.Contains("last"), "The long row preview lost its start or exceeded its display limit.");
            Messages(DatasetFile.Example(Third(line), "chat", "messages", null, null),
                ("system", "guide"), ("user", text), ("user", "again"), ("assistant", "last"));
        }
    }
}
