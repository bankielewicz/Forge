using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Forge.Core;

namespace Forge.Desktop;

// The start page: one action first, the other real choices, and what is known about the current project.
// It shows the state that the window gives to it, and it tells what the person wants. It does nothing itself.
internal sealed partial class HomeView : UserControl {
    // From these widths on there is room for the small and for the large plates beside the text.
    private const double PlatesFrom = 880, LargePlatesFrom = 1100, TextWidth = 560;
    private const string OpenProject = "Your work is kept. Open the project to go on.";

    public HomeView() {
        InitializeComponent();
        AutomationProperties.SetHelpText(OpenCaseButton, OpenCaseNote.Text);
        AutomationProperties.SetHelpText(PlanButton, PlanNote.Text);
        PrimaryButton.Click += (_, _) => Chosen?.Invoke(HomeTarget.Project);
        StartOverButton.Click += (_, _) => StartOverRequested?.Invoke();
        OpenCaseButton.Click += (_, _) => Chosen?.Invoke(HomeTarget.OpenCase);
        PlanButton.Click += (_, _) => Chosen?.Invoke(HomeTarget.Calculator);
        SizeChanged += (_, _) => PlaceParts();
    }

    internal event Action<HomeTarget>? Chosen;

    // The person wants to start over. The window asks first, and only the window lets anything go.
    internal event Action? StartOverRequested;

    // Where the window puts the focus.
    internal FrameworkElement EntryPoint => PrimaryButton;

    // Shows this state. The other input is text that only the window holds, such as a typed path.
    internal void Show(ProjectState project, WorkspaceLayout layout, bool hasOtherInput) {
        bool isWork = hasOtherInput || HasWork(project), hasNotes = layout != WorkspaceLayout.Simple;
        TitleText.Text = isWork ? "Your project" : "Ask about a file";
        StatusText.Text = isWork ? Status(project, hasOtherInput) : "Choose a file, ask a local model and check the passage it used.";
        PrimaryButton.Content = isWork ? "Resume project" : "Ask about a file";
        SetShown(StartOverButton, isWork);
        SetShown(OpenCaseNote, hasNotes);
        SetShown(PlanNote, hasNotes);
        HomeFact[] facts = FactsOf(project, layout).ToArray();
        FactRows.ItemsSource = facts;
        SetShown(Facts, facts.Length > 0);
    }

    private static bool HasWork(ProjectState project) =>
        project.Source is not null || project.Answer is not null || project.Case is not null || project.Work != ProjectWork.None || !string.IsNullOrWhiteSpace(project.Question);

    // The first line that is true now. Each one says what is there or what comes next.
    private static string Status(ProjectState project, bool hasOtherInput) => project switch {
        { Work: ProjectWork.Choosing or ProjectWork.ReadingInWsl } => "Forge is reading the file.",
        { Work: ProjectWork.Checking } => "Forge is checking the local server.",
        { Work: ProjectWork.Reviewing } => "Forge is preparing the review.",
        { Work: ProjectWork.Sending } => "Forge is asking the local model. Open the project to stop it.",
        { Work: ProjectWork.Saving } => "Forge is saving the case.",
        { Work: ProjectWork.Opening } => "Forge is opening the case.",
        { ToSend: not null } => "A request waits for your decision.",
        { OtherAnswer: not null } => "Two answers are ready to compare.",
        // With other input the person can have let the file go to choose another one. Then nobody knows that it changed.
        { Answer: not null, Source: null } when !hasOtherInput => "The file changed. Choose it again before you ask again.",
        // The other input can be a newer expected answer, so the case can need another review.
        { ToSave: not null } => hasOtherInput ? OpenProject : "A case waits for you to save it.",
        { CaseReviewed: true } => "You reviewed a case for the answer.",
        { PassageSeen: true } => "You opened the passage of the answer.",
        { Answer: not null } => "An answer is ready. Check the passage it used.",
        { CaseSource: CaseSourceState.NotChecked } => "A case is open. Choose its file again to ask.",
        { CaseSource: CaseSourceState.SameContent } => "The chosen file has the same content as in the case.",
        { CaseSource: CaseSourceState.OtherContent } => "The chosen file changed since the case.",
        { CaseSource: CaseSourceState.OtherFile } => "The chosen file is not the file of the case.",
        { Source: null } => "Your work is kept. Choose a file next.",
        // Nobody knows here what the other input is, so no step below is the next one for sure.
        _ when hasOtherInput => OpenProject,
        _ when string.IsNullOrWhiteSpace(project.Question) => "The file is ready. Write a question next.",
        _ when !CanAsk(project.Question) => "The question needs a correction first.",
        _ when !IsPort(project.Port) => "The port needs a correction first.",
        { Server: null } => "Check the local server next.",
        _ => "Ready to review the request."
    };

