// A local JSON Lines choice describes the checked prefix, not the rest of the file.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public sealed class DatasetFileColumn {
    public string Name { get; }
    public string Type { get; private set; }
    public bool HasText { get; private set; }
    public bool HasBlank { get; private set; }
    public bool HasChat { get; private set; }

    internal DatasetFileColumn(string name) { Name = name; }

    internal void Observe(JsonElement value, bool chat) {
        string type = "other";
        if (value.ValueKind == JsonValueKind.String) {
            type = "string";
            if (TrainPlan.IsBlank(value.GetString())) HasBlank = true;
            else HasText = true;
        } else if (value.ValueKind == JsonValueKind.Array) {
            type = "list";
            HasChat |= chat;
        }
        Type = Type == null || Type == type ? type : "mixed";
    }
}

public sealed class DatasetFile {
    const int MaxRows = 20000;
    const int MaxDigits = 4300;
    const int PreviewRows = 3;
    const int PreviewLength = 200;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    public int Rows { get; private set; }
    public long BytesChecked { get; private set; }
    public string Sha256 { get; private set; }
    public DatasetFileColumn[] Columns { get; private set; }
    public string[] Preview { get; private set; }
    public int SampleLine { get; private set; }
    public string[] Sample { get; private set; } = Array.Empty<string>();
    public string[] SampleRoles { get; private set; } = Array.Empty<string>();

    DatasetFile() { }

    // Only failures produced by our parser can supply a reason to the caller.
    sealed class BadLineException : Exception {
        internal BadLineException(string reason) : base(reason) { }
    }

    // All reads own the supplied stream. A visitor borrows the row only until it returns.
    public static DatasetFile Read(Stream input, int count, CancellationToken cancel, Action<int, JsonElement> visit) {
        using (input) {
            try {
                return new Reader(count, null, null, null, null, visit).Read(input, cancel);
            } catch (BadLineException error) {
                throw new InvalidDataException(error.Message);
            }
        }
    }

    // The dispatcher admits one operation and owns any pending choice. Only a native visitor
    // may run on the worker. PowerShell passes null and consumes the finished result.
    public static Task<DatasetFile> ReadAsync(Stream input, int count, CancellationToken cancel, string kind,
                                              string column, string ask, string answer, Action<int, JsonElement> visit) {
        return Background(input, cancel, () => new Reader(count, kind, column, ask, answer, visit).Read(input, cancel));
    }

    public static Task<string> HashAsync(Stream input, CancellationToken cancel) {
        return Background(input, cancel, () => Digest(input, cancel, null));
    }

    // The footer of a Parquet file names its columns. True: in the schema both names are text columns at the top level.
    // False: the schema is clear and does not have that pair. A footer that gives no clear answer fails like a file
    // that cannot be read. This is no check of every field of the footer or of the rows. No row is read, and nothing
    // of the file comes back.
    public static Task<bool> HasTextPairAsync(Stream input, CancellationToken cancel, string ask, string answer) {
        return Background(input, cancel, () => ParquetSchema.HasTextPair(input, ask, answer, cancel));
    }

