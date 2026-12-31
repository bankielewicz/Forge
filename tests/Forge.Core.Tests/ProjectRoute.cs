using System;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;

namespace Forge.Core.Tests;

// The public way through the first local project, as the window will take it. These tests came before the product had any
// project type, so this class looks the names up when it runs. Where the product has no such step, nothing happens.
internal sealed class ProjectRoute {
    private readonly dynamic? _session;

    public ProjectRoute(Func<int, HttpMessageHandler> connect) {
        Type? type = typeof(SpaceForm).Assembly.GetType("Forge.Core.ProjectSession");
        MethodInfo? create = type?.GetMethod("Create", new[] { typeof(Func<int, HttpMessageHandler>) });
        _session = create?.Invoke(null, new object[] { connect });
    }

    public Task<string> Choose(string path) => Step(s => s.ChooseFileAsync(path));
    public Task<string> ChooseWsl(string distribution, string path) => Step(s => s.ChooseWslFileAsync(distribution, path));
    public Task<string> Check() => Step(s => s.CheckServerAsync());
    public Task<string> Review() => Step(s => s.ReviewAsync());
    public Task<string> ReviewOther() => Step(s => s.ReviewOtherProfileAsync());
    public Task<string> Send() => Step(s => s.SendAsync(s.State.ToSend));
    public Task<string> Save(string path) => Step(s => s.SaveCaseAsync(s.State.ToSave, path));
    public Task<string> Open(string path) => Step(s => s.OpenCaseAsync(path));
    public string Port(int port) => Now(s => s.SetPort(port));
    public string ReviewCase(string expected) => Now(s => s.ReviewCase(expected));
    public string UseOther() => Now(s => s.UseOtherProfile());

    // The profile for the next question. The state names the other one, so the test needs no type of the product.
    public string ChooseOther() => Now(s => s.ChooseProfile(s.State.OtherProfile));
    public string Restore() => Now(s => s.RestoreProfile());

    public void Ask(string question) {
        if (_session is not null) _session.SetQuestion(question);
    }

    public void Stop() {
        if (_session is not null) _session.Stop();
    }

    // The lines that the person sees as the evidence for the answer.
    public string Passage() {
        dynamic? passage = _session is null || _session.State.Answer is null ? null : _session.ShowPassage(_session.State.Answer);
        if (passage is null) return "no passage";
        string all = "";
        foreach (dynamic line in passage.Lines) all += $"{(line.IsCited ? ">" : " ")}{line.Number} {line.Text}\n";
        return all;
    }

    public string File => _session?.State.Source is null ? "no file" : $"{_session.State.Source.Name}, {_session.State.Source.Lines.Length} lines";

    public string Server => _session?.State.Server is null ? "no server" :
        $"{_session.State.Server.Model}, {_session.State.Server.Build}, {_session.State.Server.ContextTokens} tokens, port {_session.State.Server.Port}";

    // What the person sees before a send, and the exact text that goes out.
    public string Shown => _session?.State.ToSend is null ? "no review" :
        $"{_session.State.ToSend.FileName}, {_session.State.ToSend.LineCount} lines | {_session.State.ToSend.Question} | {_session.State.ToSend.Model} | 127.0.0.1:{_session.State.ToSend.Port} | {_session.State.ToSend.Profile}";

    public string Body => _session?.State.ToSend is null ? "" : _session.State.ToSend.Body;

    // The exact text of the case that a save will write.
    public string CaseText => _session?.State.ToSave is null ? "" : _session.State.ToSave.Text;

    public string Answer => Told(_session?.State.Answer);

    public string OtherAnswer => Told(_session?.State.OtherAnswer);

    public string Question => _session is null ? "" : _session.State.Question;

    public string Profile => _session is null ? "none" : _session.State.Profile.ToString();

    public string Case => _session?.State.Case is null ? "no case" :
        $"{_session.State.Case.Question} | {_session.State.Case.ExpectedAnswer} | {_session.State.Case.Source.Name} {_session.State.Case.FirstLine}-{_session.State.Case.LastLine} | {_session.State.CaseSource}";

    // Where the saved file reference points. It is text only.
    public string CasePlace => _session?.State.Case is null ? "no place" :
        $"{_session.State.Case.Source.Distribution ?? "Windows"}: {_session.State.Case.Source.Folder}";

    private static string Told(dynamic? answer) => answer is null ? "no answer" : $"{answer.Text} [{answer.FirstLine}-{answer.LastLine}]";

    private async Task<string> Step(Func<dynamic, dynamic> step) {
        if (_session is null) return "nothing happened";
        object? problem = await step(_session);
        return problem?.ToString() ?? "done";
    }

    private string Now(Func<dynamic, dynamic?> step) {
        if (_session is null) return "nothing happened";
        object? problem = step(_session);
        return problem?.ToString() ?? "done";
    }
}
