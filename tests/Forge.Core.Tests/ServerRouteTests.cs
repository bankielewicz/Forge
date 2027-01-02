using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// What a llama.cpp server can say about itself and answer, and what a project does with it.
// All sessions of the program share the limit of one read for each drive. So the test classes with real files on this drive take turns.
[Collection("Real files of one drive")]
public sealed class ServerRouteTests : IDisposable {
    private const string Question = "How long can a lamp come back?";
    private const string Props = "GET /props", Models = "GET /v1/models", Chat = "POST /v1/chat/completions";
    private readonly OwnFolder _folder = new();
    private readonly PretendLlama _llama = new();
    private readonly ProjectRoute _route;

    public ServerRouteTests() {
        _folder.Write("Returns.md", "A lamp can come back for 30 days.\nAfter 30 days, offer a repair.\n");
        _llama.Reply = PretendLlama.Cited("30 days.", 1, 1);
        _route = new ProjectRoute(_llama.Connect);
    }

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Check_ShowsTheOneLoadedModelAndSendsNoPrompt() {
        string before = _route.Server, check = await _route.Check();
        Assert.Equal(("no server", "done", "lamp-7b, b8000-0a1b2c3d, 8192 tokens, port 8080"), (before, check, _route.Server));
        Assert.Equal(new[] { Props, Models }, _llama.Asked);
        Assert.Equal((0, 1), (_llama.Sends, _llama.Connections));
    }

    [Theory]
    [InlineData("nobody", "ServerNotFound")]
    [InlineData("loading", "ServerLoading")]
    [InlineData("model facts missing", "ServerLoading")]
    [InlineData("asleep", "ServerAsleep")]
    [InlineData("asleep or not", "ServerAnswerUnclear")]
    [InlineData("key", "ServerNeedsKey")]
    [InlineData("router", "ServerHasManyModels")]
    [InlineData("two models", "ServerHasManyModels")]
    [InlineData("no model", "ServerHasNoModel")]
    [InlineData("another program", "ServerNotLlama")]
    [InlineData("another owner", "ServerNotLlama")]
    [InlineData("moved", "ServerNotLlama")]
    [InlineData("broken", "ServerFailed")]
    [InlineData("words", "ServerAnswerUnclear")]
    [InlineData("said twice", "ServerAnswerUnclear")]
    [InlineData("endless", "ServerAnswerTooLarge")]
    public async Task Check_NamesWhyAServerCannotAnswer(string state, string wanted) {
        await _route.Check();
        Put(state);
        string bad = await _route.Check(), server = _route.Server;
        _llama.Instead.Clear();
        string good = await _route.Check();
        Assert.Equal((wanted, "no server", "done", 0), (bad, server, good, _llama.Sends));
    }

    [Theory]
    [InlineData("asleep", "ServerAsleep")]
    [InlineData("loading", "ServerLoading")]
    [InlineData("two models", "ServerHasManyModels")]
    [InlineData("key", "ServerNeedsKey")]
    [InlineData("nobody", "ServerNotFound")]
    public async Task Send_AsksTheServerForItsStateRightBeforeThePrompt(string state, string wanted) {
        await Ready();
        Put(state);
        string stopped = await _route.Send();
        Assert.Equal((wanted, 0, "no answer", Question, "no review"), (stopped, _llama.Sends, _route.Answer, _route.Question, _route.Shown));
        _llama.Instead.Clear();
        await _route.Check();
        await _route.Review();
        Assert.Equal(("done", 1, "30 days. [1-1]"), (await _route.Send(), _llama.Sends, _route.Answer));
    }

    [Fact]
    public async Task Send_ChecksPromptsAndChecksAgainOnOneConnection() {
        await Ready();
        int asked = _llama.Asked.Count, connections = _llama.Connections;
        await _route.Send();
        Assert.Equal(new[] { Props, Models, Chat, Props, Models }, _llama.Asked.Skip(asked));
        Assert.Equal(1, _llama.Connections - connections);
        Assert.All(_llama.Headers, header => Assert.Equal("http://127.0.0.1:8080", header));
    }

