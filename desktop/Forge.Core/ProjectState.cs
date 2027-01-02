using System;

namespace Forge.Core;

/// <summary>The step that a session runs now.</summary>
public enum ProjectWork { None, Choosing, Checking, Reviewing, Sending, Saving, Opening, ReadingInWsl }

/// <summary>What is known about the file of an opened case.</summary>
public enum CaseSourceState { NotChecked, SameContent, OtherContent, OtherFile }

/// <summary>All that the window shows of a project. Each step gives a new one.</summary>
public sealed record ProjectState {
    internal ProjectState() { }

    /// <summary>The chosen file, as it was when it was read.</summary>
    public SourceSnapshot? Source { get; internal init; }

    public string Question { get; internal init; } = "";

    /// <summary>The number that the person gave last. A check refuses one that is no port.</summary>
    public int Port { get; internal init; } = ProjectLimits.DefaultPort;

    /// <summary>What the server said at the last check. A send asks it again.</summary>
    public ServerFacts? Server { get; internal init; }

    public AnswerProfile Profile { get; internal init; } = AnswerProfile.Concise;
    public AnswerProfile OtherProfile => Other(Profile);

    /// <summary>The profile that Restore brings back.</summary>
    public AnswerProfile? ProfileBefore { get; internal init; }

    public ProjectWork Work { get; internal init; }

    /// <summary>The one send that the person may allow now.</summary>
    public SendReview? ToSend { get; internal init; }

    /// <summary>The one read in WSL that the person may allow now.</summary>
    public WslRead? ToRead { get; internal init; }

    public ProjectAnswer? Answer { get; internal init; }

    /// <summary>The answer to the same question and file with the other profile.</summary>
    public ProjectAnswer? OtherAnswer { get; internal init; }

    /// <summary>The person opened the lines that the answer names.</summary>
    public bool PassageSeen { get; internal init; }

    /// <summary>The case that Save writes.</summary>
    public CaseDraft? ToSave { get; internal init; }

    /// <summary>The person reviewed a case for this answer. The other profile needs it.</summary>
    public bool CaseReviewed { get; internal init; }

    /// <summary>The opened case.</summary>
    public ProjectCase? Case { get; internal init; }

    /// <summary>Compares the chosen file with the file of the opened case. It reads nothing.</summary>
    public CaseSourceState? CaseSource =>
        Case is null ? null :
        Source is null ? CaseSourceState.NotChecked :
        !Source.Reference.IsSamePlace(Case.Source) ? CaseSourceState.OtherFile :
        Source.Sha256 == Case.Sha256 ? CaseSourceState.SameContent : CaseSourceState.OtherContent;

    internal static AnswerProfile Other(AnswerProfile profile) => profile == AnswerProfile.Concise ? AnswerProfile.Explain : AnswerProfile.Concise;

    /// <summary>Gives only the name of the type, so that no text of the person comes into a log.</summary>
    public override string ToString() => nameof(ProjectState);
}

/// <summary>The one file that the small reader of Forge reads in its WSL distribution after a yes. It counts one time, and only while the session shows it.</summary>
public sealed class WslRead {
    internal WslRead(string distribution, FileReference file) => (Distribution, File) = (distribution, file);

    public string Distribution { get; }

    /// <summary>The whole path, as Linux writes it.</summary>
    public string Path => File.LinuxPath;

    internal FileReference File { get; }
}

/// <summary>Exactly what one send gives to the model. It counts one time, and only while the session shows it.</summary>
public sealed class SendReview {
    internal SendReview(SourceSnapshot source, ServerFacts server, string question, AnswerProfile profile, bool isSecond) =>
        (Source, Server, Question, Profile, IsSecond, Body) = (source, server, question, profile, isSecond, ModelRequest.Body(source, question, server.Model, profile));

    public SourceSnapshot Source { get; }
    public string FileName => Source.Name;
    public int LineCount => Source.Lines.Length;
    public string Question { get; }
    public string Model => Server.Model;
    public int Port => Server.Port;
    public AnswerProfile Profile { get; }

    /// <summary>The whole text that goes to the server. It names no folder and no expected answer.</summary>
    public string Body { get; }

    internal ServerFacts Server { get; }
    internal bool IsSecond { get; }
}

/// <summary>The words of the model and the lines that it names. The lines are in the file, but nobody checked yet that they support the words.</summary>
public sealed class ProjectAnswer {
    internal ProjectAnswer(ModelReply reply, SendReview sent) =>
        (Text, FirstLine, LastLine, Question, Profile, Source, Server) = (reply.Text, reply.FirstLine, reply.LastLine, sent.Question, sent.Profile, sent.Source, sent.Server);

    public string Text { get; }
    public int FirstLine { get; }
    public int LastLine { get; }
    public string Question { get; }
    public AnswerProfile Profile { get; }

    /// <summary>The file as it was sent.</summary>
    public SourceSnapshot Source { get; }

    public ServerFacts Server { get; }
}

/// <summary>A reviewed case and the exact text of its file.</summary>
public sealed class CaseDraft {
    internal CaseDraft(ProjectCase reviewed) => (Case, Text) = (reviewed, reviewed.ToText());

    public ProjectCase Case { get; }
    public string Text { get; }
}
