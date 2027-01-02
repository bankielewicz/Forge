using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Forge.Core;

// The rules for each text that a project takes, from a file, a person or a server.
internal static class ProjectText {
    private static readonly UTF8Encoding Utf8Only = new(false, throwOnInvalidBytes: true);
    private static readonly JsonDocumentOptions OnceAndWhole = new() { AllowDuplicateProperties = false };

    // The text of a file. A mark for UTF-8 at the start is no part of it.
    public static string Decode(ReadOnlySpan<byte> bytes) {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        try {
            return Utf8Only.GetString(bytes);
        } catch (DecoderFallbackException) {
            throw new ProjectRefusal(ProjectProblem.NotUtf8);
        }
    }

    // No signs that do not show, except a tab and the ends of lines, and no half of a letter.
    public static bool IsPlain(string text) => text.All(c => !char.IsControl(c) || c is '\t' or '\r' or '\n') && !HasHalfLetters(text);

    public static bool HasHalfLetters(string text) {
        for (int i = 0; i < text.Length; i++) {
            if (!char.IsSurrogate(text[i])) continue;
            if (i + 1 == text.Length || !char.IsSurrogatePair(text[i], text[++i])) return true;
        }
        return false;
    }

    // What a person typed, whole and as it is.
    public static string Take(string? text, int most, ProjectProblem nothing, ProjectProblem tooLong) {
        if (string.IsNullOrWhiteSpace(text)) throw new ProjectRefusal(nothing);
        if (text.Length > most) throw new ProjectRefusal(tooLong);
        return IsPlain(text) ? text : throw new ProjectRefusal(ProjectProblem.NotText);
    }

    // One JSON object from outside. A name that comes twice, a missing part or a part of another kind makes all of it unclear.
    public static T ReadObject<T>(byte[] bytes, ProjectProblem unclear, Func<JsonElement, T> read) {
        if (!Utf8.IsValid(bytes)) throw new ProjectRefusal(unclear);
        try {
            using JsonDocument document = JsonDocument.Parse(bytes, OnceAndWhole);
            return document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : throw new ProjectRefusal(unclear);
        } catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or System.Collections.Generic.KeyNotFoundException) {
            throw new ProjectRefusal(unclear);
        }
    }
}
