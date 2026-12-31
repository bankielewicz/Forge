using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Forge.Core;

/// <summary>
/// What a server says about itself and its one model. The same facts before and after a request on one connection show that
/// nothing changed in between. They do not prove who wrote the program or what is in the model file.
/// </summary>
public sealed class ServerFacts {
    private readonly string _all;

    private ServerFacts(int port, string model, string build, int contextTokens, string all) =>
        (Port, Model, Build, ContextTokens, _all) = (port, model, build, contextTokens, all);

    /// <summary>The port on 127.0.0.1.</summary>
    public int Port { get; }

    /// <summary>The name that the server gives to its model.</summary>
    public string Model { get; }

    public string Build { get; }

    public int ContextTokens { get; }

    // The place of the model file and its template count too, but only as a part of a hash.
    internal bool IsSame(ServerFacts other) => Port == other.Port && _all == other._all;

    // GET /props and GET /v1/models of llama-server. The time in "created" is new in each answer, so it says nothing.
    internal static ServerFacts Read(int port, byte[] props, byte[] models) {
        (string build, int context, string about, string? alias) = ProjectText.ReadObject(props, ProjectProblem.ServerAnswerUnclear, ReadProps);
        (string model, string meta) = ProjectText.ReadObject(models, ProjectProblem.ServerAnswerUnclear, ReadModels);
        // llama-server gives the name of its model in both answers. With two names nobody can say which model would get the text.
        if (alias is { Length: > 0 } && alias != model) throw new ProjectRefusal(ProjectProblem.ServerAnswerUnclear);
        string all = string.Join('\0', model, build, context, about, meta);
        return new ServerFacts(port, model, build, context, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(all))));
    }

    private static (string Build, int Context, string About, string? Alias) ReadProps(JsonElement root) {
        // A router loads and ends models by itself, so one checked model would mean nothing there.
        if (root.TryGetProperty("role", out JsonElement role) && role.GetString() == "router") throw new ProjectRefusal(ProjectProblem.ServerHasManyModels);
        if (!root.TryGetProperty("build_info", out JsonElement build) || !root.TryGetProperty("total_slots", out JsonElement slots) ||
            !root.TryGetProperty("default_generation_settings", out JsonElement settings)) throw new ProjectRefusal(ProjectProblem.ServerNotLlama);
        // A server that sleeps still gives the facts from before.
        if (root.TryGetProperty("is_sleeping", out JsonElement sleeps) && sleeps.GetBoolean()) throw new ProjectRefusal(ProjectProblem.ServerAsleep);
        int context = settings.GetProperty("n_ctx").GetInt32();
        if (context < 1 || slots.GetInt32() < 1) throw new ProjectRefusal(ProjectProblem.ServerAnswerUnclear);
        string about = string.Join('\0', slots.GetInt32(), Text(root, "model_path"), Text(root, "chat_template"));
        return (Word(build), context, about, root.TryGetProperty("model_alias", out JsonElement alias) ? alias.GetString() : null);
    }

    private static (string Model, string Meta) ReadModels(JsonElement root) {
        JsonElement data = root.GetProperty("data");
        int count = data.GetArrayLength();
        if (count != 1) throw new ProjectRefusal(count == 0 ? ProjectProblem.ServerHasNoModel : ProjectProblem.ServerHasManyModels);
        JsonElement entry = data[0];
        if (!entry.TryGetProperty("owned_by", out JsonElement owner) || owner.GetString() != "llamacpp") throw new ProjectRefusal(ProjectProblem.ServerNotLlama);
        if (entry.TryGetProperty("status", out _)) throw new ProjectRefusal(ProjectProblem.ServerHasManyModels);
        // The facts of the model are missing until it is loaded.
        if (!entry.TryGetProperty("meta", out JsonElement meta) || meta.ValueKind == JsonValueKind.Null) throw new ProjectRefusal(ProjectProblem.ServerLoading);
        // The name can stay the same for another model file, so the numbers of the model must be there too.
        long[] numbers = new[] { "n_params", "size", "n_vocab", "n_embd", "n_ctx_train" }.Select(name => meta.GetProperty(name).GetInt64()).ToArray();
        long kind = meta.GetProperty("vocab_type").GetInt64();
        if (kind < 0 || numbers.Any(number => number < 1)) throw new ProjectRefusal(ProjectProblem.ServerAnswerUnclear);
        return (Word(entry.GetProperty("id")), string.Join('\0', numbers.Append(kind)));
    }

    private static string Text(JsonElement root, string name) => root.TryGetProperty(name, out JsonElement text) ? text.GetRawText() : "none";

    private static string Word(JsonElement word) => word.GetString() is { Length: > 0 and <= 500 } text && ProjectText.IsPlain(text) ? text : throw new ProjectRefusal(ProjectProblem.ServerAnswerUnclear);
}
