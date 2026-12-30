using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Forge.Desktop.Tests;

// The real content of the main window with live bindings, styles and layout on a hidden thread.
internal sealed class Desk {
    public const double Wide = 1344, Tall = 861, Narrow = 984, Low = 601;
    private static readonly BindingTrace Bindings = new();
    private readonly HiddenSource _source = new();
    private readonly Border _host;

    static Desk() {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(Bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    private Desk(double width, double height, CultureInfo culture) {
        Shell = App.Compose(culture, Pc);
        View = Shell.View;
        WasContent = ReferenceEquals(Shell.Content, View);
        Shell.Content = null;
        _host = new Border { Child = View };
        FocusManager.SetIsFocusScope(_host, true);
        KeyboardNavigation.SetTabNavigation(_host, KeyboardNavigationMode.Cycle);
        _source.RootVisual = _host;
        Resize(width, height);
    }

    public MainWindow Shell { get; }
    public WorkspaceView View { get; }
    public WorkspaceSession Session => (WorkspaceSession)View.DataContext;
    public StandInLook Pc { get; } = new();
    public bool WasContent { get; }

    public static void Use(Action<Desk> test, double width = Wide, double height = Tall, string culture = "en-US") =>
        Use(test, CultureInfo.GetCultureInfo(culture), width, height);

    public static void Use(Action<Desk> test, CultureInfo culture, double width = Wide, double height = Tall) {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => {
            try {
                Bindings.Lines.Clear();
                var desk = new Desk(width, height, culture);
                test(desk);
                desk.Close();
                Assert.Empty(Bindings.Lines);
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden desk" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The hidden desk did not finish in 60 seconds.");
        failure?.Throw();
    }

    public void Close() {
        Shell.Close();
        _source.Close();
    }

    // Layout and time

    public void Resize(double width, double height) {
        _host.Width = width;
        _host.Height = height;
        _host.Measure(new Size(width, height));
        _host.Arrange(new Rect(0, 0, width, height));
        Settle();
    }

    public void Settle() {
        for (int i = 0; i < 3; i++) {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            _host.UpdateLayout();
        }
    }

    // What the person does

    public void Fill(string file, string here, string free) {
        Set(View.FileBox, file);
        Set(View.HereBox, here);
        Set(View.FreeBox, free);
    }

    public void Set(TextBox box, string text) {
        ((IValueProvider)Peer(box).GetPattern(PatternInterface.Value)).SetValue(text);
        Settle();
    }

    public void TypeInto(TextBox box, string text) {
        box.CaretIndex = box.Text.Length;
        Type(box, text);
    }

    // The person types on, and the text goes where the focus is.
    public void TypeOn(string text) {
        if (Focused is TextBox box) TypeInto(box, text);
        else Type(Focused!, text);
    }

    private void Type(UIElement target, string text) {
        var composition = new TextComposition(InputManager.Current, target, text);
        target.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = UIElement.TextInputEvent });
        Settle();
    }

    // The way of WPF itself, from the data on: it chooses the format, asks the handlers and respects a cancel, and a field
    // of one line then keeps the first line only. The test hands over its own data. The clipboard of the person is never read.
    public void Paste(TextBox box, IDataObject data) {
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
        object editor = typeof(TextBoxBase).GetProperty("TextEditor", inside)!.GetValue(box)!;
        MethodInfo paste = typeof(TextBoxBase).Assembly.GetType("System.Windows.Documents.TextEditorCopyPaste")!.GetMethod("_DoPaste", inside)
            ?? throw new MissingMethodException("TextEditorCopyPaste", "_DoPaste");
        paste.Invoke(null, BindingFlags.DoNotWrapExceptions, null, new object[] { editor, data, false }, null);
        Settle();
    }

    public string Paste(TextBox box, string text) {
        box.SelectAll();
        Paste(box, new DataObject(DataFormats.UnicodeText, text));
        return box.Text;
    }

    // The same click that a pointer makes: the button must be shown, enabled and on top at its middle.
    public bool Press(ButtonBase button) {
        button.BringIntoView();
        Settle();
        if (!IsReachable(button)) return false;
        AutomationPeer peer = Peer(button);
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider click) click.Invoke();
        else ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
        Settle();
        return true;
    }

