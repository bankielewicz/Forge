using System.Windows;
using System.Windows.Media;

namespace Forge.Desktop.Tests;

// A place for live controls without a window handle. WPF counts the content as visible and measures it,
// but nothing can reach the screen, and no element can take the real keyboard focus.
internal sealed class HiddenSource : PresentationSource {
    private Visual? _root;

    public HiddenSource() {
        AddSource();
    }

    public override Visual RootVisual {
        get => _root!;
        set {
            Visual? old = _root;
            _root = value;
            RootChanged(old, value);
        }
    }

    public override bool IsDisposed => false;

    public void Close() {
        RootVisual = null!;
        RemoveSource();
    }

    protected override CompositionTarget GetCompositionTargetCore() => null!;
}
