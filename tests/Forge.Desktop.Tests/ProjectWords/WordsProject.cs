using System;
using System.Text;
using System.Threading.Tasks;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// A real session with files and a server that exist only in the test.
internal sealed class WordsProject {
    public const string Question = "What is second?\n\tPlease say it.  ", Expected = "Two is second.\nThree is not.", Reply = "The model says two.";
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);

    public WordsProject(string text = "One\nTwo\nThree\n") {
        PretendFiles files = new();
        files.Add(FileReference.ReadWsl("Ubuntu", "/shop/Notes.md", ".md"), text);
        files.Add(FileReference.Read(@"C:\Shop\Notes.md", ".md"), text);
        Session = new ProjectSession(new ProjectFiles(files), new ModelServer(Llama.Connect, Long, Long), Long);
    }

    public PretendLlama Llama { get; } = new() { Reply = PretendLlama.Cited(Reply, 2, 3) };
    public ProjectSession Session { get; }
    public ProjectState State => Session.State;

    public static ServerFacts Server() {
        PretendLlama llama = new();
        return ServerFacts.Read(8080, Encoding.UTF8.GetBytes(llama.Props()), Encoding.UTF8.GetBytes(PretendLlama.List(llama.Entry())));
    }

    public async Task ReviewAsync(bool isWsl = true) {
        Assert.Null(isWsl ? await Session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md") : await Session.ChooseFileAsync(@"C:\Shop\Notes.md"));
        Session.SetQuestion(Question);
        Assert.Null(await Session.CheckServerAsync());
        Assert.Null(await Session.ReviewAsync());
    }

    public async Task SendAsync() => Assert.Null(await Session.SendAsync(State.ToSend));

    public async Task ReviewCaseAsync(bool isWsl = true) {
        await ReviewAsync(isWsl);
        await SendAsync();
        Session.ShowPassage(State.Answer!);
        Assert.Null(Session.ReviewCase(Expected));
    }
}
