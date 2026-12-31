using System.Linq;
using System.Text;
using System.Text.Json;

namespace Forge.Core;

// The text of a model and the lines that it names. Both are only words of the model. A line can be there and still not support the answer.
internal sealed record ModelReply(string Text, int FirstLine, int LastLine) {
    // One whole reply of the checked model and nothing else: no tool, no second choice, no cut end and no other part.
    public static ModelReply Read(byte[] bytes, ServerFacts server) {
        string content = ProjectText.ReadObject(bytes, ProjectProblem.ReplyUnclear, root => {
            if (root.GetProperty("model").GetString() != server.Model) throw new ProjectRefusal(ProjectProblem.ServerChanged);
            JsonElement choices = root.GetProperty("choices");
            if (choices.GetArrayLength() != 1) throw new ProjectRefusal(ProjectProblem.ReplyUnclear);
            JsonElement message = choices[0].GetProperty("message");
            string? end = choices[0].GetProperty("finish_reason").GetString();
            if (end == "length" || IsOverContext(root, server.ContextTokens)) throw new ProjectRefusal(ProjectProblem.ReplyCutOff);
            if (end != "stop" || message.GetProperty("role").GetString() != "assistant" || HasTools(message)) throw new ProjectRefusal(ProjectProblem.ReplyUnclear);
            return message.GetProperty("content").GetString() ?? "";
        });
        if (string.IsNullOrWhiteSpace(content)) throw new ProjectRefusal(ProjectProblem.ReplyEmpty);
        return ProjectText.ReadObject(Encoding.UTF8.GetBytes(content), ProjectProblem.ReplyUnclear, root => {
            var reply = new ModelReply(root.GetProperty("answer").GetString() ?? "", root.GetProperty("first_line").GetInt32(), root.GetProperty("last_line").GetInt32());
            if (string.IsNullOrWhiteSpace(reply.Text)) throw new ProjectRefusal(ProjectProblem.ReplyEmpty);
            return root.EnumerateObject().Count() == 3 && ProjectText.IsPlain(reply.Text) ? reply : throw new ProjectRefusal(ProjectProblem.ReplyUnclear);
        });
    }

    private static bool HasTools(JsonElement message) =>
        message.TryGetProperty("tool_calls", out JsonElement tools) && tools.ValueKind != JsonValueKind.Null && tools.GetArrayLength() > 0;

    // Some servers drop the start of a long text and go on. The counts show it.
    private static bool IsOverContext(JsonElement root, int context) =>
        root.TryGetProperty("usage", out JsonElement usage) && usage.GetProperty("prompt_tokens").GetInt64() + usage.GetProperty("completion_tokens").GetInt64() > context;
}
