using System;
using System.Windows.Input;

namespace Forge.Desktop;

// A command that is always ready. Forge says what is wrong instead of a button that does nothing.
internal sealed class ActionCommand(Action<object?> run) : ICommand {
    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => run(parameter);
}
