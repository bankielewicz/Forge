using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Threading;
using Forge.Core;
using Microsoft.Win32;
using Xunit;

namespace Forge.Desktop.Tests;

// The file windows as Windows would get them. The test answers for the person, so no window opens, and all paths are text only.
public class WindowsToolsTests {
    private const string Name = "case.forgecase";

    [Fact]
    public void Tools_OpenNoFileWindowByThemselves() => OnHiddenThread(() => {
        Person person = new();
        WindowsTools tools = new(person.Answer);
        tools.NewProject();
        tools.OpenBrowser(new Border());
        Assert.Empty(person.Seen);
    });

    [Theory]
    [InlineData("file", "*.md *.txt")]
    [InlineData("case", "*.forgecase")]
    public void Open_TakesOneFileThatIsThere(string action, string types) => OnHiddenThread(() => {
        Person person = new();
        Pick(new WindowsTools(person.Answer), action);
        Seen seen = Assert.Single(person.Seen);
        Assert.Equal("OpenFileDialog: ValidateNames CheckPathExists CheckFileExists RestoreDirectory", seen.Rules);
        Assert.Equal((types, types, 1), (seen.FirstTypes, seen.AllTypes, seen.TypeIndex));
        Assert.Equal(("", "", ""), (seen.Name, seen.Folder, seen.Extension));
    });

    // Forge shows the case before it writes, and it never writes over a file. So Windows asks nothing about that and makes no file to try.
    [Theory]
    [InlineData(Name)]
    [InlineData("another case.forgecase")]
    public void Save_OnlyChoosesAPlace(string name) => OnHiddenThread(() => {
        Person person = new();
        new WindowsTools(person.Answer).PickPlace(name);
        Seen seen = Assert.Single(person.Seen);
        Assert.Equal("SaveFileDialog: ValidateNames CheckPathExists AddExtension RestoreDirectory", seen.Rules);
        Assert.Equal(("*.forgecase", "*.forgecase", 1), (seen.FirstTypes, seen.AllTypes, seen.TypeIndex));
        Assert.Equal((name, "", "forgecase"), (seen.Name, seen.Folder, seen.Extension));
    });

    // None of these files exists. Only the project says later whether it takes a path.
    [Theory]
    [InlineData("file", "C:\\Shop\\Read me.md")]
    [InlineData("file", "c:\\shop\\NOTES.TXT")]
    [InlineData("file", "\\\\wsl.localhost\\Ubuntu\\shop\\Notes.md")]
    [InlineData("file", "C:\\Shop\\Notes.md.lnk")]
    [InlineData("case", "D:\\Cases\\Lamp 1.forgecase")]
    [InlineData("place", "D:\\Cases\\Lamp 2.ForgeCase")]
    [InlineData("place", "D:\\Cases\\Lamp.txt")]
    public void Pick_GivesThePathAsItIs(string action, string path) => OnHiddenThread(() => {
        Person person = new() { Path = path, Says = true };
        Assert.Equal((path, 1), (Pick(new WindowsTools(person.Answer), action), person.Seen.Count));
    });

    // The file window can still hold a name when the person cancels. It counts for nothing.
    [Theory]
    [InlineData("file", false)]
    [InlineData("file", null)]
    [InlineData("case", false)]
    [InlineData("case", null)]
    [InlineData("place", false)]
    [InlineData("place", null)]
    public void Cancel_GivesNothing(string action, bool? says) => OnHiddenThread(() => {
        Person person = new() { Path = "C:\\Shop\\Left.md", Says = says };
        Assert.Equal((null, 1), (Pick(new WindowsTools(person.Answer), action), person.Seen.Count));
    });

    [Theory]
    [InlineData("file")]
    [InlineData("case")]
    [InlineData("place")]
    public void Cancel_BringsNoEarlierPathBack(string action) => OnHiddenThread(() => {
        Person person = new() { Path = "C:\\Shop\\Earlier.md", Says = true };
        WindowsTools tools = new(person.Answer);
        Assert.Equal("C:\\Shop\\Earlier.md", Pick(tools, action));
        (person.Path, person.Says) = (null, false);
        foreach (string next in new[] { "file", "case", "place" }) Assert.Null(Pick(tools, next));
        Assert.Equal(new[] { "", "", Name }, person.Seen.Skip(1).Select(seen => seen.Name));
        Assert.All(person.Seen, seen => Assert.Equal("", seen.Folder));
    });

