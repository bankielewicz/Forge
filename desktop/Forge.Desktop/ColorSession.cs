using System;
using System.Collections;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;

namespace Forge.Desktop;

// The colors that are used, and the ones that a person tries out while the panel is open.
// Nothing here is saved, and nothing here touches the plan.
internal sealed class ColorSession : Notifier, INotifyDataErrorInfo {
    private const string Rule = "Type # and six hex digits, for example #FF8A3D.";
    private readonly Action<Step> _tell;
    private Look _used = Look.First;
    private string _accentText = ColorMath.Write(Look.First.Accent);

    public ColorSession(Action<Step> tell) {
        _tell = tell;
        OpenCommand = new ActionCommand(_ => Open());
        UseCommand = new ActionCommand(_ => Use());
        CancelCommand = new ActionCommand(_ => Close());
        AccentCommand = new ActionCommand(accent => AccentText = accent as string ?? ColorMath.Write(Look.First.Accent));
    }

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public ICommand OpenCommand { get; }
    public ICommand UseCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand AccentCommand { get; }

    public bool IsOpen { get; private set; }

    // What the window shows now: the preview while the panel is open.
    public Look Shown { get; private set; } = Look.First;

    public bool IsFoundry { get => Shown.Theme == Theme.Foundry; set => Choose(Theme.Foundry, value); }
    public bool IsDaylight { get => Shown.Theme == Theme.Daylight; set => Choose(Theme.Daylight, value); }
    public bool IsBench { get => Shown.Theme == Theme.Bench; set => Choose(Theme.Bench, value); }

    // A color that is still being typed is no error yet. The preview keeps the last valid one.
    public string AccentText {
        get => _accentText;
        set {
            _accentText = value;
            if (ColorMath.Read(value) is { } accent) Shown = Shown with { Accent = accent };
            Judge(ColorMath.Read(value) == null && !IsUnfinished(value.Trim()));
        }
    }

    public string AccentNote => HasErrors ? $"This is not a color. {Rule} The preview keeps {ColorMath.Write(Shown.Accent)}." : Rule;

    public bool HasErrors { get; private set; }

    public IEnumerable GetErrors(string? propertyName) => HasErrors && propertyName == nameof(AccentText) ? new[] { AccentNote } : Array.Empty<string>();

    private static bool IsUnfinished(string text) => text.Length < 7 && (text.Length == 0 || text[0] == '#' && text.Skip(1).All(char.IsAsciiHexDigit));

    private void Choose(Theme theme, bool isChosen) {
        if (!isChosen) return;
        Shown = Shown with { Theme = theme };
        Tell();
    }

    private void Open() {
        IsOpen = true;
        Tell();
        _tell(Step.ColorsOpened);
    }

    private void Use() {
        if (ColorMath.Read(AccentText) == null) {
            Judge(true);
            _tell(Step.ColorsRefused);
            return;
        }
        _used = Shown;
        Close();
    }

    // Back to the colors in use. After Use these are the ones of the preview.
    private void Close() {
        IsOpen = false;
        Shown = _used;
        _accentText = ColorMath.Write(_used.Accent);
        Judge(false);
        _tell(Step.ColorsClosed);
    }

    private void Judge(bool isWrong) {
        HasErrors = isWrong;
        Tell();
        ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(nameof(AccentText)));
    }
}
