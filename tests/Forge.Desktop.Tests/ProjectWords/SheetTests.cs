using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The exact facts that a person reads before a send and before a save. They come from the review and the draft that Core uses.
public class SheetTests {
    private const string SendLead = "This sends the question and the text of the file one time.";
    private const string Replaces = "A new answer replaces the answer that is here now.", ReplacesOther = "The answer with the other profile goes away with it.";
    private const string ReplacesCase = "The case that is not saved goes away with it.", Stays = "The first answer stays.";
    private const string Starts = "Forge reads the file again. Windows can start Ubuntu for that.";
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] Always = {
        "The server gets the whole text of the file, the question, the name of the model and the rules for the answer.",
        "Forge does not add the name of the file or its folder.",
        "The server can keep all of it in its logs.",
        "Forge keeps the answer only in memory."
    };

    [Theory]
    [InlineData(true, "WSL, Ubuntu", "/shop")]
    [InlineData(false, "Windows", @"C:\Shop")]
    public async Task Send_ShowsEachFactOfTheReview(bool isWsl, string place, string folder) {
        WordsProject project = new();
        Assert.Null(project.Session.SetPort(8123));
        await project.ReviewAsync(isWsl);
        SendReview review = project.State.ToSend!;
        ProjectSheet sheet = ProjectWords.ForSend(review, project.State, isSecond: false, English);
        Assert.Equal(new ProjectFact[] {
            new("File", "Notes.md", false),
            new("Text of the file", "All 3 lines", false),
            new("Place", place, false),
            new("Folder", folder, false),
            new("Question", WordsProject.Question, false),
            new("Profile", "Concise", false),
            new("Model", "lamp-7b", false),
            new("Server", "127.0.0.1:8123", false),
            new("Address", "http://127.0.0.1:8123/v1/chat/completions", true),
            new("SHA-256 of the file", review.Source.Sha256, true),
            new("Exact text for the server", review.Body, true)
        }, sheet.Facts);
        Assert.Equal(("Send to the local model?", SendLead), (sheet.Title, sheet.Lead));
        string[] notes = isWsl ? [.. Always, Starts] : Always;
        Assert.Equal(notes, sheet.Notes.ToArray());
    }

    [Fact]
    public async Task Send_SaysWhatGoesOutAndWhatStays() {
        WordsProject project = new();
        await project.ReviewAsync();
        ProjectSheet sheet = ProjectWords.ForSend(project.State.ToSend!, project.State, isSecond: false, English);
        // The notes must stay true for the text that really goes out.
        await project.SendAsync();
        string sent = Assert.Single(project.Llama.Prompts);
        Assert.Equal(Assert.Single(sheet.Facts, fact => fact.Label == "Exact text for the server").Value, sent);
        foreach (string part in new[] { "1: One", "2: Two", "3: Three", "What is second?", "lamp-7b" }) Assert.Contains(part, sent);
        foreach (string part in new[] { "Notes.md", "shop", "Ubuntu" }) Assert.DoesNotContain(part, sent);
    }

    [Fact]
    public async Task Send_SaysWhatANewAnswerReplaces() {
        WordsProject project = new();
        await project.ReviewAsync();
        Assert.Equal(new[] { Starts }, Added(Notes()));
        await project.ReviewCaseAsync();
        Assert.Null(await project.Session.ReviewAsync());
        Assert.Equal(new[] { Replaces, ReplacesCase, Starts }, Added(Notes()));
        Assert.Null(await project.Session.ReviewOtherProfileAsync());
        await project.SendAsync();
        Assert.Null(await project.Session.ReviewAsync());
        Assert.Equal(new[] { Replaces, ReplacesOther, ReplacesCase, Starts }, Added(Notes()));
        // After a save the case is in its file.
        ProjectState saved = project.State with { ToSave = null };
        Assert.Equal(new[] { Replaces, ReplacesOther, Starts }, Added(ProjectWords.ForSend(saved.ToSend!, saved, isSecond: false, English).Notes));

        IReadOnlyList<string> Notes() => ProjectWords.ForSend(project.State.ToSend!, project.State, isSecond: false, English).Notes;
    }

    [Fact]
    public async Task SecondSend_NamesTheOtherProfileAndKeepsTheFirstAnswer() {
        WordsProject project = new();
        await project.ReviewCaseAsync();
        project.Session.SetQuestion("A draft for later");
        Assert.Null(await project.Session.ReviewOtherProfileAsync());
        ProjectSheet sheet = ProjectWords.ForSend(project.State.ToSend!, project.State, isSecond: true, English);
        Assert.Equal("Send again with the Explain profile?", sheet.Title);
        Assert.Equal(new ProjectFact[] {
            new("File", "Notes.md", false),
            new("Text of the file", "All 3 lines", false),
            new("Place", "WSL, Ubuntu", false),
            new("Folder", "/shop", false),
            new("Question", WordsProject.Question, false),
            new("Profile", "Explain", false),
            new("Model", "lamp-7b", false),
            new("Server", "127.0.0.1:8080", false),
            new("Address", "http://127.0.0.1:8080/v1/chat/completions", true),
            new("SHA-256 of the file", project.State.ToSend!.Source.Sha256, true),
            new("Exact text for the server", project.State.ToSend!.Body, true)
        }, sheet.Facts);
        Assert.Equal(SendLead, sheet.Lead);
        Assert.Equal(new[] { Stays, Starts }, Added(sheet.Notes));
    }

    [Theory]
    [InlineData(true, "WSL, Ubuntu", "/shop")]
    [InlineData(false, "Windows", @"C:\Shop")]
    public async Task Case_ShowsEachFactOfTheDraft(bool isWsl, string place, string folder) {
        const string destination = @"D:\My cases\Second line .forgecase";
        WordsProject project = new();
        await project.ReviewCaseAsync(isWsl);
        CaseDraft draft = project.State.ToSave!;
        ProjectSheet sheet = ProjectWords.ForCase(draft, destination, English);
        Assert.Equal(new ProjectFact[] {
            new("New file", destination, false),
            new("Question", WordsProject.Question, false),
            new("Expected answer", WordsProject.Expected, false),
            new("File", "Notes.md", false),
            new("Place", place, false),
            new("Folder", folder, false),
            new("Named lines", "2 to 3", false),
            new("Profile", "Concise", false),
            new("SHA-256 of the file", draft.Case.Sha256, false),
            new("Exact text of the case", draft.Text, true)
        }, sheet.Facts);
        Assert.Equal(("Save this case?", "This makes one new file with the facts below."), (sheet.Title, sheet.Lead));
    }

    [Fact]
    public async Task Case_SaysWhatItKeepsAndWhatItLeavesOut() {
        WordsProject project = new();
        await project.ReviewCaseAsync();
        CaseDraft draft = project.State.ToSave!;
        string[] notes = {
            "The case names the folder of the file. Think of that before you share it.",
            "Forge does not add the answer of the model, its name or the server.",
            "Forge never replaces a file that is there.",
            "A case gives no permission to read the file."
        };
        Assert.Equal(notes, ProjectWords.ForCase(draft, @"C:\Shop\Second.forgecase", English).Notes.ToArray());
        // The notes must stay true for the text that a save really writes.
        Assert.Contains("/shop", draft.Text);
        foreach (string part in new[] { WordsProject.Reply, "lamp-7b", "127.0.0.1" }) Assert.DoesNotContain(part, draft.Text);
    }

    // The longest texts that Core takes. A person must review all of them, not a shorter form.
    [Fact]
    public async Task LongestTexts_StayWhole() {
        string file = string.Concat(Enumerable.Range(1, ProjectLimits.SourceLines).Select(number => $"Line {number} {new string('x', 60)}\n"));
        string question = new string('q', ProjectLimits.QuestionCharacters - 1) + "?", expected = new string('e', ProjectLimits.ExpectedAnswerCharacters - 1) + ".";
        WordsProject project = new(file);
        project.Llama.Model = new string('m', 500);
        await project.ReviewAsync();
        project.Session.SetQuestion(question);
        Assert.Null(await project.Session.ReviewAsync());
        SendReview review = project.State.ToSend!;
        ProjectSheet send = ProjectWords.ForSend(review, project.State, isSecond: false, English);
        Assert.Equal((question, project.Llama.Model), (review.Question, review.Model));
        Assert.Equal(SendFacts(review, "All 400 lines"), send.Facts);
        await project.SendAsync();
        project.Session.ShowPassage(project.State.Answer!);
        Assert.Null(project.Session.ReviewCase(expected));
        CaseDraft draft = project.State.ToSave!;
        ProjectSheet save = ProjectWords.ForCase(draft, @"C:\a.forgecase", English);
        Assert.Equal((question, expected), (draft.Case.Question, draft.Case.ExpectedAnswer));
        Assert.Equal(CaseFacts(draft, @"C:\a.forgecase", "2 to 3"), save.Facts);
        Assert.Null(await project.Session.ReviewOtherProfileAsync());
        SendReview other = project.State.ToSend!;
        ProjectSheet second = ProjectWords.ForSend(other, project.State, isSecond: true, English);
        Assert.Equal(SendFacts(other, "All 400 lines"), second.Facts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LongestPlaces_StayWhole(bool isSecond) {
        string folder = "/" + new string('d', 700), name = new string('n', 200) + ".md", destination = @"C:\" + new string('c', 900) + ".forgecase";
        FileReference place = FileReference.ReadWsl("Ubuntu", $"{folder}/{name}", ".md");
        SourceSnapshot source = new(place, "one file", "One\n"u8.ToArray());
        SendReview review = new(source, WordsProject.Server(), "What is first?", AnswerProfile.Concise, isSecond);
        CaseDraft draft = new(new ProjectCase(place, source.Sha256, "What is first?", "One.", 1, 1, AnswerProfile.Concise));
        ProjectSheet send = ProjectWords.ForSend(review, new ProjectState { Source = source, ToSend = review }, isSecond, English), save = ProjectWords.ForCase(draft, destination, English);
        Assert.Equal((folder, name), (place.Folder, place.Name));
        Assert.Equal(SendFacts(review, "1 line"), send.Facts);
        Assert.Equal(CaseFacts(draft, destination, "1"), save.Facts);
    }

    [Fact]
    public async Task OneLine_IsNoRange() {
        WordsProject project = new();
        project.Llama.Reply = PretendLlama.Cited("Two.", 2, 2);
        await project.ReviewCaseAsync();
        Assert.Contains(new ProjectFact("Named lines", "2", false), ProjectWords.ForCase(project.State.ToSave!, @"C:\a.forgecase", English).Facts);
    }

    // Every fact of a review of a WSL file, whole and in the order of the sheet.
    private static ProjectFact[] SendFacts(SendReview review, string lines) => new ProjectFact[] {
        new("File", review.FileName, false),
        new("Text of the file", lines, false),
        new("Place", "WSL, Ubuntu", false),
        new("Folder", review.Source.Reference.Folder, false),
        new("Question", review.Question, false),
        new("Profile", review.Profile.ToString(), false),
        new("Model", review.Model, false),
        new("Server", $"127.0.0.1:{review.Port}", false),
        new("Address", $"http://127.0.0.1:{review.Port}/v1/chat/completions", true),
        new("SHA-256 of the file", review.Source.Sha256, true),
        new("Exact text for the server", review.Body, true)
    };

    private static ProjectFact[] CaseFacts(CaseDraft draft, string destination, string lines) => new ProjectFact[] {
        new("New file", destination, false),
        new("Question", draft.Case.Question, false),
        new("Expected answer", draft.Case.ExpectedAnswer, false),
        new("File", draft.Case.Source.Name, false),
        new("Place", "WSL, Ubuntu", false),
        new("Folder", draft.Case.Source.Folder, false),
        new("Named lines", lines, false),
        new("Profile", draft.Case.Profile.ToString(), false),
        new("SHA-256 of the file", draft.Case.Sha256, false),
        new("Exact text of the case", draft.Text, true)
    };

    // The notes of this one send. Every send has the same notes before them.
    private static string[] Added(IReadOnlyList<string> notes) {
        Assert.Equal(Always, notes.Take(Always.Length).ToArray());
        return notes.Skip(Always.Length).ToArray();
    }
}
