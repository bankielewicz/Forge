using System.Globalization;
using System.Linq;
using Forge.Core;

namespace Forge.Desktop;

// Why a step did not happen: the reason, how far the question came, what stays, and one way on.
internal static class ProblemWords {
    private const string SameServer = "The second answer needs the same server and model as the first one. Check the server again.";

    public static ProjectMessage For(ProjectProblem problem, ProjectStep step, ProjectState after, CultureInfo culture, bool isWslFile, bool byReader) {
        (string title, string reason) = Reason(problem, step, after, culture, byReader);
        bool hasAnswer = after.Answer is not null;
        ProjectNext next = NextOf(problem, step, hasAnswer);
        // The permission for the reader in WSL ends with each check that fails or is stopped.
        if (byReader && after.Source is null && next is ProjectNext.Review or ProjectNext.ReviewOther) next = ProjectNext.ChooseFile;
        string way = Way(problem, step, next, hasAnswer);
        if (next == ProjectNext.CheckServer && (IsSecond(step) || step == ProjectStep.CheckServer) && after.Answer is { } first && first.Server.Port != after.Port) {
            // A check of the port that is set now can never bring the second answer.
            next = ProjectNext.EditPort;
            way = $"The second answer needs the same server and model as the first one, at {Address(first.Server.Port)}. Enter the port of that server, then check it.";
        }
        if (isWslFile && step == ProjectStep.ChooseFile && problem == ProjectProblem.FileNotVerified) {
            // Windows can refuse the same WSL file every time. The problem does not say which fact was missing, so the words do not claim it.
            title = "Windows could not verify the WSL file";
            reason = "Forge needs the file ID and owner. Windows may not report both.";
            way = "Check the distribution and path, or choose a Windows file you can share.";
        }
        string[] parts = { reason, Reached(problem, step), Stays(problem, step, after), problem != ProjectProblem.Busy && IsSend(step) ? "Sending again needs a new review." : "", way };
        return new ProjectMessage(title, string.Join(' ', parts.Where(part => part.Length > 0)), next);
    }

    private static string Mismatch(SourceSnapshot chosen, SourceSnapshot first) {
        // At the same place the way makes the difference, because the two ways prove different facts of the file.
        if (chosen.IsFromWslReader == first.IsFromWslReader || Place(chosen.Reference) != Place(first.Reference)) return $"The first answer came from {Place(first.Reference)}.";
        (string before, string now) = first.IsFromWslReader ? ("WSL", "Windows") : ("Windows", "WSL");
        return $"{before} read it for the first answer, and {now} read it now. Both answers need the same way.";
    }

    private static string Address(int port) => string.Create(CultureInfo.InvariantCulture, $"127.0.0.1:{port}");

    private static string Place(FileReference file) => $"{file.Name} in the folder {file.Folder}" + (file.Distribution is { } distribution ? $" of WSL, {distribution}" : "");

    private static bool IsSend(ProjectStep step) => step is ProjectStep.Send or ProjectStep.SendOther;

    private static bool IsSecond(ProjectStep step) => step is ProjectStep.ReviewOther or ProjectStep.SendOther;

    private static bool IsCase(ProjectStep step) => step is ProjectStep.SaveCase or ProjectStep.OpenCase;

    // These come only after the server got the text.
    private static bool IsReply(ProjectProblem problem) => problem is >= ProjectProblem.ContextTooSmall and <= ProjectProblem.CitationOutside;

    // Another check of the same server cannot help here.
    private static bool NeedsAnotherServer(ProjectProblem problem) => problem is ProjectProblem.ServerNeedsKey or ProjectProblem.ServerHasManyModels or ProjectProblem.ServerNotLlama;

    // Windows only cannot tell it now, so the same file can work later.
    private static bool CanPass(ProjectProblem problem) => problem is ProjectProblem.FileInUse or ProjectProblem.FileNotAllowed or ProjectProblem.FileNotVerified
        or ProjectProblem.FileNotOnComputer or ProjectProblem.FileTooSlow or ProjectProblem.EarlierReadRuns or ProjectProblem.WslReaderNotReady or ProjectProblem.Stopped;

