using System.Text;
using Forge.Core;
using Forge.Core.Tests;

namespace Forge.Desktop.Tests;

// Project states for the start page. No file is read and no server is asked.
internal static class HomeSamples {
    public const string Question = "When is a lockout urgent?";
    public const string Text = "One\nTwo\nThree\nFour\nFive\n";
    public const string PolicyPath = @"C:\Shop\Policy.md";

    public static ProjectState Empty => new();

    public static SourceSnapshot Source(string path = PolicyPath, string text = Text) => Snapshot(ProjectFiles.Source(path), text);

    public static SourceSnapshot WslSource() => Snapshot(ProjectFiles.Source("Ubuntu-D", "/home/me/Policy.md"), Text);

    public static ServerFacts Server(string model = "lamp-7b") {
        PretendLlama llama = new() { Model = model };
        return ServerFacts.Read(8080, Bytes(llama.Props()), Bytes(PretendLlama.List(llama.Entry())));
    }

    public static SendReview Review(AnswerProfile profile = AnswerProfile.Concise) => new(Source(), Server(), Question, profile, isSecond: profile == AnswerProfile.Explain);

    public static ProjectAnswer Answer(int first = 3, int last = 4, AnswerProfile profile = AnswerProfile.Concise) =>
        new(new ModelReply("Assign urgent priority.", first, last), Review(profile));

    public static ProjectCase Case() => new(Source().Reference, Source().Sha256, Question, "Urgent when all owners lost access.", 3, 4, AnswerProfile.Concise);

    // A project after its first answer.
    public static ProjectState Answered => new() { Source = Source(), Question = Question, Server = Server(), Answer = Answer() };

    private static SourceSnapshot Snapshot(FileReference place, string text) => new(place, "file 1", Bytes(text));

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
}
