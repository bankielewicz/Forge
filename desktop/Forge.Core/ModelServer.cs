using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Forge.Core;

internal interface IModelServer {
    Task<ServerFacts> CheckAsync(int port, CancellationToken cancel);

    // The last check runs on the open connection, after the server named itself again and right before the text goes out. It can still end the step.
    // "Goes out" is called when nothing can hold the text back any more.
    Task<ModelReply> AskAsync(ServerFacts server, string body, Func<CancellationToken, Task> lastCheck, CancellationToken cancel, Action? goesOut = null);
}

// A llama-server on this computer. Each step has one connection, so the program that answers the check also gets the question.
internal sealed class ModelServer(Func<int, HttpMessageHandler> connect, TimeSpan probeTime, TimeSpan replyTime) : IModelServer {
    public async Task<ServerFacts> CheckAsync(int port, CancellationToken cancel) {
        using HttpClient client = Connect(port);
        return await CheckAsync(client, port, isFirst: true, cancel);
    }

    public async Task<ModelReply> AskAsync(ServerFacts server, string body, Func<CancellationToken, Task> lastCheck, CancellationToken cancel, Action? goesOut = null) {
        using HttpClient client = Connect(server.Port);
        if (!server.IsSame(await CheckAsync(client, server.Port, isFirst: true, cancel))) throw new ProjectRefusal(ProjectProblem.ServerChanged);
        await lastCheck(cancel);
        // The window can take a change before this goes on. From here to the request nothing waits, so no change comes in between.
        cancel.ThrowIfCancellationRequested();
        goesOut?.Invoke();
        byte[] reply = await SendAsync(client, "v1/chat/completions", body, ProjectLimits.ReplyBytes, replyTime, isFirst: false, cancel);
        if (!server.IsSame(await CheckAsync(client, server.Port, isFirst: false, cancel))) throw new ProjectRefusal(ProjectProblem.ServerChanged);
        return ModelReply.Read(reply, server);
    }

    private HttpClient Connect(int port) => new(connect(port)) { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan };

    private async Task<ServerFacts> CheckAsync(HttpClient client, int port, bool isFirst, CancellationToken cancel) {
        byte[] props = await SendAsync(client, "props", null, ProjectLimits.ProbeBytes, probeTime, isFirst, cancel);
        byte[] models = await SendAsync(client, "v1/models", null, ProjectLimits.ProbeBytes, probeTime, isFirst: false, cancel);
        return ServerFacts.Read(port, props, models);
    }

    private static async Task<byte[]> SendAsync(HttpClient client, string path, string? body, int most, TimeSpan time, bool isFirst, CancellationToken cancel) {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(time);
        try {
            // The second wait ends the step even when the connection does not notice the end.
            return await ExchangeAsync(client, path, body, most, limit.Token).WaitAsync(limit.Token);
        } catch (OperationCanceledException) when (!cancel.IsCancellationRequested) {
            throw new ProjectRefusal(ProjectProblem.ServerTooSlow);
        } catch (Exception error) when (error is HttpRequestException or IOException) {
            bool nobody = isFirst && error is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError };
            throw new ProjectRefusal(nobody ? ProjectProblem.ServerNotFound : ProjectProblem.ServerLost);
        }
    }

    private static async Task<byte[]> ExchangeAsync(HttpClient client, string path, string? body, int most, CancellationToken cancel) {
        using HttpRequestMessage request = new(body is null ? HttpMethod.Get : HttpMethod.Post, path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
        byte[] bytes = new byte[most + 1];
        int count = 0;
        for (int got; count < bytes.Length && (got = await stream.ReadAsync(bytes.AsMemory(count), cancel)) > 0;) count += got;
        if (count > most) throw new ProjectRefusal(ProjectProblem.ServerAnswerTooLarge);
        bytes = bytes[..count];
        return response.StatusCode == HttpStatusCode.OK ? bytes : throw new ProjectRefusal(Why((int)response.StatusCode, bytes, isQuestion: body is not null));
    }

    private static ProjectProblem Why(int code, byte[] body, bool isQuestion) => code switch {
        401 => ProjectProblem.ServerNeedsKey,
        403 => ProjectProblem.ServerRefused,
        503 => ProjectProblem.ServerLoading,
        400 when isQuestion && IsTooLong(body) => ProjectProblem.ContextTooSmall,
        (>= 300 and < 400) or 404 or 405 or 501 when !isQuestion => ProjectProblem.ServerNotLlama,
        _ => ProjectProblem.ServerFailed
    };

    private static bool IsTooLong(byte[] body) => ProjectText.ReadObject(body, ProjectProblem.ServerFailed, root =>
        root.GetProperty("error").GetProperty("type").GetString() == "exceed_context_size_error");
}
