using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Forge.Core.Tests;

// The reader for WSL is a program of its own beside Forge, and its files can be missing. Forge then works with the files of Windows as always, and
// only a read with WSL is refused. The steps of a person run in the usual Forge first, and then in a second one that comes from memory.
public class MissingReaderTests {
    private const string Reader = "Forge.WslReader", Windows = @"C:\Shop\Notes.md", Linux = "/shop/Notes.md", Case = @"C:\Shop\Later.forgecase";
    private const string Text = "One\nTwo\nThree\n";
    private const string Notes = "14 bytes, 840995a3c79fdf88f5c58ddbe6fb31db36fb94ecb91cd0b079f3c8d74b033122, One/Two/Three";
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task File_OfWindowsNeedsNoReader(bool hasReader) {
        const string chosen = @"no problem, Windows C:\Shop Notes.md, " + Notes + ", not from the reader, 0 starts";
        Assert.Equal(chosen, await Person.ChoosesAFile());
        Assert.Equal(chosen, await InSecondForge(hasReader, nameof(Person.ChoosesAFile)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Project_OfWindowsNeedsNoReader(bool hasReader) {
        const string done = "no problem, no problem, no problem, no problem, no problem, SameContent, 0 starts";
        Assert.Equal(done, await Person.FinishesAProject());
        Assert.Equal(done, await InSecondForge(hasReader, nameof(Person.FinishesAProject)));
    }

    [Fact]
    public async Task Yes_ForWslStartsNothingWithoutTheReader() {
        const string asked = "no problem, asks for Ubuntu /shop Notes.md, ";
        Assert.Equal(asked + "no problem, Ubuntu /shop Notes.md, " + Notes + ", from the reader, then NotReviewed, 1 starts", await Person.ReadsWithWsl());
        Assert.Equal(asked + "WslReaderNotReady, no file, then NotReviewed, 0 starts", await InSecondForge(false, nameof(Person.ReadsWithWsl)));
    }

    // Before a program starts, .NET looks for each file that the list of the program names, and a missing one ends the start. So this list may not
    // name the reader as something that Forge.Core needs.
    [Fact]
    public void List_OfTheProgramNeedsNoReaderForForge() {
        using JsonDocument list = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(typeof(MissingReaderTests).Assembly.Location, ".deps.json")));
        string target = list.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        JsonElement parts = list.RootElement.GetProperty("targets").GetProperty(target);
        Assert.Contains("Forge.Core", Needs("Forge.Core.Tests"));
        Assert.DoesNotContain(Reader, Needs("Forge.Core"));

        string[] Needs(string name) {
            JsonElement part = parts.EnumerateObject().Single(one => one.Name.StartsWith(name + "/", StringComparison.Ordinal)).Value;
            return part.TryGetProperty("dependencies", out JsonElement needs) ? needs.EnumerateObject().Select(one => one.Name).ToArray() : [];
        }
    }

    // Takes the steps in a second Forge. It comes from the files of the first one, and it shares no type with it.
    private static async Task<string> InSecondForge(bool hasReader, string steps) {
        SecondForge forge = new(hasReader);
        try {
            Assembly core = forge.Read(typeof(ProjectSession).Assembly);
            Type person = forge.Read(typeof(Person).Assembly).GetType(typeof(Person).FullName!, throwOnError: true)!;
            Assembly used = person.GetMethod(nameof(Person.Core))!.CreateDelegate<Func<Assembly>>()();
            Assert.Equal((true, false, ""), (used == core, used == typeof(ProjectSession).Assembly, used.Location));

            string said = await person.GetMethod(steps)!.CreateDelegate<Func<Task<string>>>()().WaitAsync(Long);
            // This proves only the place of the test: the reader was there or it was not. What Forge did is in the words.
            Assert.Equal(hasReader, Record.Exception(() => forge.LoadFromAssemblyName(new AssemblyName(Reader))) is null);
            return said;
        } finally {
            forge.Unload();
        }
    }

    // The place of the second Forge. Nothing on the disk changes, and no other test sees it.
    private sealed class SecondForge(bool hasReader) : AssemblyLoadContext("Second Forge", isCollectible: true) {
        private readonly Dictionary<string, Assembly> _own = new(StringComparer.Ordinal);

        public Assembly Read(Assembly first) {
            using FileStream file = File.OpenRead(first.Location);
            Assembly second = LoadFromStream(file);
            return _own[second.GetName().Name!] = second;
        }

        // What gets no answer here comes from the first Forge, and that one has the reader. A fault that says "file not found" has the same effect.
        // So the refusal is a fault of another kind.
        protected override Assembly? Load(AssemblyName asked) =>
            asked.Name == Reader && !hasReader ? throw new InvalidOperationException(Reader + " is missing here.") : _own.GetValueOrDefault(asked.Name!);
    }

    // What a person does, and what Forge says to it. The second Forge takes these steps too, so they give back words and no type of Forge.
    internal static class Person {
        public static Assembly Core() => typeof(ProjectSession).Assembly;

        public static Task<string> ChoosesAFile() => Try(async () => {
            PretendReader reader = new();
            ProjectSession session = Start(reader);
            ProjectProblem? problem = await session.ChooseFileAsync(Windows);
            return $"{Words(problem)}, {Chosen(session)}, {reader.Calls.Count} starts";
        });

        // From the file to the saved case, and then the case again with the same file.
        public static Task<string> FinishesAProject() => Try(async () => {
            PretendReader reader = new();
            ProjectSession session = Start(reader);
            ProjectProblem? chosen = await session.ChooseFileAsync(Windows);
            session.SetQuestion("What is second?");
            ProjectProblem? sent = await session.CheckServerAsync() ?? await session.ReviewAsync() ?? await session.SendAsync(session.State.ToSend);
            session.ShowPassage(session.State.Answer!);
            ProjectProblem? saved = session.ReviewCase("Two.") ?? await session.SaveCaseAsync(session.State.ToSave, Case);
            ProjectProblem? opened = await session.OpenCaseAsync(Case);
            ProjectProblem? again = await session.ChooseFileAsync(Windows);
            return $"{string.Join(", ", new[] { chosen, sent, saved, opened, again }.Select(Words))}, {session.State.CaseSource}, {reader.Calls.Count} starts";
        });

        // One yes for the file that Forge names, and then the same yes one more time.
        public static Task<string> ReadsWithWsl() => Try(async () => {
            PretendReader reader = new();
            ProjectSession session = Start(reader);
            ProjectProblem? asked = session.ReviewWslRead("Ubuntu", Linux);
            WslRead? read = session.State.ToRead;
            ProjectProblem? problem = await session.ReadWithWslAsync(read);
            string chosen = Chosen(session);
            ProjectProblem? again = await session.ReadWithWslAsync(read);
            return $"{Words(asked)}, asks for {read?.Distribution} {read?.File.Folder} {read?.File.Name}, {Words(problem)}, {chosen}, "
                + $"then {Words(again)}, {reader.Calls.Count} starts";
        });

        private static ProjectSession Start(PretendReader reader) {
            PretendFiles windows = new();
            windows.Add(ProjectFiles.Source(Windows), Text);
            reader.Put("Ubuntu", Linux, Text);
            PretendLlama llama = new() { Reply = PretendLlama.Cited("Two.", 2, 2) };
            return new ProjectSession(reader.With(windows), new ModelServer(llama.Connect, Long, Long), Long);
        }

        // Without the reader the steps can end with a fault. That is something that Forge did, so the test compares it. Every other fault goes on.
        private static async Task<string> Try(Func<Task<string>> steps) {
            try {
                return await steps();
            } catch (Exception fault) when (IsOfReader(fault)) {
                return "Forge ends with a fault, because the reader is missing.";
            }
        }

        private static bool IsOfReader(Exception fault) =>
            fault is FileLoadException or FileNotFoundException or TypeLoadException && fault.Message.Contains(Reader, StringComparison.Ordinal)
            || fault.InnerException is { } cause && IsOfReader(cause);

        private static string Words(ProjectProblem? problem) => problem?.ToString() ?? "no problem";

        // A method of its own, so that a step without a file does not need the type of one.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Chosen(ProjectSession session) => session.State.Source is not { } file ? "no file"
            : $"{file.Reference.Distribution ?? "Windows"} {file.Reference.Folder} {file.Name}, {file.Bytes} bytes, {file.Sha256}, "
            + $"{string.Join('/', file.Lines.ToArray())}, {(file.IsFromWslReader ? "from the reader" : "not from the reader")}";
    }
}
