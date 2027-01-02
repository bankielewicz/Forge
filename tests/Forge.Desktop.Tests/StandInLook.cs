using System;
using System.Windows.Media;

namespace Forge.Desktop.Tests;

// Stands for the contrast setting of Windows. The real setting is never changed.
internal sealed class StandInLook : ISystemLook {
    private bool _isHighContrast;
    private Action? _changed;

    public event Action? Changed {
        add => _changed += value;
        remove => _changed -= value;
    }

    public int Listeners => _changed?.GetInvocationList().Length ?? 0;

    public SystemLook Read() => new(
        _isHighContrast, Colors.Black, Colors.White, Color.FromRgb(0x1A, 0xEB, 0xFF), Colors.Black, Colors.Yellow);

    public void Turn(bool on) {
        _isHighContrast = on;
        _changed?.Invoke();
    }
}
