using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// The one small file that keeps a reviewed case: what goes in, where it can go, and what comes back.
// All sessions of the program share the limit of one read for each drive. So the test classes with real files on this drive take turns.
[Collection("Real files of one drive")]
public sealed class CaseRouteTests : IDisposable {
    private const string Rules = "A lamp can come back for 30 days.\nAfter 30 days, offer a repair.\n";
    private const string Good = """
        { "forgeCase": 1, "question": "How long?", "expectedAnswer": "30 days.",
          "source": { "place": "windows", "folder": "C:\\Shop", "name": "Returns.md", "sha256": "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff", "firstLine": 1, "lastLine": 2 },
          "profile": "concise" }
        """;
    private readonly OwnFolder _folder = new();
    private readonly PretendLlama _llama = new();
    private readonly ProjectRoute _route;

    public CaseRouteTests() {
        _folder.Write("Returns.md", Rules);
        _llama.Reply = PretendLlama.Cited("They can return it within 30 days.", 1, 1);
        _route = new ProjectRoute(_llama.Connect);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task ReviewCase_ShowsExactlyWhatTheSaveWrites() {
        string early = _route.ReviewCase("30 days.");
        await Reviewed();
        string text = _route.CaseText, saved = await _route.Save(_folder["lamp.forgecase"]);
        Assert.Equal(("NoAnswer", "done"), (early, saved));
        Assert.Equal(text, File.ReadAllText(_folder["lamp.forgecase"]));
        Assert.Equal(new[] { "Returns.md", "lamp.forgecase" }, Names());
        foreach (string kept in new[] { "How long can a lamp come back?", "30 days, then a repair.", "Returns.md" }) Assert.Contains(kept, text);
        foreach (string left in new[] { "within 30 days", "A lamp can", "lamp-7b", "8080", "b8000" }) Assert.DoesNotContain(left, text);
    }

    [Theory]
    [InlineData("", "NoExpectedAnswer")]
    [InlineData(" \n ", "NoExpectedAnswer")]
    [InlineData("a\0b", "NotText")]
    [InlineData("8001", "ExpectedAnswerTooLong")]
    [InlineData("8000", "done")]
    public async Task ReviewCase_NeedsAnAnswerThatFits(string expected, string wanted) {
        await Answered();
        _route.Passage();
        string review = _route.ReviewCase(expected.StartsWith("800") ? new string('x', int.Parse(expected)) : expected);
        Assert.Equal((wanted, wanted == "done"), (review, _route.CaseText.Length > 0));
    }

    [Theory]
    [InlineData("a name alone", "PathNotFull")]
    [InlineData("a share", "PathNotLocal")]
    [InlineData("a folder of Linux", "PathNotLocal")]
    [InlineData("a stream", "PathNotExact")]
    [InlineData("another type", "FileTypeNotAllowed")]
    [InlineData("no folder there", "FolderNotFound")]
    [InlineData("a folder with this name", "CaseExists")]
    [InlineData("a file with this name", "CaseExists")]
    public async Task Save_NamesWhyAPlaceIsNotTakenAndKeepsTheCase(string place, string wanted) {
        await Reviewed();
        _folder.Write("Old.forgecase", "Mine.");
        string text = _route.CaseText, bad = await _route.Save(Place(place));
        Assert.Equal((wanted, text, "Mine."), (bad, _route.CaseText, File.ReadAllText(_folder["Old.forgecase"])));
        int before = Names().Length;
        Assert.Equal(("done", text), (await _route.Save(_folder["New.forgecase"]), File.ReadAllText(_folder["New.forgecase"])));
        Assert.Equal(before + 1, Names().Length);
    }

    [Fact]
    public async Task Open_BringsBackTheFactsAndEndsTheWorkBefore() {
        await Reviewed();
        _folder.Write("good.forgecase", Good.Replace("concise", "explain"));
        int asked = _llama.Asked.Count;
        string opened = await _route.Open(_folder["good.forgecase"]);
        Assert.Equal(("done", "How long? | 30 days. | Returns.md 1-2 | NotChecked", "Windows: C:\\Shop"), (opened, _route.Case, _route.CasePlace));
        Assert.Equal(("How long?", "Explain", "no file", "no answer", "no review", ""), (_route.Question, _route.Profile, _route.File, _route.Answer, _route.Shown, _route.CaseText));
        Assert.Equal(asked, _llama.Asked.Count);
    }

    [Fact]
    public async Task Open_KeepsAPathOfLinuxAsText() {
        _folder.Write("linux.forgecase", Good.Replace("\"windows\", \"folder\": \"C:\\\\Shop\"", "\"wsl\", \"distribution\": \"Ubuntu\", \"folder\": \"/home/me\""));
        Assert.Equal(("done", "Ubuntu: /home/me", "no file"), (await _route.Open(_folder["linux.forgecase"]), _route.CasePlace, _route.File));
    }

    [Theory]
    [InlineData("\"forgeCase\": 1", "\"forgeCase\": 2", "CaseNotSupported")]
    [InlineData("\"forgeCase\": 1", "\"forgeCase\": \"1\"", "CaseUnclear")]
    [InlineData("\"forgeCase\": 1, ", "", "CaseUnclear")]
    [InlineData("\"question\": \"How long?\"", "\"question\": \"How long?\", \"question\": \"Who?\"", "CaseUnclear")]
    [InlineData("\"question\": \"How long?\", ", "", "CaseUnclear")]
    [InlineData("How long?", " ", "CaseUnclear")]
    [InlineData("\"30 days.\"", "null", "CaseUnclear")]
    [InlineData("\"concise\"", "\"concise\", \"reply\": \"30 days.\"", "CaseUnclear")]
    [InlineData("concise", "loud", "CaseUnclear")]
    [InlineData("concise", "Concise", "CaseUnclear")]
    [InlineData("\"firstLine\": 1", "\"firstLine\": 0", "CaseUnclear")]
    [InlineData("\"firstLine\": 1", "\"firstLine\": 3", "CaseUnclear")]
    [InlineData("\"lastLine\": 2", "\"lastLine\": 401", "CaseUnclear")]
    [InlineData("\"lastLine\": 2", "\"lastLine\": 2.5", "CaseUnclear")]
    [InlineData("\"Returns.md\"", "\"..\\\\Returns.md\"", "CaseUnclear")]
    [InlineData("Returns.md", "Returns.exe", "CaseUnclear")]
    [InlineData("C:\\\\Shop", "\\\\\\\\server\\\\shop", "CaseUnclear")]
    [InlineData("\"windows\"", "\"web\"", "CaseUnclear")]
    [InlineData("\"windows\"", "\"windows\", \"distribution\": \"Ubuntu\"", "CaseUnclear")]
    [InlineData("0011", "00", "CaseUnclear")]
    [InlineData("aabb", "AABB", "CaseUnclear")]
    [InlineData("{ \"forgeCase\"", "// A note.\n{ \"forgeCase\"", "CaseUnclear")]
    [InlineData("\"concise\" }", "\"concise\", }", "CaseUnclear")]
    [InlineData("\"concise\" }", "\"concise\" } {}", "CaseUnclear")]
    public async Task Open_RefusesAnUnclearCaseAndKeepsTheWork(string part, string instead, string wanted) {
        await Reviewed();
        string text = _route.CaseText, changed = Good.Replace(part, instead);
        Assert.NotEqual(Good, changed);
        _folder.Write("bad.forgecase", changed);
        string bad = await _route.Open(_folder["bad.forgecase"]);
        Assert.Equal((wanted, "no case", "Returns.md, 2 lines", "They can return it within 30 days. [1-1]", text), (bad, _route.Case, _route.File, _route.Answer, _route.CaseText));
    }

    [Theory]
    [InlineData("a name alone", "PathNotFull")]
    [InlineData("a share", "PathNotLocal")]
    [InlineData("another type", "FileTypeNotAllowed")]
    [InlineData("no folder there", "FileNotFound")]
    [InlineData("a folder with this name", "NotAPlainFile")]
    [InlineData("too large", "FileTooLarge")]
    [InlineData("another encoding", "NotUtf8")]
    public async Task Open_ReadsOnlyASmallLocalCaseFile(string place, string wanted) {
        _folder.Write("Large.forgecase", Good + new string(' ', 128 * 1024));
        File.WriteAllBytes(_folder["Latin.forgecase"], Encoding.Latin1.GetBytes(Good.Replace("Shop", "Caf" + (char)0xE9)));
        Assert.Equal((wanted, "no case"), (await _route.Open(Place(place)), _route.Case));
    }

    private string Place(string place) => place switch {
        "a name alone" => "lamp.forgecase",
        "a share" => "\\\\127.0.0.1\\c$\\lamp.forgecase",
        "a folder of Linux" => "\\\\wsl.localhost\\Ubuntu\\home\\me\\lamp.forgecase",
        "a stream" => _folder["Returns.md"] + ":lamp.forgecase",
        "another type" => _folder["lamp.json"],
        "no folder there" => Path.Combine(_folder.Path, "Nothing", "lamp.forgecase"),
        "a folder with this name" => Directory.CreateDirectory(_folder["Folder.forgecase"]).FullName,
        "a file with this name" => _folder["Old.forgecase"],
        "too large" => _folder["Large.forgecase"],
        "another encoding" => _folder["Latin.forgecase"],
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };

    private string[] Names() {
        string[] names = Array.ConvertAll(Directory.GetFileSystemEntries(_folder.Path), entry => Path.GetFileName(entry));
        Array.Sort(names, StringComparer.Ordinal);
        return names;
    }

    private async Task Answered() {
        await _route.Choose(_folder["Returns.md"]);
        _route.Ask("How long can a lamp come back?");
        await _route.Check();
        await _route.Review();
        await _route.Send();
    }

    private async Task Reviewed() {
        await Answered();
        _route.Passage();
        _route.ReviewCase("30 days, then a repair.");
    }
}