    private static bool IsPath(ProjectProblem problem) => problem is <= ProjectProblem.DistributionNotFound or ProjectProblem.FileNotFound;

    private static ProjectNext NextOf(ProjectProblem problem, ProjectStep step, bool hasAnswer) => problem == ProjectProblem.Busy ? ProjectNext.Wait : step switch {
        ProjectStep.ChooseFile => ProjectNext.ChooseFile,
        ProjectStep.SetPort => ProjectNext.EditPort,
        ProjectStep.CheckServer => problem == ProjectProblem.PortOutside || NeedsAnotherServer(problem) && !hasAnswer ? ProjectNext.EditPort : ProjectNext.CheckServer,
        ProjectStep.ReviewCase => problem switch {
            ProjectProblem.NoAnswer => ProjectNext.Review,
            ProjectProblem.PassageNotSeen => ProjectNext.ShowPassage,
            _ => ProjectNext.EditExpected
        },
        ProjectStep.SaveCase => problem == ProjectProblem.CaseNotReviewed ? ProjectNext.ReviewCase : ProjectNext.ChoosePlace,
        ProjectStep.OpenCase => ProjectNext.OpenCase,
        ProjectStep.ChangeProfile => problem == ProjectProblem.NoOtherAnswer ? ProjectNext.ReviewOther : ProjectNext.None,
        _ => NextOfRequest(problem, step)
    };

    // A review or a send. Core forgets a changed file, and after a problem with the server also what the server said.
    private static ProjectNext NextOfRequest(ProjectProblem problem, ProjectStep step) => problem switch {
        ProjectProblem.NoSource or ProjectProblem.SourceChanged or ProjectProblem.WslFileNotVerified or ProjectProblem.WslReaderNotReady => ProjectNext.ChooseFile,
        ProjectProblem.NoServer or >= ProjectProblem.ServerNotFound and <= ProjectProblem.ServerChanged =>
            step == ProjectStep.Send && NeedsAnotherServer(problem) ? ProjectNext.EditPort : ProjectNext.CheckServer,
        ProjectProblem.NoAnswer when IsSecond(step) => ProjectNext.Review,
        ProjectProblem.CaseNotReviewed when IsSecond(step) => ProjectNext.ReviewCase,
        // The request is fixed, so the same review would most likely bring the same reply.
        _ when IsSecond(step) => IsReply(problem) ? ProjectNext.None : ProjectNext.ReviewOther,
        ProjectProblem.NoQuestion or ProjectProblem.QuestionTooLong or ProjectProblem.NotText => ProjectNext.EditQuestion,
        _ => IsReply(problem) ? ProjectNext.EditQuestion : ProjectNext.Review
    };

    private static string Reached(ProjectProblem problem, ProjectStep step) {
        // The step that runs instead can be a send, so this says nothing about it.
        if (problem == ProjectProblem.Busy) return "";
        if (step == ProjectStep.CheckServer) return "The check sent no question and no text of the file.";
        if (step is ProjectStep.ReviewSend or ProjectStep.ReviewOther) return "Nothing was sent.";
        if (!IsSend(step)) return "";
        if (problem is ProjectProblem.NotReviewed or ProjectProblem.ServerNotFound) return "Nothing was sent.";
        return IsReply(problem) ? "The server received the question and the text of the file." : "The question and the text of the file may have reached the server.";
    }

    private static string Stays(ProjectProblem problem, ProjectStep step, ProjectState after) => step switch {
        ProjectStep.ChooseFile when after.Source is not null => "The file from before stays chosen.",
        ProjectStep.SaveCase => "The case is not saved.",
        ProjectStep.OpenCase => "The current project did not change.",
        _ => IsSecond(step) && problem != ProjectProblem.NoAnswer ? "The first answer stays." : ""
    };

