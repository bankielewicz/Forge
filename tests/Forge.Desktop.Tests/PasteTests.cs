using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace Forge.Desktop.Tests;

// A paste gives a field the whole text or nothing. Every source is an object of the test, so nothing here reads the clipboard.
public class PasteTests {
    [Theory]
    [InlineData("UnicodeText", "1.5 GiB", "1.5 GiB")]
    [InlineData("UnicodeText", "1\r\n5 GiB", "1 5 GiB")]
    [InlineData("Text", "1.5 GiB", "1.5 GiB")]
    [InlineData("Text", "700 MiB\r\n", "700 MiB")]
    [InlineData("Text", "1\r\n5 GiB", "1 5 GiB")]
    public void Size_TakesTheWholeText(string format, string text, string kept) => Desk.Use(d => {
        foreach (TextBox box in new[] { d.View.FileBox, d.View.HereBox, d.View.FreeBox }) {
            box.SelectAll();
            d.Paste(box, new Source(format, text));
            Assert.Equal((box.Name, kept), (box.Name, box.Text));
        }
    });

    [Theory]
    [InlineData("Text", "#336699", "#336699", "#336699 with #FFFFFF")]
    [InlineData("Text", "#336699\r\n#000000", "#336699 #000000", "#4EA1FF with #000000")]
    [InlineData("UnicodeText", "#336699\r\n#000000", "#336699 #000000", "#4EA1FF with #000000")]
    public void Accent_TakesTheWholeText(string format, string text, string kept, string action) => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.Press(d.View.BluePreset);
        d.View.AccentBox.SelectAll();
        d.Paste(d.View.AccentBox, new Source(format, text));
        Assert.Equal((kept, action), (d.View.AccentBox.Text, d.Action()));
    });

    // A line break keeps two texts apart. Without it, the pasted text and the text beside it could become another valid value.
    // One bar shows the place of the paste, and two bars show what is selected.
    [Theory]
    [InlineData("|5 GiB", "1\r\n", "1 5 GiB")]
    [InlineData("1|", "\r\n5 GiB", "1 5 GiB")]
    [InlineData("1|23|4 GiB", "9\n", "19 4 GiB")]
    [InlineData("1|23|4 GiB", "\n9", "1 94 GiB")]
    [InlineData("1|23|4 GiB", "\r\n9\r\n", "1 9 4 GiB")]
    [InlineData("|5 GiB", "1\x2028", "1 5 GiB")]
    [InlineData("|5 GiB", "1\x2029", "1 5 GiB")]
    [InlineData("|5 GiB", "1\x0085", "1 5 GiB")]
    [InlineData("|5 GiB", "1\v", "1 5 GiB")]
    [InlineData("|5 GiB", "1\f", "1 5 GiB")]
    // Here nothing on the other side needs the line break.
    [InlineData("|5| GiB", "8\r\n", "8 GiB")]
    [InlineData("5 |", "\r\nGiB", "5 GiB")]
    [InlineData("|5 GiB|", "\r\n8 GiB\r\n", "8 GiB")]
    [InlineData("1|", "2\r\n", "12")]
    [InlineData("|5 GiB", "1", "15 GiB")]
    [InlineData("1|23|4 GiB", "9", "194 GiB")]
    public void Size_KeepsALineBreakAsABlank(string field, string clip, string kept) => Desk.Use(d => {
        foreach (TextBox box in Sizes(d)) {
            Put(d, box, field);
            d.Paste(box, new Source("UnicodeText", clip));
            Assert.Equal((box.Name, kept), (box.Name, box.Text));
        }
    });

    [Theory]
    [InlineData("#3366|", "\r\n99", "#3366 99", "#4EA1FF with #000000")]
    [InlineData("|6699", "#33\r\n", "#33 6699", "#4EA1FF with #000000")]
    [InlineData("#33|00|99", "66\n", "#3366 99", "#330099 with #FFFFFF")]
    [InlineData("#33|00|6699", "\n", "#33006699", "#4EA1FF with #000000")]
    [InlineData("|#4EA1FF|", "#336699\r\n", "#336699", "#336699 with #FFFFFF")]
    [InlineData("#33|00|99", "66", "#336699", "#336699 with #FFFFFF")]
    public void Accent_KeepsALineBreakAsABlank(string field, string clip, string kept, string action) => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.Press(d.View.BluePreset);
        Put(d, d.View.AccentBox, field);
        d.Paste(d.View.AccentBox, new Source("UnicodeText", clip));
        Assert.Equal((kept, action), (d.View.AccentBox.Text, d.Action()));
    });

    // Only line breaks are no text, so the selection stays.
    [Theory]
    [InlineData("1|23|4 GiB", "\r\n")]
    [InlineData("1|23|4 GiB", "\n\n\n")]
    [InlineData("1|23|4 GiB", "\x2028")]
    [InlineData("|4 GiB|", "\r\n")]
    [InlineData("1|4 GiB", "\v")]
    public void Paste_OfOnlyLineBreaksChangesNothing(string field, string clip) => Desk.Use(d => {
        foreach (TextBox box in Sizes(d).Append(d.View.LabelBox)) {
            Put(d, box, field);
            string before = Marked(box);
            d.Paste(box, new Source("UnicodeText", clip));
            Assert.Equal((box.Name, before), (box.Name, Marked(box)));
        }
    });

    // The decimal sign of Windows can be a blank. Then a blank between two numbers would make one number of them.
    [Theory]
    [InlineData("|4|", "1\r\n5 GiB")]
    [InlineData("1|", "\n5")]
    [InlineData("|5", "1\n")]
    [InlineData("| 5", "1\n")]
    [InlineData("|4|", "1\t5")]
    public void Size_RefusesTwoNumbersWhereABlankIsTheSign(string field, string clip) => Desk.Use(d => {
        foreach (TextBox box in Sizes(d)) {
            Put(d, box, field);
            string before = Marked(box);
            d.Paste(box, new Source("UnicodeText", clip));
            Assert.Equal((box.Name, before), (box.Name, Marked(box)));
        }
    }, BlankSign());

    [Fact]
    public void Size_TakesOneNumberWhereABlankIsTheSign() => Desk.Use(d => {
        (TextBox, string)[] pastes = {
            (d.View.FileBox, "4 5 GiB\r\n"), (d.View.HereBox, "1 GiB"), (d.View.FreeBox, "\n8.5"), (d.View.LabelBox, "My\nmodel") };
        foreach ((TextBox box, string clip) in pastes) {
            box.SelectAll();
            d.Paste(box, new Source("UnicodeText", clip));
        }
        d.Press(d.View.EstimateButton);
        Assert.Equal(("4 5 GiB | 1 GiB | 8.5 | My model", "", "3 5 GiB", "Enough space. 5 GiB stays free after the download."),
            (string.Join(" | ", d.View.FileBox.Text, d.View.HereBox.Text, d.View.FreeBox.Text, d.View.LabelBox.Text), d.Errors, d.Read(d.View.AmountText), d.Status));
    }, BlankSign());

    // A line break before the unit cannot become a decimal sign. So a new number and a new unit go in, whatever the sign is,
    // from both kinds of text.
    [Theory]
    [InlineData("|5| GiB", "8\r\n", "8 GiB")]
    [InlineData("1 |5| GiB", "8\n", "1 8 GiB")]
    [InlineData("5 |", "\r\nGiB", "5 GiB")]
    [InlineData("5 |GiB|", "\nMiB\n", "5 MiB")]
    [InlineData("5|", "\nKiB", "5 KiB")]
    [InlineData("|5 GiB|", "8\r\nGiB\r\n", "8 GiB")]
    [InlineData("|5 GiB|", "8\tB", "8 B")]
    public void Size_TakesALineBreakBeforeTheUnit(string field, string clip, string kept) {
        var wrong = new List<string>();
        foreach (bool blank in new[] { false, true }) {
            Desk.Use(d => {
                foreach (string format in new[] { "UnicodeText", "Text" })
                foreach (TextBox box in Sizes(d)) {
                    Put(d, box, field);
                    d.Paste(box, new Source(format, clip));
                    if (box.Text != kept) wrong.Add($"{(blank ? "a blank" : "a period")} as the sign, {format}, {box.Name}: {box.Text}");
                }
            }, Culture(blank));
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    // The answer uses the new number and the new unit. With the old ones a person could plan with a wrong size.
    [Theory]
    [InlineData(false, "UnicodeText")]
    [InlineData(false, "Text")]
    [InlineData(true, "UnicodeText")]
    [InlineData(true, "Text")]
    public void Estimate_UsesWhatWasPastedBesideTheUnit(bool blank, string format) => Desk.Use(d => {
        string Estimate() {
            d.Press(d.View.EstimateButton);
            return $"{d.View.FileBox.Text}, {d.View.HereBox.Text}, {d.View.FreeBox.Text}: {d.Read(d.View.AmountText)}, {d.Status}";
        }
        d.Fill("5 GiB", "1 GiB", "20 GiB");
        string first = Estimate();
        foreach ((TextBox box, string clip) in new[] { (d.View.FileBox, "8\r\n"), (d.View.HereBox, "2\r\n"), (d.View.FreeBox, "30\r\n") }) {
            box.Select(0, box.Text.IndexOf(' '));
            d.Paste(box, new Source(format, clip));
        }
        string numbers = Estimate();
        Put(d, d.View.FileBox, "9 |MiB|");
        d.Paste(d.View.FileBox, new Source(format, "\r\nGiB"));
        Assert.Equal("5 GiB, 1 GiB, 20 GiB: 4 GiB, Enough space. 16 GiB stays free after the download.", first);
        Assert.Equal("8 GiB, 2 GiB, 30 GiB: 6 GiB, Enough space. 24 GiB stays free after the download.", numbers);
        Assert.Equal("9 GiB, 2 GiB, 30 GiB: 7 GiB, Enough space. 23 GiB stays free after the download.", Estimate());
    }, Culture(blank));

    // Beside a unit, two numbers are still two numbers. An unclear paste changes nothing where a blank is the sign.
    [Theory]
    [InlineData("1 |5| GiB", "\n8")]
    [InlineData("|1| 5 GiB", "8\n")]
    [InlineData("5| GiB", "\r\n8")]
    [InlineData("| 5 GiB", "1\t")]
    [InlineData("|4|", "1\r\n5\r\nGiB")]
    [InlineData("|4|", "8\nGiB 5")]
    [InlineData("|4|", "8\nGB")]
    public void Size_RefusesAnUnclearPasteWhereABlankIsTheSign(string field, string clip) => Desk.Use(d => {
        foreach (string format in new[] { "UnicodeText", "Text" })
        foreach (TextBox box in Sizes(d)) {
            d.Fill("4", "3", "8");
            d.Press(d.View.EstimateButton);
            Put(d, box, field);
            string before = $"{Marked(box)}, {d.Kept()}, {d.Answer()}";
            d.Paste(box, new Source(format, clip));
            Assert.Equal((box.Name, before), (box.Name, $"{Marked(box)}, {d.Kept()}, {d.Answer()}"));
        }
    }, BlankSign());

    // A label has at most 80 characters. WPF alone would keep the first part of a longer paste.
    [Theory]
    [InlineData(0, 0, 0, 80, true)]
    [InlineData(0, 0, 0, 81, false)]
    [InlineData(78, 10, 3, 5, true)]
    [InlineData(78, 10, 3, 6, false)]
    [InlineData(80, 10, 7, 7, true)]
    [InlineData(80, 10, 7, 8, false)]
    [InlineData(80, 80, 0, 1, false)]
    public void Label_TakesTheWholeTextOrNothing(int length, int start, int selected, int pasted, bool fits) => Desk.Use(d => {
        TextBox box = d.View.LabelBox;
        string old = new('a', length), clip = new('b', pasted);
        d.Fill("4", "3", "8");
        d.Set(box, old);
        d.Press(d.View.EstimateButton);
        box.Select(start, selected);
        string kept = d.Kept(), marked = Marked(box), title = d.Read(d.View.TitleText), answer = d.Answer(), look = d.Look();
        d.Paste(box, new Source("UnicodeText", clip));
        if (fits) {
            string whole = old.Remove(start, selected).Insert(start, clip);
            Assert.Equal((whole, whole, answer), (box.Text, d.Read(d.View.TitleText), d.Answer()));
            return;
        }
        Assert.Equal((kept, marked, title, answer, look), (d.Kept(), Marked(box), d.Read(d.View.TitleText), d.Answer(), d.Look()));
        // A shorter text still goes in at the same place, and typing still ends at 80.
        string next = new('c', 80 - length + selected);
        if (next.Length > 0) d.Paste(box, new Source("Text", next));
        d.TypeInto(box, "d");
        Assert.Equal((old.Remove(start, selected).Insert(start, next), 80), (box.Text, box.MaxLength));
    });

    [Theory]
    [InlineData("My|", "\r\nmodel", "My model")]
    [InlineData("|model", "My\r\n", "My model")]
    public void Label_KeepsALineBreakAsABlank(string field, string clip, string kept) => Desk.Use(d => {
        Put(d, d.View.LabelBox, field);
        d.Paste(d.View.LabelBox, new Source("UnicodeText", clip));
        Assert.Equal(kept, d.View.LabelBox.Text);
    });

    // WPF counts an emoji as two characters. A line break at the end goes away and does not count.
    [Theory]
    [InlineData(78, "\xD83D\xDE00", true)]
    [InlineData(79, "\xD83D\xDE00", false)]
    [InlineData(80, "\r\n", true)]
    public void Label_CountsLikeWpf(int letters, string end, bool fits) => Desk.Use(d => {
        string clip = new string('b', letters) + end;
        d.Paste(d.View.LabelBox, new Source("UnicodeText", clip));
        Assert.Equal(fits ? clip.TrimEnd('\r', '\n') : "", d.View.LabelBox.Text);
    });

    // The size and color fields take a text of any length, so Forge can say what is wrong with it.
    [Fact]
    public void Fields_TakeALongPasteWhole() => Desk.Use(d => {
        string clip = new('1', 200);
        d.Press(d.View.ColorsButton);
        foreach (TextBox box in Sizes(d).Append(d.View.AccentBox)) {
            box.SelectAll();
            d.Paste(box, new Source("UnicodeText", clip));
            Assert.Equal((box.Name, clip), (box.Name, box.Text));
        }
    });

    // Another program promises a text and then fails to give it. WPF would ask it again, and could cut what comes then.
    [Theory]
    [InlineData("no text", 1)]
    [InlineData("no text at first", 1)]
    [InlineData("an error", 1)]
    [InlineData("an error at first", 1)]
    [InlineData("an error for plain text", 1)]
    [InlineData("no memory", 1)]
    [InlineData("no memory at first", 1)]
    [InlineData("no memory for plain text", 1)]
    [InlineData("bytes", 1)]
    [InlineData("another format", 0)]
    public void Paste_ChangesNothingWithoutTheText(string what, int reads) => Desk.Use(d => {
        d.Set(d.View.LabelBox, "My model");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        d.Press(d.View.ColorsButton);
        foreach (TextBox box in new[] { d.View.FileBox, d.View.HereBox, d.View.FreeBox, d.View.LabelBox, d.View.AccentBox }) {
            box.Select(0, 1);
            Source source = Broken(what);
            string kept = d.Kept(), answer = d.Answer(), look = d.Look();
            Exception? error = Record.Exception(() => d.Paste(box, source));
            Assert.Equal((box.Name, "no error", kept, answer, look, 0, 1, reads),
                (box.Name, error?.GetType().Name ?? "no error", d.Kept(), d.Answer(), d.Look(), box.SelectionStart, box.SelectionLength, source.Reads));
        }
        // The next try works, by a paste and by typing.
        d.View.FreeBox.SelectAll();
        d.Paste(d.View.FreeBox, new Source("UnicodeText", "16"));
        d.TypeInto(d.View.FreeBox, "0");
        d.Press(d.View.EstimateButton);
        Assert.Equal(("160", "Enough space. 159 GiB stays free after the download."), (d.View.FreeBox.Text, d.Status));
    });

    private static TextBox[] Sizes(Desk d) => new[] { d.View.FileBox, d.View.HereBox, d.View.FreeBox };

    private static void Put(Desk d, TextBox box, string field) {
        int from = field.IndexOf('|'), to = field.LastIndexOf('|');
        d.Set(box, field.Replace("|", ""));
        box.Select(from, Math.Max(0, to - from - 1));
    }

    private static string Marked(TextBox box) => box.Text.Insert(box.SelectionStart + box.SelectionLength, "|").Insert(box.SelectionStart, "|");

    private static CultureInfo Culture(bool blank) => blank ? BlankSign() : CultureInfo.GetCultureInfo("en-US");

    private static CultureInfo BlankSign() {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.NumberFormat.NumberDecimalSeparator = " ";
        return culture;
    }

    private static Source Broken(string what) => what switch {
        "no text" => new Source("UnicodeText", new object?[] { null }),
        "no text at first" => new Source("UnicodeText", null, "1\r\n5 GiB"),
        "an error" => new Source("UnicodeText", new COMException()),
        "an error at first" => new Source("UnicodeText", new COMException(), "1\r\n5 GiB"),
        "an error for plain text" => new Source("Text", new ExternalException()),
        "no memory" => new Source("UnicodeText", new OutOfMemoryException()),
        "no memory at first" => new Source("UnicodeText", new OutOfMemoryException(), "1\r\n5 GiB"),
        "no memory for plain text" => new Source("Text", new OutOfMemoryException()),
        "bytes" => new Source("UnicodeText", new byte[] { 49, 50 }),
        "another format" => new Source("Bitmap", "16"),
        _ => throw new ArgumentOutOfRangeException(nameof(what))
    };

    // Promises one format and gives one answer for each read. The last answer stays.
    private sealed class Source : IDataObject {
        private readonly string _format;
        private readonly object?[] _answers;

        public Source(string format, params object?[] answers) => (_format, _answers) = (format, answers);

        public int Reads { get; private set; }

        public object GetData(string format, bool autoConvert) {
            object? answer = format == _format ? _answers[Math.Min(Reads++, _answers.Length - 1)] : null;
            return answer is Exception error ? throw error : answer!;
        }

        public object GetData(string format) => GetData(format, true);
        public object GetData(Type format) => null!;
        public bool GetDataPresent(string format, bool autoConvert) => format == _format;
        public bool GetDataPresent(string format) => format == _format;
        public bool GetDataPresent(Type format) => false;
        public string[] GetFormats(bool autoConvert) => new[] { _format };
        public string[] GetFormats() => new[] { _format };
        public void SetData(string format, object? data, bool autoConvert) => throw new NotSupportedException();
        public void SetData(string format, object? data) => throw new NotSupportedException();
        public void SetData(Type format, object? data) => throw new NotSupportedException();
        public void SetData(object? data) => throw new NotSupportedException();
    }
}
