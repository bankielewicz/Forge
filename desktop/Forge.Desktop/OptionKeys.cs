using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Forge.Desktop;

// The arrow keys choose within a group of options, as in the dialogs of Windows.
internal static class OptionKeys {
    public static void Attach(Panel group, Action<RadioButton> goTo) => group.KeyDown += (_, e) => {
        int step = e.Key switch { Key.Right or Key.Down => 1, Key.Left or Key.Up => -1, _ => 0 };
        RadioButton[] options = group.Children.OfType<RadioButton>().ToArray();
        int at = Array.IndexOf(options, e.OriginalSource);
        if (step == 0 || at < 0) return;
        RadioButton next = options[(at + step + options.Length) % options.Length];
        next.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        goTo(next);
        e.Handled = true;
    };
}