    private static string Way(ProjectProblem problem, ProjectStep step, ProjectNext next, bool hasAnswer) => next switch {
        ProjectNext.Wait => "Wait until the other step ends.",
        ProjectNext.ChooseFile when IsSecond(step) => "The second answer needs the same file with the same content as the first one. Choose the same file again.",
        ProjectNext.ChooseFile when step == ProjectStep.ChooseFile && problem == ProjectProblem.WslFileNotVerified => "Use the exact path without links.",
        ProjectNext.ChooseFile when step == ProjectStep.ChooseFile && problem == ProjectProblem.NotReviewed => "Choose the file again and confirm its path.",
        ProjectNext.ChooseFile when step == ProjectStep.ChooseFile && !CanPass(problem) => IsPath(problem) ? "Choose another file or correct the path." : "Choose another file.",
        ProjectNext.ChooseFile => problem == ProjectProblem.NoSource ? "Choose a file." : "Choose the file again.",
        ProjectNext.EditQuestion => problem == ProjectProblem.NoQuestion ? "Type a question." : "Change the question.",
        ProjectNext.EditPort => problem == ProjectProblem.PortOutside ? "Enter a port in this range." : "Enter the port of another server.",
        ProjectNext.CheckServer when IsSecond(step) || step == ProjectStep.CheckServer && hasAnswer => SameServer,
        ProjectNext.CheckServer => problem == ProjectProblem.NoServer ? "Check the server." : "Check the server again.",
        ProjectNext.Review => problem == ProjectProblem.NoAnswer ? "Review the question and send it first." : "Review the question again.",
        ProjectNext.ReviewOther => step == ProjectStep.ChangeProfile ? "Review the other profile first." : "Both answers need the same question. Review the other profile again.",
        ProjectNext.ShowPassage => "Show the passage and read it first.",
        ProjectNext.EditExpected => problem == ProjectProblem.NoExpectedAnswer ? "Type the expected answer." : "Change the expected answer.",
        ProjectNext.ReviewCase => step == ProjectStep.SaveCase ? "Review the case again before you save." : "Review the case first.",
        ProjectNext.ChoosePlace => "Choose another place.",
        ProjectNext.OpenCase => CanPass(problem) ? "Open the case again." : IsPath(problem) ? "Open another case or correct the path." : "Open another case.",
        _ => IsSecond(step) ? "Both answers need the same question. Keep the current profile." : "Keep the current profile."
    };

