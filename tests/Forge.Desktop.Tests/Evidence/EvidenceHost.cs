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
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The live view between two plain answers, in a page with the colors, the edges and the widths of the window. It has no window.
internal sealed class EvidenceHost {
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly Warnings Bindings = new();
    private readonly HiddenSource _source = new();
    private readonly WorkspaceSession _workspace = new(CultureInfo.GetCultureInfo("en-US"));
    private readonly StandInLook _system = new();
    private readonly List<object> _intents = new();
    private readonly Border _root = new() { UseLayoutRounding = true };
    private readonly Grid _board = new() { MaxWidth = 1360 };

    static EvidenceHost() {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(Bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    private EvidenceHost(EvidenceProject project) {
        Project = project;
        View = new EvidenceView(FirstAnswer, SecondAnswer, _workspace.Culture);
        View.PassageRequested += _intents.Add;
        View.CaseReviewRequested += _intents.Add;
        View.Chosen += action => _intents.Add(action);
        _board.Children.Add(View);
        Page.Content = _board;
        _root.Child = Page;
        _root.DataContext = _workspace;
        _root.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        _root.SetResourceReference(TextElement.ForegroundProperty, "InkBrush");
        TextElement.SetFontFamily(_root, new FontFamily("Segoe UI"));
        TextElement.SetFontSize(_root, 15);
        _root.Resources.MergedDictionaries.Add(new ResourceDictionary());
        FocusManager.SetIsFocusScope(_root, true);
        KeyboardNavigation.SetTabNavigation(_root, KeyboardNavigationMode.Cycle);
        Paint(Theme.Foundry, false);
        _source.RootVisual = _root;
        Resize(1344, 861);
    }

    public EvidenceProject Project { get; }
    public EvidenceView View { get; }
    public TextBox FirstAnswer { get; } = Answer("FirstAnswer");
    public TextBox SecondAnswer { get; } = Answer("SecondAnswer");
    public ScrollViewer Page { get; } = new() { Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };

    // The last save, as the window keeps it.
    public SavedCase? Saved { get; set; }

    // What the project said to the last step of a connected view.
    public ProjectProblem? Problem { get; private set; }

    public static void Use(EvidenceProject project, Action<EvidenceHost> test) {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => {
            try {
                Bindings.Lines.Clear();
                var host = new EvidenceHost(project);
                test(host);
                host._source.Close();
                Assert.Empty(Bindings.Lines);
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden evidence" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(90)), "The hidden view did not finish in 90 seconds.");
        failure?.Throw();
    }

    // What the window does

    public void Show(ProjectState? state = null) {
        View.Show(state ?? Project.State, _workspace.Layout, Saved);
        Settle();
    }

    public void Lay(string layout) {
        _workspace.Layout = Enum.Parse<WorkspaceLayout>(layout);
        Show();
    }

    public FrameworkElement? Passage(ProjectAnswer answer) {
        FrameworkElement? box = View.ShowPassage(answer, Project.Session.ShowPassage(answer));
        Settle();
        return box;
    }

    // From here on each intent goes to the project, and each new state comes back at once, before the step has ended.
    public void Connect() {
        Project.Session.Changed += (_, _) => {
            if (View.CheckAccess()) View.Show(Project.State, _workspace.Layout, Saved);
        };
        View.PassageRequested += answer => View.ShowPassage(answer, Project.Session.ShowPassage(answer));
        View.CaseReviewRequested += expected => Problem = Project.Session.ReviewCase(expected);
        View.Chosen += action => Problem = action switch {
            EvidenceAction.UseOther => Project.Session.UseOtherProfile(),
            EvidenceAction.Restore => Project.Session.RestoreProfile(),
            _ => null
        };
    }

    public object[] TakeIntents() {
        object[] all = _intents.ToArray();
        _intents.Clear();
        return all;
    }

    public void Resize(double width, double height) {
        _board.Margin = new Thickness(width >= 1100 ? 32 : 24);
        (_root.Width, _root.Height) = (width, height);
        _root.Measure(new Size(width, height));
        _root.Arrange(new Rect(0, 0, width, height));
        Settle();
    }

    public void Paint(Theme theme, bool isHighContrast) {
        _system.Turn(isHighContrast);
        _root.Resources.MergedDictionaries[0] = Palette.Brushes(Look.First with { Theme = theme }, _system.Read());
        Settle();
    }

    public void Settle() {
        for (int i = 0; i < 3; i++) {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            _root.UpdateLayout();
        }
    }

    // What the person sees

    public bool IsShown(string name) => Find(name) is { } part && Desk.Shown(part);

    public T Get<T>(string name) where T : FrameworkElement {
        Assert.True(IsShown(name), name + " is not shown.");
        return Assert.IsAssignableFrom<T>(Find(name));
    }

    public string Read(string name) => !IsShown(name) ? "(hidden)" : Desk.Plain(Find(name) switch {
        TextBlock text => text.Text,
        TextBox box => box.Text,
        ContentControl { Content: string label } => label,
        _ => "(no text)"
    });

    public string Buttons() => string.Join(' ', ShownButtons().Select(button => button.Name));

    // The buttons with the accent. Only the next action has it.
    public string MainActions() {
        string accent = Desk.Hex((Brush)_root.FindResource("AccentBrush"));
        return string.Join(' ', ShownButtons().Where(button => Desk.Hex(Desk.Face(button)?.Background) == accent).Select(button => button.Name));
    }

    public string Next() => $"main {MainActions()}, entry {View.EntryPoint.Name}";

    public Rect Place(FrameworkElement part) => part.TransformToAncestor(_root).TransformBounds(new Rect(part.RenderSize));

    public Rect Place(string name) => Place(Get<FrameworkElement>(name));

    // Where the first row of one line of a text lies.
    public Rect PlaceOfLine(TextBox box, int start) => box.TransformToAncestor(_root).TransformBounds(box.GetRectFromCharacterIndex(start));

    // Each number beside a passage, with a star for the bold ones.
    public string Numbers(string name) => string.Join(' ', Desk.All<TextBlock>(Get<FrameworkElement>(name)).Where(Desk.Shown)
        .Select(number => number.Text + (number.FontWeight.ToOpenTypeWeight() >= 600 ? "*" : "")));

    public string NameOf(UIElement part) => Peer(part).GetName();

    public IEnumerable<Control> Stops() => Desk.All<Control>(View).Where(part => part is Button or TextBox && Desk.Shown(part) && part != FirstAnswer && part != SecondAnswer);

    // Texts that leave the view or lose a row, and texts and edges that are hard to see.
    public List<string> Cut() {
        var cut = new List<string>();
        Rect room = Place(View);
        foreach (TextBlock text in ShownTexts()) {
            var whole = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, TextWrapping = text.TextWrapping, UseLayoutRounding = true };
            whole.Measure(new Size(text.ActualWidth, double.PositiveInfinity));
            Rect at = Place(text);
            if (whole.DesiredSize.Height > text.ActualHeight + 1 || at.Left < room.Left - 1 || at.Right > room.Right + 1) cut.Add($"{text.Name}: {text.Text}");
        }
        return cut;
    }

    public List<string> Pale() {
        var pale = new List<string>();
        foreach (TextBlock text in ShownTexts()) {
            if (Ratio.Of(Solid(text.Foreground), Behind(text)) < 4.5) pale.Add(text.Text);
        }
        foreach (Control part in Stops()) {
            if (Desk.Contrast(part).Rim < 3) pale.Add("edge of " + part.Name);
            if (part is TextBox && Desk.Contrast(part).Label < 4.5) pale.Add("text in " + part.Name);
        }
        return pale;
    }

    public bool HasRing(Control part) {
        string ring = Desk.Hex((Brush)_root.FindResource("FocusBrush"));
        return Desk.All<Border>(part).Any(border => border.IsVisible && border.BorderThickness.Left >= 2 && Desk.Hex(border.BorderBrush) == ring);
    }

    // What the person does

    public string Focus => (FocusManager.GetFocusedElement(_root) as FrameworkElement)?.Name ?? "";

    public void FocusOn(string name) {
        FocusManager.SetFocusedElement(_root, Get<FrameworkElement>(name));
        Settle();
    }

    public void Fill(string name, string text) {
        ((IValueProvider)Peer(Get<TextBox>(name)).GetPattern(PatternInterface.Value)).SetValue(text);
        Settle();
    }

    // Gives the text to the paste of WPF itself. The clipboard of the person stays untouched.
    public void Paste(string name, string text) {
        TextBox box = Get<TextBox>(name);
        object? editor = typeof(TextBoxBase).GetProperty("TextEditor", Inside)?.GetValue(box);
        MethodInfo? paste = typeof(TextBoxBase).Assembly.GetType("System.Windows.Documents.TextEditorCopyPaste")?.GetMethod("_DoPaste", Inside);
        Assert.True(editor is not null && paste is not null, "This WPF has another way to paste.");
        paste!.Invoke(null, new[] { editor, new DataObject(DataFormats.UnicodeText, text), false });
        Settle();
    }

    public void Press(string name, string way = "click") {
        Button button = Get<Button>(name);
        button.BringIntoView();
        Settle();
        Assert.True(button.IsEnabled && IsOnTop(button), name + " cannot be reached.");
        if (way == "click") ((IInvokeProvider)Peer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        else Hit(button, Enum.Parse<Key>(way));
        Settle();
    }

    public void Hit(UIElement target, Key key) {
        // WPF reads the real keyboard, and a person can type in another window meanwhile.
        for (int i = 0; Keyboard.Modifiers != ModifierKeys.None; i++) {
            Assert.True(i < 500, "A key for a shortcut is held all the time.");
            Thread.Sleep(20);
        }
        foreach (RoutedEvent what in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent, Keyboard.PreviewKeyUpEvent, Keyboard.KeyUpEvent }) {
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, _source, 0, key) { RoutedEvent = what });
        }
        // Without a window a button never has the mouse, so it does not notice that the key is up. Losing the focus ends that.
        if (target is Button { IsPressed: true }) {
            target.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, target, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        }
        Settle();
    }

    public void Wheel(UIElement over, int delta) {
        over.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = Mouse.MouseWheelEvent });
        Settle();
    }

    // Only a shown window can have the real keyboard, so the test sets the state that comes with it.
    public void PretendKeyboard(UIElement part, bool on) {
        object? key = typeof(UIElement).GetField("IsKeyboardFocusedPropertyKey", Inside)?.GetValue(null);
        part.SetValue(Assert.IsType<DependencyPropertyKey>(key), on);
        Settle();
    }

    // Each stop of the Tab key from one part on, once around.
    public string Route(string from, bool back = false) {
        FrameworkElement start = Get<FrameworkElement>(from), at = start;
        var names = new List<string>();
        do {
            names.Add(at.Name);
            FocusManager.SetFocusedElement(_root, null);
            at.MoveFocus(new TraversalRequest(back ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            at = FocusManager.GetFocusedElement(_root) as FrameworkElement ?? start;
        } while (at != start && names.Count < 40);
        return string.Join(' ', names);
    }

    private static TextBox Answer(string name) => new() { Name = name, Text = "The words of the model.", IsReadOnly = true, TextWrapping = TextWrapping.Wrap };

    private static AutomationPeer Peer(UIElement part) => UIElementAutomationPeer.CreatePeerForElement(part);

    private static Color Solid(Brush? brush) => brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static Color Behind(DependencyObject part) {
        for (DependencyObject? at = VisualTreeHelper.GetParent(part); at is not null; at = VisualTreeHelper.GetParent(at)) {
            Brush? brush = at switch { Border border => border.Background, Panel panel => panel.Background, _ => null };
            if (Desk.Hex(brush) != "none") return Solid(brush);
        }
        return Colors.White;
    }

    private FrameworkElement? Find(string name) => Desk.All<FrameworkElement>(View).FirstOrDefault(part => part.Name == name);

    private IEnumerable<Button> ShownButtons() => Desk.All<Button>(View).Where(Desk.Shown);

    private IEnumerable<TextBlock> ShownTexts() => Desk.All<TextBlock>(View).Where(text => Desk.Shown(text) && text.Text.Length > 0);

    private bool IsOnTop(FrameworkElement part) {
        Rect at = Place(part);
        var hit = _root.InputHitTest(new Point(at.Left + at.Width / 2, at.Top + at.Height / 2)) as DependencyObject;
        while (hit is not null && hit != part) hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
        return hit is not null;
    }

    private sealed class Warnings : TraceListener {
        public List<string> Lines { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
