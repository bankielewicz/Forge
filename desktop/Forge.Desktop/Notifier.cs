using System.ComponentModel;

namespace Forge.Desktop;

// Tells the window that something it shows may be new. The state is small, so one signal covers all of it.
internal abstract class Notifier : INotifyPropertyChanged {
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Tell() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
