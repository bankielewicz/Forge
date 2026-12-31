using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Forge.Core.Tests;

// A llama.cpp server that exists only in this process. It answers like the real one and keeps what it was asked.
internal sealed class PretendLlama {
    public string Model { get; set; } = "lamp-7b";
    public string Build { get; set; } = "b8000-0a1b2c3d";
    public long Parameters { get; set; } = 7_000_000_000;
    public string Reply { get; set; } = Cited("No. After 30 days, offer a repair.", 4, 4);
    public string Finish { get; set; } = "stop";

    // Another answer for one path, for example "GET /props".
    public Dictionary<string, Func<HttpResponseMessage>> Instead { get; } = new();

    // Runs when a prompt has arrived, before its answer goes out.
    public Func<Task>? BeforeReply { get; set; }

    // Runs when any request has arrived, before its answer goes out.
    public Func<Task>? BeforeAnswer { get; set; }

    public int Connections { get; private set; }
    public List<string> Asked { get; } = new();
    public List<string> Headers { get; } = new();
    public List<string> Prompts { get; } = new();
    public int Sends => Prompts.Count;

    public static string Cited(string answer, int first, int last) =>
        $$$"""{"answer":{{{JsonSerializer.Serialize(answer)}}},"first_line":{{{first}}},"last_line":{{{last}}}}""";

    public static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public string Props(string more = "") => $$$"""
        {"default_generation_settings":{"id":0,"n_ctx":8192,"is_processing":false},"total_slots":1,
        "model_path":"C:/Models/{{{Model}}}.gguf","chat_template":"plain","build_info":"{{{Build}}}"{{{more}}} }
        """;

    public string Entry(string more = "") => $$$"""
        {"id":"{{{Model}}}","object":"model","created":{{{Asked.Count}}},"owned_by":"llamacpp","meta":{"vocab_type":2,"n_vocab":1000,
        "n_ctx_train":32768,"n_embd":4096,"n_params":{{{Parameters}}},"size":4000000000}{{{more}}} }
        """;

    public static string List(params string[] entries) => $$$"""{"object":"list","data":[{{{string.Join(',', entries)}}}]}""";

    public string Completion(string more = "") => $$$"""
        {"object":"chat.completion","model":"{{{Model}}}","system_fingerprint":"{{{Build}}}","choices":[{"index":0,"finish_reason":"{{{Finish}}}",
        "message":{"role":"assistant","content":{{{JsonSerializer.Serialize(Reply)}}}{{{more}}} } }],"usage":{"prompt_tokens":90,"completion_tokens":20} }
        """;

    public HttpMessageHandler Connect(int port) {
        Connections++;
        return new Connection(this, port);
    }

    private sealed class Connection(PretendLlama llama, int port) : HttpMessageHandler {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) {
            Uri place = request.RequestUri!;
            if (place.Port != port) throw new InvalidOperationException("A request must stay on the port of its connection.");
            string what = $"{request.Method} {place.PathAndQuery}";
            llama.Asked.Add(what);
            llama.Headers.Add($"{place.GetLeftPart(UriPartial.Authority)} {string.Join(' ', request.Headers.Select(header => header.Key))}".TrimEnd());
            if (request.Content is not null) {
                llama.Prompts.Add(await request.Content.ReadAsStringAsync(CancellationToken.None));
                if (llama.BeforeReply is { } wait) await wait();
            }
            if (llama.BeforeAnswer is { } pause) await pause();
            HttpResponseMessage answer = llama.Instead.TryGetValue(what, out var other) ? other() : what switch {
                "GET /props" => Json(llama.Props()),
                "GET /v1/models" => Json(List(llama.Entry())),
                "POST /v1/chat/completions" => Json(llama.Completion()),
                _ => Json("""{"error":{"code":404}}""", HttpStatusCode.NotFound)
            };
            answer.RequestMessage = request;
            return answer;
        }
    }
}
