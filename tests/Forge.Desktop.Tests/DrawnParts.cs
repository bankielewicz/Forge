using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

// What the window really draws. A page cuts off what it has scrolled away, and the layout gives each letter of a text its place.
// The desk compares whole rectangles, and it asks a copy of a text how high it wants to be. For a part behind the edge of a page
// and for a value that is longer than a line, only the drawn parts tell the truth.
internal static class DrawnParts {
    // One action of a part, in each size. It can be reached, nothing lies on anything else, every part comes into view and every text is whole.
    // Each long value stands in one piece in the part, and both of its ends can be read.
    public static void Fit(Desk d, string part, string action, (double Width, double Height)[] sizes, params string[] longValues) {
        foreach ((double width, double height) in sizes) {
            d.Resize(width, height);
            string size = $"at {width} x {height}";
            ScrollViewer page = d.Part<FrameworkElement>(part) as ScrollViewer ?? Desk.All<ScrollViewer>(d.Part<FrameworkElement>(part)).First(view => view.Name == "Page");
            EachStop(d, page, stop => {
                None(Collisions(d, part), $"{size}, {stop}");
                None(Covered(d, part, page), $"{size}, {stop}");
            });
            None(OutOfReach(d, page), size);
            None(CutTexts(d, longValues), size);
            foreach (string value in longValues) {
                List<FrameworkElement> holders = Holders(d, part, value);
                Assert.True(holders.Count > 0, $"No text holds {value[..8]}... in one piece {size}.");
                Assert.All(holders, holder => {
                    Assert.True(ShowsLetter(d, holder, value, 0), $"The start of {value[..8]}... is out of reach {size}.");
                    Assert.True(ShowsLetter(d, holder, value, value.Length - 1), $"The end of {value[..8]}... is out of reach {size}.");
                });
            }
            Button next = d.Part<Button>(action);
            next.BringIntoView();
            d.Settle();
            Assert.True(d.IsReachable(next), $"{action} is out of reach {size}.");
        }
    }

    // The shown texts, fields, buttons and scroll bars of a part that lie on each other. A control and what it holds belong together.
    public static List<string> Collisions(Desk d, string part) {
        var items = Items(d.Part<FrameworkElement>(part)).Select(item => (Name: NameOf(d, item), Of: item, At: Cut(d, item, new Rect(item.RenderSize))))
            .Where(item => !item.At.IsEmpty).ToList();
        var over = new List<string>();
        for (int i = 0; i < items.Count; i++) {
            for (int j = i + 1; j < items.Count; j++) {
                if (items[i].Of.IsAncestorOf(items[j].Of) || items[j].Of.IsAncestorOf(items[i].Of)) continue;
                Rect both = Rect.Intersect(items[i].At, items[j].At);
                if (!both.IsEmpty && both.Width > 1 && both.Height > 1) over.Add($"{items[i].Name} / {items[j].Name}");
            }
        }
        return over;
    }

    // The buttons beside a page stay in their place when the page moves. These are the ones that something covers or cuts.
    public static List<string> Covered(Desk d, string part, ScrollViewer page) =>
        Desk.All<Button>(d.Part<FrameworkElement>(part)).Where(button => Desk.Shown(button) && !page.IsAncestorOf(button))
            .Where(button => !d.IsReachable(button) || !IsWhole(Cut(d, button, new Rect(button.RenderSize)), new Rect(button.RenderSize)))
            .Select(button => $"{button.Name}: covered").ToList();

    // Goes from the start of a page to its end, one page at a time, and checks each stop.
    public static void EachStop(Desk d, ScrollViewer page, Action<string> check) {
        page.ScrollToTop();
        d.Settle();
        for (double before = -1; page.VerticalOffset > before + 0.5;) {
            check($"moved {page.VerticalOffset:N0} of {page.ScrollableHeight:N0}");
            before = page.VerticalOffset;
            page.PageDown();
            d.Settle();
        }
        Assert.True(page.VerticalOffset >= page.ScrollableHeight - 1, "The page does not get to its end.");
    }

    // The parts of a page that do not come into view in their whole width, at their start and at their end.
    public static List<string> OutOfReach(Desk d, ScrollViewer page) {
        var lost = new List<string>();
        foreach (FrameworkElement item in Items(page).Where(item => item is not ScrollBar).ToList()) {
            (double width, double height) = (item.RenderSize.Width, item.RenderSize.Height);
            double line = Math.Min(height, 20);
            foreach (Rect end in new[] { new Rect(0, 0, width, line), new Rect(0, height - line, width, line) }) {
                if (!Shows(d, item, end)) lost.Add($"{NameOf(d, item)}: out of reach");
            }
        }
        return lost;
    }

