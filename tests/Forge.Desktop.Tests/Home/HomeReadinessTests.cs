using System;
using System.Threading.Tasks;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// Home may call a step ready only when the person can take it now. The sessions here are real ones with files and a server that exist
// only in the test.
public class HomeReadinessTests {
    private const string Open = "Your work is kept. Open the project to go on.";

    // The session keeps what the person typed, and its review refuses it.
    [Theory]
    [InlineData("too long", ProjectProblem.QuestionTooLong)]
    [InlineData("with a hidden sign", ProjectProblem.NotText)]
    public async Task Question_ThatAReviewRefusesIsNotReady(string what, ProjectProblem problem) {
        ProjectSession session = await CheckedAsync();
        session.SetQuestion(what == "too long" ? new string('a', ProjectLimits.QuestionCharacters + 1) : "Why?" + (char)1);
        Assert.Equal(problem, await session.ReviewAsync());
        Assert.NotNull(session.State.Server);
        HomeHost.Home((h, home) => {
            h.Show(home, session.State, "Simple");
            Assert.Equal(("Resume project", "The question needs a correction first."), (h.NameOf(home.EntryPoint), h.Read("StatusText")));
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public async Task Port_ThatACheckRefusesIsNoNextStep(int port) {
        ProjectSession session = await CheckedAsync();
        session.SetPort(port);
        Assert.Equal(ProjectProblem.PortOutside, await session.CheckServerAsync());
        HomeHost.Home((h, home) => {
            h.Show(home, session.State);
            Assert.Equal(("Resume project", "The port needs a correction first."), (h.NameOf(home.EntryPoint), h.Read("StatusText")));
        });
    }

    // The window holds newer text. It can be another path or another expected answer, so nothing here is ready for sure.
    [Theory]
    [InlineData("a file", "The file is ready. Write a question next.")]
    [InlineData("a request", "Ready to review the request.")]
    [InlineData("a case", "A case waits for you to save it.")]
    public void OtherInput_TakesBackTheReadyWords(string what, string before) => HomeHost.Home((h, home) => {
        ProjectState state = what switch {
            "a file" => new() { Source = HomeSamples.Source() },
            "a request" => new() { Source = HomeSamples.Source(), Question = HomeSamples.Question, Server = HomeSamples.Server() },
            _ => HomeSamples.Answered with { PassageSeen = true, ToSave = new CaseDraft(HomeSamples.Case()), CaseReviewed = true }
        };
        h.Show(home, state);
        Assert.Equal(before, h.Read("StatusText"));
        h.Show(home, state, hasOtherInput: true);
        Assert.Equal(("Resume project", Open), (h.NameOf(home.EntryPoint), h.Read("StatusText")));
    });

    // Controls: what the session takes stays ready.

    [Fact]
    public async Task Question_AtTheLimitIsReady() {
        ProjectSession session = await CheckedAsync();
        session.SetQuestion(new string('a', ProjectLimits.QuestionCharacters));
        ProjectState asked = session.State;
        Assert.Equal("", (await session.ReviewAsync()).ToString());
        HomeHost.Home((h, home) => {
            h.Show(home, asked);
            Assert.Equal("Ready to review the request.", h.Read("StatusText"));
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65535)]
    public async Task Port_AtTheLimitLeadsToTheCheck(int port) {
        ProjectSession session = await CheckedAsync();
        session.SetPort(port);
        ProjectState changed = session.State;
        Assert.Equal("", (await session.CheckServerAsync()).ToString());
        HomeHost.Home((h, home) => {
            h.Show(home, changed);
            Assert.Equal("Check the local server next.", h.Read("StatusText"));
        });
    }

    // The person let the file go to type another path. Nobody knows of a change on the disk, and the answer is still there.
    [Fact]
    public void ClearedFile_IsNotCalledAChangedFile() => HomeHost.Home((h, home) => {
        h.Show(home, HomeSamples.Answered with { Source = null }, hasOtherInput: true);
        Assert.Equal("An answer is ready. Check the passage it used.", h.Read("StatusText"));
    });

    [Fact]
    public void Developer_NamesNoAddressForAnInvalidPort() => HomeHost.Home((h, home) => {
        h.Show(home, new() { Question = HomeSamples.Question, Port = 0 }, "Developer");
        Assert.Contains("Server: 127.0.0.1, no valid port", h.Facts().Split('\n'));
    });

    // A project with a file, a question and a checked server.
    private static async Task<ProjectSession> CheckedAsync() {
        PretendFiles files = new();
        files.Add(ProjectFiles.Source(HomeSamples.PolicyPath), HomeSamples.Text);
        TimeSpan time = TimeSpan.FromSeconds(10);
        ProjectSession session = new(new ProjectFiles(files), new ModelServer(new PretendLlama().Connect, time, time), time);
        ProjectProblem? chosen = await session.ChooseFileAsync(HomeSamples.PolicyPath);
        session.SetQuestion(HomeSamples.Question);
        Assert.Equal(new ProjectProblem?[] { null, null }, new[] { chosen, await session.CheckServerAsync() });
        return session;
    }
}
