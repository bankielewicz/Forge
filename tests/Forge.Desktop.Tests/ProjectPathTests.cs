using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The way from one file to a saved case, with the real project behind the window. Only the computer is a stand-in.
public class ProjectPathTests {
    private const string Send = "Send to the local model? This sends the question and the text of the file one time.";
    private const string Again = "Send again with the Explain profile? This sends the question and the text of the file one time.";
    private const string Save = "Save this case? This makes one new file with the facts below.";

    [Fact]
    public void Path_LeadsFromAFileToASavedCaseThatOpensAgain() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        Assert.Equal(("project", "UseFileButton", StandInComputer.Nothing), (d.At, d.MainActions(), pc.Uses));
        d.ChooseFile();
        Assert.Equal(("Rules.md, no server, no answer", "CheckServerButton", 0), (pc.Holds, d.MainActions(), pc.Llama.Connections));
        d.CheckServer();
        Assert.Equal(("Rules.md, lamp-7b, no answer", "ReviewButton", "none"), (pc.Holds, d.MainActions(), d.Decision));
        d.Write("QuestionBox", StandInComputer.Question);
        d.AskForReview();
        Assert.Equal((Send, "SheetActionButton", 0), (d.Decision, d.MainActions(), pc.Llama.Sends));
        d.Decide();
        Assert.Equal(("none", "No. Offer a repair.", "FirstPassageButton", 1), (d.Decision, d.Reply(), d.MainActions(), pc.Llama.Sends));

        d.WriteExpected();
        Assert.Contains("After 30 days, offer a repair.", d.Part<TextBox>("FirstPassageText").Text);
        pc.Pick(StandInComputer.Place);
        d.Click("ReviewCaseButton");
        Assert.Equal((Save, false), (d.Decision, pc.HasCase()));
        Assert.StartsWith("New file: " + StandInComputer.Place, d.Facts());
        d.Decide();
        Assert.Equal(("none", true, $"Saved in {StandInComputer.Place}."), (d.Decision, pc.HasCase(), d.Read("CaseStatus")));