    static async Task<T> Background<T>(Stream input, CancellationToken cancel, Func<T> work) {
        // Ownership surrounds scheduling too. A canceled delegate may never start. A running
        // delegate must leave its last read before anyone disposes the stream.
        T result;
        try {
            using (input) {
                cancel.ThrowIfCancellationRequested();
                result = await Task.Run(work, cancel).ConfigureAwait(false);
            }
        } catch (BadLineException error) {
            throw new InvalidDataException(error.Message);
        } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidDataException) {
            throw new IOException("The file could not be read.");
        }
        cancel.ThrowIfCancellationRequested();
        return result;
    }

    // A split member uses every byte. A local file can stop inside the final block, even
    // between CR and LF. No decoded or re-encoded value supplies bytes to this hash.
    static string Digest(Stream input, CancellationToken cancel, Reader reader) {
        var block = new byte[64 * 1024];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true) {
            cancel.ThrowIfCancellationRequested();
            int length = input.Read(block, 0, block.Length);
            cancel.ThrowIfCancellationRequested();
            if (length == 0) break;
            int used = reader == null ? length : reader.Consume(block.AsSpan(0, length), cancel);
            hash.AppendData(block, 0, used);
            if (reader != null) {
                reader.Result.BytesChecked += used;
                if (reader.Full) break;
            }
        }
        return BitConverter.ToString(hash.GetHashAndReset()).Replace("-", "").ToLowerInvariant();
    }

    // Only the unfinished physical line spans reads. No row document escapes this reader.
    sealed class Reader {
        readonly int limit;
        readonly string kind, column, ask, answer;
        readonly Action<int, JsonElement> visit;
        readonly ArrayBufferWriter<byte> line = new ArrayBufferWriter<byte>();
        readonly OrderedDictionary columns = new OrderedDictionary(StringComparer.Ordinal);
        readonly List<string> preview = new List<string>(PreviewRows);
        readonly List<(string Role, string Text)> sample = new List<(string, string)>(PreviewRows);
        int number;
        bool afterCr;

        internal readonly DatasetFile Result = new DatasetFile();
        internal bool Full => Result.Rows == limit;

        internal Reader(int count, string kind, string column, string ask, string answer, Action<int, JsonElement> visit) {
            if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
            limit = Math.Min(count, MaxRows);
            this.kind = kind;
            this.column = column;
            this.ask = ask;
            this.answer = answer;
            this.visit = visit;
        }

        internal DatasetFile Read(Stream input, CancellationToken cancel) {
            Result.Sha256 = Digest(input, cancel, this);
            if (line.WrittenCount != 0) FinishLine(cancel);
            Result.Columns = new DatasetFileColumn[columns.Count];
            columns.Values.CopyTo(Result.Columns, 0);
            Result.Preview = preview.ToArray();
            cancel.ThrowIfCancellationRequested();
            return Result;
        }

        internal int Consume(ReadOnlySpan<byte> block, CancellationToken cancel) {
            int start = 0;
            while (start < block.Length) {
                if (afterCr) {
                    afterCr = false;
                    if (block[start] == '\n') { start++; continue; }
                }
                var tail = block.Slice(start);
                int end = tail.IndexOfAny((byte)'\r', (byte)'\n');
                if (end < 0) {
                    line.Write(tail);
                    return block.Length;
                }
                line.Write(tail.Slice(0, end));
                afterCr = tail[end] == '\r';
                start += end + 1;
                FinishLine(cancel);
                if (Full) break;
            }
            return start;
        }

        void FinishLine(CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            number++;
            using (var document = ParseLine(line.WrittenMemory, number, cancel)) {
                if (document != null) {
                    var row = document.RootElement;
                    Result.Rows++;
                    foreach (var field in row.EnumerateObject()) {
                        string name = field.Name;
                        var facts = (DatasetFileColumn)columns[name];
                        if (facts == null) {
                            facts = new DatasetFileColumn(name);
                            columns.Add(name, facts);
                        }
                        facts.Observe(field.Value, Chat(field.Value, null, 0));
                    }
                    if (preview.Count < PreviewRows) preview.Add(Clip(PlainRow(row)));
                    if (kind != null && Result.SampleLine == 0) CollectSample(row);
                    cancel.ThrowIfCancellationRequested();
                    visit?.Invoke(number, row);
                    cancel.ThrowIfCancellationRequested();
                }
            }
            line.Clear();
        }

        void CollectSample(JsonElement row) {
            if (Select(row, kind, column, ask, answer, sample, PreviewRows)) {
                Result.SampleLine = number;
                Result.Sample = sample.ConvertAll(item => Clip(new[] { item.Text })).ToArray();
                if (kind != "text") Result.SampleRoles = sample.ConvertAll(item => item.Role).ToArray();
            }
            sample.Clear();
        }
    }

    static JsonDocument ParseLine(ReadOnlyMemory<byte> bytes, int number, CancellationToken cancel) {
        if (number == 1 && bytes.Span.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes.Slice(3);
        string text;
        try {
            text = Utf8.GetString(bytes.Span);
        } catch (DecoderFallbackException) {
            throw new BadLineException($"Invalid UTF-8 on line {number}.");
        }
        if (TrainPlan.IsBlank(text)) return null;
        CheckDepth(text, number);
        try {
            bool duplicates = CheckTokens(bytes.Span, number, cancel);
            if (!duplicates) return JsonDocument.Parse(bytes);

            // A JsonElement normally enumerates even the superseded properties. Present the
            // same ordered object to the visitor, evidence collector and example selector.
            using var original = JsonDocument.Parse(bytes);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer)) {
                WriteDistinct(writer, original.RootElement, cancel);
            }
            return JsonDocument.Parse(buffer.WrittenMemory);
        } catch (JsonException) {
            throw new BadLineException($"Invalid JSON on line {number}.");
        }
    }

    // The trainer checks depth across the entire decoded line before reporting syntax errors.
    static void CheckDepth(string text, int number) {
        int depth = 0;
        bool quoted = false, escaped = false;
        foreach (char c in text) {
            if (escaped) escaped = false;
            else if (quoted && c == '\\') escaped = true;
            else if (c == '"') quoted = !quoted;
            else if (!quoted) {
                if (c == '[' || c == '{') {
                    if (++depth > 64)
                        throw new BadLineException($"Line {number} has more than 64 levels of objects and lists.");
                } else if (c == ']' || c == '}') depth--;
            }
        }
    }

    static BadLineException IncompletePair(int number) {
        return new BadLineException($"Line {number} has an incomplete Unicode escape pair. Replace it with the full character.");
    }

    // The trainer calls its integer hook before checking the following separator.
    // Utf8JsonReader may reject that separator (or a dangling "." or "e") before
    // returning a number token. Inspect just the next value at a legal value position.
    static void CheckInteger(ReadOnlySpan<byte> tail, JsonTokenType previous, bool inArray, int number) {
        int pos = 0;
        while (pos < tail.Length && (tail[pos] == ' ' || tail[pos] == '\t')) pos++;
        if (previous != JsonTokenType.None && previous != JsonTokenType.PropertyName && previous != JsonTokenType.StartArray) {
            if (!inArray || pos == tail.Length || tail[pos] != ',') return;
            pos++;
            while (pos < tail.Length && (tail[pos] == ' ' || tail[pos] == '\t')) pos++;
        }
        if (pos < tail.Length && tail[pos] == '-') pos++;
        // A leading zero completes a one-digit integer. An adjacent digit is a syntax error.
        if (tail.Length - pos <= MaxDigits || tail[pos] < '1' || tail[pos] > '9') return;
        int start = pos;
        while (DigitAt(tail, pos)) pos++;
        if (pos - start <= MaxDigits) return;
        if (pos < tail.Length && tail[pos] == '.' && DigitAt(tail, pos + 1)) return;
        if (pos < tail.Length && (tail[pos] == 'e' || tail[pos] == 'E')) {
            pos++;
            if (pos < tail.Length && (tail[pos] == '+' || tail[pos] == '-')) pos++;
            if (DigitAt(tail, pos)) return;
        }
        throw new BadLineException($"Line {number} has a whole number with more than 4,300 digits.");
    }

    static bool DigitAt(ReadOnlySpan<byte> bytes, int at) {
        return at < bytes.Length && bytes[at] >= '0' && bytes[at] <= '9';
    }

    // Python checks integers as it reads them, but checks strings (including strings in
    // arrays) when their enclosing dictionary closes. An inner failure therefore wins
    // immediately, even if a later key would overwrite the entire dictionary.
    static bool CheckTokens(ReadOnlySpan<byte> bytes, int number, CancellationToken cancel) {
        var reader = new Utf8JsonReader(bytes);
        var objects = new Stack<(int Depth, HashSet<string> Names)>();
        bool rootObject = false, duplicates = false;
        int incompleteAt = -1;
        while (true) {
            cancel.ThrowIfCancellationRequested();
            if (bytes.Length - reader.BytesConsumed > MaxDigits) {
                int objectDepth = objects.Count == 0 ? 0 : objects.Peek().Depth;
                CheckInteger(bytes.Slice((int)reader.BytesConsumed), reader.TokenType, reader.CurrentDepth > objectDepth, number);
            }
            if (!reader.Read()) break;
            switch (reader.TokenType) {
                case JsonTokenType.StartObject:
                    if (reader.CurrentDepth == 0) rootObject = true;
                    objects.Push((reader.CurrentDepth + 1, new HashSet<string>(StringComparer.Ordinal)));
                    break;
                case JsonTokenType.EndObject:
                    if (incompleteAt == objects.Count) throw IncompletePair(number);
                    objects.Pop();
                    break;
                case JsonTokenType.PropertyName:
                case JsonTokenType.String:
                    bool key = reader.TokenType == JsonTokenType.PropertyName;
                    if (!key && reader.ValueSpan.IndexOf((byte)'\\') < 0) break;
                    string value;
                    try {
                        value = reader.GetString();
                    } catch (InvalidOperationException) {
                        // Read already verified the escape syntax. Decoding can still
                        // fail on a lone surrogate. Defer that error to the object hook.
                        incompleteAt = objects.Count;
                        break;
                    }
                    if (key && !objects.Peek().Names.Add(value)) duplicates = true;
                    break;
            }
        }
        if (incompleteAt == 0) throw IncompletePair(number);
        if (!rootObject) throw new BadLineException($"Expected a JSON object on line {number}.");
        return duplicates;
    }

    static void WriteDistinct(Utf8JsonWriter writer, JsonElement value, CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        if (value.ValueKind == JsonValueKind.Object) {
            var fields = new OrderedDictionary(StringComparer.Ordinal);
            foreach (var field in value.EnumerateObject()) fields[field.Name] = field.Value;
            writer.WriteStartObject();
            foreach (string name in fields.Keys) {
                writer.WritePropertyName(name);
                WriteDistinct(writer, (JsonElement)fields[name], cancel);
            }
            writer.WriteEndObject();
        } else if (value.ValueKind == JsonValueKind.Array) {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteDistinct(writer, item, cancel);
            writer.WriteEndArray();
        } else {
            // In particular, leave integer digits and floating point exponents intact.
            value.WriteTo(writer);
        }
    }

    // Return an independent, untrimmed trainer example. The background result retains
    // only a few display strings from the first usable row, never the example itself.
    public static JsonElement? Example(JsonElement row, string kind, string column, string ask, string answer) {
        var messages = new List<(string Role, string Text)>();
        if (!Select(row, kind, column, ask, answer, messages, int.MaxValue)) return null;
        if (kind == "text") return row.GetProperty(column).Clone();
        var items = messages.ConvertAll(item => new { role = item.Role, content = item.Text });
        using var result = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(items));
        return result.RootElement.Clone();
    }

    static string Text(JsonElement row, string name) {
        if (!row.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        string text = value.GetString();
        return TrainPlan.IsBlank(text) ? null : text;
    }

    static bool Select(JsonElement row, string kind, string column, string ask, string answer,
                       List<(string Role, string Text)> messages, int limit) {
        if (row.ValueKind != JsonValueKind.Object) return false;
        if (kind == "pairs") {
            if (!TrainPlan.CanPassName(ask) || !TrainPlan.CanPassName(answer) || ask == answer) return false;
            string question = Text(row, ask), reply = Text(row, answer);
            if (question == null || reply == null) return false;
            messages.Add(("user", question));
            messages.Add(("assistant", reply));
            return true;
        }
        if (!TrainPlan.CanPassName(column)) return false;
        if (kind == "text") {
            string text = Text(row, column);
            if (text == null) return false;
            messages.Add((null, text));
            return true;
        }
        return kind == "chat" && row.TryGetProperty(column, out var chat) && Chat(chat, messages, limit);
    }

    static bool Message(JsonElement item, string roleKey, string textKey, out string role, out string text) {
        role = Text(item, roleKey);
        if (role == "human") role = "user";
        if (role == "gpt") role = "assistant";
        text = Text(item, textKey);
        return text != null && (role == "system" || role == "user" || role == "assistant");
    }

    static bool Chat(JsonElement value, List<(string Role, string Text)> messages, int limit) {
        if (value.ValueKind != JsonValueKind.Array) return false;
        bool user = false, assistant = false;
        foreach (var item in value.EnumerateArray()) {
            if (item.ValueKind != JsonValueKind.Object) return false;
            if (!Message(item, "role", "content", out var role, out var text) &&
                !Message(item, "from", "value", out role, out text)) return false;
            user |= role == "user";
            assistant |= role == "assistant";
            // A bad message anywhere invalidates even a complete-looking first exchange.
            if (messages != null && messages.Count < limit) messages.Add((role, text));
        }
        return user && assistant;
    }

    static IEnumerable<string> PlainRow(JsonElement row) {
        bool first = true;
        foreach (var field in row.EnumerateObject()) {
            if (!first) yield return ", ";
            first = false;
            yield return field.Name;
            yield return " = ";
            yield return field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() : field.Value.GetRawText();
        }
    }

    static string Clip(IEnumerable<string> parts) {
        var result = new StringBuilder(PreviewLength);
        int left = PreviewLength;
        foreach (string part in parts) {
            foreach (var scalar in part.EnumerateRunes()) {
                if (Rune.IsControl(scalar) || scalar.Value == 0x2028 || scalar.Value == 0x2029) result.Append(' ');
                else result.Append(scalar.ToString());
                if (--left == 0) return result.ToString();
            }
        }
        return result.ToString();
    }
}
