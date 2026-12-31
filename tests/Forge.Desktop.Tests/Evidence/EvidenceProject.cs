using System;
using System.Threading.Tasks;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// A real project over files and a server that exist only in the test. Each step that waits runs away from the thread of the view.
internal sealed class EvidenceProject {
    public const string Question = "Can I refund a lamp after 30 days?";
    public const string Notes = "/shop/Notes.md";
    public const string Expected = "No. Offer a repair after 30 days.";
    public const string CasePath = @"C:\Cases\repair.forgecase";

    public static readonly string[] Lines = {
        "Rules of the shop", "", "A lamp can come back for 30 days.", "After 30 days, offer a repair.", "\tAsk the duty lead first.",
        "The repair is free in the first year.", "Keep the receipt.", "Thank the customer."
    };

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private readonly PretendFiles _files = new();
    private readonly TaskCompletionSource _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<ProjectProblem?>? _send;

    public EvidenceProject(params string[] lines) {
        Add(Notes, lines.Length == 0 ? Lines : lines);
        Session = new ProjectSession(new ProjectFiles(_files), new ModelServer(Llama.Connect, Long, Long), Long);
    }

    public PretendLlama Llama { get; } = new() { Reply = PretendLlama.Cited("No. Offer a repair.", 4, 4) };
    public ProjectSession Session { get; }
    public ProjectState State => Session.State;

    public void Add(string path, params string[] lines) => _files.Add(FileReference.ReadWsl("Ubuntu", path, ".md"), string.Join('\n', lines) + "\n");

    public ProjectProblem? Run(Func<ProjectSession, Task<ProjectProblem?>> step) =>
        Task.Run(() => step(Session)).WaitAsync(Long).GetAwaiter().GetResult();

    public EvidenceProject Choose(string path = Notes) {
        Assert.Null(Run(session => session.ChooseWslFileAsync("Ubuntu", path)));
        return this;
    }

    // The next reply names these lines.
    public EvidenceProject Cite(int first, int last) {
        Llama.Reply = PretendLlama.Cited("See the lines.", first, last);
        return this;
    }

    public EvidenceProject Ask(string question = Question, string path = Notes) {
        Choose(path);
        Session.SetQuestion(question);
        Assert.Null(Run(session => session.CheckServerAsync()));
        Assert.Null(Run(session => session.ReviewAsync()));
        Assert.Null(Run(session => session.SendAsync(session.State.ToSend)));
        return this;
    }

    public EvidenceProject Review(string expected = Expected) {
        Session.ShowPassage(State.Answer!);
        Assert.Null(Session.ReviewCase(expected));
        return this;
    }

    public SavedCase Save(string path = CasePath) {
        _files.AddFolders(ProjectFiles.Case(path));
        CaseDraft draft = State.ToSave!;
        Assert.Null(Run(session => session.SaveCaseAsync(draft, path)));
        return new SavedCase(draft, path);
    }

    public EvidenceProject Open(string path = CasePath) {
        Assert.Null(Run(session => session.OpenCaseAsync(path)));
        return this;
    }

    // The same question with the other profile, and a reply that names other lines.
    public ProjectProblem? Second(int first = 6, int last = 7) {
        Cite(first, last);
        Assert.Null(Run(session => session.ReviewOtherProfileAsync()));
        return Run(session => session.SendAsync(session.State.ToSend));
    }

    // Goes on until the server has the second question, and holds its reply back.
    public EvidenceProject HoldSecond() {
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Llama.BeforeReply = () => {
            asked.TrySetResult();
            return _reply.Task;
        };
        Assert.Null(Run(session => session.ReviewOtherProfileAsync()));
        _send = Task.Run(() => Session.SendAsync(State.ToSend));
        asked.Task.WaitAsync(Long).GetAwaiter().GetResult();
        Assert.Equal(ProjectWork.Sending, State.Work);
        return this;
    }

    public void StopSecond() {
        Session.Stop();
        _reply.TrySetResult();
        Assert.Equal(ProjectProblem.Stopped, _send!.WaitAsync(Long).GetAwaiter().GetResult());
        Llama.BeforeReply = null;
    }
}
