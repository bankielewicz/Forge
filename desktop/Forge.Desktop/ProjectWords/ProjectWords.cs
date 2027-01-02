using System.Collections.Generic;
using System.Globalization;
using Forge.Core;

namespace Forge.Desktop;

// The step that the person asked for. The two sends differ in what a new try needs.
internal enum ProjectStep { ChooseFile, SetPort, CheckServer, ReviewSend, ReviewOther, Send, SendOther, ReviewCase, SaveCase, OpenCase, ChangeProfile }

// The place that helps next. The window can lead there, but it never starts a step by itself.
internal enum ProjectNext { None, Wait, ChooseFile, EditQuestion, EditPort, CheckServer, Review, ReviewOther, ShowPassage, EditExpected, ReviewCase, ChoosePlace, OpenCase }

internal sealed record ProjectMessage(string Title, string Detail, ProjectNext Next) {
    // The words for one announcement.
    public string Sentence => $"{Title}. {Detail}";
}

// What the window says about the steps of a project. It reads nothing and asks nobody.
internal static class ProjectWords {
    // The state is the one after the step. It holds no refused file, so the caller says if the choice was a WSL file, and if the reader in WSL reads it.
    public static ProjectMessage Explain(ProjectProblem problem, ProjectStep step, ProjectState after, CultureInfo culture, bool isWslFile = false, bool byReader = false) =>
        ProblemWords.For(problem, step, after, culture, isWslFile, byReader);

    public static string ReaderStarts(string distribution) => $"Forge uses the WSL reader again. This can start {distribution}.";

    // What runs now, or nothing.
    public static ProjectMessage? Progress(ProjectState state, CultureInfo culture) {
        const string stop = "Stop ends this step.";
        string seconds = ProjectLimits.FileTime.TotalSeconds.ToString("N0", culture), minutes = ProjectLimits.ReplyTime.TotalMinutes.ToString("N0", culture);
        string starts = state.Source is not { Reference.Distribution: { } distribution } source ? ""
            : source.IsFromWslReader ? " " + ReaderStarts(distribution) : $" Windows can start {distribution} for that.";
        return state.Work switch {
            ProjectWork.Choosing => Says("Forge reads the file", $"Windows has up to {seconds} seconds for it. {stop}"),
            ProjectWork.ReadingInWsl => Says("Forge reads the file with WSL",
                $"Forge may start the distribution. It waits up to {seconds} seconds for the file. Nothing is sent. Choose Stop to cancel."),
            ProjectWork.Checking => Says("Forge checks the server", $"The check sends no question and no text of the file. {stop}"),
            ProjectWork.Reviewing => Says("Forge prepares the review", $"It reads the file again.{starts} Nothing is sent. {stop}"),
            ProjectWork.Sending => Says("The model works on the answer", $"Forge reads the file again before and after the send.{starts} The question and the text of the file may have reached the server. " +
                $"The answer can take up to {minutes} minutes. Stop ends the wait, and a late answer does not count."),
            ProjectWork.Saving => Says("Forge saves the case", "A save runs to its end."),
            ProjectWork.Opening => Says("Forge opens the case", $"Forge reads only the case file. {stop}"),
            _ => null
        };

        static ProjectMessage Says(string title, string detail) => new(title, detail, ProjectNext.Wait);
    }

    // Comes before a file of WSL is read. Without a name, the path can still be one of WSL.
    public static ProjectMessage WslStart(string? distribution) => new("WSL can start",
        $"“Use this file” asks Windows to read it. {(distribution is null ? "For a path in WSL, Windows can start its WSL distribution" : $"Windows can start {distribution}")} to open the file. " +
        "Forge runs no command there. If Windows cannot verify it, you can ask WSL to read it instead. Then a small reader runs there.", ProjectNext.ChooseFile);

    // What a new project or an opened case drops, or nothing. The question of an opened case is still in its file.
    public static ProjectMessage? Replace(ProjectState state) {
        var lost = new List<string>();
        if (!string.IsNullOrWhiteSpace(state.Question) && state.Question != state.Case?.Question) lost.Add("the question");
        if (state.Source is not null) lost.Add("the choice of the file");
        if (state.Answer is not null) lost.Add("the answer");
        if (state.OtherAnswer is not null) lost.Add("the second answer");
        if (state.ToSave is not null) lost.Add("the case that is not saved");
        if (lost.Count == 0) return null;
        string all = lost.Count == 1 ? lost[0] : $"{string.Join(", ", lost.GetRange(0, lost.Count - 1))} and {lost[^1]}";
        return new ProjectMessage("This replaces the current project", $"Forge drops {all}. No file is deleted.", ProjectNext.None);
    }

    public static ProjectMessage UseOther(ProjectState state) {
        AnswerProfile first = state.Answer?.Profile ?? state.Profile, second = state.OtherAnswer?.Profile ?? state.OtherProfile;
        return new ProjectMessage($"Use the {second} profile", $"It is for the next question. This does not show that its answers are better. This sends nothing. You can restore {first}.", ProjectNext.None);
    }

    public static ProjectMessage Restore(ProjectState state) =>
        new($"Restore the {state.ProfileBefore ?? state.OtherProfile} profile", "It is for the next question. Both answers stay. This sends nothing.", ProjectNext.None);

    // How the chosen file stands to the one of the opened case, or nothing without a case.
    public static ProjectMessage? CaseSource(ProjectState state) => state.CaseSource switch {
        null => null,
        CaseSourceState.NotChecked => new("The file of the case is not checked", "A case gives no permission to read it. Choose the file again to compare it.", ProjectNext.ChooseFile),
        CaseSourceState.SameContent => new("The file is still the same", "It has the same content as in the case.", ProjectNext.None),
        CaseSourceState.OtherContent => new("The file changed", "It has other content than in the case. The facts of the case stay as they are.", ProjectNext.None),
        _ => new("This is another file", "The case names a file at a different place. Choose that file to compare it.", ProjectNext.ChooseFile)
    };

    public static ProjectSheet ForRead(WslRead read) => ProjectSheet.ForRead(read);

    public static ProjectSheet ForSend(SendReview review, ProjectState state, bool isSecond, CultureInfo culture) => ProjectSheet.ForSend(review, state, isSecond, culture);

    public static ProjectSheet ForCase(CaseDraft draft, string destination, CultureInfo culture) => ProjectSheet.ForCase(draft, destination, culture);
}
