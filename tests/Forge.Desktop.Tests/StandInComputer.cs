using System;
using System.Collections.Generic;
using System.Windows.Media;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The computer of a window test. Its files, its server, the file windows and the browser exist only here. It counts what the window
// asks for, and it gives nothing that a test did not put there.
internal sealed class StandInComputer : IProjectTools {
    public const string Distribution = "Ubuntu", Rules = "/shop/Rules.md", WindowsRules = @"C:\Shop\Rules.md";
    public const string Place = @"C:\Cases\repair.forgecase", OtherPlace = @"C:\Cases\second.forgecase";
    public const string Question = "Can I refund a lamp after 30 days?", Expected = "No. Offer a repair after 30 days.";
    public const string Nothing = "0 file steps, 0 connections, 0 file windows, 0 browsers";

    public static readonly string[] Lines = {
        "Rules of the shop", "", "A lamp can come back for 30 days.", "After 30 days, offer a repair.", "\tAsk the duty lead first.",
        "The repair is free in the first year.", "Keep the receipt.", "Thank the customer."
    };

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
    private readonly Queue<string?> _picks = new();
    private int _browserAsks;

    public StandInComputer() {
        Put(Rules, Lines);
        Files.Add(ProjectFiles.Source(WindowsRules), Text(Lines));
        Files.AddFolders(ProjectFiles.Case(Place));
    }

    public PretendFiles Files { get; } = new();

    // The same files of WSL for the reader that Forge can start there. It counts its starts.
    public PretendReader Reader { get; } = new();
    public PretendLlama Llama { get; } = new() { Reply = PretendLlama.Cited("No. Offer a repair.", 4, 4) };
    public List<ProjectSession> Projects { get; } = new();

    // What Windows throws instead of a file window.
    public Exception? WindowFault { get; set; }

    // The file windows that opened, in their order.
    public List<string> Windows { get; } = new();

    // Runs while a file window is open. A real one lets the rest of the program go on in that time.
    public Action? WhileOpen { get; set; }

    // A computer without a browser is the usual one here, so an answer stays plain text.
    public bool HasBrowser { get; set; }
    public List<PretendBrowser> Browsers { get; } = new();

    public string Uses => $"{Files.Steps.Count} file steps, {Llama.Connections} connections, {Windows.Count} file windows, {_browserAsks} browsers";

    public ProjectSession Project {
        get {
            Assert.True(Projects.Count > 0, "The window has no project.");
            return Projects[^1];
        }
    }

    public ProjectState State => Project.State;

    // What the project has, in one line.
    public string Holds => $"{State.Source?.Name ?? "no file"}, {State.Server?.Model ?? "no server"}, {State.Answer?.Text ?? "no answer"}";

    public PretendFile RulesFile => Files[ProjectFiles.Source(Distribution, Rules).OpenPath];

    // A file of the WSL distribution.
    public void Put(string path, params string[] lines) {
        Files.Add(ProjectFiles.Source(Distribution, path), Text(lines));
        Reader.Put(Distribution, path, Text(lines));
    }

    public bool HasCase(string place = Place) => Files.Has(ProjectFiles.Case(place).OpenPath);

    public PretendFile Case(string place = Place) => Files[ProjectFiles.Case(place).OpenPath];

    // What the person does in the next file windows. Without an answer the person cancels.
    public void Pick(params string?[] paths) {
        foreach (string? path in paths) _picks.Enqueue(path);
    }

    public ProjectSession NewProject() {
        Projects.Add(new ProjectSession(Reader.With(Files), new ModelServer(Llama.Connect, Long, Long), Long));
        return Projects[^1];
    }

    public IAnswerBrowser? OpenBrowser(Visual place) {
        _browserAsks++;
        if (!HasBrowser) return null;
        Browsers.Add(new PretendBrowser());
        return Browsers[^1];
    }

    public string? PickFile() => Next("file");

    public string? PickCase() => Next("case");

    public string? PickPlace(string name) => Next("place for " + name);

    private string? Next(string window) {
        if (WindowFault is { } fault) throw fault;
        Windows.Add(window);
        WhileOpen?.Invoke();
        return _picks.Count > 0 ? _picks.Dequeue() : null;
    }

    private static string Text(string[] lines) => string.Join('\n', lines) + "\n";
}
