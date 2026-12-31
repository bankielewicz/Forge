using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Xunit;
using Xunit.Abstractions;

namespace Forge.Desktop.Tests;

// Three everyday uses of the calculator on the hidden desk. Each test writes down what it saw before it judges.
public sealed class CalculatorUseTests {
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private const string Word = "word";
    private readonly ITestOutputHelper _output;

    public CalculatorUseTests(ITestOutputHelper output) => _output = output;

    // A point and a comma are both the decimal sign where Windows uses a comma. The count under the field tells 4,7 from 4700.
    [Fact]
    public void GermanSize_ShowsWhichNumberForgeRead() => Desk.Use(d => {
        var counts = new List<string>();
        var answers = new List<string>();
        foreach (string size in new[] { "4.700 MiB", "4,7 MiB", "4700 MiB" }) {
            d.Fill(size, "0", "100 MiB");
            string before = d.Read(d.View.FileNote);
            Assert.True(d.Press(d.View.EstimateButton));
            counts.Add(d.Read(d.View.FileNote));
            answers.Add(d.Answer());
            _output.WriteLine($"{size}: before Estimate '{before}', after it '{counts[^1]}', errors '{d.Errors}'");
            _output.WriteLine($"  answer: {answers[^1].Replace("\n", " / ")}");
            _output.WriteLine($"  details: {d.Details().Replace("\n", " / ")}");
        }
        Assert.Equal(new[] { "Counts as 4.928.308 B.", "Counts as 4.928.308 B.", "Counts as 4.928.307.200 B." }, counts);
        Assert.Equal(answers[0], answers[1]);
        Assert.NotEqual(answers[0], answers[2]);
    }, culture: "de-DE");

    // A work area that is smaller than the smallest window. The window keeps its smallest size, so a part of it lies outside.
    // These are sizes of the layout. Nothing here changes the scale of a screen.
    [Fact]
    public void LastRow_CanBeReachedInTheSmallestWindow() => Desk.Use(d => {
        var window = App.Compose(CultureInfo.InvariantCulture, new StandInLook());
        window.FitTo(new Rect(0, 0, 960, 492));
        _output.WriteLine(FormattableString.Invariant($"Work area 960 x 492 at 0, 0: window {window.Width} x {window.Height} at {window.Left}, {window.Top}"));
        window.Close();
        ScrollViewer page = d.View.Page;
        foreach (string layout in new[] { "Normal", "Developer" }) {
            d.Choose(layout);
            page.ScrollToBottom();
            d.Settle();
            _output.WriteLine(FormattableString.Invariant($"{layout}: client 984 x 601, viewport {page.ViewportHeight:0.##}, scrolled to {page.VerticalOffset:0.##} of {page.ScrollableHeight:0.##}"));
            foreach (Control control in new Control[] { d.View.EstimateButton, d.View.LabelBox, d.View.HelpButton, d.View.ClearButton }) {
                if (!Desk.Shown(control)) continue;
                Rect place = d.Place(control);
                string under = place.Top >= 492 ? "all of it" : place.Bottom > 492 ? "a part of it" : "nothing of it";
                _output.WriteLine(FormattableString.Invariant($"  {control.Name}: top {place.Top:0.##}, bottom {place.Bottom:0.##}, under 492 without a title bar: {under}"));
            }
            Assert.Equal(page.ScrollableHeight, page.VerticalOffset, 0.5);
            Assert.True(d.IsReachable(d.View.ClearButton));
        }
        Assert.Equal((0.0, 0.0, 1000.0, 640.0), (window.Left, window.Top, window.Width, window.Height));
    }, Desk.Narrow, Desk.Low);

    // A person can move a selected word inside one field with the pointer. The steps are those of dotnet/wpf 10.0.16,
    // TextEditorDragDrop.cs lines 558-580 and TextEditorCopyPaste.cs lines 173-218: in one change, WPF takes the word out, sets
    // the caret and pastes the word. The test takes them with its own data, without a pointer or the clipboard.
    [Theory]
    [InlineData(40, true)]
    [InlineData(76, true)]
    [InlineData(77, false)]
    [InlineData(80, false)]
    public void Label_KeepsAWordThatMovesInsideIt(int length, bool isShort) => Desk.Use(d => {
        TextBox box = d.View.LabelBox;
        string rest = new string('a', length - Word.Length - 1) + " ", old = rest + Word;
        d.Set(box, old);
        List<string> seen = Watch(box);
        bool taken = MoveWord(box, rest.Length, 0);
        d.Settle();
        string moved = box.Text;
        string result = moved == Word + rest ? "complete" : moved == old ? "unchanged" : moved.Contains(Word) ? "changed in another way" : "the word is lost";
        bool undid = box.Undo();
        d.Settle();
        string undone = box.Text;
        _output.WriteLine($"{length} characters, AllowDrop {box.AllowDrop}, MaxLength {box.MaxLength}: taken {taken}, {moved.Length} characters after the move, {result}");
        _output.WriteLine($"  in the paste event: {string.Join("; ", seen)}");
        _output.WriteLine($"  one undo: {undid}, {undone.Length} characters, {(undone == old ? "the text from before" : "another text")}");
        Assert.Equal(old, undone);
        Assert.True(result == "complete" || result == "unchanged" && !isShort, $"At {length} characters, {result}.");
    });

