using System.Collections.Generic;
using System.Globalization;
using Forge.Core;

namespace Forge.Desktop;

// One exact value with its name. A detail is only for the Developer layout.
internal sealed record ProjectFact(string Label, string Value, bool IsDetail);

// All that a person reads before a send or a save. Each value comes from the review or the draft that Core uses.
internal sealed record ProjectSheet(string Title, string Lead, IReadOnlyList<ProjectFact> Facts, IReadOnlyList<string> Notes) {
    // Comes before anything starts in WSL. It names the distribution and the whole path, what runs there, and each time that it runs.
    public static ProjectSheet ForRead(WslRead read) => new(
        "Read this file with WSL?",
        "Use only a distribution you trust. Forge may start it and run a small C# reader with .NET 10. Forge starts the reader without a shell.",
        new ProjectFact[] { new("Distribution", read.Distribution, false), new("File", read.Path, false) },
        new[] { "Forge reads this file again at review, before it sends your question and after the reply. It sends nothing now." });

    public static ProjectSheet ForSend(SendReview review, ProjectState state, bool isSecond, CultureInfo culture) {
        FileReference file = review.Source.Reference;
        string server = string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{review.Port}");
        var notes = new List<string> {
            "The server gets the whole text of the file, the question, the name of the model and the rules for the answer.",
            "Forge does not add the name of the file or its folder.",
            "The server can keep all of it in its logs.",
            "Forge keeps the answer only in memory."
        };
        if (isSecond) {
            notes.Add("The first answer stays.");
        } else if (state.Answer is not null) {
            notes.Add("A new answer replaces the answer that is here now.");
            if (state.OtherAnswer is not null) notes.Add("The answer with the other profile goes away with it.");
            if (state.ToSave is not null) notes.Add("The case that is not saved goes away with it.");
        }
        bool byReader = review.Source.IsFromWslReader;
        if (file.Distribution is { } distribution) notes.Add(byReader ? ProjectWords.ReaderStarts(distribution) : $"Forge reads the file again. Windows can start {distribution} for that.");
        ProjectFact[] reader = byReader ? [new("Reader", $"WSL · {file.Distribution}", false)] : [];
        return new ProjectSheet(
            isSecond ? $"Send again with the {review.Profile} profile?" : "Send to the local model?",
            "This sends the question and the text of the file one time.",
            [
                .. reader,
                new("File", review.FileName, false),
                new("Text of the file", review.LineCount == 1 ? "1 line" : $"All {review.LineCount.ToString("N0", culture)} lines", false),
                new("Place", Place(file), false),
                new("Folder", file.Folder, false),
                new("Question", review.Question, false),
                new("Profile", review.Profile.ToString(), false),
                new("Model", review.Model, false),
                new("Server", server, false),
                new("Address", $"http://{server}/v1/chat/completions", true),
                new("SHA-256 of the file", review.Source.Sha256, true),
                new("Exact text for the server", review.Body, true)
            ],
            notes);
    }

    public static ProjectSheet ForCase(CaseDraft draft, string destination, CultureInfo culture) {
        ProjectCase kept = draft.Case;
        string first = kept.FirstLine.ToString("N0", culture), last = kept.LastLine.ToString("N0", culture);
        return new ProjectSheet(
            "Save this case?",
            "This makes one new file with the facts below.",
            new ProjectFact[] {
                new("New file", destination, false),
                new("Question", kept.Question, false),
                new("Expected answer", kept.ExpectedAnswer, false),
                new("File", kept.Source.Name, false),
                new("Place", Place(kept.Source), false),
                new("Folder", kept.Source.Folder, false),
                new("Named lines", first == last ? first : $"{first} to {last}", false),
                new("Profile", kept.Profile.ToString(), false),
                new("SHA-256 of the file", kept.Sha256, false),
                new("Exact text of the case", draft.Text, true)
            },
            new[] {
                "The case names the folder of the file. Think of that before you share it.",
                "Forge does not add the answer of the model, its name or the server.",
                "Forge never replaces a file that is there.",
                "A case gives no permission to read the file."
            });
    }

    private static string Place(FileReference file) => file.Distribution is null ? "Windows" : $"WSL, {file.Distribution}";
}
