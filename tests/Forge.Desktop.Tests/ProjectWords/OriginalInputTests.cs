using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;
using static Forge.Core.ProjectProblem;

namespace Forge.Desktop.Tests;

// The second answer needs the file and the server of the first one. When the person chose others since then, nothing changed on the disk
// or in the server. So the words must name what the first answer had, and not blame a change.
public class OriginalInputTests {
    private const string Before = "Nothing was sent.", Stays = "The first answer stays.";
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);

    // Both are good files. The second one even has the same name and the same text as the first one.
    [Theory]
    [InlineData("Ubuntu", "/shop/Other.md")]
    [InlineData(null, @"C:\Shop\Notes.md")]
    public async Task AnotherFile_LeadsBackToTheFirstOne(string? distribution, string path) {
        (ProjectSession session, _, PretendLlama llama) = await AnsweredAsync();
        Assert.Null(distribution is null ? await session.ChooseFileAsync(path) : await session.ChooseWslFileAsync(distribution, path));
        ProjectState chosen = session.State;
        Assert.Equal((SourceChanged, 1), (await session.ReviewOtherProfileAsync(), llama.Sends));
        ProjectMessage message = ProjectWords.Explain(SourceChanged, ProjectStep.ReviewOther, chosen, English);
        Assert.Equal(ProjectNext.ChooseFile, message.Next);
        Assert.Equal("", Faults(message, new[] { "Notes.md", "/shop", "Ubuntu", Before, Stays }, new[] { "changed", "not the same any more" }));
    }

    // The other server is good too. Another check of it can never bring the second answer.
    [Fact]
    public async Task AnotherPort_LeadsBackToTheFirstOne() {
        (ProjectSession session, _, PretendLlama llama) = await AnsweredAsync();
        Assert.Null(session.SetPort(9090));
        Assert.Null(await session.CheckServerAsync());
        ProjectState chosen = session.State;
        Assert.Equal((ServerChanged, 1), (await session.ReviewOtherProfileAsync(), llama.Sends));
        ProjectMessage message = ProjectWords.Explain(ServerChanged, ProjectStep.ReviewOther, chosen, English);
        Assert.Equal("", Faults(message, new[] { "127.0.0.1:8080", Before, Stays }, new[] { "changed", "not the same any more", "does not run the same model" }));
        Assert.Equal(ProjectNext.EditPort, message.Next);
    }

    // The port is right, but its server has another model now. A check helps only after the first model is back, so its name must be there.
    [Fact]
    public async Task AnotherModel_NamesTheFirstOne() {
        (ProjectSession session, _, PretendLlama llama) = await AnsweredAsync();
        llama.Model = "desk-3b";
        Assert.Null(await session.CheckServerAsync());
        ProjectState chosen = session.State;
        Assert.Equal((ServerChanged, 1), (await session.ReviewOtherProfileAsync(), llama.Sends));
        ProjectMessage message = ProjectWords.Explain(ServerChanged, ProjectStep.ReviewOther, chosen, English);
        Assert.Equal(ProjectNext.CheckServer, message.Next);
        Assert.Equal("", Faults(message, new[] { "lamp-7b", Before, Stays }, Array.Empty<string>()));
    }

    // A server on another port that needs a key cannot help, however often it is checked. The first server is still at its own port.
    [Fact]
    public async Task FailedCheckOfAnotherPort_LeadsBackToTheFirstOne() {
        (ProjectSession session, _, PretendLlama llama) = await AnsweredAsync();
        Assert.Null(session.SetPort(9090));
        llama.Instead["GET /props"] = () => PretendLlama.Json("{}", HttpStatusCode.Unauthorized);
        Assert.Equal(ServerNeedsKey, await session.CheckServerAsync());
        ProjectMessage message = ProjectWords.Explain(ServerNeedsKey, ProjectStep.CheckServer, session.State, English);
        Assert.Equal("", Faults(message, new[] { "127.0.0.1:8080", "The check sent no question and no text of the file." }, Array.Empty<string>()));
        Assert.Equal(ProjectNext.EditPort, message.Next);
    }

    // A real change that the new read finds. Core drops the choice then, and the words may say that the file changed.
    [Fact]
    public async Task ChangedFile_IsStillCalledChanged() {
        (ProjectSession session, PretendFiles files, PretendLlama llama) = await AnsweredAsync();
        files.Add(FileReference.ReadWsl("Ubuntu", "/shop/Notes.md", ".md"), "One\nTwo\nFour\n");
        Assert.Equal((SourceChanged, 1), (await session.ReviewOtherProfileAsync(), llama.Sends));
        Assert.Null(session.State.Source);
        ProjectMessage message = ProjectWords.Explain(SourceChanged, ProjectStep.ReviewOther, session.State, English);
        Assert.Equal(ProjectNext.ChooseFile, message.Next);
        Assert.Equal("", Faults(message, new[] { "changed", Before, Stays }, Array.Empty<string>()));
    }

    // The model changed after the review, and the check of the send finds it. The port is still the one of the first answer.
    [Fact]
    public async Task ChangedServer_IsCheckedAgain() {
        (ProjectSession session, _, PretendLlama llama) = await AnsweredAsync();
        Assert.Null(await session.ReviewOtherProfileAsync());
        llama.Model = "desk-3b";
        Assert.Equal((ServerChanged, 1), (await session.SendAsync(session.State.ToSend), llama.Sends));
        Assert.Null(session.State.Server);
        ProjectMessage message = ProjectWords.Explain(ServerChanged, ProjectStep.SendOther, session.State, English);
        Assert.Equal(ProjectNext.CheckServer, message.Next);
        Assert.Equal("", Faults(message, new[] { Stays, "Sending again needs a new review." }, Array.Empty<string>()));
    }

    // A number that is no port asks nobody, so only another number helps.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckOfANumberThatIsNoPort_LeadsToTheNumber(bool hasAnswer) {
        (ProjectSession session, _, PretendLlama llama) = await AnsweredAsync(hasAnswer);
        int asked = llama.Asked.Count;
        Assert.Equal(PortOutside, session.SetPort(70000));
        Assert.Equal((PortOutside, asked), (await session.CheckServerAsync(), llama.Asked.Count));
        Assert.Equal(hasAnswer, session.State.Answer is not null);
        ProjectMessage message = ProjectWords.Explain(PortOutside, ProjectStep.CheckServer, session.State, English);
        Assert.Equal(ProjectNext.EditPort, message.Next);
        Assert.Equal("", Faults(message, new[] { "1 to 65535", "Enter" }, new[] { "Check the server again." }));
    }

    // A project with one answer from /shop/Notes.md and lamp-7b on port 8080, and a reviewed case. Without the answer it is only empty.
    private static async Task<(ProjectSession Session, PretendFiles Files, PretendLlama Llama)> AnsweredAsync(bool hasAnswer = true) {
        PretendFiles files = new();
        PretendLlama llama = new() { Reply = PretendLlama.Cited(WordsProject.Reply, 2, 3) };
        files.Add(FileReference.ReadWsl("Ubuntu", "/shop/Notes.md", ".md"), "One\nTwo\nThree\n");
        files.Add(FileReference.ReadWsl("Ubuntu", "/shop/Other.md", ".md"), "Four\nFive\nSix\n");
        files.Add(FileReference.Read(@"C:\Shop\Notes.md", ".md"), "One\nTwo\nThree\n");
        ProjectSession session = new(new ProjectFiles(files), new ModelServer(llama.Connect, Long, Long), Long);
        if (!hasAnswer) return (session, files, llama);
        Assert.Null(await session.ChooseWslFileAsync("Ubuntu", "/shop/Notes.md"));
        session.SetQuestion(WordsProject.Question);
        Assert.Null(await session.CheckServerAsync());
        Assert.Null(await session.ReviewAsync());
        Assert.Null(await session.SendAsync(session.State.ToSend));
        session.ShowPassage(session.State.Answer!);
        Assert.Null(session.ReviewCase(WordsProject.Expected));
        return (session, files, llama);
    }

    private static string Faults(ProjectMessage message, IEnumerable<string> needed, IEnumerable<string> wrong) => string.Join("\n",
        needed.Where(words => !message.Detail.Contains(words, StringComparison.Ordinal)).Select(words => $"does not say \"{words}\"")
            .Concat(wrong.Where(words => message.Sentence.Contains(words, StringComparison.OrdinalIgnoreCase)).Select(words => $"says \"{words}\"")));
}