    // The rule of the review for a question: not too long, no signs that do not show except a tab and the ends of lines, and no half of a letter.
    private static bool CanAsk(string question) {
        if (question.Length > ProjectLimits.QuestionCharacters) return false;
        for (int i = 0; i < question.Length; i++) {
            if (char.IsControl(question[i]) && question[i] is not ('\t' or '\r' or '\n')) return false;
            if (char.IsSurrogate(question[i]) && (i + 1 == question.Length || !char.IsSurrogatePair(question[i], question[++i]))) return false;
        }
        return true;
    }

    private static bool IsPort(int port) => port is >= 1 and <= 65535;

    // Only what is known. Simple names the file, Normal adds the task, and Developer adds the exact facts and the limits.
    private static IEnumerable<HomeFact> FactsOf(ProjectState project, WorkspaceLayout layout) {
        bool isDeveloper = layout == WorkspaceLayout.Developer;
        if (project.Source is { } source) {
            yield return new("File", source.Name);
            if (isDeveloper) {
                yield return new("Place", source.Reference.Distribution is { } distribution ? $"WSL, {distribution}" : "Windows");
                yield return new("Folder", source.Reference.Folder);
                yield return new("Length", $"{source.Lines.Length} {(source.Lines.Length == 1 ? "line" : "lines")}, {source.Bytes} {(source.Bytes == 1 ? "byte" : "bytes")}");
                yield return new("Fingerprint", source.Sha256);
            }
        } else if (project.Case is { } opened) {
            yield return new("File", $"{opened.Source.Name}, named by the case and not chosen yet");
        }
        if (layout == WorkspaceLayout.Simple) yield break;
        if (!string.IsNullOrWhiteSpace(project.Question)) yield return new("Question", project.Question);
        if (isDeveloper) {
            yield return new("Profile", project.Profile.ToString());
            yield return new("Server", !IsPort(project.Port) ? "127.0.0.1, no valid port" : $"127.0.0.1:{project.Port}, {(project.Server is null ? "not checked" : "checked")}");
        }
        if (project.Server is { } server) {
            yield return new("Model", server.Model);
            if (isDeveloper) {
                yield return new("Build", server.Build);
                yield return new("Context", $"{server.ContextTokens} tokens");
            }
        }
        // The answer keeps its own file, because the person can already have chosen the next one.
        if (project.Answer is { } answer) {
            string lines = answer.FirstLine == answer.LastLine ? $"Line {answer.FirstLine}" : $"Lines {answer.FirstLine} to {answer.LastLine}";
            yield return new("Answer", $"{lines} of {answer.Source.Name}");
        }
        if (isDeveloper) {
            yield return new("Limits", $"One .md or .txt file, up to {ProjectLimits.SourceBytes / 1024} KiB and {ProjectLimits.SourceLines} lines. " +
                $"A question has up to {ProjectLimits.QuestionCharacters} characters.");
        }
    }

    // The text keeps its width, and the plates take only what is left.
    private void PlaceParts() {
        bool isLarge = ActualWidth >= LargePlatesFrom, hasPlates = ActualWidth >= PlatesFrom;
        double gap = isLarge ? 64 : 40;
        SetShown(Art, hasPlates);
        Art.Width = isLarge ? 400 : 260;
        Art.Margin = new Thickness(gap, 8, 0, 0);
        Board.Margin = new Thickness(isLarge ? 32 : 24);
        Board.MaxWidth = TextWidth + (hasPlates ? gap + Art.Width : 0);
    }

    private static void SetShown(UIElement part, bool isShown) => part.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
}

// One known fact of a project, with its name.
internal sealed record HomeFact(string Name, string Value) {
    public string Spoken => $"{Name}: {Value}";
}
