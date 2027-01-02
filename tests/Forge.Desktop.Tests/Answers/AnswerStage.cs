using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace Forge.Desktop.Tests;

// Answers on a page with the real styles, colors and layout, on a hidden thread without a window.
internal sealed class AnswerStage {
    private static readonly BindingLines Bindings = new();
    private readonly HiddenSource _source = new();
    private readonly StandInLook _pc = new();
    private readonly StackPanel _board = new();
    private readonly List<AnswerView> _views = new();
    private readonly Border _host = new();

    static AnswerStage() {
        // Desk turns on the messages of WPF about bindings. A second time could take its listener away.
        RuntimeHelpers.RunClassConstructor(typeof(Desk).TypeHandle);
        PresentationTraceSources.DataBindingSource.Listeners.Add(Bindings);
    }

    private AnswerStage(double width, double height) {
        _host.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Forge.Desktop;component/Looks.xaml", UriKind.Relative)));
        _host.Resources.MergedDictionaries.Add(new ResourceDictionary());
        _host.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        TextElement.SetFontFamily(_host, new FontFamily("Segoe UI"));
        FocusManager.SetIsFocusScope(_host, true);
        KeyboardNavigation.SetTabNavigation(_host, KeyboardNavigationMode.Cycle);
        Page = new ScrollViewer { Content = _board, Style = (Style)_host.FindResource("Page") };
        _host.Child = Page;
        _board.Children.Add(Before);
        _board.Children.Add(After);
        _source.RootVisual = _host;
        Use(Look.First);
        Resize(width, height);
    }

    public ScrollViewer Page { get; }
    public Button Before { get; } = new() { Name = "BeforeButton", Content = "Before" };
    public Button After { get; } = new() { Name = "AfterButton", Content = "After" };

    // Every browser that a view got, the newest last.
    public List<PretendBrowser> Browsers { get; } = new();
    public int Asked { get; private set; }
    public bool HasBrowser { get; set; } = true;
    public Exception? OpenFault { get; set; }
    public Action<PretendBrowser> Prepare { get; set; } = _ => { };

    public static void Use(Action<AnswerStage> test, double width = Desk.Wide, double height = Desk.Tall) {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => {
            try {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Bindings.Lines.Clear();
                var stage = new AnswerStage(width, height);
                test(stage);
                stage.Close();
                Assert.All(stage.Browsers, browser => Assert.Equal(1, browser.Disposals));
                Assert.Empty(Bindings.Lines);
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden answers" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The hidden answers did not finish in 60 seconds.");
        failure?.Throw();
    }

    private void Close() {
        foreach (AnswerView view in _views) view.Dispose();
        Settle();
        _source.Close();
    }

    // The page

    public AnswerView Add(bool isPainted = true) {
        AnswerView view = new(Open);
        Attach(view);
        if (isPainted) view.Paint(false);
        Settle();
        return view;
    }

    public void Attach(AnswerView view) {
        if (!_views.Contains(view)) _views.Add(view);
        _board.Children.Insert(_board.Children.IndexOf(After), view);
        Settle();
    }

    public void Detach(AnswerView view) {
        _board.Children.Remove(view);
        Settle();
    }

    public void Use(Look look, bool isHighContrast = false) {
        _pc.Turn(isHighContrast);
        _host.Resources.MergedDictionaries[^1] = Palette.Brushes(look, _pc.Read());
        foreach (AnswerView view in _views) view.Paint(isHighContrast);
        Settle();
    }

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

    // The way of an answer

    // The text is there at once, and a new browser starts behind it.
    public PretendBrowser Start(AnswerView view, string text, string name = "Concise answer") {
        int before = Browsers.Count;
        view.Show(text, name);
        Settle();
        Assert.Equal(("text", text), (Shown(view), view.AnswerText.Text));
        Assert.Equal(before + 1, Browsers.Count);
        return Browsers[^1];
    }

    public void Finish(PretendBrowser browser) {
        browser.Ready();
        Settle();
        browser.Load();
        Settle();
    }

    public PretendBrowser Format(AnswerView view, string text, string name = "Concise answer") {
        PretendBrowser browser = Start(view, text, name);
        Finish(browser);
        Assert.Equal("browser, Show plain text", State(view));
        return browser;
    }

    // What the person sees

    public static string Shown(AnswerView view) => (view.AnswerText.IsVisible, view.BrowserHost.IsVisible) switch {
        (true, true) => "both",
        (true, false) => "text",
        (false, true) => "browser",
        _ => "none"
    };

    public static string State(AnswerView view) => $"{Shown(view)}, {(view.PlainTextButton.IsVisible ? view.PlainTextButton.Content : "no button")}";

    // The last letter lies inside the text box, and the text box lies inside the page.
    public bool HoldsAll(AnswerView view) {
        TextBox box = view.AnswerText;
        Rect last = box.GetRectFromCharacterIndex(box.Text.Length);
        Rect at = box.TransformToAncestor(_host).TransformBounds(new Rect(box.RenderSize));
        return !last.IsEmpty && last.Bottom <= box.ActualHeight + 1 && at.Left >= 0 && at.Right <= _host.ActualWidth + 1;
    }

    public string Hex(string role) => Desk.Hex((Brush)_host.FindResource(role + "Brush"));

    public static string NameOf(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element).GetName();

    // What the person does

    public string Focus => (FocusManager.GetFocusedElement(_host) as FrameworkElement)?.Name ?? "";

    public void FocusOn(FrameworkElement element) {
        FocusManager.SetFocusedElement(_host, element);
        Settle();
    }

    public void Press(Button button) {
        Assert.True(button.IsVisible, "The button is not there.");
        FocusOn(button);
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
        Settle();
    }

    public void TurnWheel(UIElement target) {
        if (!Turn(Mouse.PreviewMouseWheelEvent)) Turn(Mouse.MouseWheelEvent);
        Settle();

        bool Turn(RoutedEvent what) {
            var turn = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = what };
            target.RaiseEvent(turn);
            return turn.Handled;
        }
    }

    // Only a shown window gets the real keyboard focus. A hidden test sets the state itself.
    public void PretendKeyboard(UIElement element, bool on) {
        FieldInfo key = typeof(UIElement).GetField("IsKeyboardFocusedPropertyKey", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException("IsKeyboardFocusedPropertyKey");
        element.SetValue((DependencyPropertyKey)key.GetValue(null)!, on);
        Settle();
    }

    public string Route(bool back) {
        var stops = new List<string>();
        FrameworkElement at = Before;
        while (stops.Count < 10) {
            FocusManager.SetFocusedElement(_host, null);
            at.MoveFocus(new TraversalRequest(back ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            if (FocusManager.GetFocusedElement(_host) is not FrameworkElement next || next == Before) break;
            stops.Add(next.Name);
            at = next;
        }
        return string.Join(" ", stops);
    }

    private IAnswerBrowser? Open(Visual place) {
        Asked++;
        if (OpenFault is { } fault) throw fault;
        if (!HasBrowser) return null;
        PretendBrowser browser = new();
        Prepare(browser);
        Browsers.Add(browser);
        return browser;
    }

    private sealed class BindingLines : TraceListener {
        public List<string> Lines { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