    [Theory]
    [InlineData("another model")]
    [InlineData("asleep")]
    public async Task Send_DropsAReplyWhenTheServerIsNotTheSameAfterIt(string change) {
        await Ready();
        _llama.BeforeReply = () => {
            if (change == "asleep") Put(change);
            else _llama.Parameters++;
            return Task.CompletedTask;
        };
        string changed = await _route.Send();
        Assert.Equal((change == "asleep" ? "ServerAsleep" : "ServerChanged", 1, "no answer", Question), (changed, _llama.Sends, _route.Answer, _route.Question));
        _llama.BeforeReply = null;
        _llama.Instead.Clear();
        await _route.Check();
        await _route.Review();
        Assert.Equal(("done", 2), (await _route.Send(), _llama.Sends));
    }

    [Fact]
    public async Task Send_TakesAnotherCreatedTimeAsTheSameModel() {
        await Ready();
        string before = _llama.Entry(), sent = await _route.Send();
        Assert.NotEqual(before, _llama.Entry());
        Assert.Equal(("done", "30 days. [1-1]"), (sent, _route.Answer));
    }

    [Fact]
    public async Task Send_SendsExactlyWhatTheReviewShows() {
        await Ready();
        string shown = _route.Shown, body = _route.Body;
        await _route.Send();
        string sent = Assert.Single(_llama.Prompts);
        Assert.Equal(("Returns.md, 2 lines | How long can a lamp come back? | lamp-7b | 127.0.0.1:8080 | Concise", body), (shown, sent));
        JsonNode all = JsonNode.Parse(sent)!;
        Assert.Equal("cache_prompt chat_template_kwargs max_tokens messages model response_format seed stream temperature",
            string.Join(' ', all.AsObject().Select(part => part.Key).Order(StringComparer.Ordinal)));
        Assert.Equal(("lamp-7b", 2), ((string?)all["model"], all["messages"]!.AsArray().Count));
        string user = (string?)all["messages"]![1]!["content"] ?? "";
        Assert.Contains("1: A lamp can come back for 30 days.\n2: After 30 days, offer a repair.\n", user);
        Assert.Contains(Question, user);
        foreach (string other in new[] { "Returns.md", Path.GetFileName(_folder.Path), "Projects" }) Assert.DoesNotContain(other, sent, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("cut off", "ReplyCutOff")]
    [InlineData("more than fits", "ReplyCutOff")]
    [InlineData("nothing", "ReplyEmpty")]
    [InlineData("spaces", "ReplyEmpty")]
    [InlineData("words", "ReplyUnclear")]
    [InlineData("no lines", "ReplyUnclear")]
    [InlineData("half a line", "ReplyUnclear")]
    [InlineData("a command", "ReplyUnclear")]
    [InlineData("a tool", "ReplyUnclear")]
    [InlineData("two replies", "ReplyUnclear")]
    [InlineData("line 0", "CitationOutside")]
    [InlineData("backwards", "CitationOutside")]
    [InlineData("line 3", "CitationOutside")]
    [InlineData("another name", "ServerChanged")]
    [InlineData("too little room", "ContextTooSmall")]
    [InlineData("broken", "ServerFailed")]
    [InlineData("endless", "ServerAnswerTooLarge")]
    public async Task Send_NamesWhyAReplyIsNoAnswerAndKeepsTheOneBefore(string reply, string wanted) {
        await Ready();
        await _route.Send();
        _route.Ask("And after that?");
        await _route.Review();
        Reply(reply);
        string bad = await _route.Send();
        Assert.Equal((wanted, "30 days. [1-1]", "And after that?", 2), (bad, _route.Answer, _route.Question, _llama.Sends));
        _llama.Instead.Clear();
        (_llama.Reply, _llama.Finish) = (PretendLlama.Cited("Offer a repair.", 2, 2), "stop");
        await _route.Check();
        await _route.Review();
        Assert.Equal(("done", "Offer a repair. [2-2]"), (await _route.Send(), _route.Answer));
    }

    [Fact]
    public async Task Port_IsTheOnlyChoiceAndNeedsANewCheck() {
        await Ready();
        string low = _route.Port(0), high = _route.Port(65536), kept = _route.Server;
        string other = _route.Port(9090), server = _route.Server, review = await _route.Review(), send = await _route.Send();
        Assert.Equal(("PortOutside", "PortOutside", "no server"), (low, high, kept));
        Assert.Equal(("done", "no server", "NoServer", "NotReviewed", 0), (other, server, review, send, _llama.Sends));
        await _route.Check();
        await _route.Review();
        Assert.Equal(("done", "http://127.0.0.1:9090"), (await _route.Send(), _llama.Headers.Last()));
    }

    private async Task Ready() {
        await _route.Choose(_folder["Returns.md"]);
        _route.Ask(Question);
        await _route.Check();
        await _route.Review();
    }

    private void Put(string state) {
        switch (state) {
            case "nobody": _llama.Instead[Props] = () => throw new HttpRequestException(HttpRequestError.ConnectionError, "Nobody listens."); break;
            case "loading": Say(Props, """{"error":{"code":503,"message":"Loading model","type":"unavailable_error"}}""", HttpStatusCode.ServiceUnavailable); break;
            case "model facts missing": Say(Models, PretendLlama.List("""{"id":"lamp-7b","object":"model","created":1,"owned_by":"llamacpp","meta":null}""")); break;
            case "asleep": Say(Props, _llama.Props(""","is_sleeping":true""")); break;
            case "asleep or not": Say(Props, _llama.Props(""","is_sleeping":"yes" """)); break;
            case "key": Say(Props, """{"error":{"code":401,"message":"Invalid API Key","type":"authentication_error"}}""", HttpStatusCode.Unauthorized); break;
            case "router": Say(Props, """{"role":"router","max_instances":4,"model_path":"none","default_generation_settings":{"params":{},"n_ctx":0}}"""); break;
            case "two models": Say(Models, PretendLlama.List(_llama.Entry(), _llama.Entry())); break;
            case "no model": Say(Models, PretendLlama.List()); break;
            case "another program": Say(Props, """{"error":{"code":404,"message":"File Not Found"}}""", HttpStatusCode.NotFound); break;
            case "another owner": Say(Models, PretendLlama.List(_llama.Entry().Replace("llamacpp", "somebody"))); break;
            case "moved": Say(Props, "", HttpStatusCode.Found); break;
            case "broken": Say(Props, """{"error":{"code":500,"message":"Failed"}}""", HttpStatusCode.InternalServerError); break;
            case "words": Say(Props, "Hello."); break;
            case "said twice": Say(Props, _llama.Props(""","total_slots":1""")); break;
            case "endless": Say(Props, _llama.Props($""","more":"{new string('x', 300_000)}" """)); break;
            default: throw new ArgumentOutOfRangeException(nameof(state));
        }
    }

    private void Reply(string reply) {
        switch (reply) {
            case "cut off": _llama.Finish = "length"; break;
            case "more than fits": Say(Chat, _llama.Completion().Replace("\"prompt_tokens\":90", "\"prompt_tokens\":8190")); break;
            case "nothing": _llama.Reply = ""; break;
            case "spaces": _llama.Reply = PretendLlama.Cited("  ", 1, 1); break;
            case "words": _llama.Reply = "30 days, see line 1."; break;
            case "no lines": _llama.Reply = """{"answer":"30 days."}"""; break;
            case "half a line": _llama.Reply = """{"answer":"30 days.","first_line":1.5,"last_line":2}"""; break;
            case "a command": _llama.Reply = """{"answer":"30 days.","first_line":1,"last_line":1,"command":"dir"}"""; break;
            case "a tool": Say(Chat, _llama.Completion(""","tool_calls":[{"id":"1","type":"function","function":{"name":"read","arguments":"{}"}}]""")); break;
            case "two replies": Say(Chat, _llama.Completion().Replace("\"choices\":[", "\"choices\":[{\"index\":1},")); break;
            case "line 0": _llama.Reply = PretendLlama.Cited("30 days.", 0, 1); break;
            case "backwards": _llama.Reply = PretendLlama.Cited("30 days.", 2, 1); break;
            case "line 3": _llama.Reply = PretendLlama.Cited("30 days.", 2, 3); break;
            case "another name": Say(Chat, _llama.Completion().Replace("lamp-7b", "lamp-8b")); break;
            case "too little room": Say(Chat, """{"error":{"code":400,"message":"The request is too long.","type":"exceed_context_size_error","n_prompt_tokens":9000,"n_ctx":8192}}""", HttpStatusCode.BadRequest); break;
            case "broken": Say(Chat, """{"error":{"code":500,"message":"Failed"}}""", HttpStatusCode.InternalServerError); break;
            case "endless": _llama.Reply = PretendLlama.Cited(new string('x', 300_000), 1, 1); break;
            default: throw new ArgumentOutOfRangeException(nameof(reply));
        }
    }

    private void Say(string path, string body, HttpStatusCode code = HttpStatusCode.OK) => _llama.Instead[path] = () => PretendLlama.Json(body, code);
}
