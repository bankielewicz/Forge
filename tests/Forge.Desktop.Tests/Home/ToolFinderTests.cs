using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xunit;

namespace Forge.Desktop.Tests;

public class ToolFinderTests {
    private const string All = "Home, Project, Plan a download, Open a case";
    private const string Start = "Type a name, or press Down to choose.";
    private static readonly string[] Rows = { "HomeResult", "ProjectResult", "PlanResult", "CaseResult" };

    [Fact]
    public void Opening_ShowsEveryToolAndChoosesNone() => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        finder.Reset();
        h.Settle();
        TextBox box = h.Get<TextBox>("SearchBox");
        Assert.Equal((All, "", Start, true), (h.Labels(), box.Text, h.Read("SearchNote"), box == finder.EntryPoint));
        Assert.Empty(done);
    });

    [Theory]
    [InlineData("home", "Home", "1 tool found. Press Enter to open it.")]
    [InlineData("PROJ", "Project", "1 tool found. Press Enter to open it.")]
    [InlineData("calculator", "Plan a download", "1 tool found. Press Enter to open it.")]
    [InlineData("space  plan", "Plan a download", "1 tool found. Press Enter to open it.")]
    [InlineData(" case ", "Open a case", "1 tool found. Press Enter to open it.")]
    [InlineData("the", All, "4 tools found. Press Down to choose.")]
    [InlineData("ea", "Open a case", "1 tool found. Press Enter to open it.")]
    [InlineData("of", "Open a case", "1 tool found. Press Enter to open it.")]
    [InlineData("an", "Project, Plan a download", "2 tools found. Press Down to choose.")]
    [InlineData("   ", All, Start)]
    [InlineData("zebra", "", "No tool matches \"zebra\". Try home, project, calculator or case.")]
    public void Typing_OnlyFilters(string query, string tools, string note) => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        TextBox box = Open(h, finder);
        foreach (char sign in query) h.Type(box, sign.ToString());
        Assert.Equal((query, tools, note, note), (box.Text, h.Labels(), h.Read("SearchNote"), h.HelpOf(box)));
        Assert.Equal("SearchBox", h.Focus);
        Assert.Empty(done);
    });

    [Theory]
    [InlineData("home", "Home")]
    [InlineData("project", "Project")]
    [InlineData("calculator", "Calculator")]
    [InlineData("case", "OpenCase")]
    public void Enter_WithOneMatchOpensItOnce(string query, string place) => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        TextBox box = Open(h, finder);
        h.Type(box, query);
        h.Hit(box, Key.Enter, isHeld: true);
        Assert.Empty(done);
        h.Hit(box, Key.Enter);
        Assert.Equal(new[] { place }, done);
        h.Hit(box, Key.Enter, isHeld: true);
        h.Hit(box, Key.Enter);
        Assert.Equal(new[] { place }, done);
    });

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("an")]
    [InlineData("zebra")]
    public void Enter_WithoutOneClearMatchDoesNothing(string query) => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        TextBox box = Open(h, finder);
        if (query.Length > 0) h.Type(box, query);
        h.Hit(box, Key.Enter);
        Assert.Equal((query, "SearchBox"), (box.Text, h.Focus));
        Assert.Empty(done);
    });

    [Fact]
    public void Arrows_MoveThroughTheResultsAndBack() => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        TextBox box = Open(h, finder);
        List<string> way = new();
        foreach (Key key in new[] { Key.Up, Key.Down, Key.Down, Key.Down, Key.Down, Key.Down, Key.Up, Key.Up, Key.Up, Key.Up }) {
            h.Hit(h.Get<Control>(h.Focus), key);
            way.Add(h.Focus);
        }
        Assert.Equal("SearchBox HomeResult ProjectResult PlanResult CaseResult CaseResult PlanResult ProjectResult HomeResult SearchBox", string.Join(" ", way));

        h.Type(box, "an");
        h.Hit(box, Key.Down);
        string first = h.Focus;
        h.Hit(h.Get<Control>(first), Key.Down);
        Assert.Equal(("ProjectResult", "PlanResult"), (first, h.Focus));

        finder.Reset();
        h.FocusOn(box);
        h.Type(box, "zebra");
        h.Hit(box, Key.Down);
        Assert.Equal("SearchBox", h.Focus);
        Assert.Empty(done);
    });

    [Theory]
    [InlineData("HomeResult", "Home")]
    [InlineData("ProjectResult", "Project")]
    [InlineData("PlanResult", "Calculator")]
    [InlineData("CaseResult", "OpenCase")]
    public void Result_OpensItsPlaceOnce(string row, string place) => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        foreach (string way in new[] { "Click", "Enter", "Space" }) {
            Open(h, finder);
            done.Clear();
            h.FocusOn(h.Get<Button>(row));
            h.Hit(h.Get<Button>(row), Key.Enter, isHeld: true);
            Assert.Empty(done);
            h.Act(row, way);
            Assert.Equal((way, place), (way, string.Join(", ", done)));
            h.Act(row, way);
            Assert.Equal((way, place), (way, string.Join(", ", done)));
        }
    });

    [Theory]
    [InlineData("", "SearchBox")]
    [InlineData("case", "SearchBox")]
    [InlineData("zebra", "SearchBox")]
    [InlineData("", "PlanResult")]
    public void Escape_ClosesOnce(string query, string from) => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        TextBox box = Open(h, finder);
        if (query.Length > 0) h.Type(box, query);
        Control at = h.Get<Control>(from);
        h.FocusOn(at);
        h.Hit(at, Key.Escape, isHeld: true);
        Assert.Empty(done);
        h.Hit(at, Key.Escape);
        Assert.Equal(new[] { "closed" }, done);
        h.Hit(at, Key.Escape);
        h.Hit(at, Key.Enter);
        Assert.Equal(new[] { "closed" }, done);
    });

    [Fact]
    public void Reset_StartsAFreshSearch() => HomeHost.Finder((h, finder) => {
        List<string> done = Listen(finder);
        TextBox box = Open(h, finder);
        h.Type(box, "case");
        h.Hit(box, Key.Enter);
        Assert.Equal(new[] { "OpenCase" }, done);
        Open(h, finder);
        Assert.Equal((All, "", Start), (h.Labels(), box.Text, h.Read("SearchNote")));
        h.Type(box, "home");
        h.Hit(box, Key.Enter);
        Open(h, finder);
        h.Hit(box, Key.Escape);
        Assert.Equal(new[] { "OpenCase", "Home", "closed" }, done);
    });

    // The event that WPF raises before a paste. The clipboard of the person is never read.
    [Fact]
    public void Paste_IsTakenWholeOrNotAtAll() => HomeHost.Finder((h, finder) => {
        TextBox box = Open(h, finder);
        Assert.Equal((false, "plan download"), Paste("plan\r\ndownload\r\n"));
        Assert.True(Paste(new string('a', 101)).IsRefused, "A text above the limit was not refused.");
        Assert.Equal((false, new string('a', 100)), Paste(new string('a', 100)));

        (bool IsRefused, string? Text) Paste(string text) {
            DataObjectPastingEventArgs paste = new(new DataObject(DataFormats.UnicodeText, text), false, DataFormats.UnicodeText);
            box.RaiseEvent(paste);
            return (paste.CommandCancelled, paste.DataObject.GetData(DataFormats.UnicodeText) as string);
        }
    });

    [Fact]
    public void Tab_ReachesTheBoxAndEveryShownResult() => HomeHost.Finder((h, finder) => {
        TextBox box = Open(h, finder);
        Assert.Equal((string.Join(" ", Rows), string.Join(" ", Enumerable.Reverse(Rows))), (h.Route(box, false), h.Route(box, true)));
        h.Type(box, "an");
        Assert.Equal(("ProjectResult PlanResult", "PlanResult ProjectResult"), (h.Route(box, false), h.Route(box, true)));
        foreach (Control control in new Control[] { box, h.Get<Button>("ProjectResult") }) {
            bool before = h.HasRing(control);
            h.Pretend(control, "IsKeyboardFocused", true);
            Assert.Equal((control.Name, false, true), (control.Name, before, h.HasRing(control)));
            h.Pretend(control, "IsKeyboardFocused", false);
        }
    });

    [Fact]
    public void Names_ExplainEachPart() => HomeHost.Finder((h, finder) => {
        TextBox box = Open(h, finder);
        Assert.Equal(("Find a tool", "Find a tool"), (h.Read("SearchTitle"), h.NameOf(box)));
        Assert.Equal(new[] {
            "Home: Go to the start page.",
            "Project: Ask about a file and check the answer.",
            "Plan a download: Calculator for the space that the file needs.",
            "Open a case: Read the facts of a reviewed case." }, Rows.Select(row => h.Get<Button>(row)).Select(row => $"{h.NameOf(row)}: {h.HelpOf(row)}"));
        foreach (string row in Rows) {
            Button button = h.Get<Button>(row);
            string[] words = Desk.All<TextBlock>(button).Where(Desk.Shown).Select(text => text.Text).ToArray();
            Assert.Equal(new[] { h.NameOf(button), h.HelpOf(button) }, words);
        }
    });

    [Fact]
    public void Results_LineUpAtEverySize() => HomeHost.Finder((h, finder) => {
        TextBox box = Open(h, finder);
        foreach ((double width, double height) in new[] { (984.0, 601.0), (1120, 670), (1344, 861), (1920, 1080), (984, 601) }) {
            h.Resize(width, height);
            Rect at = h.Place(box);
            Assert.Equal(4, h.Buttons().Count);
            foreach (Button row in h.Buttons()) {
                Rect place = h.Place(row);
                Assert.Equal(at.Left, place.Left, 1.0);
                Assert.Equal(at.Right, place.Right, 1.0);
                Assert.True(place.Height >= 56, row.Name + " is too low.");
                Assert.InRange(place.Bottom + 4, 0, h.PageHeight);
            }
            double[] texts = Desk.All<TextBlock>(finder).Where(text => h.Buttons().Any(row => row.IsAncestorOf(text))).Select(text => h.Place(text).Left).ToArray();
            Assert.All(texts, left => Assert.Equal(texts[0], left, 1.0));
            Assert.InRange(at.Width, 300, 560);
            Assert.Empty(h.Misplaced());
        }
        h.Type(box, new string('w', 100));
        Assert.Equal("", h.Labels());
        Assert.Contains(new string('w', 100), h.Read("SearchNote"));
        Assert.Empty(h.Misplaced());
    });

    [Theory]
    [InlineData("Foundry", false)]
    [InlineData("Daylight", false)]
    [InlineData("Bench", false)]
    [InlineData("Foundry", true)]
    public void Colors_KeepEveryPartReadable(string theme, bool isHighContrast) => HomeHost.Finder((h, finder) => {
        h.Paint(Enum.Parse<Theme>(theme), isHighContrast);
        Open(h, finder);
        Assert.Equal(4, h.Buttons().Count);
        Assert.Empty(h.Pale());
        foreach (Button row in h.Buttons()) {
            h.Pretend(row, "IsMouseOver", true);
            Assert.Empty(h.Pale());
            h.Pretend(row, "IsMouseOver", false);
        }
    });

    private static List<string> Listen(ToolFinder finder) {
        List<string> done = new();
        finder.Chosen += target => done.Add(target.ToString());
        finder.Dismissed += () => done.Add("closed");
        return done;
    }

    // The same steps as the window: a fresh search, then the focus.
    private static TextBox Open(HomeHost h, ToolFinder finder) {
        finder.Reset();
        h.Settle();
        TextBox box = h.Get<TextBox>("SearchBox");
        h.FocusOn(box);
        return box;
    }
}
