using System;

namespace Forge.Core;

/// <summary>Why a step of a project did not happen. The window has one text for each reason.</summary>
public enum ProjectProblem {
    // The place of a file, as text.
    PathNotFull = 1,
    PathNotExact,
    PathNotLocal,
    DistributionNotNamed,
    FileTypeNotAllowed,

    // What Windows says about the file and the folders above it.
    DistributionNotFound,
    FolderNotFound,
    FolderIsLink,
    FileNotFound,
    FileNotAllowed,
    FileInUse,
    NotAPlainFile,
    FileHasOtherNames,
    FileNotOnComputer,
    FileNotVerified,
    FileTooSlow,

    // Windows has not ended an earlier read, so nothing new was opened. The person can try again a little later.
    EarlierReadRuns,

    // The small reader of Forge in WSL. It says no more about the file, and no text of it or of WSL comes here.
    WslFileNotVerified,
    WslReaderNotReady,

    // What is in a file or in a field.
    FileEmpty,
    FileTooLarge,
    TooManyLines,
    NotUtf8,
    NotText,

    // What a step needs before it can run.
    Busy,
    Stopped,
    NoSource,
    NoQuestion,
    QuestionTooLong,
    PortOutside,
    NoServer,
    NotReviewed,
    SourceChanged,

    // The server. After each of these, the session forgets what the server said before.
    ServerNotFound,
    ServerTooSlow,
    ServerNeedsKey,
    ServerRefused,
    ServerLoading,
    ServerAsleep,
    ServerHasNoModel,
    ServerHasManyModels,
    ServerNotLlama,
    ServerFailed,
    ServerLost,
    ServerAnswerTooLarge,
    ServerAnswerUnclear,
    ServerChanged,

    // The reply of the model.
    ContextTooSmall,
    ReplyCutOff,
    ReplyEmpty,
    ReplyUnclear,
    CitationOutside,

    // The case and the other profile.
    NoAnswer,
    PassageNotSeen,
    NoExpectedAnswer,
    ExpectedAnswerTooLong,
    CaseNotReviewed,
    CaseExists,
    CaseNotSaved,
    CaseNotSupported,
    CaseUnclear,
    NoOtherAnswer,
    NoOtherProfile
}

// Ends a step with its reason. The session turns it into the answer for the window. It never holds a text of the person.
internal sealed class ProjectRefusal(ProjectProblem problem) : Exception(problem.ToString()) {
    public ProjectProblem Problem { get; } = problem;

    // The chosen file counts no more after this, whatever the reason is.
    public bool EndsSource { get; init; }
}