    private static (string Title, string Reason) Reason(ProjectProblem problem, ProjectStep step, ProjectState after, CultureInfo culture, bool byReader) {
        return problem switch {
            ProjectProblem.PathNotFull => ("The path is not complete", IsCase(step)
                ? "A case needs the full path, from the letter of a Windows drive on."
                : "Use the full path, from the letter of the drive or from the first / of WSL on."),
            ProjectProblem.PathNotExact => ("The path is not exact", $"Write it just as its own system does, with at most {Number(ProjectLimits.PathCharacters)} characters."),
            ProjectProblem.PathNotLocal => IsCase(step)
                ? ("The case needs a Windows drive", "A case file must be on a Windows drive of this computer. WSL and a network do not work for it.")
                : ("The file is not on this computer", "Forge reads no file from a network."),
            ProjectProblem.DistributionNotNamed => ("The WSL distribution has no exact name", "Use its name as WSL shows it, such as Ubuntu."),
            ProjectProblem.FileTypeNotAllowed => ("Forge does not take this type of file", IsCase(step) ? "The name of a case ends with .forgecase." : "The name must end with .txt or .md."),

            ProjectProblem.DistributionNotFound => ("The WSL distribution does not answer", "Windows cannot find it now, or cannot open its files."),
            ProjectProblem.FolderNotFound => ("The folder is not there", "Forge makes no new folder."),
            ProjectProblem.FolderIsLink => ("A folder in the path is a link", "Forge follows no links."),
            ProjectProblem.FileNotFound => ("The file is not there", "Windows finds nothing with this name."),
            ProjectProblem.FileNotAllowed => ("Windows does not allow it", step == ProjectStep.SaveCase ? "This account may not make a file there." : "This account may not read the file."),
            ProjectProblem.FileInUse => ("The file is in use", "A program can write to it now. Close the file there first."),
            ProjectProblem.NotAPlainFile => ("This is no plain file", "It is a folder, a link or a device."),
            ProjectProblem.FileHasOtherNames => ("The file has more than one name", "It is linked from other places too, and Forge takes only a file with one name."),
            ProjectProblem.FileNotOnComputer => ("The file is only online", "Let its cloud program keep it on this computer first."),
            ProjectProblem.FileNotVerified => step == ProjectStep.SaveCase
                ? ("Windows cannot identify the drive", "Forge saves only on a drive that Windows knows.")
                : ("Windows cannot identify the file", "Forge must be able to know the same file again later."),
            ProjectProblem.FileTooSlow => ("The file takes too long", $"It gave no answer in {Number(ProjectLimits.FileTime.TotalSeconds)} seconds."),
            ProjectProblem.EarlierReadRuns => ("An earlier read still runs",
                (byReader ? "An earlier read has not ended. Forge did not start the reader. " : "Windows has not ended an earlier read. Forge did not open the file again. ") +
                $"It keeps one read for each drive or distribution, and at most {Number(ProjectLimits.FileReads)} in all. Wait a moment."),

            ProjectProblem.WslFileNotVerified => ("WSL could not verify this file", step == ProjectStep.ChooseFile
                ? "Choose a regular .txt or .md file that you own in this distribution."
                : "It must be a regular .txt or .md file that you own in this distribution. The path must be exact and have no links."),
            ProjectProblem.WslReaderNotReady => ("The reader in WSL is not ready",
                "Check the distribution name. The reader needs x64 Linux, a non-root user and .NET 10 at /usr/bin/dotnet."),

            ProjectProblem.FileEmpty => ("The file is empty", "It has no text for a question."),
            ProjectProblem.FileTooLarge => IsCase(step)
                ? ("The case file is too large", $"Forge takes at most {Number(ProjectLimits.CaseBytes / 1024)} KiB.")
                : ("The file is too large", $"Forge takes at most {Number(ProjectLimits.SourceBytes / 1024)} KiB and cuts nothing off."),
            ProjectProblem.TooManyLines => ("The file has too many lines", $"Forge takes at most {Number(ProjectLimits.SourceLines)} lines and cuts nothing off."),
            ProjectProblem.NotUtf8 => ("The file is not UTF-8 text", "Save it as UTF-8 in its own program first."),
            ProjectProblem.NotText => step switch {
                ProjectStep.ReviewCase => ("The expected answer is not plain text", "It has signs that do not show."),
                ProjectStep.ReviewSend or ProjectStep.ReviewOther or ProjectStep.Send or ProjectStep.SendOther => ("The question is not plain text", "It has signs that do not show."),
                _ => ("The file is not plain text", "It has signs that do not show.")
            },

            ProjectProblem.Busy => ("Forge is busy", "This step did not start."),
            ProjectProblem.Stopped => ("The step was stopped", IsSend(step) ? "A late answer does not count." : "A late result does not count."),
            ProjectProblem.NoSource => ("No file is chosen", "A question needs one file."),
            ProjectProblem.NoQuestion => ("The question is empty", "The model needs your words."),
            ProjectProblem.QuestionTooLong => ("The question is too long", $"It can have at most {Number(ProjectLimits.QuestionCharacters)} characters. Forge cuts nothing off."),
            ProjectProblem.PortOutside => ("This is no port", "A port is a whole number from 1 to 65535."),
            ProjectProblem.NoServer => ("No server is checked", "Forge must know the server and its model first."),
            ProjectProblem.NotReviewed when step == ProjectStep.ChooseFile => ("Review the file again", "Approval applies once to the exact file you reviewed."),
            ProjectProblem.NotReviewed => ("This permission is used up", "It counts one time, and only for the facts that the review shows now."),
            // The review keeps a file that the person chose since the first answer. A file that a new read refused is gone from the state.
            ProjectProblem.SourceChanged when step == ProjectStep.ReviewOther && after is { Source: { } chosen, Answer: { } first } =>
                ("The chosen file does not match the first answer", Mismatch(chosen, first.Source)),
            ProjectProblem.SourceChanged => ("The file is not the same any more", "Its content or the file itself changed after Forge read it."),

            ProjectProblem.ServerNotFound => ("No server answers", $"Nothing listens at {Address(after.Port)}. Start your server first."),
            ProjectProblem.ServerTooSlow => ("The server takes too long", step == ProjectStep.CheckServer
                ? $"It gave no answer in {Number(ProjectLimits.ProbeTime.TotalSeconds)} seconds."
                : "It gave no answer in time."),
            ProjectProblem.ServerNeedsKey => ("The server requires an API key", "This version cannot supply an API key. Leave the protection of the server as it is. Your question stays here."),
            ProjectProblem.ServerRefused => ("The server refused the request", "Its own rules do not allow it. Look for the reason in the log of the server."),
            ProjectProblem.ServerLoading => ("The model is still loading", "Wait until the server is ready."),
            ProjectProblem.ServerAsleep => ("The server sleeps", "Its model is not in memory now. Wake it in its own window first."),
            ProjectProblem.ServerHasNoModel => ("The server has no model", "Load one model there first."),
            ProjectProblem.ServerHasManyModels => ("The server has more than one model", "Forge needs a server with exactly one."),
            ProjectProblem.ServerNotLlama => ("This is no llama.cpp server", "The program there does not answer like llama-server."),
            ProjectProblem.ServerFailed => ("The server reports an error", "Look for the reason in the log of the server."),
            ProjectProblem.ServerLost => ("The connection ended", "The server closed it before its answer was complete."),
            ProjectProblem.ServerAnswerTooLarge => ("The server says too much", "Its answer is larger than Forge takes, and Forge uses no part of it."),
            ProjectProblem.ServerAnswerUnclear => ("The server is not clear", "Its answer misses facts that Forge needs."),
            ProjectProblem.ServerChanged when IsSecond(step) && after.Answer is { } first =>
                ("The server does not match the first answer", $"The first answer came from the model {first.Server.Model} at {Address(first.Server.Port)}. It must run there with the same settings."),
            ProjectProblem.ServerChanged => ("The server is not the same any more", "It does not run the same model with the same settings as before."),

            ProjectProblem.ContextTooSmall => ("The text does not fit into the model", after.Server is { } server
                ? $"The model has room for {Number(server.ContextTokens)} tokens, and the answer needs a part of them."
                : "The model has no room for the file, the question and an answer."),
            ProjectProblem.ReplyCutOff => ("The answer was cut off", $"It reached its limit of {Number(ProjectLimits.ReplyTokens)} tokens or the end of the context. Forge shows no part of it."),
            ProjectProblem.ReplyEmpty => ("The answer is empty", "The model gave no words."),
            ProjectProblem.ReplyUnclear => ("The answer is not clear", "It does not have the form that Forge asked for."),
            ProjectProblem.CitationOutside => ("The answer names lines that are not there", "Forge cannot show a passage for it."),

            ProjectProblem.NoAnswer => ("There is no answer yet", IsSecond(step) ? "The other profile comes after a first answer." : "A case needs an answer of the model."),
            ProjectProblem.PassageNotSeen => ("The passage is not checked yet", "A case needs your own look at the lines that the answer names."),
            ProjectProblem.NoExpectedAnswer => ("The expected answer is empty", "A case needs the answer that you expect."),
            ProjectProblem.ExpectedAnswerTooLong => ("The expected answer is too long", $"It can have at most {Number(ProjectLimits.ExpectedAnswerCharacters)} characters. Forge cuts nothing off."),
            ProjectProblem.CaseNotReviewed => ("The case is not reviewed", IsSecond(step) ? "The other profile comes after a reviewed case." : "Only the case that you reviewed last can be saved."),
            ProjectProblem.CaseExists => ("The name is already taken", "The file that is there did not change."),
            ProjectProblem.CaseNotSaved => ("Windows could not make the case file", "It did not take the whole text."),
            ProjectProblem.CaseNotSupported => ("The case is from another version", "This version cannot read its form."),
            ProjectProblem.CaseUnclear => ("The case file is not clear", "A fact in it is missing or not allowed."),
            ProjectProblem.NoOtherAnswer => ("There is no second answer", "The other profile has not answered this question."),
            _ => ("There is no earlier profile", "Forge has nothing to restore.")
        };

        string Number(double value) => value.ToString("N0", culture);
    }
}
