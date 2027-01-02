using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace Forge.Desktop;

// The contrast setting of Windows and the colors that belong to it.
internal sealed record SystemLook(bool IsHighContrast, Color Window, Color WindowText, Color Highlight, Color HighlightText, Color HotTrack);

internal interface ISystemLook {
    event Action? Changed;

    SystemLook Read();
}

// Reads the real setting. It changes nothing in Windows.
internal sealed class WindowsLook : ISystemLook {
    private Action? _changed;

    public event Action? Changed {
        add {
            if (_changed == null) SystemParameters.StaticPropertyChanged += OnChanged;
            _changed += value;
        }
        remove {
            _changed -= value;
            if (_changed == null) SystemParameters.StaticPropertyChanged -= OnChanged;
        }
    }

    public SystemLook Read() => new(SystemParameters.HighContrast, SystemColors.WindowColor, SystemColors.WindowTextColor,
        SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.HotTrackColor);

    internal void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) _changed?.Invoke();
    }
}
