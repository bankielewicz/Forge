using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// Time, size and the one connection. What a server says is in ServerRouteTests.
public class ModelServerTests {
    private const string Props = "GET /props", Models = "GET /v1/models", Chat = "POST /v1/chat/completions";
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(50), Long = TimeSpan.FromMinutes(1);
    private static readonly Func<CancellationToken, Task> Go = _ => Task.CompletedTask;
    private readonly PretendLlama _llama = new();

    [Fact]
    public async Task Check_EndsWhenNobodyAnswersInTime() =>
        Assert.Equal(ProjectProblem.ServerTooSlow, await Refused(new ModelServer(_ => new Silent(), Short, Long).CheckAsync(8080, CancellationToken.None)));

    [Fact]
    public async Task Check_EndsAtOnceWhenThePersonStops() {
        using CancellationTokenSource stop = new();
        Task check = new ModelServer(_ => new Silent(), Long, Long).CheckAsync(8080, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
    }

    [Fact]
    public async Task Ask_EndsWhenTheReplyDoesNotComeInTime() {
        ServerFacts facts = await Server(Long).CheckAsync(8080, CancellationToken.None);
        _llama.BeforeReply = () => new TaskCompletionSource().Task;
        Assert.Equal(ProjectProblem.ServerTooSlow, await Refused(Server(Short).AskAsync(facts, "{}", Go, CancellationToken.None)));
    }

    [Fact]
    public async Task Ask_NamesAConnectionThatBreaks() {
        ServerFacts facts = await Server(Long).CheckAsync(8080, CancellationToken.None);
        _llama.Instead[Chat] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless(1000)) };
        Assert.Equal(ProjectProblem.ServerLost, await Refused(Server(Long).AskAsync(facts, "{}", Go, CancellationToken.None)));
        _llama.Instead[Chat] = () => throw new HttpRequestException(HttpRequestError.ResponseEnded, "It ended.");
        Assert.Equal(ProjectProblem.ServerLost, await Refused(Server(Long).AskAsync(facts, "{}", Go, CancellationToken.None)));
    }

    [Fact]
    public async Task Check_ReadsNoMoreThanItsLimit() {
        Endless endless = new(int.MaxValue);
        _llama.Instead[Props] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(endless) };
        Assert.Equal(ProjectProblem.ServerAnswerTooLarge, await Refused(Server(Long).CheckAsync(8080, CancellationToken.None)));
        Assert.InRange(endless.Given, ProjectLimits.ProbeBytes + 1, ProjectLimits.ProbeBytes + 100_000);
    }

    [Theory]
    [InlineData(new byte[] { 0x7B, 0x22, 0xFF, 0x22, 0x3A, 0x31, 0x7D })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x7B, 0x00, 0x7D, 0x00 })]
    [InlineData(new byte[] { 0x5B, 0x5D })]
    [InlineData(new byte[0])]
    public async Task Check_TakesOnlyAWholeObjectInUtf8(byte[] body) {
        _llama.Instead[Props] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        Assert.Equal(ProjectProblem.ServerAnswerUnclear, await Refused(Server(Long).CheckAsync(8080, CancellationToken.None)));
    }

    [Theory]
    [InlineData("created", true)]
    [InlineData("path", false)]
    [InlineData("template", false)]
    [InlineData("context", false)]
    [InlineData("slots", false)]
    [InlineData("build", false)]
    [InlineData("size", false)]
    public async Task IsSame_ComparesAllThatTheServerSaysAboutTheModel(string part, bool same) {
        ServerFacts first = await Server(Long).CheckAsync(8080, CancellationToken.None);
        string props = _llama.Props(), entry = _llama.Entry();
        (string from, string to) = part switch {
            "created" => ("\"created\":", "\"created\":9"),
            "path" => ("C:/Models/", "D:/Models/"),
            "template" => ("plain", "other"),
            "context" => ("8192", "4096"),
            "slots" => ("\"total_slots\":1", "\"total_slots\":2"),
            "build" => ("b8000", "b8001"),
            _ => ("4000000000", "4000000001")
        };
        Assert.Contains(from, props + entry);
        _llama.Instead[Props] = () => PretendLlama.Json(props.Replace(from, to));
        _llama.Instead[Models] = () => PretendLlama.Json(PretendLlama.List(entry.Replace(from, to)));
        ServerFacts second = await Server(Long).CheckAsync(8080, CancellationToken.None);
        Assert.Equal((same, true), (first.IsSame(second), second.IsSame(second)));
        Assert.DoesNotContain(typeof(ServerFacts).GetProperties(), fact => (fact.GetValue(second) as string)?.Contains("Models") == true);
    }

    // The last question to the session comes on the open connection, after the server named itself and before the text goes out.
    [Fact]
    public async Task Ask_AsksForTheLastTimeRightBeforeTheText() {
        ServerFacts facts = await Server(Long).CheckAsync(8123, CancellationToken.None);
        PretendWire wire = new(PretendWire.Answer(_llama.Props()), PretendWire.Answer(PretendLlama.List(_llama.Entry())));
        List<int> dialed = new(), before = new();
        Task No(CancellationToken cancel) {
            before.Add(wire.Requests.Count);
            throw new ProjectRefusal(ProjectProblem.SourceChanged);
        }
        Assert.Equal(ProjectProblem.SourceChanged, await Refused(Over(wire, dialed).AskAsync(facts, "{}", No, CancellationToken.None)));
        Assert.Equal((1, 2, "2"), (dialed.Count, wire.Requests.Count, string.Join(',', before)));
    }

    // A server can refuse for many reasons, and only 401 asks for a key. Forge names no key here and tries nothing again.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Ask_EndsWhereTheServerRefuses(int request) {
        ServerFacts facts = await Server(Long).CheckAsync(8123, CancellationToken.None);
        string props = PretendWire.Answer(_llama.Props()), models = PretendWire.Answer(PretendLlama.List(_llama.Entry()));
        string[] answers = { props, models, PretendWire.Answer(_llama.Completion()), props, models };
        answers[request - 1] = PretendWire.Answer("""{"error":{"code":403,"message":"Not here.","type":"permission_error"}}""", "403 Forbidden");
        PretendWire wire = new(answers);
        List<int> dialed = new();
        Assert.Equal(ProjectProblem.ServerRefused, await Refused(Over(wire, dialed).AskAsync(facts, "{}", Go, CancellationToken.None)));
        Assert.Equal((1, request), (dialed.Count, wire.Requests.Count));
        Assert.DoesNotContain(wire.Requests, sent => sent.Contains("Authorization", StringComparison.OrdinalIgnoreCase));
    }

    // A name can stay the same while another model file is behind it. So each number of the model must be there and make sense.
    [Theory]
    [InlineData("\"n_vocab\":1000,", "")]
    [InlineData("\"n_vocab\":1000", "\"n_vocab\":true")]
    [InlineData("\"vocab_type\":2", "\"vocab_type\":-1")]
    [InlineData("\"n_ctx_train\":32768", "\"n_ctx_train\":0")]
    [InlineData("\"n_embd\":4096", "\"n_embd\":4096.5")]
    [InlineData("\"size\":4000000000", "\"size\":null")]
    [InlineData("\"size\":4000000000", "\"size\":\"4000000000\"")]
    [InlineData("\"size\":4000000000", "\"size\":-1")]
    public async Task Check_NeedsEachNumberOfTheModel(string from, string to) {
        string entry = _llama.Entry();
        Assert.Contains(from, entry);
        _llama.Instead[Models] = () => PretendLlama.Json(PretendLlama.List(entry.Replace(from, to)));
        Assert.Equal(ProjectProblem.ServerAnswerUnclear, await Refused(Server(Long).CheckAsync(8080, CancellationToken.None)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"loaded\"")]
    public async Task Check_NeedsFactsAboutTheModel(string meta) {
        _llama.Instead[Models] = () => PretendLlama.Json(PretendLlama.List($$$"""{"id":"lamp-7b","object":"model","created":1,"owned_by":"llamacpp","meta":{{{meta}}} }"""));
        Assert.Equal(ProjectProblem.ServerAnswerUnclear, await Refused(Server(Long).CheckAsync(8080, CancellationToken.None)));
    }

    // llama-server takes "model_alias" and "id" from one name. When they differ, nobody can say which model it runs.
    [Theory]
    [InlineData("\"lamp-13b\"")]
    [InlineData("\"Lamp-7b\"")]
    [InlineData("7")]
    public async Task Check_NeedsOneNameForTheModel(string alias) {
        _llama.Instead[Props] = () => PretendLlama.Json(_llama.Props($",\"model_alias\":{alias}"));
        Assert.Equal(ProjectProblem.ServerAnswerUnclear, await Refused(Server(Long).CheckAsync(8080, CancellationToken.None)));
    }

    // The name in the settings is not needed. An empty one names no other model.
    [Theory]
    [InlineData("")]
    [InlineData(",\"model_alias\":null")]
    [InlineData(",\"model_alias\":\"\"")]
    [InlineData(",\"model_alias\":\"lamp-7b\"")]
    public async Task Check_NeedsNoSecondNameForTheModel(string more) {
        _llama.Instead[Props] = () => PretendLlama.Json(_llama.Props(more));
        Assert.Equal("lamp-7b", (await Server(Long).CheckAsync(8080, CancellationToken.None)).Model);
    }

    // The step can end after the last check and before the text. Then the text stays here.
    [Fact]
    public async Task Ask_GivesNoTextAwayWhenTheStepHasEnded() {
        ServerFacts facts = await Server(Long).CheckAsync(8080, CancellationToken.None);
        using CancellationTokenSource stop = new();
        Func<CancellationToken, Task> ends = _ => { stop.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Server(Long).AskAsync(facts, "{}", ends, stop.Token));
        Assert.Equal(0, _llama.Sends);
    }

    // The settings of a healthy server can have only the parameters and the size, and the models can come in two lists.
    [Fact]
    public async Task Check_TakesTheShortAnswerOfAHealthyServer() {
        const string list = """
            {
              "models":[{"name":"lamp-7b","model":"lamp-7b","modified_at":"","size":"","digest":"","type":"model","description":"","tags":[""],
                "capabilities":["completion"],"parameters":"","details":{"parent_model":"","format":"gguf","family":"","families":[""],"parameter_size":"","quantization_level":""}}],
              "object":"list",
              "data":[{"id":"lamp-7b","aliases":["lamp-7b"],"tags":[],"object":"model","created":1767139200,"owned_by":"llamacpp",
                "meta":{"vocab_type":2,"n_vocab":32000,"n_ctx_train":32768,"n_embd":4096,"n_params":7000000000,"size":4000000000,"ftype":"Q4_K - Medium"}}]
            }
            """;
        _llama.Instead[Props] = () => PretendLlama.Json("""
            {
              "default_generation_settings":{"params":{"seed":4294967295,"temperature":0.8,"samplers":["top_k","temperature"]},"n_ctx":8192},
              "total_slots":1,"model_alias":"lamp-7b","model_path":"C:/Models/lamp-7b.gguf","modalities":{"vision":false,"audio":false},
              "endpoint_slots":true,"endpoint_props":false,"endpoint_metrics":false,"webui":true,"webui_settings":{},
              "chat_template":"plain","chat_template_caps":{"supports_tools":true},"bos_token":"<s>","eos_token":"</s>","build_info":"b8000-1a2b3c4","is_sleeping":false
            }
            """);
        _llama.Instead[Models] = () => PretendLlama.Json(list);
        ServerFacts first = await Server(Long).CheckAsync(8080, CancellationToken.None);
        Assert.Equal((8080, "lamp-7b", "b8000-1a2b3c4", 8192), (first.Port, first.Model, first.Build, first.ContextTokens));
        _llama.Instead[Models] = () => PretendLlama.Json(list.Replace("1767139200", "1767139260"));
        Assert.True(first.IsSame(await Server(Long).CheckAsync(8080, CancellationToken.None)));
        Assert.DoesNotContain(typeof(ServerFacts).GetProperties(), fact => (fact.GetValue(first) as string)?.Contains("Models/") == true);
    }

    [Fact]
    public async Task Connection_CarriesBareRequestsAndIsMadeOnce() {
        PretendWire wire = new(PretendWire.Answer(_llama.Props()), PretendWire.Answer(PretendLlama.List(_llama.Entry())));
        List<int> dialed = new();
        ServerFacts facts = await Over(wire, dialed).CheckAsync(8123, CancellationToken.None);
        Assert.Equal(("lamp-7b", 8123), (facts.Model, facts.Port));
        Assert.Equal(new[] { "GET /props HTTP/1.1\r\nHost: 127.0.0.1:8123\r\n\r\n", "GET /v1/models HTTP/1.1\r\nHost: 127.0.0.1:8123\r\n\r\n" }, wire.Requests);
        Assert.Equal(new[] { 8123 }, dialed);
    }

    [Fact]
    public async Task Connection_IsNotMadeAgainWhenTheServerEndsIt() {
        string last = PretendWire.Answer(_llama.Props()).Replace("Content-Type", "Connection: close\r\nContent-Type");
        PretendWire wire = new(last, PretendWire.Answer(PretendLlama.List(_llama.Entry())));
        List<int> dialed = new();
        Assert.Equal(ProjectProblem.ServerLost, await Refused(Over(wire, dialed).CheckAsync(8123, CancellationToken.None)));
        Assert.Equal((1, 1), (dialed.Count, wire.Requests.Count));
    }

    // The library sends a request again when a used connection ends without a word. Here that could give the prompt to another program.
    [Fact]
    public async Task Ask_SendsThePromptOnlyOnce() {
        ServerFacts facts = await Server(Long).CheckAsync(8123, CancellationToken.None);
        PretendWire wire = new(PretendWire.Answer(_llama.Props()), PretendWire.Answer(PretendLlama.List(_llama.Entry())), null);
        List<int> dialed = new();
        Assert.Equal(ProjectProblem.ServerLost, await Refused(Over(wire, dialed).AskAsync(facts, "{}", Go, CancellationToken.None)));
        Assert.Equal((1, 3, 1), (dialed.Count, wire.Requests.Count, wire.Requests.Count(sent => sent.StartsWith("POST /v1/chat/completions ", StringComparison.Ordinal))));
    }

    // Any of the five requests can meet a server that wants a key. It gets no key, and nothing is tried again.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Ask_EndsWhereTheServerWantsAKey(int request) {
        ServerFacts facts = await Server(Long).CheckAsync(8123, CancellationToken.None);
        string props = PretendWire.Answer(_llama.Props()), models = PretendWire.Answer(PretendLlama.List(_llama.Entry()));
        string[] answers = { props, models, PretendWire.Answer(_llama.Completion()), props, models };
        answers[request - 1] = PretendWire.Answer("""{"error":{"code":401,"message":"Invalid API Key","type":"authentication_error"}}""", "401 Unauthorized")
            .Replace("Content-Type", "WWW-Authenticate: Basic realm=\"llama\"\r\nContent-Type");
        PretendWire wire = new(answers);
        List<int> dialed = new();
        Assert.Equal(ProjectProblem.ServerNeedsKey, await Refused(Over(wire, dialed).AskAsync(facts, "{}", Go, CancellationToken.None)));
        Assert.Equal((1, request), (dialed.Count, wire.Requests.Count));
        Assert.DoesNotContain(wire.Requests, sent => sent.Contains("Authorization", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Connection_FollowsNoOtherAddress() {
        string moved = PretendWire.Answer("", "302 Found").Replace("Content-Type", "Location: http://127.0.0.1:9999/props\r\nSet-Cookie: a=b\r\nContent-Type");
        PretendWire wire = new(moved);
        List<int> dialed = new();
        Assert.Equal(ProjectProblem.ServerNotLlama, await Refused(Over(wire, dialed).CheckAsync(8123, CancellationToken.None)));
        Assert.Equal((1, 1), (dialed.Count, wire.Requests.Count));
    }

    private ModelServer Server(TimeSpan reply) => new(_llama.Connect, Long, reply);

    private static ModelServer Over(PretendWire wire, List<int> dialed) => new(port => LoopbackConnection.Open(port, (place, _) => {
        dialed.Add(place);
        return ValueTask.FromResult<Stream>(wire);
    }), Long, Long);

    private static async Task<ProjectProblem> Refused(Task step) => (await Assert.ThrowsAsync<ProjectRefusal>(() => step)).Problem;

    // A server that never answers and does not notice that the person has stopped.
    private sealed class Silent : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => new TaskCompletionSource<HttpResponseMessage>().Task;
    }

    // Letters without an end, or a connection that breaks after some of them.
    private sealed class Endless(int most) : MemoryStream {
        public int Given { get; private set; }
        public override bool CanSeek => false;

        public override ValueTask<int> ReadAsync(Memory<byte> into, CancellationToken cancel = default) {
            if (Given >= most) throw new IOException("The connection broke.");
            int count = Math.Min(into.Length, most - Given);
            into.Span[..count].Fill((byte)'x');
            Given += count;
            return ValueTask.FromResult(count);
        }
    }
}
