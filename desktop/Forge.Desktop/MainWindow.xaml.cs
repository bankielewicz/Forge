using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;

namespace Forge.Desktop;

public partial class MainWindow : Window {
    internal MainWindow(WorkspaceSession session, ISystemLook system) {
        InitializeComponent();
        FitTo(SystemParameters.WorkArea);
        View = new WorkspaceView(session, system);
        Content = View;
        View.Leaving += Close;
        // The window itself shows for a moment while it grows.
        SetBinding(BackgroundProperty, new Binding(nameof(Background)) { Source = View });
    }

    internal WorkspaceView View { get; }

    // As large as wanted, but no larger than the free part of the main screen and no smaller than the window works.
    // The place comes from the same screen, because Windows itself would center on the screen with the pointer.
    // On an even smaller screen the window starts at the corner. In the middle, its caption would lie above the screen.
    internal void FitTo(Rect room) {
        Width = Math.Max(MinWidth, Math.Min(Width, room.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, room.Height));
        bool fits = Width <= room.Width && Height <= room.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = room.Left + (fits ? (room.Width - Width) / 2 : 0);
        Top = room.Top + (fits ? (room.Height - Height) / 2 : 0);
    }

    // The view knows what a close would lose.
    protected override void OnClosing(CancelEventArgs e) {
        base.OnClosing(e);
        if (!e.Cancel && !View.MayClose()) e.Cancel = true;
    }

    protected override void OnClosed(EventArgs e) {
        View.Release();
        base.OnClosed(e);
    }
}
