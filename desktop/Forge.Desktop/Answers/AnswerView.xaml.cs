using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Forge.Desktop;

// Shows the words of one answer, as native text or in a browser that can do nothing else.
// The text is always there first. The browser takes its place only with a finished page of the same answer.
public sealed partial class AnswerView : UserControl, IDisposable {
    // A browser draws on one surface of a limited size. A longer answer stays native text. The second limit counts letters,
    // because WPF measures a very long text in parts and does not know its height at once.
    private const double Tallest = 3000;
    private const int Longest = 32 * 1024;

    private readonly Func<Visual, IAnswerBrowser?> _open;
    private IAnswerBrowser? _browser;
    private string? _text, _document;
    private string _name = "";
    private ulong? _page;
    private bool _hasColors, _isHighContrast, _isPlain, _isOff, _isDisposed;

    // The way of the browser: it runs, a page is on its way, and it shows a page. It worked once for any answer.
    private bool _isReady, _isLoading, _isDrawn, _hasWorked;

    // The person used the text when the browser could take its place. It stays until the person chooses.
    private bool _isTextInUse;
    private bool _isStartAsked;

    public AnswerView() : this(WebAnswerBrowser.Open) { }

    internal AnswerView(Func<Visual, IAnswerBrowser?> open) {
        _open = open;
        InitializeComponent();
        PlainTextButton.Click += (_, _) => IsPlain = ShowsBrowser;
        AnswerText.SizeChanged += (_, _) => {
            // More width can make room for the browser again. It does not take away a text that the person uses.
            if (_isDrawn && BrowserHost.Visibility != Visibility.Visible && UsesText) _isTextInUse = true;
            PlaceParts();
            AskForStart();
        };
        Loaded += (_, _) => AskForStart();
        Unloaded += (_, _) => ReleaseBrowser();
        PlaceParts();
    }

    // The person wants the native text.
    internal bool IsPlain {
        get => _isPlain;
        set {
            _isPlain = value;
            _isTextInUse = false;
            PlaceParts();
            AskForStart();
        }
    }

    // Where the focus goes when the window leads to the answer.
    internal FrameworkElement Entry => PlainTextButton.Visibility == Visibility.Visible ? PlainTextButton : AnswerText;

    private bool Fits => _text?.Length <= Longest && AnswerText.ActualHeight <= Tallest;

    private bool ShowsBrowser => _isDrawn && !_isPlain && !_isTextInUse && Fits;

    private bool UsesText => Focused == AnswerText || AnswerText.SelectionLength > 0;

    private IInputElement? Focused => FocusManager.GetFocusedElement(FocusManager.GetFocusScope(this));

    // A new answer gets a new browser, so a late page of the old one can never stand under it.
    internal void Show(string text, string name) {
        if (_isDisposed || (text == _text && name == _name)) return;
        ReleaseBrowser();
        Take(text, name);
        AskForStart();
    }

    internal void Clear() {
        Take(null, "");
        ReleaseBrowser();
    }

    // Takes the colors that the window has now.
    internal void Paint(bool isHighContrast) {
        _hasColors = true;
        _isHighContrast = isHighContrast;
        if (isHighContrast) ReleaseBrowser();
        Draw();
        PlaceParts();
        AskForStart();
    }

    public void Dispose() {
        _isDisposed = true;
        Clear();
    }

    // The page under the pointer moves. The answer itself has nothing to scroll.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e) {
        base.OnPreviewMouseWheel(e);
        if (e.Handled) return;
        e.Handled = true;
        RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    private void Take(string? text, string name) {
        _text = text;
        _name = name;
        _isTextInUse = false;
        AnswerText.Text = text ?? "";
        AutomationProperties.SetName(AnswerText, name);
        PlaceParts();
    }

