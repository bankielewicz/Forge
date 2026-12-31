using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace Forge.Desktop.Tests;

// The way of a person through a project. Each step uses the controls that the window shows.
internal static class ProjectSteps {
    public static void GoTo(this Desk d, string result) {
        d.Click("MenuButton");
        d.Click(result);
    }

    public static void ChooseFile(this Desk d, string path = StandInComputer.Rules) {
        d.Take("WslOption");
        d.Write("DistributionBox", StandInComputer.Distribution);
        d.Write("WslPathBox", path);
        d.Click("UseFileButton");
        d.Rest();
    }

    public static void CheckServer(this Desk d, string port = "8080") {
        d.Write("PortBox", port);
        d.Click("CheckServerButton");
        d.Rest();
    }

    // From the start page to a question with its file and its server. Nothing is reviewed or sent yet.
    public static void Prepare(this Desk d) {
        d.Click("PrimaryButton");
        d.ChooseFile();
        d.CheckServer();
        d.Write("QuestionBox", StandInComputer.Question);
    }

    public static void AskForReview(this Desk d) {
        d.Click("ReviewButton");
        d.Rest();
    }

    public static void Decide(this Desk d) {
        d.Click("SheetActionButton");
        d.Rest();
    }

    public static void GetAnswer(this Desk d) {
        d.Prepare();
        d.AskForReview();
        d.Decide();
    }

    // The question is out and the model works. The answer comes when the test sets the result.
    public static TaskCompletionSource SendAndWait(this Desk d) {
        TaskCompletionSource asked = new(), reply = new();
        d.Computer.Llama.BeforeReply = () => {
            asked.TrySetResult();
            return reply.Task;
        };
        if (d.At == "start page") d.Prepare();
        d.AskForReview();
        d.Click("SheetActionButton");
        d.Wait(() => asked.Task.IsCompleted, "The question does not go out.");
        return reply;
    }

    // The person reads the passage and writes what the answer should be.
    public static void WriteExpected(this Desk d) {
        d.Click("FirstPassageButton");
        d.Write("ExpectedBox", StandInComputer.Expected);
    }

    public static void SaveCase(this Desk d) {
        d.WriteExpected();
        d.Computer.Pick(StandInComputer.Place);
        d.Click("ReviewCaseButton");
        d.Decide();
    }

    // An answer as the person reads it without a browser.
    public static string Reply(this Desk d, string view = "FirstAnswer") =>
        string.Join("|", Desk.All<TextBox>(d.Part<AnswerView>(view)).Where(box => box.Name == "AnswerText" && Desk.Shown(box)).Select(box => box.Text));
}