    public void Choose(string option) {
        ((ISelectionItemProvider)Peer(Option(option)).GetPattern(PatternInterface.SelectionItem)).Select();
        Settle();
    }

    public void UseColors(string theme, string accent) {
        Press(View.ColorsButton);
        Choose(theme);
        Set(View.AccentBox, accent);
        Press(View.UseColorsButton);
    }

    // One key as routed events. The way through the tree is the real one, the key is not.
    public bool Hit(UIElement target, Key key) {
        WaitForFreeKeys();
        bool taken = Raise(target, key, Keyboard.PreviewKeyDownEvent) || Raise(target, key, Keyboard.KeyDownEvent);
        Raise(target, key, Keyboard.PreviewKeyUpEvent);
        Raise(target, key, Keyboard.KeyUpEvent);
        // A button lets go when it loses the mouse. Without a window it never had the mouse, so the harness lets go for it.
        if (target is ButtonBase { IsPressed: true } held) Press(held, false);
        Settle();
        return taken;
    }

    public bool Raise(UIElement target, Key key, RoutedEvent what, bool isRepeat = false) {
        var press = new KeyEventArgs(Keyboard.PrimaryDevice, _source, 0, key) { RoutedEvent = what };
        // Only WPF itself can say that a key is still held, so the harness sets it the same way.
        if (isRepeat) typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(press, new object[] { true });
        target.RaiseEvent(press);
        return press.Handled;
    }