    // The start waits for the layout, because the height of the answer decides about it.
    private void AskForStart() {
        if (_isStartAsked) return;
        _isStartAsked = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => {
            _isStartAsked = false;
            Start();
        });
    }

    private void Start() {
        if (_text == null || _browser != null || !_hasColors || _isHighContrast || _isPlain || _isOff || !IsLoaded) return;
        UpdateLayout();
        if (!Fits) return;
        try {
            _browser = _open(this);
        } catch (Exception) {
            TurnOff();
        }
        if (_browser is not { } browser) return;
        // A call of a browser that is gone finds another one here, or none.
        browser.Starting += page => browser == _browser && Allows(page);
        browser.Completed += (page, isThere) => {
            if (browser == _browser && _isLoading && page == _page) OnPage(isThere && IsOwnPage(browser));
        };
        browser.Failed += () => {
            if (browser == _browser) TurnOff();
        };
        AutomationProperties.SetName(browser.Element, _name);
        BrowserHost.Child = browser.Element;
        PlaceParts();
        _ = RunAsync(browser);
    }

    // Whatever is wrong with the browser of a computer, the text is still there. So every error ends the same way.
    private async Task RunAsync(IAnswerBrowser browser) {
        try {
            await browser.StartAsync();
            if (browser != _browser) return;
            _isReady = true;
            Draw();
        } catch (Exception) {
            if (browser == _browser) TurnOff();
        }
    }

    // One page at a time. New colors during a load wait for its end, and the same page is not drawn twice.
    private void Draw() {
        if (_browser is not { } browser || _text == null || !_isReady || _isLoading || !IsLoaded) return;
        string document = AnswerDocument.Write(_text, new AnswerColors(ColorOf("InkBrush"), ColorOf("PanelBrush"), ColorOf("FocusBrush")));
        if (document == _document) return;
        _document = document;
        _page = null;
        _isLoading = true;
        try {
            browser.Navigate(document);
        } catch (Exception) {
            TurnOff();
        }
    }

    private Color ColorOf(string brush) => ((SolidColorBrush)FindResource(brush)).Color;

    // Only the first page after a call of Draw is the own one.
    private bool Allows(ulong page) {
        if (!_isLoading || _page != null) return false;
        _page = page;
        return true;
    }

    // A browser can also report its empty start page as finished. A browser that cannot answer has no page of ours.
    private static bool IsOwnPage(IAnswerBrowser browser) {
        try {
            return browser.Title == AnswerDocument.Title;
        } catch (Exception) {
            return false;
        }
    }

    private void OnPage(bool isThere) {
        _isLoading = false;
        if (!isThere) {
            TurnOff();
            return;
        }
        if (!_isDrawn) _isTextInUse = UsesText;
        _isDrawn = _hasWorked = true;
        Draw();
        PlaceParts();
    }

    // After an error this view tries no more.
    private void TurnOff() {
        _isOff = true;
        ReleaseBrowser();
        PlaceParts();
    }

    private void ReleaseBrowser() {
        if (_browser is not { } browser) return;
        bool hadFocus = Focused == browser.Element;
        _browser = null;
        _document = null;
        _page = null;
        _isReady = _isLoading = _isDrawn = false;
        PlaceParts();
        if (hadFocus) GoToText();
        BrowserHost.Child = null;
        browser.Dispose();
    }

    // Exactly one of the two shows the answer. The browser gets more room than the text, because its lines can break at other words.
    private void PlaceParts() {
        bool browser = ShowsBrowser, offers = _hasWorked && !_isOff && !_isHighContrast && Fits;
        bool leaves = _browser != null && !browser && Focused == _browser.Element || !offers && Focused == PlainTextButton;
        AnswerText.Visibility = _text == null ? Visibility.Collapsed : browser ? Visibility.Hidden : Visibility.Visible;
        BrowserHost.Visibility = browser ? Visibility.Visible : _browser != null ? Visibility.Hidden : Visibility.Collapsed;
        BrowserHost.MinHeight = browser ? AnswerText.ActualHeight * 1.1 + 24 : 0;
        PlainTextButton.Visibility = offers ? Visibility.Visible : Visibility.Collapsed;
        PlainTextButton.Content = browser ? "Show plain text" : "Show formatted view";
        if (leaves) GoToText();
    }

    private void GoToText() {
        if (!AnswerText.IsVisible) return;
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(this), AnswerText);
        AnswerText.Focus();
    }
}