    // Every text of the window that is not whole, measured at its own lines, and the reports of the desk.
    // The desk asks a copy of a text with the rounded width, so the copy can need one more line than the text has. It also takes a long value
    // for a word. Such a report falls only when each text that it can mean shows every one of its lines.
    public static List<string> CutTexts(Desk d, params string[] longValues) {
        var faults = Items(d.View).Where(IsText).ToList().ToDictionary(item => item, item => Faults(d, item, longValues));
        bool IsDisproved(string report) {
            var meant = faults.Where(text => text.Key is TextBlock && report.StartsWith(NameOf(d, text.Key) + ": ", StringComparison.Ordinal)).ToList();
            if (meant.Count == 0 || meant.Any(text => text.Value.Count > 0)) return false;
            return report.EndsWith(": a line is missing", StringComparison.Ordinal) || report.EndsWith(": a word is broken", StringComparison.Ordinal)
                && meant.All(text => longValues.Any(value => TextOf(text.Key).Contains(value, StringComparison.Ordinal)));
        }
        return faults.Values.SelectMany(found => found).Concat(d.CutTexts().Where(report => !IsDisproved(report))).ToList();
    }

    // The texts and fields of a part that hold a value in one piece.
    public static List<FrameworkElement> Holders(Desk d, string part, string value) =>
        Items(d.Part<FrameworkElement>(part)).Where(item => IsText(item) && TextOf(item).Contains(value, StringComparison.Ordinal)).ToList();

    // Brings one letter of a value into view. The window must draw it whole, and nothing may lie on it.
    public static bool ShowsLetter(Desk d, FrameworkElement item, string value, int index) {
        if (Letters(item) is not { } letters) return false;
        Rect letter = letters(TextOf(item).IndexOf(value, StringComparison.Ordinal) + index);
        if (!Shows(d, item, letter) || !HasRoom(item, letter)) return false;
        Rect at = Cut(d, item, letter);
        var hit = d.View.InputHitTest(new Point(at.Left + at.Width / 2, at.Top + at.Height / 2)) as DependencyObject;
        while (hit is not null && hit != item) hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
        return hit is not null;
    }

    // What is wrong with one text or field. Each line stands inside its element, it is as high as its letters, and the window draws all of it.
    // A break inside a word is right only in one of the long values, and there only at the end of a full line.
    private static List<string> Faults(Desk d, FrameworkElement item, string[] longValues) {
        (string name, string text) = (NameOf(d, item), TextOf(item));
        if (Letters(item) is not { } letters || item is TextBlock { TextTrimming: not TextTrimming.None }) return new List<string> { $"{name}: not the whole text" };
        var faults = new List<string>();
        // A field that scrolls inside has more lines than it shows. They still must not run out at the side.
        bool scrolls = item is TextBox { VerticalScrollBarVisibility: ScrollBarVisibility.Auto or ScrollBarVisibility.Visible };
        double high = item is TextBlock block ? block.FontFamily.LineSpacing * block.FontSize : 0;
        List<int> starts = LineStarts(letters, text.Length);
        double longest = 0;
        for (int line = 0; line < starts.Count; line++) {
            (int first, int last) = (starts[line], (line + 1 < starts.Count ? starts[line + 1] : text.Length) - 1);
            while (first <= last && char.IsWhiteSpace(text[first])) first++;
            while (last >= first && char.IsWhiteSpace(text[last])) last--;
            if (last < first) continue;
            (Rect start, Rect end) = (letters(first), letters(last));
            Rect whole = start.IsEmpty || end.IsEmpty ? Rect.Empty : Rect.Union(start, end);
            longest = Math.Max(longest, whole.Right);
            bool isWhole = !whole.IsEmpty && whole.Left >= -1 && whole.Right <= item.RenderSize.Width + 1 && whole.Height >= high - 1
                && (scrolls || whole.Top >= -1 && whole.Bottom <= item.RenderSize.Height + 1 && Shows(d, item, whole));
            if (!isWhole) faults.Add($"{name}: a letter is cut (line {line + 1} of {starts.Count}, {whole} in {item.RenderSize})");
        }
        foreach (int next in starts.Skip(1)) {
            if (!char.IsLetterOrDigit(text[next - 1]) || !char.IsLetterOrDigit(text[next])) continue;
            if (!longValues.Any(value => IsInside(text, value, next))) faults.Add($"{name}: a word is broken");
            else if (letters(next - 1).Right + letters(next).Width < longest - 1) faults.Add($"{name}: a line ends early");
        }
        return faults;
    }