    // What a field can see when WPF hands it a moved word. The word is out of the field by then, and the paste says that it is a drag.
    [Fact]
    public void Label_SeesAMovedWordAfterItWasTakenOut() => Desk.Use(d => {
        TextBox box = d.View.LabelBox;
        d.Set(box, "Lamp for the " + Word);
        List<string> seen = Watch(box);
        bool taken = MoveWord(box, "Lamp for the ".Length, 5);
        d.Settle();
        _output.WriteLine($"WPF {typeof(TextBoxBase).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
        _output.WriteLine($"in the paste event: {string.Join("; ", seen)}");
        Assert.StartsWith("drag True, cancelled False, caret 5+0, in the field 'Lamp for the '", Assert.Single(seen));
        Assert.Equal((true, "Lamp wordfor the "), (taken, box.Text));
    });

    // All of the text was in the label before, so every place inside it can take the word back.
    [Theory]
    [InlineData(77, 73, 0)]
    [InlineData(80, 76, 30)]
    [InlineData(80, 40, 41)]
    [InlineData(80, 0, 76)]
    public void Label_MovesAWordWholeUpToItsLimit(int length, int from, int to) => Desk.Use(d => {
        TextBox box = d.View.LabelBox;
        string rest = string.Concat(Enumerable.Range(0, length - Word.Length).Select(i => (char)('a' + i % 26))), old = rest.Insert(from, Word);
        d.Set(box, old);
        bool taken = MoveWord(box, from, to);
        d.Settle();
        string moved = box.Text;
        bool undid = box.Undo();
        d.Settle();
        Assert.Equal((true, rest.Insert(to, Word), true, old), (taken, moved, undid, box.Text));
    });

    // A drop from outside is a new text. It comes in whole or not at all.
    [Theory]
    [InlineData(76, true)]
    [InlineData(77, false)]
    public void Label_TakesADropFromOutsideWholeOrNotAtAll(int length, bool fits) => Desk.Use(d => {
        TextBox box = d.View.LabelBox;
        string old = new('a', length);
        d.Set(box, old);
        box.CaretIndex = 10;
        List<string> seen = Watch(box);
        bool taken = Drop(box, new DataObject(DataFormats.UnicodeText, Word));
        d.Settle();
        Assert.StartsWith($"drag True, cancelled {!fits}, caret 10+0, in the field '{old}'", Assert.Single(seen));
        Assert.Equal((fits, fits ? old.Insert(10, Word) : old), (taken, box.Text));
    });

    // Watches the real paste event of the field, after the handler of Forge.
    private static List<string> Watch(TextBox box) {
        var seen = new List<string>();
        DataObject.AddPastingHandler(box, (_, e) => seen.Add($"drag {e.IsDragDrop}, cancelled {e.CommandCancelled}, " +
            $"caret {box.SelectionStart}+{box.SelectionLength}, in the field '{InField(box)}', Text gives '{box.Text}'"));
        return seen;
    }

    // The text that the field holds right now, as a screen reader gets it.
    private static string InField(TextBox box) =>
        ((ITextProvider)UIElementAutomationPeer.CreatePeerForElement(box).GetPattern(PatternInterface.Text)).DocumentRange.GetText(-1);

    private static bool MoveWord(TextBox box, int from, int to) {
        box.BeginChange();
        try {
            box.Select(from, Word.Length);
            box.SelectedText = "";
            box.CaretIndex = to;
            return Drop(box, new DataObject(DataFormats.UnicodeText, Word));
        } finally {
            box.EndChange();
        }
    }

    // The same way as a paste of the desk, with the sign that the data comes from a move.
    private static bool Drop(TextBox box, IDataObject data) {
        object editor = typeof(TextBoxBase).GetProperty("TextEditor", Inside)!.GetValue(box)!;
        MethodInfo paste = typeof(TextBoxBase).Assembly.GetType("System.Windows.Documents.TextEditorCopyPaste")!.GetMethod("_DoPaste", Inside)!;
        return (bool)paste.Invoke(null, BindingFlags.DoNotWrapExceptions, null, new object[] { editor, data, true }, null)!;
    }
}
