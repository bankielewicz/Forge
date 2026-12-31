using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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
using Forge.Core.Tests;
using Xunit;

namespace Forge.Desktop.Tests;

// The live request editor in a page on a hidden thread, with the colors of the window and room for the header of the shell.
// It notes each event. A step on a control that is not shown does nothing, so the test sees the missing result.
internal sealed class RequestHost {
    // The header of the window, and a header of the project.
    private const double Above = 64 + 100;
    private const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly Warnings Bindings = new();
    private readonly HiddenSource _source = new();
    private readonly StandInLook _pc = new();
    private readonly Border _root;

    static RequestHost() {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(Bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    private RequestHost(double width, double height) {
        Editor = new RequestEditor(name => name is null ? "WSL can start." : $"WSL can start {name}.");
        Editor.Edited += part => Events.Add($"Edited {part}");
        Editor.Needed += part => Events.Add($"Needed {part}");
        Editor.Asked += intent => Events.Add("Asked " + intent switch {
            RequestIntent.UseFile => $"UseFile {Choice}",
            RequestIntent.CheckServer => $"CheckServer {Editor.Port}",
            RequestIntent.Review => $"Review {Choice} | {Editor.Port} | {Editor.Question} | {Editor.Profile}",
            _ => intent.ToString()
        });
        Page = new ScrollViewer {
            Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(24), Child = Editor }
        };
        var header = new Border { Height = Above };
        DockPanel.SetDock(header, Dock.Top);
        _root = new Border { DataContext = Window, Child = new DockPanel { Children = { header, Page } } };
        _root.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        _root.SetResourceReference(TextElement.ForegroundProperty, "InkBrush");
        TextElement.SetFontFamily(_root, new FontFamily("Segoe UI"));
        TextElement.SetFontSize(_root, 15);
        Paint(Theme.Foundry, false);
        FocusManager.SetIsFocusScope(_root, true);
        KeyboardNavigation.SetTabNavigation(_root, KeyboardNavigationMode.Cycle);
        _source.RootVisual = _root;
        Editor.Start(State);
        Editor.Show(State, Window.Layout);
        Resize(width, height);
    }

    public RequestEditor Editor { get; }
    public ScrollViewer Page { get; }
    public WorkspaceSession Window { get; } = new(CultureInfo.GetCultureInfo("en-US"));
    public ProjectState State { get; private set; } = new();
    public List<string> Events { get; } = new();
    public string Choice => $"{Editor.File.Distribution ?? "Windows"} {Editor.File.Path}";
    public string Focus => (FocusManager.GetFocusedElement(_root) as FrameworkElement)?.Name ?? "";

    public static void Use(Action<RequestHost> test, double width = 1344, double height = 861) {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => {
            try {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Bindings.Lines.Clear();
                var host = new RequestHost(width, height);
                test(host);
                host._source.Close();
                Assert.Empty(Bindings.Lines);
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden request" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The hidden request did not finish in 60 seconds.");
        failure?.Throw();
    }

    // Facts as the project gives them

    public static SourceSnapshot Source(string path = @"C:\Shop\Policy.md") =>
        new(FileReference.Read(path, ".md", ".txt"), "file 1", Encoding.UTF8.GetBytes("One\nTwo\n"));

    public static SourceSnapshot WslSource(string distribution, string path) =>
        new(FileReference.ReadWsl(distribution, path, ".md", ".txt"), "file 2", Encoding.UTF8.GetBytes("One\n"));

    public static ServerFacts Server(int port = 8080) {
        var llama = new PretendLlama();
        return ServerFacts.Read(port, Encoding.UTF8.GetBytes(llama.Props()), Encoding.UTF8.GetBytes(PretendLlama.List(llama.Entry())));
    }

    // What the shell does

    public bool Give(ProjectState state) {
        State = state;
        bool moved = Editor.Show(state, Window.Layout);
        Settle();
        return moved;
    }

    // A step that runs and then fails. The project keeps the file and the server from before it.
    // What the button asks for again is old from the press on, at every moment.
    public void Fail(string button, ProjectWork work) {
        Press(button);
        CheckOld("after the press");
        Give(State with { Work = work });
        CheckOld("while the step runs");
        bool moved = Give(State with { Work = ProjectWork.None });
        CheckOld("right after the failure");
        Assert.False(moved, "A failed step opened the next part.");

        void CheckOld(string moment) {
            bool isFile = work == ProjectWork.Choosing;
            Assert.False(isFile ? Editor.FileIsCurrent : Editor.ServerIsCurrent, $"The old {(isFile ? "file" : "server")} counts {moment}.");
        }
    }

    public void Begin(ProjectState state) {
        Editor.Start(state);
        Give(state);
    }

    public void Open(RequestPart part) {
        Editor.Open(part);
        Settle();
    }

    public void Arrange(string layout) {
        Window.Layout = Enum.Parse<WorkspaceLayout>(layout);
        Give(State);
    }

    public void Paint(Theme theme, bool isHighContrast) {
        _pc.Turn(isHighContrast);
        _root.Resources = Palette.Brushes(new Look(theme, Look.First.Accent), _pc.Read());
    }

    public void Resize(double width, double height) {
        (_root.Width, _root.Height) = (width, height);
        _root.Measure(new Size(width, height));
        _root.Arrange(new Rect(0, 0, width, height));
        Settle();
    }

    public void Settle() {
        for (int i = 0; i < 3; i++) {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            _root.UpdateLayout();
        }
    }

    // The dispatcher goes on while a step runs, because the step comes back to it. Without a step there is no result.
    public T? Wait<T>(Task<T>? step) {
        if (step is null) return default;
        var time = Stopwatch.StartNew();
        while (!step.IsCompleted) {
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(20), "The step did not end.");
            Settle();
            Thread.Sleep(1);
        }
        Settle();
        return step.GetAwaiter().GetResult();
    }

    // What the person does

    public void UseFile(string path = @"C:\Shop\Policy.md") {
        Open(RequestPart.File);
        Choose("WindowsOption");
        Set("WindowsPathBox", path);
        Press("UseFileButton");
        Give(State with { Source = Source(path) });
    }

    public void CheckServer(int port = 8080) {
        Open(RequestPart.Server);
        Set("PortBox", port.ToString(CultureInfo.InvariantCulture));
        Press("CheckServerButton");
        Give(State with { Port = port, Server = Server(port) });
    }

    public void Ask(string question) {
        Open(RequestPart.Question);
        Set("QuestionBox", question);
        Give(State with { Question = question });
    }

    // Everything that a review needs. The events up to here are forgotten.
    public void Ready(string question = "Who is told first?") {
        UseFile();
        CheckServer();
        Ask(question);
        Events.Clear();
    }

    public void Set(string name, string text) {
        if (Find<TextBox>(name) is not { IsReadOnly: false } box) return;
        ((IValueProvider)Peer(box).GetPattern(PatternInterface.Value)).SetValue(text);
        Settle();
    }

    public void Type(string name, string text) {
        if (Find<TextBox>(name) is not { } box) return;
        var words = new TextComposition(InputManager.Current, box, text);
        box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, words) { RoutedEvent = UIElement.TextInputEvent });
        Settle();
    }

    // The paste of WPF, with the text of the test in place of all that the field holds. The clipboard is never read.
    public void Paste(string name, string text) {
        if (Find<TextBox>(name) is not { } box) return;
        box.SelectAll();
        object? editor = typeof(TextBoxBase).GetProperty("TextEditor", Inside)?.GetValue(box);
        MethodInfo? paste = typeof(TextBoxBase).Assembly.GetType("System.Windows.Documents.TextEditorCopyPaste")?.GetMethod("_DoPaste", Inside);
        Assert.True(editor is not null && paste is not null, "This WPF has another way to paste.");
        paste!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, new object[] { editor!, new DataObject(DataFormats.UnicodeText, text), false }, null);
        Settle();
    }

    public void Choose(string name) {
        if (Find<RadioButton>(name) is not { } option) return;
        ((ISelectionItemProvider)Peer(option).GetPattern(PatternInterface.SelectionItem)).Select();
        Settle();
    }

    public void Press(string name) {
        if (Find<Button>(name) is not { IsEnabled: true } button) return;
        ((IInvokeProvider)Peer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        Settle();
    }

    public void Hit(string name, Key key) {
        if (Find<Control>(name) is not { } target) return;
        // A person who holds Ctrl or Shift in another window must not change a test.
        for (int i = 0; Keyboard.Modifiers != ModifierKeys.None && i < 500; i++) Thread.Sleep(20);
        foreach (RoutedEvent what in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent, Keyboard.PreviewKeyUpEvent, Keyboard.KeyUpEvent }) {
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, _source, 0, key) { RoutedEvent = what });
        }
        Settle();
    }

    public void Wheel(string name, int delta) {
        Find<Control>(name)?.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = Mouse.MouseWheelEvent });
        Settle();
    }

    public void FocusOn(string name) {
        FocusManager.SetFocusedElement(_root, Find<Control>(name));
        Settle();
    }

    // The stops of the Tab key from the first one until it comes round.
    public string Route(string first, bool back) {
        var stops = new List<string>();
        FrameworkElement? at = Find<Control>(first);
        while (at is not null && stops.Count < 30 && !stops.Contains(at.Name)) {
            stops.Add(at.Name);
            FocusManager.SetFocusedElement(_root, null);
            at.MoveFocus(new TraversalRequest(back ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            at = FocusManager.GetFocusedElement(_root) as FrameworkElement;
        }
        return string.Join(" ", stops);
    }

    // What the person sees

    public T? Find<T>(string name) where T : FrameworkElement => Shown<T>().FirstOrDefault(part => part.Name == name);

    public string Text(string name) => Find<TextBox>(name)?.Text ?? "(not shown)";

    public string Read(string name) => Find<TextBlock>(name)?.Text ?? "(not shown)";

    public bool IsChosen(string name) => Find<RadioButton>(name)?.IsChecked == true;

    public string NameOf(string name) => Find<Control>(name) is { } part ? Peer(part).GetName() : "(not shown)";

    public string HelpOf(string name) => Find<Control>(name) is { } part ? Peer(part).GetHelpText() : "(not shown)";

    // The buttons with the accent. The person needs exactly one.
    public string MainActions() => string.Join(" ", Shown<Button>().Where(button => button.Background == _root.Resources["AccentBrush"]).Select(button => button.Name));

    public bool IsInPage(string name) {
        if (Find<FrameworkElement>(name) is not { } part) return false;
        Rect at = Place(part, Page);
        return at.Top >= 0 && at.Bottom <= Page.ViewportHeight;
    }

    // Everything shown that leaves the page, is cut, or lies over something else.
    public List<string> Faults() {
        var faults = new List<string>();
        FrameworkElement[] parts = Shown<FrameworkElement>().Where(part => part is TextBox or ButtonBase or TextBlock && !IsInControl(part)).ToArray();
        for (int i = 0; i < parts.Length; i++) {
            Rect at = Place(parts[i], Page);
            if (at.Left < 0 || at.Right > Page.ViewportWidth + 1) faults.Add($"{Label(parts[i])} leaves the page");
            for (DependencyObject? up = parts[i]; up is FrameworkElement whole && up != Page; up = VisualTreeHelper.GetParent(up)) {
                // The page itself cuts what is scrolled away.
                if (up is ScrollContentPresenter || LayoutInformation.GetLayoutClip(whole) is not { } clip) continue;
                Rect room = clip.Bounds;
                room.Inflate(1, 1);
                Rect wanted = whole == parts[i] ? new Rect(whole.RenderSize) : Place(parts[i], whole);
                if (!room.Contains(wanted)) faults.Add($"{Label(parts[i])} is cut");
            }
            foreach (FrameworkElement other in parts.Skip(i + 1)) {
                Rect both = Rect.Intersect(at, Place(other, Page));
                if (!both.IsEmpty && both.Width > 1 && both.Height > 1) faults.Add($"{Label(parts[i])} lies over {Label(other)}");
            }
        }
        return faults;
    }

    // Text below 4.5:1, and edges of fields and buttons below 3:1.
    public List<string> Pale() {
        var pale = new List<string>();
        foreach (TextBlock text in Shown<TextBlock>().Where(text => text.Text.Trim().Length > 0)) {
            if (Ratio.Of(Solid(text.Foreground), Under(text)) < 4.5) pale.Add($"text {Label(text)}");
        }
        foreach (Control control in Shown<Control>().Where(part => part is TextBox or Button)) {
            Border? face = All<Border>(control).FirstOrDefault(border => border.IsVisible);
            Color around = Under(control), fill = Solid(face?.Background), edge = Solid(face?.BorderBrush);
            if (Math.Max(Ratio.Of(fill, around), Ratio.Of(edge, around)) < 3) pale.Add($"edge of {control.Name}");
            if (control is TextBox && Ratio.Of(Solid(control.Foreground), fill) < 4.5) pale.Add($"text in {control.Name}");
        }
        return pale;
    }

    // WPF sets this state from the real keyboard only, so a hidden test sets it itself.
    public bool HasRing(string name) {
        if (Find<Control>(name) is not { } control) return false;
        var key = (DependencyPropertyKey)typeof(UIElement).GetField("IsKeyboardFocusedPropertyKey", Inside)!.GetValue(null)!;
        bool before = Ring();
        control.SetValue(key, true);
        Settle();
        bool focused = Ring();
        control.SetValue(key, false);
        Settle();
        return !before && focused;

        bool Ring() => All<Border>(control).Any(border => border.IsVisible && border.BorderThickness.Left >= 2 && border.BorderBrush == _root.Resources["FocusBrush"]);
    }

    private IEnumerable<T> Shown<T>() where T : FrameworkElement => All<T>(Editor).Where(part => part.IsVisible && part.ActualWidth > 0 && part.ActualHeight > 0);

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (T deeper in All<T>(child)) yield return deeper;
        }
    }

    private static bool IsInControl(DependencyObject part) {
        for (DependencyObject? up = VisualTreeHelper.GetParent(part); up is not null; up = VisualTreeHelper.GetParent(up)) {
            if (up is TextBox or ButtonBase) return true;
        }
        return false;
    }

    private static Rect Place(FrameworkElement part, Visual within) => part.TransformToAncestor(within).TransformBounds(new Rect(part.RenderSize));

    private static string Label(FrameworkElement part) => part.Name.Length > 0 ? part.Name : (part as TextBlock)?.Text ?? part.GetType().Name;

    private static AutomationPeer Peer(UIElement part) => UIElementAutomationPeer.CreatePeerForElement(part);

    private static Color Solid(Brush? brush) => (brush as SolidColorBrush)?.Color ?? Colors.Transparent;

    private static Color Under(DependencyObject part) {
        for (DependencyObject? up = VisualTreeHelper.GetParent(part); up is not null; up = VisualTreeHelper.GetParent(up)) {
            Color color = Solid(up is Border border ? border.Background : (up as Panel)?.Background);
            if (color.A == 255) return color;
        }
        return Colors.White;
    }

    private sealed class Warnings : TraceListener {
        public List<string> Lines { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
