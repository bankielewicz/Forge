using System;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Forge.Core;

/// <summary>The facts that a person reviewed, and nothing else. A case names its file, but it gives no permission to read it.</summary>
public sealed class ProjectCase {
    private const int Version = 1;
    private static readonly JsonSerializerOptions Written = new() {
        WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal ProjectCase(FileReference source, string sha256, string question, string expectedAnswer, int firstLine, int lastLine, AnswerProfile profile) =>
        (Source, Sha256, Question, ExpectedAnswer, FirstLine, LastLine, Profile) = (source, sha256, question, expectedAnswer, firstLine, lastLine, profile);

    public FileReference Source { get; }

    /// <summary>The hash of the file at the time of the answer.</summary>
    public string Sha256 { get; }

    public string Question { get; }

    /// <summary>The answer that the person wrote or approved. The words of the model are in no case.</summary>
    public string ExpectedAnswer { get; }

    public int FirstLine { get; }
    public int LastLine { get; }
    public AnswerProfile Profile { get; }

    internal string ToText() => JsonSerializer.Serialize(new {
        forgeCase = Version,
        question = Question,
        expectedAnswer = ExpectedAnswer,
        source = new {
            place = Source.Distribution is null ? "windows" : "wsl",
            distribution = Source.Distribution,
            folder = Source.Folder,
            name = Source.Name,
            sha256 = Sha256,
            firstLine = FirstLine,
            lastLine = LastLine
        },
        profile = Profile == AnswerProfile.Concise ? "concise" : "explain"
    }, Written) + "\n";

    // The text of a case file. It must hold each name once and no other name, and only values that a person could give in the window too.
    internal static ProjectCase Read(byte[] bytes) {
        byte[] text = Encoding.UTF8.GetBytes(ProjectText.Decode(bytes));
        try {
            return ProjectText.ReadObject(text, ProjectProblem.CaseUnclear, ReadFacts);
        } catch (ProjectRefusal refusal) when (refusal.Problem != ProjectProblem.CaseNotSupported) {
            throw new ProjectRefusal(ProjectProblem.CaseUnclear);
        }
    }

    private static ProjectCase ReadFacts(JsonElement root) {
        if (root.GetProperty("forgeCase").GetInt32() != Version) throw new ProjectRefusal(ProjectProblem.CaseNotSupported);
        JsonElement source = root.GetProperty("source");
        string? distribution = Text(source, "place") switch { "windows" => null, "wsl" => Text(source, "distribution"), _ => throw Unclear() };
        CheckNames(root, "forgeCase", "question", "expectedAnswer", "source", "profile");
        CheckNames(source, ["place", .. distribution is null ? Array.Empty<string>() : ["distribution"], "folder", "name", "sha256", "firstLine", "lastLine"]);
        string sha256 = Text(source, "sha256");
        int first = source.GetProperty("firstLine").GetInt32(), last = source.GetProperty("lastLine").GetInt32();
        if (sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigitLower) || first < 1 || last < first || last > ProjectLimits.SourceLines) throw Unclear();
        return new ProjectCase(
            Place(distribution, Text(source, "folder"), Text(source, "name")), sha256,
            ProjectText.Take(Text(root, "question"), ProjectLimits.QuestionCharacters, ProjectProblem.NoQuestion, ProjectProblem.QuestionTooLong),
            ProjectText.Take(Text(root, "expectedAnswer"), ProjectLimits.ExpectedAnswerCharacters, ProjectProblem.NoExpectedAnswer, ProjectProblem.ExpectedAnswerTooLong),
            first, last,
            Text(root, "profile") switch { "concise" => AnswerProfile.Concise, "explain" => AnswerProfile.Explain, _ => throw Unclear() });
    }

    // The saved place, by the same rules as a chosen one. This only reads the text. It does not look for the file.
    private static FileReference Place(string? distribution, string folder, string name) {
        char mark = distribution is null ? '\\' : '/';
        string path = folder.EndsWith(mark) ? folder + name : folder + mark + name;
        FileReference place = distribution is null ? ProjectFiles.Source(path) : ProjectFiles.Source(distribution, path);
        return (place.Distribution, place.Folder, place.Name) == (distribution, folder, name) ? place : throw Unclear();
    }

    private static void CheckNames(JsonElement part, params string[] names) {
        if (part.EnumerateObject().Count() != names.Length || !names.All(name => part.TryGetProperty(name, out _))) throw Unclear();
    }

    private static string Text(JsonElement part, string name) => part.GetProperty(name).GetString() ?? throw Unclear();

    private static ProjectRefusal Unclear() => new(ProjectProblem.CaseUnclear);
}
