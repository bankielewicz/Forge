using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Forge.Desktop;

// A text at its full height. It has nothing to scroll in itself, so the wheel always moves the page.
public sealed class WholeTextBox : TextBox {
    // WPF makes a blank of each pasted tab when the field takes no tabs. So the field takes them for the paste only,
    // and the Tab key still goes to the next part.
    public WholeTextBox() => DataObject.AddPastingHandler(this, (_, _) => AcceptsTab = true);

    protected override void OnTextChanged(TextChangedEventArgs e) {
        AcceptsTab = false;
        base.OnTextChanged(e);
    }

    // A paste that changed nothing must not leave the Tab key to the text.
    protected override void OnPreviewKeyDown(KeyEventArgs e) {
        AcceptsTab = false;
        base.OnPreviewKeyDown(e);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e) { }
}
