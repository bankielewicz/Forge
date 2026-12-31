using System;
using System.Threading.Tasks;
using System.Windows;

namespace Forge.Desktop;

// The one door to a browser that draws an answer. It gets a finished page and gives back only how far it came.
// The element is in the window before the start, because a browser needs a window to draw in.
internal interface IAnswerBrowser : IDisposable {
    // The browser is about to open a page. Only an answer of true lets it.
    event Func<ulong, bool>? Starting;

    // A page is there, or it did not come.
    event Action<ulong, bool>? Completed;

    // The browser stopped working.
    event Action? Failed;

    FrameworkElement Element { get; }

    // The title of the page that is there now, or nothing when the browser cannot say it.
    string? Title => null;

    Task StartAsync();

    void Navigate(string document);
}