        (int asked, int steps) = (pc.Llama.Asked.Count, pc.Files.Steps.Count);
        d.GoTo("HomeResult");
        pc.Pick(StandInComputer.Place);
        d.Click("OpenCaseButton");
        Assert.StartsWith("This replaces the current project", d.Decision);
        d.Decide();
        Assert.Equal(("project", 2, "no file, no server, no answer"), (d.At, pc.Projects.Count, pc.Holds));
        Assert.Equal((StandInComputer.Expected, StandInComputer.Question), (d.Part<TextBox>("ReviewedText").Text, pc.State.Question));
        Assert.Equal((asked, false), (pc.Llama.Asked.Count, d.Sees("FirstAnswer")));
        Assert.DoesNotContain(pc.Files.Steps.Skip(steps), step => step.Contains("Rules.md"));
    });

    [Fact]
    public void Browse_OnlyWritesThePath() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Click("PrimaryButton");
        pc.Pick(StandInComputer.WindowsRules);
        d.Click("BrowseButton");
        Assert.Equal((StandInComputer.WindowsRules, "0 file steps, 0 connections, 1 file windows, 0 browsers"), (d.Part<TextBox>("WindowsPathBox").Text, pc.Uses));
        d.Click("UseFileButton");
        d.Rest();
        Assert.Equal("Rules.md, no server, no answer", pc.Holds);
        d.Click("OpenFileButton");
        d.Click("BrowseButton");
        Assert.Equal((StandInComputer.WindowsRules, "Rules.md, no server, no answer"), (d.Part<TextBox>("WindowsPathBox").Text, pc.Holds));
        d.Write("WindowsPathBox", StandInComputer.WindowsRules + "x");
        Assert.Equal("no file, no server, no answer", pc.Holds);
    });

    [Fact]
    public void Nothing_IsSentByItself() => Desk.Start(d => {
        d.Prepare();
        string uses = d.Computer.Uses;
        TextBox question = d.Part<TextBox>("QuestionBox");
        question.CaretIndex = question.Text.Length;
        d.Hit(question, Key.Enter);
        d.TypeOn("And after 40 days?");
        d.Take("ExplainOption");
        foreach (string layout in new[] { "Simple", "Developer", "Normal" }) d.Choose(layout);
        d.GoTo("PlanResult");
        d.GoTo("HomeResult");
        d.Click("PrimaryButton");
        Assert.Equal(("project", "none", uses), (d.At, d.Decision, d.Computer.Uses));
        Assert.Equal(AnswerProfile.Explain, d.Computer.State.Profile);
        Assert.StartsWith(StandInComputer.Question, d.Computer.State.Question);
        Assert.EndsWith("And after 40 days?", d.Computer.State.Question);
    });

    [Fact]
    public void Review_ShowsExactlyWhatGoesOut() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.Prepare();
        d.AskForReview();
        Assert.Equal(string.Join("\n",
            "File: Rules.md", "Text of the file: All 8 lines", "Place: WSL, Ubuntu", "Folder: /shop", "Question: " + StandInComputer.Question,
            "Profile: Concise", "Model: lamp-7b", "Server: 127.0.0.1:8080"), d.Facts());
        Assert.Contains("The server can keep all of it in its logs.", d.DecisionText());
        d.Click("SheetCancelButton");
        Assert.Equal(("none", "ReviewButton", 0), (d.Decision, d.Focus, pc.Llama.Sends));
        d.Choose("Developer");
        d.AskForReview();
        string body = pc.State.ToSend?.Body ?? "(no review)";
        Assert.EndsWith("Exact text for the server: " + body, d.Facts());
        d.Decide();
        Assert.Equal(body, Assert.Single(pc.Llama.Prompts));
    });

    [Fact]
    public void Decision_KeepsTheKeyboardAndStartsAtTheSafeAction() => Desk.Start(d => {
        d.Prepare();
        d.AskForReview();
        FrameworkElement sheet = d.Part<FrameworkElement>("SheetPanel"), cancel = d.Part<Button>("SheetCancelButton");
        Assert.Equal(("SheetCancelButton", "Cancel", "Send once"), (d.Focus, d.NameOf(cancel), d.NameOf(d.Part<Button>("SheetActionButton"))));
        List<FrameworkElement> there = d.Stops(cancel, back: false), home = d.Stops(cancel, back: true);
        Assert.Contains(there, stop => stop.Name == "SheetActionButton");
        Assert.All(there.Concat(home), stop => Assert.True(sheet.IsAncestorOf(stop), $"{stop.Name} is behind the decision."));
        Assert.Equal(string.Join(", ", there.Select(stop => d.NameOf(stop)).Reverse()), string.Join(", ", home.Select(stop => d.NameOf(stop))));

        d.FocusOn(cancel);
        Assert.False(d.Shortcut(Key.K, ModifierKeys.Control), "Ctrl+K works behind the decision.");
        Assert.Equal((false, false), (d.IsReachable(d.View.ColorsButton), d.IsReachable(d.Part<Button>("ReviewButton"))));
        // WPF asks the window first. Only a held key that it lets through reaches the button.
        Button send = d.Part<Button>("SheetActionButton");
        if (!d.Raise(send, Key.Enter, Keyboard.PreviewKeyDownEvent, isRepeat: true)) d.Raise(send, Key.Enter, Keyboard.KeyDownEvent, isRepeat: true);
        Assert.Equal((Send, 0), (d.Decision, d.Computer.Llama.Sends));
        d.Hit(cancel, Key.Escape);
        Assert.Equal(("none", "ReviewButton", 0), (d.Decision, d.Focus, d.Computer.Llama.Sends));
        Assert.Null(d.Computer.State.ToSend);
    });

    [Fact]
    public void Stop_EndsTheWaitAndALateAnswerDoesNotCount() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        TaskCompletionSource asked = new(), reply = new();
        pc.Llama.BeforeReply = () => {
            asked.TrySetResult();
            return reply.Task;
        };
        d.Prepare();
        d.AskForReview();
        d.Click("SheetActionButton");
        d.Wait(() => asked.Task.IsCompleted, "The question does not go out.");
        Assert.Equal(("none", "The model works on the answer", "StopButton"), (d.Decision, d.Read("WorkTitle"), d.Focus));
        d.Click("StopButton");
        d.Rest();
        Assert.Equal(("The step was stopped", "NextButton", 1), (d.Read("WorkTitle"), d.Focus, pc.Llama.Sends));
        reply.SetResult();
        d.Settle();
        Assert.Equal(("Rules.md, lamp-7b, no answer", 1), (pc.Holds, pc.Llama.Sends));
    });

    [Fact]
    public void SecondAnswer_StandsBesideTheFirstAndEachChoiceIsItsOwnDecision() => Desk.Start(d => {
        StandInComputer pc = d.Computer;
        d.GetAnswer();
        d.SaveCase();
        pc.Llama.Reply = PretendLlama.Cited("A repair. The duty lead decides.", 4, 5);
        d.Click("ReviewOtherButton");
        d.Rest();
        Assert.Equal((Again, 1), (d.Decision, pc.Llama.Sends));
        d.Decide();
        Assert.Equal(("No. Offer a repair.", "A repair. The duty lead decides.", 2), (d.Reply(), d.Reply("SecondAnswer"), pc.Llama.Sends));

        int asked = pc.Llama.Asked.Count;
        d.Click("UseOtherButton");
        Assert.StartsWith("Use the Explain profile", d.Decision);
        Assert.Equal(AnswerProfile.Concise, pc.State.Profile);
        d.Decide();
        Assert.Equal(("none", AnswerProfile.Explain), (d.Decision, pc.State.Profile));
        d.Click("RestoreButton");
        Assert.StartsWith("Restore the Concise profile", d.Decision);
        d.Decide();
        Assert.Equal(("none", AnswerProfile.Concise, asked), (d.Decision, pc.State.Profile, pc.Llama.Asked.Count));
        Assert.Equal(("No. Offer a repair.", "A repair. The duty lead decides."), (d.Reply(), d.Reply("SecondAnswer")));
    });
}
