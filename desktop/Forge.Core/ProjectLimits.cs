using System;

namespace Forge.Core;

/// <summary>The limits of a project. The window shows these numbers. Nothing is cut to fit them.</summary>
public static class ProjectLimits {
    public const int SourceBytes = 32 * 1024;
    public const int SourceLines = 400;
    public const int QuestionCharacters = 2000;
    public const int ExpectedAnswerCharacters = 8000;

    /// <summary>The most characters of a path.</summary>
    public const int PathCharacters = 1000;

    /// <summary>The largest case file. Every case inside the other limits fits in it.</summary>
    public const int CaseBytes = 128 * 1024;

    /// <summary>How many lines a passage shows before and after the lines that an answer names.</summary>
    public const int LinesAround = 2;

    public const int DefaultPort = 8080;

    /// <summary>The most tokens of one reply. Both profiles have the same limit.</summary>
    public const int ReplyTokens = 1024;

    public const int ReplyBytes = 64 * 1024;

    /// <summary>The most bytes of what a server says about itself. The chat template of a model is a part of it.</summary>
    public const int ProbeBytes = 256 * 1024;

    /// <summary>The most reads of files that can wait for Windows at one time. A drive or a WSL distribution has only one of them.</summary>
    public const int FileReads = 4;

    /// <summary>How long a file may take to answer. Windows can start a WSL distribution in that time.</summary>
    public static readonly TimeSpan FileTime = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan ProbeTime = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ReplyTime = TimeSpan.FromMinutes(5);
}
