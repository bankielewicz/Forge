using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

// Stands for the browser. The test says when it starts, loads or breaks.
internal sealed class PretendBrowser : IAnswerBrowser {
    private readonly TaskCompletionSource _start = new();
    private Func<ulong, bool>? _starting;
    private Action<ulong, bool>? _completed;
    private Action? _failed;
    private ulong _page;

    public PretendBrowser() {
        Element = new Border { Name = "Browser", Focusable = true, Background = Brushes.Transparent };
        Element.MouseWheel += (_, _) => Wheels++;
    }

    // A real browser can have a call on its way when the view lets go of it. So this one forgets no listener.
    public event Func<ulong, bool>? Starting { add => _starting += value; remove { } }
    public event Action<ulong, bool>? Completed { add => _completed += value; remove { } }
    public event Action? Failed { add => _failed += value; remove { } }

    public FrameworkElement Element { get; }

    // What the browser says about the page that is there. An empty start page has no title.
    public string? Title { get; set; } = "Answer";
    public List<string> Pages { get; } = new();
    public Exception? StartFault { get; set; }
    public Exception? PageFault { get; set; }
    public bool WasInTheWindow { get; private set; }
    public int Wheels { get; private set; }
    public int Disposals { get; private set; }

    public Task StartAsync() {
        WasInTheWindow = PresentationSource.FromVisual(Element) != null;
        return StartFault is { } fault ? throw fault : _start.Task;
    }

    public void Navigate(string document) {
        ObjectDisposedException.ThrowIf(Disposals > 0, this);
        if (PageFault is { } fault) throw fault;
        Pages.Add(document);
    }

    public void Dispose() => Disposals++;

    // What the browser does

    public void Ready() => _start.TrySetResult();

    public void Refuse() => _start.TrySetException(new InvalidOperationException("There is no browser on this computer."));

    // Without a listener a browser opens every page.
    public bool Begin(ulong page) => _starting?.Invoke(page) ?? true;

    public void End(ulong page, bool isThere) => _completed?.Invoke(page, isThere);

    public void Load(bool isThere = true) {
        ulong page = ++_page;
        Assert.True(Begin(page), "The view stops its own page.");
        End(page, isThere);
    }

    public void Crash() => _failed?.Invoke();
}
