using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace Forge.Desktop.Tests;

// The sheet view above one button, with the real styles and brushes, on a hidden thread.
internal sealed class WordsHost {
    private static readonly BindingTrace Bindings = new();
    private readonly HiddenSource _source = new();
    private readonly Border _host = new();

    static WordsHost() {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(Bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    private WordsHost(double width, double height) {
        Button cancel = new() { Content = "Cancel" };
        Grid page = new();
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(cancel, 1);
        page.Children.Add(View);
        page.Children.Add(cancel);
        _host.Resources.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri("/Forge.Desktop;component/Looks.xaml", UriKind.Relative)));
        _host.Resources.MergedDictionaries.Add(new ResourceDictionary());
        _host.SetResourceReference(Border.BackgroundProperty, "CanvasBrush");
        _host.SetResourceReference(TextElement.ForegroundProperty, "InkBrush");
        _host.Child = page;
        FocusManager.SetIsFocusScope(_host, true);
        KeyboardNavigation.SetTabNavigation(_host, KeyboardNavigationMode.Cycle);
        _source.RootVisual = _host;
        Resize(width, height);
        Paint(Theme.Foundry, false);
    }

    public ProjectSheetView View { get; } = new();

    public object? Focused => FocusManager.GetFocusedElement(_host);

    public static void Use(Action<WordsHost> test, double width = 984, double height = 601) {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() => {
            try {
                Bindings.Lines.Clear();
                var host = new WordsHost(width, height);
                test(host);
                host._source.Close();
                Assert.Empty(Bindings.Lines);
            } catch (Exception error) {
                failure = ExceptionDispatchInfo.Capture(error);
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }) { IsBackground = true, Name = "Hidden sheet" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The hidden sheet did not finish in 60 seconds.");
        failure?.Throw();
    }

    public void Show(ProjectSheet sheet) {
        View.Show(sheet);
        Settle();
    }

    public void ScrollPage(bool down) {
        View.ScrollPage(down);
        Settle();
    }

    public void Resize(double width, double height) {
        (_host.Width, _host.Height) = (width, height);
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

    public void Paint(Theme theme, bool isHighContrast) {
        StandInLook system = new();
        system.Turn(isHighContrast);
        _host.Resources.MergedDictionaries[^1] = Palette.Brushes(new Look(theme, Look.First.Accent), system.Read());
        Settle();
    }

    public string Brush(string name) => Desk.Hex((Brush)_host.FindResource(name));

    // The values that show, in the order of the page.
    public TextBox[] Values() => Desk.All<TextBox>(View).Where(Desk.Shown).ToArray();

    public string Labels() => string.Join(", ", Values().Select(NameOf));

    public TextBox Value(string label) {
        TextBox? box = Values().FirstOrDefault(value => NameOf(value) == label);
        Assert.True(box is not null, $"No value with the name {label} shows. The values are: {Labels()}");
        return box;
    }

    public TextBlock[] Texts() => Desk.All<TextBlock>(View).Where(text => Desk.Shown(text) && text.Text.Trim().Length > 0).ToArray();

    public ScrollViewer Page() {
        ScrollViewer? page = Desk.All<ScrollViewer>(View).FirstOrDefault();
        Assert.True(page is not null, "The sheet has no scroll area.");
        return page;
    }

    public Rect Place(FrameworkElement element) => element.TransformToAncestor(Page()).TransformBounds(new Rect(element.RenderSize));

    // A turn of the wheel over the middle of what shows of a value. It starts where a pointer would hit.
    public void Wheel(TextBox over, int delta) {
        Rect seen = Rect.Intersect(InHost(over), InHost(Page()));
        Assert.False(seen.IsEmpty, "The pointer cannot reach the value.");
        IInputElement? hit = _host.InputHitTest(new Point(seen.Left + seen.Width / 2, seen.Top + seen.Height / 2));
        Assert.True(hit is Visual at && (at == over || over.IsAncestorOf(at)), "Something lies over the value.");
        hit.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, delta) { RoutedEvent = UIElement.MouseWheelEvent });
        Settle();
    }

    // The way of the Tab key from one value around to it again. A button has its own text as its name.
    public string Route(TextBox start) {
        var stops = new List<string>();
        FrameworkElement at = start;
        while (stops.Count < 20) {
            FocusManager.SetFocusedElement(_host, null);
            at.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            if (FocusManager.GetFocusedElement(_host) is not FrameworkElement next || next == start) break;
            stops.Add(NameOf(next));
            at = next;
        }
        return string.Join(", ", stops);
    }

    // Without a window no control gets the real keyboard focus. A hidden test can only set the state itself.
    public void PretendFocus(TextBox box) {
        FieldInfo key = typeof(UIElement).GetField("IsKeyboardFocusedPropertyKey", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingFieldException("IsKeyboardFocused");
        box.SetValue((DependencyPropertyKey)key.GetValue(null)!, true);
        Settle();
    }

    private static string NameOf(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element).GetName();

    private Rect InHost(FrameworkElement element) => element.TransformToAncestor(_host).TransformBounds(new Rect(element.RenderSize));

    private sealed class BindingTrace : TraceListener {
        public List<string> Lines { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message) => Lines.Add(message ?? "");
    }
}
