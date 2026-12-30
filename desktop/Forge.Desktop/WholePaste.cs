using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Forge.Desktop;

// A field of one line cuts a paste at its first line break and at its greatest length, and a size or a color could silently
// become another one. Here a field takes the whole text or nothing, so Forge can refuse what it cannot read. A paste without
// a text ends here too, because WPF would ask the source again and could then cut the answer.
internal static class WholePaste {
    // A field that takes a size gives the format of its numbers.
    public static void Attach(TextBox box, NumberFormatInfo? format = null) => DataObject.AddPastingHandler(box, (_, e) => {
        if (Read(e) is { } text && Fit(text, box, format) is { } whole) e.DataObject = new DataObject(DataFormats.UnicodeText, whole);
        else e.CancelCommand();
    });

    // The whole text for its place in the field, with a blank for each line break, or nothing when the field cannot take it.
    private static string? Fit(string text, TextBox box, NumberFormatInfo? format) {
        string before = box.Text[..box.SelectionStart], after = box.Text[(box.SelectionStart + box.SelectionLength)..];
        string lines = text.Replace('\v', '\n').ReplaceLineEndings("\n"), whole = lines.Trim('\n');
        if (whole.Length == 0) return null;
        // The decimal sign of Windows can be a blank. Then a blank between two numbers would make one number of them,
        // so only a unit can come after the first line break or tab.
        if (format?.NumberDecimalSeparator.Contains(' ') == true) {
            string all = (before + lines + after).Trim();
            int split = all.AsSpan().IndexOfAny('\n', '\t');
            if (split >= 0 && all[split..].Trim() is not ("GiB" or "MiB" or "KiB" or "B")) return null;
        }
        // A line break at the edge goes away, but not when it keeps the text apart from the text beside it.
        if (lines[0] == '\n' && before.Length > 0 && before[^1] != ' ') whole = " " + whole;
        if (lines[^1] == '\n' && after.Length > 0 && after[0] != ' ') whole += " ";
        return box.MaxLength == 0 || before.Length + whole.Length + after.Length <= box.MaxLength ? whole.Replace('\n', ' ') : null;
    }

    // Another program can promise a text and then fail to give it. WPF takes the same two errors as no text.
    private static string? Read(DataObjectPastingEventArgs e) {
        try {
            return e.SourceDataObject.GetData(e.FormatToApply, true) as string;
        } catch (ExternalException) {
            return null;
        } catch (OutOfMemoryException) {
            return null;
        }
    }
}
