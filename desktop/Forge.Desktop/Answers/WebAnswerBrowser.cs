using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Forge.Desktop;

// The browser of Windows, closed to everything except the page that it gets. It decides nothing and only passes on what happens.
internal sealed class WebAnswerBrowser : IAnswerBrowser {
    private readonly WebView2CompositionControl _control = new() {
        AllowExternalDrop = false,
        CreationProperties = new CoreWebView2CreationProperties {
            UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Forge Desktop", "AnswerView"),
            IsInPrivateModeEnabled = true
        }
    };
    private bool _isStarting, _isDisposed;

    public event Func<ulong, bool>? Starting;
    public event Action<ulong, bool>? Completed;
    public event Action? Failed;

    public FrameworkElement Element => _control;

    public string? Title => _control.CoreWebView2?.DocumentTitle;

    // Gives none for a place without a real window, because the control can draw only in one.
    public static IAnswerBrowser? Open(Visual place) =>
        PresentationSource.FromVisual(place) is HwndSource source && source.Handle != IntPtr.Zero ? new WebAnswerBrowser() : null;

    // The control loses track of a browser that arrives after its end. So an end during the start waits for the start.
    public async Task StartAsync() {
        _isStarting = true;
        try {
            await _control.EnsureCoreWebView2Async();
            if (!_isDisposed) Restrict(_control.CoreWebView2);
        } finally {
            _isStarting = false;
            if (_isDisposed) _control.Dispose();
        }
    }

    public void Navigate(string document) => _control.NavigateToString(document);

    public void Dispose() {
        if (_isDisposed) return;
        _isDisposed = true;
        if (!_isStarting) _control.Dispose();
    }

    private void Restrict(CoreWebView2 web) {
        CoreWebView2Settings settings = web.Settings;
        settings.IsScriptEnabled = false;
        settings.IsWebMessageEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsSwipeNavigationEnabled = false;

        web.NavigationStarting += (_, e) => e.Cancel = Starting?.Invoke(e.NavigationId) != true;
        web.FrameNavigationStarting += (_, e) => e.Cancel = true;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.DownloadStarting += (_, e) => e.Cancel = true;
        web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        web.NavigationCompleted += (_, e) => {
            (ulong page, bool isThere) = (e.NavigationId, e.IsSuccess);
            Later(() => Completed?.Invoke(page, isThere));
        };
        // The browser starts its other processes again by itself.
        web.ProcessFailed += (_, e) => {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) Later(() => Failed?.Invoke());
        };
    }

    // The view can end the browser when it hears of this, and a browser must not end inside its own call.
    private void Later(Action tell) => _control.Dispatcher.BeginInvoke(tell);
}
