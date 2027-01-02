using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// Real files of this test, the real file, server and case code, and a server that exists only in this process.
// All sessions of the program share the limit of one read for each drive. So the test classes with real files on this drive take turns.
[Collection("Real files of one drive")]
public sealed class ProjectRouteTests : IDisposable {
    private const string Rules = "# Returns\n\nA lamp can come back for 30 days.\nAfter 30 days, offer a repair.\nShipping is never paid back.\n";
    private const string Question = "Can a lamp come back after six weeks?";
    private const string Expected = "No. Offer a repair.";
    private readonly OwnFolder _folder = new();
    private readonly PretendLlama _llama = new();
    private readonly ProjectRoute _route;

    public ProjectRouteTests() {
        _folder.Write("Returns.md", Rules);
        _route = new ProjectRoute(_llama.Connect);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Choose_ShowsTheFileAndAsksNobody() {
        await _route.Choose(Place("Returns.md"));
        await _route.Choose(Place("Nothing.md"));
        Assert.Equal(("Returns.md, 5 lines", "no answer", 0), (_route.File, _route.Answer, _llama.Asked.Count));
    }

    [Fact]
    public async Task Send_GivesOneAnswerWithItsLines() {
        await Ready();
        string first = await _route.Send(), second = await _route.Send();
        Assert.Equal(("No. After 30 days, offer a repair. [4-4]", "done", "NotReviewed", 1), (_route.Answer, first, second, _llama.Sends));
        Assert.Equal(" 2 \n 3 A lamp can come back for 30 days.\n>4 After 30 days, offer a repair.\n 5 Shipping is never paid back.\n", _route.Passage());
    }

    [Fact]
    public async Task Send_NeedsAReviewOfThisQuestion() {
        await Ready();
        _route.Ask("Who pays for shipping?");
        string old = await _route.Send();
        int before = _llama.Sends;
        await _route.Review();
        string anew = await _route.Send();
        Assert.Equal(("NotReviewed", 0, "done", 1, "Who pays for shipping?"), (old, before, anew, _llama.Sends, _route.Question));
        Assert.Contains("Who pays for shipping?", _llama.Prompts.Single());
        Assert.DoesNotContain(Question, _llama.Prompts.Single());
    }

    [Fact]
    public async Task Send_StopsWhenTheFileChanged() {
        await Ready();
        File.WriteAllText(Place("Returns.md"), Rules.Replace("30", "60"));
        string changed = await _route.Send();
        Assert.Equal(("SourceChanged", 0, Question, "no file"), (changed, _llama.Sends, _route.Question, _route.File));
        int asked = _llama.Asked.Count;
        await _route.Choose(Place("Returns.md"));
        string shown = _route.Shown, revived = await _route.Send();
        Assert.Equal(("no review", "NotReviewed", 0), (shown, revived, _llama.Sends));
        await NothingIsApproved(asked);
        await _route.Review();
        Assert.Equal(("done", 1), (await _route.Send(), _llama.Sends));
    }

    [Fact]
    public async Task Send_StopsWhenAnotherModelAnswers() {
        await Ready();
        _llama.Parameters++;
        string changed = await _route.Send();
        Assert.Equal(("ServerChanged", 0, Question), (changed, _llama.Sends, _route.Question));
        await _route.Check();
        await _route.Review();
        Assert.Equal(("done", 1), (await _route.Send(), _llama.Sends));
    }

    [Fact]
    public async Task Reply_OutsideTheFileIsNoAnswer() {
        await Ready();
        _llama.Reply = PretendLlama.Cited("Yes.", 5, 6);
        string outside = await _route.Send();
        Assert.Equal(("CitationOutside", "no answer", Question), (outside, _route.Answer, _route.Question));
        _llama.Reply = PretendLlama.Cited("Never.", 5, 5);
        await _route.Review();
        await _route.Send();
        Assert.Equal(("Never. [5-5]", 2), (_route.Answer, _llama.Sends));
    }

    [Fact]
    public async Task Stop_DropsALateReply() {
        await Ready();
        TaskCompletionSource asked = new(), late = new();
        _llama.BeforeReply = () => { asked.SetResult(); return late.Task; };
        Task<string> send = _route.Send();
        await Task.WhenAny(asked.Task, send);
        _route.Stop();
        late.TrySetResult();
        Assert.Equal(("Stopped", "no answer", Question, 1), (await send, _route.Answer, _route.Question, _llama.Sends));
        _llama.BeforeReply = null;
        await _route.Review();
        Assert.Equal(("done", 2), (await _route.Send(), _llama.Sends));
    }

    [Fact]
    public async Task SaveCase_WritesTheReviewedFactsAndNeverOverAFile() {
        await Ready();
        await _route.Send();
        string unseen = _route.ReviewCase(Expected);
        _route.Passage();
        string seen = _route.ReviewCase(Expected), saved = await _route.Save(Place("lamp.forgecase"));
        _route.ReviewCase("Something else.");
        string again = await _route.Save(Place("lamp.forgecase"));
        Assert.Equal(("PassageNotSeen", "done", "done", "CaseExists"), (unseen, seen, saved, again));
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Rules)));
        JsonNode wanted = new JsonObject {
            ["forgeCase"] = 1, ["question"] = Question, ["expectedAnswer"] = Expected,
            ["source"] = new JsonObject { ["place"] = "windows", ["folder"] = _folder.Path, ["name"] = "Returns.md", ["sha256"] = hash, ["firstLine"] = 4, ["lastLine"] = 4 },
            ["profile"] = "concise"
        };
        Assert.Equal(wanted.ToJsonString(), JsonNode.Parse(File.ReadAllText(Place("lamp.forgecase")))!.ToJsonString());
    }

    [Fact]
    public async Task OpenCase_RestoresTheFactsAndNoPermission() {
        await Ready();
        await _route.Send();
        _route.Passage();
        _route.ReviewCase(Expected);
        await _route.Save(Place("lamp.forgecase"));
        File.Delete(Place("Returns.md"));
        PretendLlama quiet = new();
        ProjectRoute later = new(quiet.Connect);
        string opened = await later.Open(Place("lamp.forgecase"));
        Assert.Equal(("done", $"{Question} | {Expected} | Returns.md 4-4 | NotChecked", "no file", "no answer", 0),
            (opened, later.Case, later.File, later.Answer, quiet.Asked.Count));
        Assert.Equal("NoSource", await later.Review());
        File.WriteAllText(Place("Returns.md"), Rules + "New.\n");
        await later.Choose(Place("Returns.md"));
        string other = later.Case;
        File.WriteAllText(Place("Returns.md"), Rules);
        await later.Choose(Place("Returns.md"));
        Assert.EndsWith("OtherContent", other);
        Assert.EndsWith("SameContent", later.Case);
        Assert.Empty(quiet.Asked);
    }

    [Fact]
    public async Task OtherProfile_NeedsItsOwnSendAndGoesBackWithoutOne() {
        await Ready();
        await _route.Send();
        int answered = _llama.Asked.Count;
        string early = await _route.ReviewOther(), unsent = await _route.Send();
        Assert.Equal(("CaseNotReviewed", "NotReviewed", "no answer", 1), (early, unsent, _route.OtherAnswer, _llama.Sends));
        _route.Passage();
        Assert.Equal("done", _route.ReviewCase(Expected));
        _llama.Reply = PretendLlama.Cited("After 30 days the rules offer a repair, so the lamp stays with the customer.", 3, 4);
        Assert.Equal("done", await _route.ReviewOther());
        Assert.Equal(answered, _llama.Asked.Count);
        int reviewed = _llama.Sends;
        await _route.Send();
        int asked = _llama.Asked.Count;
        // Use ends a review that is still open. Restore brings its profile back, but not the review.
        await _route.Review();
        string open = _route.Shown, text = _route.CaseText;
        string before = _route.Profile, use = _route.UseOther(), after = _route.Profile, used = _route.Shown, restore = _route.Restore();
        string back = _route.Shown, revived = await _route.Send();
        Assert.Equal(("No. After 30 days, offer a repair. [4-4]", "After 30 days the rules offer a repair, so the lamp stays with the customer. [3-4]"), (_route.Answer, _route.OtherAnswer));
        Assert.Equal((1, 2, "Concise", "done", "Explain", "done", "Concise"), (reviewed, _llama.Sends, before, use, after, restore, _route.Profile));
        Assert.Equal(asked, _llama.Asked.Count);
        Assert.NotEqual(_llama.Prompts[0], _llama.Prompts[1]);
        Assert.Equal(WithoutInstruction(_llama.Prompts[0]), WithoutInstruction(_llama.Prompts[1]));
        Assert.Equal(("Concise", "Explain"), (Direction(_llama.Prompts[0]), Direction(_llama.Prompts[1])));
        Assert.EndsWith(" | Concise", open);
        Assert.Equal(("no review", "no review", "NotReviewed", text), (used, back, revived, _route.CaseText));
        await NothingIsApproved(asked);
    }

    [Fact]
    public async Task OtherProfile_FailureKeepsTheAnswerTheCaseAndTheProfile() {
        await Ready();
        await _route.Send();
        _route.Passage();
        _route.ReviewCase(Expected);
        string text = _route.CaseText, review = await _route.ReviewOther();
        _llama.Reply = PretendLlama.Cited("Yes.", 9, 9);
        string failed = await _route.Send();
        Assert.Equal(("done", "CitationOutside", "No. After 30 days, offer a repair. [4-4]", "no answer", "Concise"), (review, failed, _route.Answer, _route.OtherAnswer, _route.Profile));
        Assert.Equal(("NoOtherAnswer", "NoOtherProfile", text), (_route.UseOther(), _route.Restore(), _route.CaseText));
        Assert.Equal("done", await _route.Save(Place("lamp.forgecase")));
    }

    // After a change, the bytes from before are not enough. The person must choose the file again. The first answer, its lines
    // and its case stay, so the first question never has to go out a second time.
    [Fact]
    public async Task OtherProfile_NeedsTheSameFile() {
        await Ready();
        await _route.Send();
        int asked = _llama.Asked.Count;
        string passage = _route.Passage();
        _route.ReviewCase(Expected);
        string text = _route.CaseText;
        // A review of the first bytes is open when the file changes.
        Assert.Equal("done", await _route.ReviewOther());
        _folder.Write("Returns.md", Rules + "New.\n");
        string changed = await _route.ReviewOther(), send = await _route.Send();
        Assert.Equal(("SourceChanged", "NotReviewed", 1, "No. After 30 days, offer a repair. [4-4]"), (changed, send, _llama.Sends, _route.Answer));
        _folder.Write("Returns.md", Rules);
        string again = await _route.ReviewOther(), resend = await _route.Send();
        Assert.Equal(("NoSource", "NotReviewed", "no file", "no review", 1), (again, resend, _route.File, _route.Shown, _llama.Sends));
        Assert.Equal((Question, "No. After 30 days, offer a repair. [4-4]", "no answer", "Concise", passage, text),
            (_route.Question, _route.Answer, _route.OtherAnswer, _route.Profile, _route.Passage(), _route.CaseText));
        // The same bytes in another file, and other bytes in the same file, are not the file of the first answer.
        await _route.Choose(_folder.Write("Copy.md", Rules));
        await NothingIsApproved(asked);
        string copy = await _route.ReviewOther(), copySend = await _route.Send();
        await _route.Choose(_folder.Write("Returns.md", Rules + "New.\n"));
        await NothingIsApproved(asked);
        string other = await _route.ReviewOther(), otherSend = await _route.Send();
        Assert.Equal(("SourceChanged", "NotReviewed", "SourceChanged", "NotReviewed", 1), (copy, copySend, other, otherSend, _llama.Sends));
        await _route.Choose(_folder.Write("Returns.md", Rules));
        string chosen = _route.Shown, early = await _route.Send();
        Assert.Equal(("no review", "NotReviewed", "no answer", 1, asked), (chosen, early, _route.OtherAnswer, _llama.Sends, _llama.Asked.Count));
        Assert.Equal("done", await _route.ReviewOther());
        Assert.Equal(("Returns.md, 5 lines | Can a lamp come back after six weeks? | lamp-7b | 127.0.0.1:8080 | Explain", 1), (_route.Shown, _llama.Sends));
        Assert.Equal((Question, "No. After 30 days, offer a repair. [4-4]", "Concise", passage, text), (_route.Question, _route.Answer, _route.Profile, _route.Passage(), _route.CaseText));
        // The same choice once more ends the open review. Only a new review brings one.
        await _route.Choose(Place("Returns.md"));
        string ended = _route.Shown, revived = await _route.Send();
        Assert.Equal(("no review", "NotReviewed", "no answer", 1, asked), (ended, revived, _route.OtherAnswer, _llama.Sends, _llama.Asked.Count));
        await NothingIsApproved(asked);
    }

    // Concise is only the first offer. A person can start with Explain and compare it with Concise later.
    [Fact]
    public async Task Profile_CanBeExplainBeforeTheFirstSend() {
        string first = _route.Profile;
        await Ready();
        int ready = _llama.Asked.Count;
        string concise = _route.Shown, choose = _route.ChooseOther(), chosen = _route.Shown, old = await _route.Send();
        Assert.Equal(("Concise", "done", "Explain", "NotReviewed", "no review", 0), (first, choose, _route.Profile, old, _route.Shown, _llama.Sends));
        Assert.EndsWith(" | Concise", concise);
        Assert.Equal("no review", chosen);
        await _route.Review();
        Assert.EndsWith(" | Explain", _route.Shown);
        // Concise does not bring the first review back, and Explain does not bring back the second one.
        string away = _route.ChooseOther(), between = _route.Shown, again = _route.ChooseOther(), shown = _route.Shown, revived = await _route.Send();
        Assert.Equal(("done", "done", "Explain", "no review", "NotReviewed", 0), (away, again, _route.Profile, shown, revived, _llama.Sends));
        Assert.Equal("no review", between);
        await NothingIsApproved(ready);
        await _route.Review();
        string send = await _route.Send(), early = await _route.ReviewOther();
        Assert.Equal(("done", "No. After 30 days, offer a repair. [4-4]", "CaseNotReviewed", 1), (send, _route.Answer, early, _llama.Sends));
        Assert.Contains(">4 After 30 days, offer a repair.", _route.Passage());
        Assert.Equal("done", _route.ReviewCase(Expected));
        Assert.Equal("explain", (string?)JsonNode.Parse(_route.CaseText)!["profile"]);
        _llama.Reply = PretendLlama.Cited("No. Offer a repair instead.", 4, 4);
        string review = await _route.ReviewOther(), trial = _route.Shown;
        int reviewed = _llama.Sends;
        string second = await _route.Send();
        int asked = _llama.Asked.Count;
        await _route.Review();
        string open = _route.Shown, text = _route.CaseText;
        Assert.Equal(("done", 1, "done", 2), (review, reviewed, second, _llama.Sends));
        Assert.EndsWith(" | Concise", trial);
        Assert.Equal(("No. After 30 days, offer a repair. [4-4]", "No. Offer a repair instead. [4-4]", "Explain"), (_route.Answer, _route.OtherAnswer, _route.Profile));
        string use = _route.UseOther(), used = _route.Profile, gone = _route.Shown, refused = await _route.Send(), restore = _route.Restore();
        string back = _route.Shown, resend = await _route.Send();
        Assert.Equal(("done", "Concise", "done", "Explain"), (use, used, restore, _route.Profile));
        Assert.Equal((2, asked), (_llama.Sends, _llama.Asked.Count));
        Assert.EndsWith(" | Explain", open);
        Assert.Equal(("no review", "NotReviewed", "no review", "NotReviewed"), (gone, refused, back, resend));
        await NothingIsApproved(asked);
        Assert.Equal(("No. After 30 days, offer a repair. [4-4]", "No. Offer a repair instead. [4-4]", text), (_route.Answer, _route.OtherAnswer, _route.CaseText));
        Assert.Equal(("Explain", "Concise"), (Direction(_llama.Prompts[0]), Direction(_llama.Prompts[1])));
        Assert.NotEqual(_llama.Prompts[0], _llama.Prompts[1]);
        Assert.Equal(WithoutInstruction(_llama.Prompts[0]), WithoutInstruction(_llama.Prompts[1]));
        Assert.All(_llama.Prompts, prompt => Assert.DoesNotContain(Expected, prompt));
    }

    [Theory]
    [InlineData("", "NoQuestion")]
    [InlineData(" \t ", "NoQuestion")]
    [InlineData("a\0b", "NotText")]
    [InlineData("2001", "QuestionTooLong")]
    [InlineData("2000", "done")]
    public async Task Review_NeedsAQuestionThatFits(string question, string wanted) {
        await Ready();
        _route.Ask(question.StartsWith("200") ? new string('x', int.Parse(question)) : question);
        Assert.Equal((wanted, wanted == "done"), (await _route.Review(), _route.Shown != "no review"));
    }

    // No review is there before and after a send, the send is refused, and nobody was asked since the count.
    private async Task NothingIsApproved(int asked) {
        string shown = _route.Shown, send = await _route.Send();
        Assert.Equal(("no review", "NotReviewed", "no review", asked), (shown, send, _route.Shown, _llama.Asked.Count));
    }

    // The direction that the system message of a prompt gives. Both or none of the two is unclear.
    private static string Direction(string prompt) {
        JsonNode system = JsonNode.Parse(prompt)!["messages"]![0]!;
        Assert.Equal("system", (string?)system["role"]);
        string text = (string?)system["content"] ?? "";
        bool concise = text.Contains("Answer concisely.", StringComparison.Ordinal), explain = text.Contains("Explain the answer.", StringComparison.Ordinal);
        return concise == explain ? "unclear" : concise ? "Concise" : "Explain";
    }

    private static string WithoutInstruction(string prompt) {
        JsonNode all = JsonNode.Parse(prompt)!;
        Assert.Equal("system", (string?)all["messages"]![0]!["role"]);
        all["messages"]![0]!["content"] = "";
        return all.ToJsonString();
    }

    private async Task Ready() {
        await _route.Choose(Place("Returns.md"));
        _route.Ask(Question);
        await _route.Check();
        await _route.Review();
    }

    private string Place(string name) => _folder[name];
}