    // A window that does not open is no cancel. The person must hear of it, so the error goes on as it is.
    [Theory]
    [InlineData("file", "state")]
    [InlineData("file", "windows")]
    [InlineData("case", "part")]
    [InlineData("place", "state")]
    [InlineData("place", "part")]
    public void Failure_GoesToTheHost(string action, string kind) => OnHiddenThread(() => {
        Exception fault = kind switch {
            "state" => new InvalidOperationException("The file window did not open."),
            "windows" => new Win32Exception(5),
            _ => new COMException("The file window did not open.", unchecked((int)0x80004005))
        };
        Person person = new() { Fault = fault };
        WindowsTools tools = new(person.Answer);
        Assert.Same(fault, Record.Exception(() => { Pick(tools, action); }));
        (person.Fault, person.Path, person.Says) = (null, "C:\\Shop\\Next.md", true);
        Assert.Equal(("C:\\Shop\\Next.md", 2), (Pick(tools, action), person.Seen.Count));
    });

    [Fact]
    public void NewProject_IsFreshAndIdle() => OnHiddenThread(() => {
        WindowsTools tools = new();
        ProjectSession first = tools.NewProject(), second = tools.NewProject();
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        first.SetQuestion("What is first?");
        Assert.Equal((null, "", null, null, ProjectWork.None), (second.State.Source, second.State.Question, second.State.Server, second.State.ToSend, second.State.Work));
    });

    // A browser needs a real window. A part that is in none gets no browser, and nothing starts.
    [Fact]
    public void OpenBrowser_GivesNoneOutsideAWindow() => OnHiddenThread(() => Assert.Null(new WindowsTools().OpenBrowser(new Border())));

    private static string? Pick(WindowsTools tools, string action) => action switch {
        "file" => tools.PickFile(),
        "case" => tools.PickCase(),
        "place" => tools.PickPlace(Name),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static void OnHiddenThread(Action test) {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() => {
            try {
                test();
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden file windows" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The hidden thread did not finish in 60 seconds.");
        failure?.Throw();
    }

    // The person at the file window. It keeps what the window was like at that moment and never opens it.
    private sealed class Person {
        public string? Path { get; set; }
        public bool? Says { get; set; } = false;
        public Exception? Fault { get; set; }
        public List<Seen> Seen { get; } = new();

        public bool? Answer(FileDialog dialog) {
            Seen.Add(new Seen(dialog));
            if (Fault is not null) throw Fault;
            if (Path is not null) dialog.FileName = Path;
            return Says;
        }
    }

    // The settings of one file window before the person answers.
    private sealed class Seen {
        public Seen(FileDialog dialog) {
            (string Rule, bool IsOn)[] rules = {
                ("ValidateNames", dialog.ValidateNames), ("CheckPathExists", dialog.CheckPathExists), ("CheckFileExists", dialog.CheckFileExists),
                ("AddExtension", dialog.AddExtension), ("AddToRecent", dialog.AddToRecent), ("DereferenceLinks", dialog.DereferenceLinks),
                ("RestoreDirectory", dialog.RestoreDirectory), ("Multiselect", dialog is OpenFileDialog { Multiselect: true }),
                ("CreatePrompt", dialog is SaveFileDialog { CreatePrompt: true }), ("OverwritePrompt", dialog is SaveFileDialog { OverwritePrompt: true }),
                ("CreateTestFile", dialog is SaveFileDialog { CreateTestFile: true })
            };
            Rules = dialog.GetType().Name + ": " + string.Join(' ', rules.Where(rule => rule.IsOn).Select(rule => rule.Rule));
            // A label and its types take turns.
            string[] types = dialog.Filter.Split('|').Where((_, at) => at % 2 == 1).ToArray();
            (FirstTypes, AllTypes, TypeIndex) = (Sorted(types.Take(1)), Sorted(types), dialog.FilterIndex);
            (Name, Folder, Extension) = (dialog.FileName, dialog.InitialDirectory, dialog.DefaultExt);
        }

        public string Rules { get; }
        public string FirstTypes { get; }
        public string AllTypes { get; }
        public int TypeIndex { get; }
        public string Name { get; }
        public string Folder { get; }
        public string Extension { get; }

        private static string Sorted(IEnumerable<string> types) =>
            string.Join(' ', types.SelectMany(all => all.Split(';')).Select(type => type.Trim()).Distinct().Order(StringComparer.Ordinal));
    }
}
