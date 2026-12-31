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
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// One part of the window on a hidden thread, inside a page like the one of the window. The styles, the colors, the plates and the
// session are the real ones of the app. No window is shown.
internal sealed class HomeHost {
    private const double Header = 64;
    private static readonly BindingErrors Errors = new();
    private readonly HiddenSource _source = new();
    private readonly StandInLook _system = new();
    private readonly MainWindow _shell;
    private readonly UserControl _frame;
    private readonly ScrollViewer _page;
    private readonly Border _root;

    static HomeHost() {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(Errors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    private HomeHost(Func<FrameworkElement> make) {
        _shell = App.Compose(CultureInfo.GetCultureInfo("en-US"), _system);
        _frame = new UserControl { FontFamily = new FontFamily("Segoe UI"), FontSize = 15, UseLayoutRounding = true, DataContext = Session };
        _frame.SetResourceReference(Control.BackgroundProperty, "CanvasBrush");
        _frame.SetResourceReference(Control.ForegroundProperty, "InkBrush");
        _frame.Resources["Plate"] = _shell.View.TryFindResource("Plate");
        _frame.Resources.MergedDictionaries.Add(new ResourceDictionary());
        Paint(Theme.Foundry, false);
        _page = new ScrollViewer { Style = (Style)_shell.View.FindResource("Page"), Content = make() };
        _frame.Content = _page;
        _root = new Border { Child = _frame };
        FocusManager.SetIsFocusScope(_root, true);
        KeyboardNavigation.SetTabNavigation(_root, KeyboardNavigationMode.Cycle);
        _source.RootVisual = _root;
        Resize(Desk.Wide, Desk.Tall);
    }

    private WorkspaceSession Session => (WorkspaceSession)_shell.View.DataContext;

    public static void Home(Action<HomeHost, HomeView> test) => Use(() => new HomeView(), test);

    public static void Finder(Action<HomeHost, ToolFinder> test) => Use(() => new ToolFinder(), test);

    private static void Use<T>(Func<T> make, Action<HomeHost, T> test) where T : FrameworkElement {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() => {
            try {
                Errors.Lines.Clear();
                HomeHost host = new(make);
                test(host, (T)host._page.Content);
                host._shell.Close();
                host._source.Close();
                Assert.Empty(Errors.Lines);
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden home" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The hidden page did not finish in 60 seconds.");
        failure?.Throw();
    }

    // What the window does

    public void Show(HomeView home, ProjectState state, string layout = "Normal", bool hasOtherInput = false) {
        Session.Layout = Enum.Parse<WorkspaceLayout>(layout);
        home.Show(state, Session.Layout, hasOtherInput);
        Settle();
    }

    // The size of the inside of the window. The header takes its part of it.
    public void Resize(double width, double height) {
        (_root.Width, _root.Height) = (width, height - Header);
        _root.Measure(new Size(width, height - Header));
        _root.Arrange(new Rect(0, 0, width, height - Header));
        Settle();
    }

    public void Paint(Theme theme, bool isHighContrast) {
        _system.Turn(isHighContrast);
        _frame.Resources.MergedDictionaries[^1] = Palette.Brushes(new Look(theme, Look.First.Accent), _system.Read());
    }

    public void Settle() {
        for (int i = 0; i < 3; i++) {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            _root.UpdateLayout();
        }
    }

    // What the person does

    public void Act(string button, string way) {
        Button target = Get<Button>(button);
        if (way == "Click") Click(target);
        else Hit(target, Enum.Parse<Key>(way));
    }

    public void Click(Button button) {
        Rect at = Place(button);
        DependencyObject? hit = _root.InputHitTest(new Point(at.Left + at.Width / 2, at.Top + at.Height / 2)) as DependencyObject;
        while (hit is not null && hit != button) hit = hit is Visual ? VisualTreeHelper.GetParent(hit) : LogicalTreeHelper.GetParent(hit);
        Assert.True(hit == button && button.IsEnabled, $"A click does not reach {button.Name}.");
        ((IInvokeProvider)Peer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        Settle();
    }

    public void Type(TextBox box, string text) {
        box.CaretIndex = box.Text.Length;
        TextComposition composition = new(InputManager.Current, box, text);
        box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = UIElement.TextInputEvent });
        Settle();
    }

    // One key as routed events, or the repeat of a key that is still down.
    public void Hit(UIElement target, Key key, bool isHeld = false) {
        for (int i = 0; Keyboard.Modifiers != ModifierKeys.None; i++) {
            Assert.True(i < 500, "A Ctrl, Alt, Shift or Windows key is held all the time.");
            Thread.Sleep(20);
        }
        if (!Raise(Keyboard.PreviewKeyDownEvent)) Raise(Keyboard.KeyDownEvent);
        if (!isHeld) {
            Raise(Keyboard.PreviewKeyUpEvent);
            Raise(Keyboard.KeyUpEvent);
        }
        // Without a window a button never had the mouse, so the host lets go of it.
        if (target is ButtonBase { IsPressed: true }) {
            target.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, target, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        }
        Settle();

        bool Raise(RoutedEvent what) {
            KeyEventArgs press = new(Keyboard.PrimaryDevice, _source, 0, key) { RoutedEvent = what };
            if (isHeld) typeof(KeyEventArgs).GetMethod("SetRepeat", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(press, new object[] { true });
            target.RaiseEvent(press);
            return press.Handled;
        }
    }

    // WPF takes these states from the real pointer and keyboard. A hidden test can only set them itself.
    public void Pretend(UIElement element, string state, bool isOn) {
        FieldInfo key = typeof(UIElement).GetField(state + "PropertyKey", BindingFlags.Static | BindingFlags.NonPublic) ?? throw new MissingFieldException(state);
        element.SetValue((DependencyPropertyKey)key.GetValue(null)!, isOn);
        Settle();
    }

    public string Focus => (FocusManager.GetFocusedElement(_root) as FrameworkElement)?.Name ?? "";

    public void FocusOn(FrameworkElement element) {
        FocusManager.SetFocusedElement(_root, element);
        Settle();
    }

    // The names that the Tab key reaches until it is back at the start.
    public string Route(FrameworkElement start, bool isBack) {
        List<string> stops = new();
        FrameworkElement at = start;
        while (stops.Count < 20) {
            FocusManager.SetFocusedElement(_root, null);
            at.MoveFocus(new TraversalRequest(isBack ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            if (FocusManager.GetFocusedElement(_root) is not FrameworkElement next || next == start) break;
            stops.Add(next.Name);
            at = next;
        }
        return string.Join(" ", stops);
    }

    // What the person sees

    public T Get<T>(string name) where T : FrameworkElement {
        T? found = Desk.All<T>(_root).FirstOrDefault(element => element.Name == name && Desk.Shown(element));
        Assert.True(found is not null, $"The person sees no {name}.");
        return found!;
    }

    public bool Sees(string name) => Desk.All<FrameworkElement>(_root).Any(element => element.Name == name && Desk.Shown(element));

    public string Read(string name) => Desk.All<TextBlock>(_root).FirstOrDefault(text => text.Name == name && Desk.Shown(text))?.Text ?? "(hidden)";

    public List<TextBlock> Texts() => Desk.All<TextBlock>(_root).Where(text => Desk.Shown(text) && text.Text.Length > 0).ToList();

    public List<Button> Buttons() => Desk.All<Button>(_root).Where(Desk.Shown).OrderBy(button => Place(button).Top).ThenBy(button => Place(button).Left).ToList();

    public string Labels() => string.Join(", ", Buttons().Select(NameOf));

    // Each fact in one line, as "name: value".
    public string Facts() {
        FrameworkElement? facts = Desk.All<FrameworkElement>(_root).FirstOrDefault(element => element.Name == "Facts" && Desk.Shown(element));
        return facts is null ? "" : string.Join("\n", Desk.All<TextBlock>(facts).Where(Desk.Shown).Select(text => text.Text).Chunk(2).Select(pair => string.Join(": ", pair)));
    }

    public string NameOf(UIElement element) => Peer(element).GetName();

    public string HelpOf(UIElement element) => Peer(element).GetHelpText();

    public Rect Place(FrameworkElement element) => element.TransformToAncestor(_root).TransformBounds(new Rect(element.RenderSize));

    public double PageHeight => _page.ViewportHeight;

    public string Color(string brush) => Desk.Hex((Brush)_frame.FindResource(brush));

    public bool HasRing(Control control) =>
        Desk.All<Border>(control).Any(border => border.IsVisible && border.BorderThickness.Left >= 2 && Desk.Hex(border.BorderBrush) == Color("FocusBrush"));

    // Every shown text that leaves the page or misses a part, and every two parts that lie over each other.
    public List<string> Misplaced() {
        List<string> wrong = new();
        foreach (TextBlock text in Texts()) {
            Rect at = Place(text);
            TextBlock whole = new() {
                Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, TextWrapping = text.TextWrapping, UseLayoutRounding = true
            };
            whole.Measure(new Size(text.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : text.ActualWidth, double.PositiveInfinity));
            bool isCut = whole.DesiredSize.Height > text.ActualHeight + 1 || whole.DesiredSize.Width > text.ActualWidth + 1;
            if (isCut || LayoutInformation.GetLayoutClip(text) is not null || text.TextTrimming != TextTrimming.None) wrong.Add($"{Short(text.Text)} is cut");
            if (at.Left < 0 || at.Right > _page.ViewportWidth + 1) wrong.Add($"{Short(text.Text)} leaves the page");
        }
        List<FrameworkElement> parts = new(Buttons());
        parts.AddRange(Desk.All<TextBox>(_root).Where(Desk.Shown));
        parts.AddRange(Desk.All<Viewbox>(_root).Where(box => box.Name == "Art" && Desk.Shown(box)));
        parts.AddRange(Texts().Where(text => !parts.Any(part => part.IsAncestorOf(text))).ToList());
        for (int i = 0; i < parts.Count; i++) {
            for (int j = i + 1; j < parts.Count; j++) {
                Rect both = Rect.Intersect(Place(parts[i]), Place(parts[j]));
                if (!both.IsEmpty && both.Width > 1 && both.Height > 1) wrong.Add($"{Called(parts[i])} lies over {Called(parts[j])}");
            }
        }
        return wrong;

        static string Short(string text) => text.Length > 40 ? text[..40] : text;
        static string Called(FrameworkElement part) => part is TextBlock text ? Short(text.Text) : part.Name;
    }

    // Every text below 4.5 to 1 and every edge of a control below 3 to 1.
    public List<string> Pale() {
        List<string> pale = new();
        foreach (TextBlock text in Texts()) {
            double ratio = Ratio.Of(Solid(text.Foreground), Under(text));
            if (ratio < 4.5) pale.Add(FormattableString.Invariant($"{text.Text}: {ratio:F2}"));
        }
        foreach (Control control in Desk.All<Control>(_root).Where(control => Desk.Shown(control) && control is Button or TextBox)) {
            (double label, double rim) = Desk.Contrast(control);
            if (label < 4.5 || rim < 3) pale.Add(FormattableString.Invariant($"{control.Name}: label {label:F2}, edge {rim:F2}"));
        }
        return pale;
    }

    private static Color Solid(Brush? brush) => brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static Color Under(DependencyObject from) {
        for (DependencyObject? at = VisualTreeHelper.GetParent(from); at is not null; at = VisualTreeHelper.GetParent(at)) {
            Brush? back = at is Border border ? border.Background : at is Panel panel ? panel.Background : null;
            if (Desk.Hex(back) != "none") return Solid(back);
        }
        return Colors.White;
    }

    private static AutomationPeer Peer(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element);

    private sealed class BindingErrors : TraceListener {
        public List<string> Lines { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