    // WPF sets these states from the real pointer and keyboard. A hidden test can only set them itself.
    public void Pretend(UIElement element, string state, bool on) {
        FieldInfo key = typeof(UIElement).GetField(state + "PropertyKey", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(state);
        element.SetValue((DependencyPropertyKey)key.GetValue(null)!, on);
        Settle();
    }

    // The look of a held button. Losing the focus lets go of it without a click.
    public void Press(Control button, bool on) {
        WaitForFreeKeys();
        if (on) Raise(button, Key.Space, Keyboard.KeyDownEvent);
        else button.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, button, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Settle();
    }

    // WPF reads the real Ctrl, Alt, Shift and Windows keys. A person who types in another window must not change a test.
    private void WaitForFreeKeys() {
        for (int i = 0; Keyboard.Modifiers != ModifierKeys.None; i++) {
            Assert.True(i < 500, "A Ctrl, Alt, Shift or Windows key is held all the time.");
            Thread.Sleep(20);
            Settle();
        }
    }

    // WPF keeps the device of the last real input. A hidden test can only set it itself.
    public void LastUsed(InputDevice device) => typeof(InputManager).GetProperty("MostRecentInputDevice")!.SetValue(InputManager.Current, device);

    // The focus that the window asks for. Only a shown window can prove the real one.

    public FrameworkElement? Focused => FocusManager.GetFocusedElement(_host) as FrameworkElement;

    public string Focus => Focused?.Name ?? "";

    public void FocusOn(FrameworkElement element) {
        FocusManager.SetFocusedElement(_host, element);
        Settle();
    }

    public string Route(FrameworkElement start, bool back) {
        var stops = new List<string>();
        FrameworkElement at = start;
        while (stops.Count < 40) {
            FocusManager.SetFocusedElement(_host, null);
            at.MoveFocus(new TraversalRequest(back ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            if (FocusManager.GetFocusedElement(_host) is not FrameworkElement next || next == start) break;
            stops.Add(next.Name);
            at = next;
        }
        return string.Join(" ", stops);
    }

    // What the person reads

    public static string Plain(string text) => text.Replace('\x00A0', ' ');

    public static bool Shown(FrameworkElement element) => element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0;

    public string Read(TextBlock text) => Shown(text) ? Plain(text.Text) : "(hidden)";

    public List<string> Texts() => ShownTexts().Select(text => Plain(text.Text)).ToList();

    public string Status => $"{Read(View.StatusTitle)}. {Read(View.StatusDetail)}";

    public string Answer() => !Shown(View.AmountText) || View.AmountText.Text.Length == 0
        ? "no result"
        : string.Join("\n", $"{Read(View.AmountText)} {Read(View.AmountCaption)}", Status, Read(View.RailText), Read(View.MatchText));

    public string Details() {
        if (!Shown(View.Details)) return "no details";
        string[] texts = All<TextBlock>(View.DetailsRows).Where(Shown).Select(text => Plain(text.Text)).ToArray();
        return string.Join("\n", texts.Chunk(2).Select(pair => string.Join(": ", pair)));
    }

    public string Errors {
        get {
            (TextBox Box, TextBlock Note)[] fields = { (View.FileBox, View.FileNote), (View.HereBox, View.HereNote), (View.FreeBox, View.FreeNote) };
            return string.Join("\n", fields.Where(f => Validation.GetHasError(f.Box)).Select(f => $"{f.Box.Name}: {Read(f.Note)}"));
        }
    }

    // What the person typed, chose and got, in one line.
    public string Kept() {
        string texts = string.Join(" | ", View.FileBox.Text, View.HereBox.Text, View.FreeBox.Text, View.LabelBox.Text);
        string colors = Shown(View.ColorsPanel) ? $"colors open with {View.AccentBox.Text}" : "colors closed";
        return $"{texts} | selected {View.FileBox.SelectionStart}+{View.FileBox.SelectionLength} | {Read(View.StatusTitle)} | {colors} | canvas {Hex(View.Background)}";
    }

    public string NameOf(UIElement element) => Peer(element).GetName();

    public string HelpOf(UIElement element) => Plain(Peer(element).GetHelpText());

    public RadioButton Option(string name) => (RadioButton)View.FindName(name + "Option");

    public TextBox Box(string name) => (TextBox)View.FindName(name);

    // Where things are

    public Rect Place(FrameworkElement element) => element.TransformToAncestor(_host).TransformBounds(new Rect(element.RenderSize));

    public bool IsInView(FrameworkElement element) {
        if (!Shown(element)) return false;
        Rect at = element.TransformToAncestor(View.Page).TransformBounds(new Rect(element.RenderSize));
        return at.Top >= -1 && at.Bottom <= View.Page.ViewportHeight + 1;
    }

    // The whole control with room for its focus ring, or the place where it lies instead. This scrolls nothing.
    public string Where(FrameworkElement element) {
        if (!View.Page.IsAncestorOf(element)) return "in view";
        Rect at = element.TransformToAncestor(View.Page).TransformBounds(new Rect(element.RenderSize));
        at.Inflate(4, 4);
        return at.Top >= 0 && at.Bottom <= View.Page.ViewportHeight ? "in view" : FormattableString.Invariant($"at {at.Top:0} to {at.Bottom:0} of {View.Page.ViewportHeight:0}");
    }

    public bool IsReachable(FrameworkElement element) {
        if (!element.IsEnabled || !Shown(element)) return false;
        Rect at = Place(element);
        var hit = _host.InputHitTest(new Point(at.Left + at.Width / 2, at.Top + at.Height / 2)) as DependencyObject;
        while (hit != null && hit != element) hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
        return hit != null;
    }

    public string Shape() {
        string fields = "fields hidden";
        if (Shown(View.FileBox)) {
            Rect[] at = { Place(View.FileBox), Place(View.HereBox), Place(View.FreeBox), Place(View.EstimateButton) };
            bool row = at.All(r => Math.Abs(r.Top - at[0].Top) < 2) && at.Zip(at.Skip(1)).All(p => p.First.Right <= p.Second.Left);
            bool column = at.All(r => Math.Abs(r.Left - at[0].Left) < 2) && at.Zip(at.Skip(1)).All(p => p.First.Bottom <= p.Second.Top);
            fields = row ? "fields in one row" : column ? "fields in one column" : "fields mixed";
        }
        string stack = !Shown(View.Art) ? "no stack" : Place(View.Art).Left >= Place(View.TitleText).Right - 1 ? "stack beside" : "stack over the text";
        string details = !Shown(View.Details) ? "no details"
            : Place(View.Details).Left >= Place(View.Form).Right ? "details beside"
            : Place(View.Details).Top >= Place(View.Form).Bottom ? "details below" : "details over the form";
        return $"{fields}, {stack}, {details}, {(Shown(View.EditButton) ? "edit" : "no edit")}";
    }

    // Every shown text that does not fit: it leaves the page, a line is missing, a word is broken or a parent cuts it.
    public List<string> CutTexts() {
        var cut = new List<string>();
        foreach (TextBlock text in ShownTexts()) {
            string name = text.Name.Length > 0 ? text.Name : Plain(text.Text);
            double room = View.Page.IsAncestorOf(text) ? View.Page.ViewportWidth : _host.ActualWidth;
            Rect at = Place(text);
            if (at.Left < 0 || at.Right > room + 1) cut.Add($"{name}: outside the page");
            if (Natural(text, text.Text, text.ActualWidth).Height > text.ActualHeight + 1) cut.Add($"{name}: a line is missing");
            foreach (string word in text.Text.Replace("-", "- ").Split(' ')) {
                if (Natural(text, word, double.PositiveInfinity).Width > text.ActualWidth + 1) cut.Add($"{name}: a word is broken");
            }
            if (IsClipped(text)) cut.Add($"{name}: cut by a parent");
        }
        return cut;
    }

    public List<string> Overlaps() {
        var items = ShownTexts().Where(View.Page.IsAncestorOf).Select(text => (Name: Plain(text.Text), At: Place(text))).ToList();
        if (Shown(View.Art)) items.Add(("the stack", Place(View.Art)));
        var over = new List<string>();
        for (int i = 0; i < items.Count; i++) {
            for (int j = i + 1; j < items.Count; j++) {
                Rect both = Rect.Intersect(items[i].At, items[j].At);
                if (!both.IsEmpty && both.Width > 1 && both.Height > 1) over.Add($"{items[i].Name} / {items[j].Name}");
            }
        }
        return over;
    }

    // Colors as painted

    public static string Hex(Brush? brush) => brush is SolidColorBrush { Color.A: 255 } solid
        ? $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}" : "none";

    public static Color Paint(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static Border? Face(DependencyObject control) => All<Border>(control).FirstOrDefault(b => b.IsVisible && Hex(b.Background) != "none");

    public string Action() => $"{Hex(Face(View.EstimateButton)?.Background)} with {Hex(View.EstimateButton.Foreground)}";

    public string Look() => $"canvas {Hex(View.Background)}, panel {Hex(View.Header.Background)}, text {Hex(View.TitleText.Foreground)}, action {Action()}";

    public bool HasRing(Control control, string color) =>
        All<Border>(control).Any(b => b.IsVisible && b.BorderThickness.Left >= 2 && Hex(b.BorderBrush) == color);

    // How well the label of a button reads on its face, and how well its rim stands out from what is around it.
    public static (double Label, double Rim) Contrast(Control button) {
        Border? face = Face(button);
        return (Ratio.Of(Solid(button.Foreground), Solid(face?.Background)), Ratio.Of(Solid(face?.BorderBrush), Surface(button)));
    }

    // Every shown text below 4.5:1 and every shown edge of a control below 3:1 against what is around it.
    public List<string> Pale() {
        var pale = new List<string>();
        foreach (TextBlock text in ShownTexts()) {
            double ratio = Ratio.Of(Solid(text.Foreground), Surface(text));
            if (ratio < 4.5) pale.Add($"{Plain(text.Text)}: {ratio:F2}");
        }
        foreach (Control control in All<Control>(_host).Where(c => Shown(c) && c is TextBox or Button)) {
            if (Face(control) is not { } face) continue;
            Color around = Surface(control);
            double rim = face.BorderThickness.Left > 0 ? Ratio.Of(Solid(face.BorderBrush), around) : 1;
            double ratio = Math.Max(rim, Ratio.Of(Solid(face.Background), around));
            if (ratio < 3) pale.Add($"edge of {control.Name}: {ratio:F2}");
            if (control is not TextBox box) continue;
            Color ink = Solid(box.Foreground), field = Solid(face.Background);
            if (Ratio.Of(ink, field) < 4.5) pale.Add($"text in {box.Name}");
            if (Ratio.Of(ink, Mix(field, Solid(box.SelectionBrush), box.SelectionOpacity)) < 4.5) pale.Add($"chosen text in {box.Name}");
        }
        foreach (Thumb thumb in All<Thumb>(_host).Where(Shown)) {
            if (Ratio.Of(Solid(Face(thumb)?.Background), Surface(thumb)) < 3) pale.Add("the scroll bar");
        }
        return pale;
    }

    // Every painted surface and text except the main action, its sample and what the person types.
    public List<string> OtherPaint() {
        bool Other(DependencyObject at) => !View.EstimateButton.IsAncestorOf(at) && !View.AccentSample.IsAncestorOf(at) && at != View.AccentSample;
        return All<Border>(_host).Where(b => Shown(b) && Other(b)).Select(b => $"{Hex(b.Background)} {Hex(b.BorderBrush)}")
            .Concat(ShownTexts().Where(Other).Select(t => $"{Plain(t.Text)} {Hex(t.Foreground)}")).ToList();
    }

    public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (T deeper in All<T>(child)) yield return deeper;
        }
    }

    private static AutomationPeer Peer(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element);

    private static Color Mix(Color under, Color over, double share) {
        byte Part(byte low, byte high) => (byte)Math.Round(low * (1 - share) + high * share);
        return Color.FromRgb(Part(under.R, over.R), Part(under.G, over.G), Part(under.B, over.B));
    }

    private static Color Solid(Brush? brush) => brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static Color Surface(DependencyObject from) {
        for (DependencyObject? at = VisualTreeHelper.GetParent(from); at != null; at = VisualTreeHelper.GetParent(at)) {
            Brush? back = at is Border border ? border.Background : at is Panel panel ? panel.Background : null;
            if (Hex(back) != "none") return Solid(back);
        }
        return Colors.White;
    }

    private static Size Natural(TextBlock like, string text, double width) {
        var probe = new TextBlock {
            Text = text, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = like.FontWeight,
            TextWrapping = double.IsInfinity(width) ? TextWrapping.NoWrap : like.TextWrapping, UseLayoutRounding = like.UseLayoutRounding,
        };
        probe.Measure(new Size(width, double.PositiveInfinity));
        return probe.DesiredSize;
    }

    private IEnumerable<TextBlock> ShownTexts() => All<TextBlock>(_host).Where(text => Shown(text) && text.Text.Trim().Length > 0);

    private bool IsClipped(FrameworkElement element) {
        for (DependencyObject? at = element; at != null && at != View.Board && at != _host; at = VisualTreeHelper.GetParent(at)) {
            if (at is not FrameworkElement parent || LayoutInformation.GetLayoutClip(parent) is not { } clip) continue;
            Rect room = clip.Bounds;
            room.Inflate(1, 1);
            if (!room.Contains(element.TransformToVisual(parent).TransformBounds(new Rect(element.RenderSize)))) return true;
        }
        return false;
    }

    private sealed class BindingTrace : TraceListener {
        public List<string> Lines { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
