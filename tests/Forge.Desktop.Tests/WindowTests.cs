using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

public class WindowTests {
    [Fact]
    public void Window_HasAPlainFrameAndTheAgreedSizes() => Desk.Use(d => {
        Assert.Equal(("Forge Desktop", 1000.0, 640.0, WindowStyle.SingleBorderWindow, ResizeMode.CanResize, true),
            (d.Shell.Title, d.Shell.MinWidth, d.Shell.MinHeight, d.Shell.WindowStyle, d.Shell.ResizeMode, d.WasContent));
        Assert.Equal((Math.Max(1000, Math.Min(1360, SystemParameters.WorkArea.Width)), Math.Max(640, Math.Min(900, SystemParameters.WorkArea.Height))),
            (d.Shell.Width, d.Shell.Height));
        Assert.False(d.Shell.IsVisible);
    });

    [Theory]
    [InlineData(1920, 1040, 1360, 900, "centered")]
    [InlineData(1280, 824, 1280, 824, "centered")]
    [InlineData(1093, 576, 1093, 640, "at the corner 20, 40")]
    [InlineData(900, 1040, 1000, 900, "at the corner 20, 40")]
    public void Window_FitsTheScreenAndKeepsItsCaptionInReach(double roomWidth, double roomHeight, double width, double height, string place) => Desk.Use(d => {
        var window = App.Compose(CultureInfo.InvariantCulture, new StandInLook());
        var room = new Rect(20, 40, roomWidth, roomHeight);
        (window.Width, window.Height) = (1360, 900);
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.FitTo(room);
        Assert.Equal((width, height, place), (window.Width, window.Height, PlaceIn(room, window)));
        window.Close();
    });

    // Windows centers on the screen with the pointer, and that can be another one than the screen that the window was measured for.
    [Theory]
    [InlineData(0, 0, 1920, 1040, 280, 70)]
    [InlineData(62, 0, 1858, 1080, 311, 90)]
    [InlineData(-1920, -200, 1920, 1040, -1640, -130)]
    [InlineData(20, 40, 1361, 901, 20.5, 40.5)]
    public void Window_StandsInTheMiddleOfTheMeasuredScreen(double x, double y, double width, double height, double left, double top) => Desk.Use(d => {
        var window = App.Compose(CultureInfo.InvariantCulture, new StandInLook());
        (window.Width, window.Height) = (1360, 900);
        window.FitTo(new Rect(x, y, width, height));
        Assert.Equal((WindowStartupLocation.Manual, left, top, 1360.0, 900.0), (window.WindowStartupLocation, window.Left, window.Top, window.Width, window.Height));
        window.Close();
    });

    // The first composition measures the real main screen. The test only reads that size.
    [Fact]
    public void Window_StartsOnTheMainScreen() => Desk.Use(d => {
        Rect main = SystemParameters.WorkArea, smaller = new(100, 50, 1100, 700);
        bool fits = d.Shell.Width <= main.Width && d.Shell.Height <= main.Height;
        Assert.Equal(fits ? "centered" : FormattableString.Invariant($"at the corner {main.Left}, {main.Top}"), PlaceIn(main, d.Shell));
        (d.Shell.Width, d.Shell.Height) = (1360, 900);
        d.Shell.FitTo(smaller);
        Assert.Equal((1100.0, 700.0, "centered"), (d.Shell.Width, d.Shell.Height, PlaceIn(smaller, d.Shell)));
    });

    [Fact]
    public void Window_StartsInTheFirstFieldAndLetsGoAtTheEnd() => Desk.Use(d => {
        (string, int) start = (d.Focus, d.Pc.Listeners);
        d.Shell.Close();
        Assert.Equal((("FileBox", 1), 0), (start, d.Pc.Listeners));
    });

    [Fact]
    public void Escape_WithoutAPreviewChangesNothing() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        string before = d.Kept() + d.Answer();
        d.Hit(d.View.FileBox, Key.Escape);
        Assert.StartsWith("1 GiB", d.Answer());
        Assert.Equal(before, d.Kept() + d.Answer());
    });

    [Fact]
    public void SystemColors_ChangeTheLookAgain() => Desk.Use(d => {
        d.Pc.Turn(true);
        d.Settle();
        object? first = d.View.TryFindResource("CanvasBrush");
        d.View.Resources[SystemColors.WindowTextBrushKey] = Brushes.Red;
        d.Settle();
        Assert.Equal((Desk.Paint("#000000").ToString(), false), (first?.ToString() ?? "none", ReferenceEquals(first, d.View.TryFindResource("CanvasBrush"))));
    });

    [Fact]
    public void WindowsLook_ReadsTheRealSettingAndTellsAChange() => Desk.Use(d => {
        var look = new WindowsLook();
        int told = 0;
        void Count() => told++;
        look.Changed += Count;
        look.OnChanged(null, new PropertyChangedEventArgs("HighContrast"));
        look.OnChanged(null, new PropertyChangedEventArgs("WorkArea"));
        look.Changed -= Count;
        look.OnChanged(null, new PropertyChangedEventArgs("HighContrast"));
        Assert.Equal(1, told);
        Assert.Equal(new SystemLook(SystemParameters.HighContrast, SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor, SystemColors.HotTrackColor), look.Read());
    });

    // Where the window itself says that it stands. The name of a mode is no place.
    private static string PlaceIn(Rect room, Window window) {
        if (window.WindowStartupLocation != WindowStartupLocation.Manual) return $"left to Windows by {window.WindowStartupLocation}";
        double left = window.Left - room.Left, right = room.Right - window.Left - window.Width;
        double top = window.Top - room.Top, bottom = room.Bottom - window.Top - window.Height;
        bool centered = left >= 0 && top >= 0 && Math.Abs(left - right) < 0.01 && Math.Abs(top - bottom) < 0.01;
        return centered ? "centered" : FormattableString.Invariant($"at the corner {window.Left}, {window.Top}");
    }
}