    // The first letter of each line. The lines go down, so halving finds the next one.
    private static List<int> LineStarts(Func<int, Rect> letters, int count) {
        var starts = new List<int> { 0 };
        while (true) {
            double top = letters(starts[^1]).Top;
            (int here, int next) = (starts[^1], count);
            while (next - here > 1) {
                int middle = (here + next) / 2;
                if (letters(middle).Top > top + 1) next = middle;
                else here = middle;
            }
            if (next == count) return starts;
            starts.Add(next);
        }
    }

    // The place of each letter in its element, as the layout made it.
    private static Func<int, Rect>? Letters(FrameworkElement item) {
        if (item is TextBox box) return index => Between(box.GetRectFromCharacterIndex(index), box.GetRectFromCharacterIndex(index, true));
        TextPointer start = ((TextBlock)item).ContentStart;
        while (start.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart) start = start.GetNextContextPosition(LogicalDirection.Forward)!;
        if (start.GetTextInRun(LogicalDirection.Forward) != TextOf(item)) return null;
        return index => Between(start.GetPositionAtOffset(index)!.GetCharacterRect(LogicalDirection.Forward),
            start.GetPositionAtOffset(index + 1)!.GetCharacterRect(LogicalDirection.Backward));
    }

    private static Rect Between(Rect left, Rect right) =>
        left.IsEmpty || right.IsEmpty ? Rect.Empty : new Rect(left.Left, left.Top, Math.Max(0, right.Right - left.Left), left.Height);

    private static IEnumerable<FrameworkElement> Items(FrameworkElement root) => Desk.All<FrameworkElement>(root).Where(item => Desk.Shown(item)
        && (item is TextBlock text ? text.Text.Trim().Length > 0 : item is TextBoxBase or ButtonBase or ScrollBar));

    // A field for one line of input moves its text to the side. Everything else must show its text.
    private static bool IsText(FrameworkElement item) =>
        item is TextBlock || item is TextBox box && box.Text.Trim().Length > 0 && (box.IsReadOnly || box.TextWrapping != TextWrapping.NoWrap);

    private static string TextOf(FrameworkElement item) => item is TextBox box ? box.Text : ((TextBlock)item).Text;

    private static string NameOf(Desk d, FrameworkElement item) => item is ScrollBar ? "the scroll bar"
        : item is TextBlock text ? (text.Name.Length > 0 ? text.Name : Desk.Plain(text.Text)) : d.NameOf(item);

    // Where a piece of an element is on the window, without what a page or a parent cuts off.
    private static Rect Cut(Desk d, FrameworkElement element, Rect piece) {
        Rect at = Rect.Intersect(element.TransformToAncestor(d.View).TransformBounds(piece), new Rect(d.View.RenderSize));
        for (DependencyObject? up = element; up is not null && up != d.View && !at.IsEmpty; up = VisualTreeHelper.GetParent(up)) {
            if (up is not Visual holder || VisualTreeHelper.GetClip(holder) is not { } clip) continue;
            at.Intersect(holder.TransformToAncestor(d.View).TransformBounds(clip.Bounds));
        }
        return at;
    }

    // An element shows its text only inside its own edges, and a field only inside the page that it holds. The clips around it do not tell that.
    private static bool HasRoom(FrameworkElement item, Rect letter) {
        var room = new Rect(item.RenderSize);
        if (item is TextBox) {
            foreach (ScrollContentPresenter page in Desk.All<ScrollContentPresenter>(item)) {
                room.Intersect(page.TransformToAncestor(item).TransformBounds(new Rect(page.RenderSize)));
            }
        }
        return letter.Left >= room.Left - 1 && letter.Right <= room.Right + 1 && letter.Top >= room.Top - 1 && letter.Bottom <= room.Bottom + 1;
    }

    // Brings a piece of an element into view. Then the window must draw all of it.
    private static bool Shows(Desk d, FrameworkElement element, Rect piece) {
        if (piece.IsEmpty) return false;
        if (IsWhole(Cut(d, element, piece), piece)) return true;
        element.BringIntoView(piece);
        d.Settle();
        return IsWhole(Cut(d, element, piece), piece);
    }

    private static bool IsWhole(Rect drawn, Rect wanted) => !drawn.IsEmpty && drawn.Width >= wanted.Width - 1 && drawn.Height >= wanted.Height - 1;

    private static bool IsInside(string text, string value, int index) {
        for (int from = text.IndexOf(value, StringComparison.Ordinal); from >= 0; from = text.IndexOf(value, from + 1, StringComparison.Ordinal)) {
            if (from < index && index < from + value.Length) return true;
        }
        return false;
    }

    private static void None(List<string> found, string where) => Assert.True(found.Count == 0, $"{where}: {string.Join("; ", found.Take(6))}");
}
