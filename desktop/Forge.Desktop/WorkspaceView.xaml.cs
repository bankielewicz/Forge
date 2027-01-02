using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using Forge.Core;

namespace Forge.Desktop;

// The one content of the window. It shows the session, puts the parts in their places,
// and answers each step of a command with focus and with words for a screen reader.
public partial class WorkspaceView : UserControl {
    // From here on there is room for the large stack, and for the inspector beside three fields that hold every number.
    private const double WideFrom = 1100, BesideFrom = 1260;

    // Follows a system color, so new contrast colors reach the window also while high contrast stays on.
    private static readonly DependencyProperty SystemTextProperty = DependencyProperty.Register(
        "SystemText", typeof(object), typeof(WorkspaceView), new PropertyMetadata(null, (view, _) => ((WorkspaceView)view).Paint()));

    private readonly WorkspaceSession _session;
    private readonly ISystemLook _system;
    private readonly FrameworkElement[] _fields;
    private Look _painted;
    private IInputElement? _pressedFrom, _before;
    private double _offset;

    internal WorkspaceView(WorkspaceSession session, ISystemLook system) {
        _session = session;
        _system = system;
        _flow = session.Project;
        _first = new AnswerView(_flow.Tools.OpenBrowser) { Name = "FirstAnswer" };
        _second = new AnswerView(_flow.Tools.OpenBrowser) { Name = "SecondAnswer" };
        _evidence = new EvidenceView(_first, _second, session.Culture);
        InitializeComponent();
        _fields = new FrameworkElement[] { ThemeField, AccentField, FileField, HereField, FreeField, ActionBlock, LabelField };
        Resources.MergedDictionaries.Add(new ResourceDictionary());
        SetResourceReference(SystemTextProperty, SystemColors.WindowTextBrushKey);
        Paint();
        DataContext = session;

        session.PropertyChanged += (_, _) => {
            if (session.Layout != _drawnLayout) DrawProject();
            PlaceParts();
        };
        session.Colors.PropertyChanged += (_, _) => {
            if (session.Colors.Shown != _painted) Paint();
        };
        session.Stepped += OnStep;
        system.Changed += Paint;
        SizeChanged += (_, _) => PlaceParts();
        Loaded += OnLoaded;
        foreach (FrameworkElement board in new FrameworkElement[] { HomeBoard, ProjectBoard, Board }) board.RequestBringIntoView += OnBringIntoView;
        HelpButton.Checked += (_, _) => {
            SetShown(HelpText, true);
            Reveal(HelpText);
        };
        HelpButton.Unchecked += (_, _) => SetShown(HelpText, false);
        // The mouse gives the button the focus before the click. A press that was no click is forgotten with that focus.
        ColorsButton.PreviewMouseLeftButtonDown += (_, _) => _pressedFrom = Focused;
        ColorsButton.LostFocus += (_, _) => _pressedFrom = null;
        foreach (TextBox box in new[] { FileBox, HereBox, FreeBox }) WholePaste.Attach(box, _session.Culture.NumberFormat);
        foreach (TextBox box in new[] { LabelBox, AccentBox }) WholePaste.Attach(box);
        OptionKeys.Attach(LayoutGroup, GoTo);
        OptionKeys.Attach(ThemeGroup, GoTo);
        ConnectProject();
        PlaceParts();
    }

    // The words that a screen reader gets after a committed step. Typing gives none.
    internal event Action<string>? Announced;

    private IInputElement? Focused => FocusManager.GetFocusedElement(FocusManager.GetFocusScope(this));

    internal void Release() {
        _system.Changed -= Paint;
        ReleaseProject();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e) {
        base.OnPreviewKeyDown(e);
        switch (e.Key) {
            // A held Enter key acts once. Else it would go back and forth between the form and the result.
            case Key.Enter when e.IsRepeat:
                break;
            case Key.PageDown or Key.PageUp:
                bool isDown = e.Key == Key.PageDown;
                if (SheetPanel.IsVisible) Sheet.ScrollPage(isDown);
                // The page behind the tools stays where it is.
                else if (FinderPanel.IsVisible || Focused is TextBox field && HasMore(field, isDown)) return;
                else if (isDown) ShownPage.PageDown();
                else ShownPage.PageUp();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        if (SheetPanel.IsVisible) EndDecision(_drop);
        else if (FinderPanel.IsVisible) CloseTools();
        else if (_session.Colors.IsOpen) _session.Colors.CancelCommand.Execute(null);
        else return;
        e.Handled = true;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) {
        Loaded -= OnLoaded;
        GoTo(Entry);
    }

    private void Paint() {
        SystemLook system = _system.Read();
        _painted = _session.Colors.Shown;
        Resources.MergedDictionaries[^1] = Palette.Brushes(_painted, system);
        foreach (AnswerView answer in new[] { _first, _second }) answer.Paint(system.IsHighContrast);
        SetShown(ContrastNote, system.IsHighContrast);
    }

    // One summary, one form and one inspector. Only their places change with the layout and the width.
    private void PlaceParts() {
        bool simple = _session.IsSimple, developer = _session.IsDeveloper, wide = ActualWidth >= WideFrom;
        bool beside = developer && ActualWidth >= BesideFrom, result = _session.ShowsResult;
        double reading = !simple ? double.PositiveInfinity : result && wide ? 1160 : 560;

        PlaceShortcuts();
        HomeBoard.Margin = ProjectBoard.Margin = Board.Margin = new Thickness(wide ? 32 : 24);
        SideGap.Width = new GridLength(beside ? 16 : 0);
        Side.Width = new GridLength(beside ? 1 : 0, GridUnitType.Star);
        Grid.SetColumnSpan(Summary, beside ? 1 : 3);
        Grid.SetColumnSpan(Form, beside ? 1 : 3);
        Summary.MaxWidth = reading;
        Form.MaxWidth = simple ? 560 : double.PositiveInfinity;
        Form.Margin = new Thickness(0, simple ? 24 : 16, 0, 0);

        SetShown(LeadText, !simple && !result);
        SetShown(Result, result);
        SetShown(EditButton, simple && result);
        SetShown(Form, _session.ShowsForm);
        SetShown(Art, simple ? result && wide : !developer || wide);
        SetShown(ArtGrid, !simple);
        Art.Width = simple ? 560 : developer ? 220 : wide ? 400 : 260;
        Art.Margin = new Thickness(simple ? 40 : 24, 0, 0, 0);
        SummaryText.VerticalAlignment = simple ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        SummaryText.MinHeight = simple ? 0 : developer ? 280 : 300;
        Grid.SetRow(StatusStrip, simple ? 1 : 5);

        SetShown(Details, developer);
        Grid.SetRow(Details, beside ? 1 : 3);
        Grid.SetRowSpan(Details, beside ? 2 : 1);
        Grid.SetColumn(Details, beside ? 2 : 0);
        Grid.SetColumnSpan(Details, beside ? 1 : 3);
        Details.Margin = new Thickness(0, beside ? 0 : 16, 0, 0);
        DetailsRows.ItemsPanel = (ItemsPanelTemplate)Resources[beside ? "OneColumn" : "TwoColumns"];

        FrameworkElement[] fields = { FileField, HereField, FreeField, ActionBlock };
        for (int i = 0; i < fields.Length; i++) {
            Grid.SetRow(fields[i], simple ? i : 0);
            Grid.SetColumn(fields[i], simple ? 0 : i);
            Grid.SetColumnSpan(fields[i], simple ? 4 : 1);
            fields[i].Margin = new Thickness(0, 0, simple || i == 3 ? 0 : 16, simple ? 12 : 0);
        }
        if (!simple) ActionBlock.Margin = new Thickness(0, 26, 0, 0);
        foreach (Control control in new Control[] { FileBox, HereBox, FreeBox, EstimateButton, LabelBox, HelpButton, ClearButton }) control.Height = developer ? 36 : 40;

        if (IsVisible && Focused is UIElement { IsVisible: false } gone) GoTo(Shortcuts.IsAncestorOf(gone) ? MenuButton : Entry);
    }

    private void OnStep(Step step) {
        switch (step) {
            case Step.Estimated:
                if (_session.IsSimple) GoTo(EditButton);
                RevealAnswer();
                break;
            case Step.Refused:
                GoTo(_session.FirstWrong switch { SpaceField.FileSize => FileBox, SpaceField.AlreadyPresent => HereBox, _ => FreeBox });
                break;
            case Step.Editing or Step.Cleared:
                Page.ScrollToTop();
                GoTo(FileBox);
                break;
            case Step.ColorsOpened:
                _turns++;
                if (_before == null) {
                    _before = _pressedFrom ?? Focused ?? Entry;
                    _offset = ShownPage.VerticalOffset;
                }
                // The colors take the place of the tools. The way back leads past them.
                if (FinderPanel.IsVisible) {
                    if (_before is UIElement held && FinderPanel.IsAncestorOf(held)) _before = _toolsFrom ?? Entry;
                    SetShown(FinderPanel, false);
                }
                GoTo(ThemeGroup.Children.OfType<RadioButton>().First(option => option.IsChecked == true));
                Reveal(ColorsPanel);
                break;
            case Step.ColorsRefused:
                GoTo(AccentBox);
                break;
            case Step.ColorsClosed:
                // A person who already went back to the plan stays there.
                ShownPage.ScrollToVerticalOffset(_offset);
                GoTo(new[] { Focused, _before }.OfType<FrameworkElement>().Select(OrMenu).FirstOrDefault(place => place is { IsVisible: true, IsEnabled: true }) ?? Entry);
                _before = null;
                break;
        }
        if (step is Step.Estimated or Step.Refused or Step.Cleared) Announce(StatusTitle, _session.StatusSentence);
        else if (step is Step.ColorsRefused) Announce(AccentNote, _session.Colors.AccentNote);
    }

    // A long text that scrolls inside keeps the page keys until the caret is on its last or first line.
    private static bool HasMore(TextBox field, bool isDown) {
        if (field.ExtentHeight <= field.ViewportHeight + 1) return false;
        int line = field.GetLineIndexFromCharacterIndex(field.CaretIndex);
        return isDown ? line < field.LineCount - 1 : line > 0;
    }

    // A screen reader hears it one time. The same words stand in the window.
    private void Say(string text) {
        UIElementAutomationPeer.CreatePeerForElement(this).RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, text, "Project");
        Announced?.Invoke(text);
    }

    private void Announce(TextBlock source, string text) {
        UIElementAutomationPeer.CreatePeerForElement(source).RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        Announced?.Invoke(text);
    }

    // Asks for the focus. The window keeps the element as its focused one also while another window is active.
    private void GoTo(FrameworkElement target) {
        UpdateLayout();
        FocusManager.SetFocusedElement(FocusManager.GetFocusScope(this), target);
        target.Focus();
        Reveal(target);
    }

    // Scrolls only when needed. A control comes with the words around it and with room for its focus ring.
    // A part that is taller than the page shows its start.
    private void Reveal(FrameworkElement part) {
        UpdateLayout();
        FrameworkElement whole = FieldOf(part);
        whole.BringIntoView(new Rect(-8, -8, whole.ActualWidth + 16, Math.Min(whole.ActualHeight + 16, ShownPage.ViewportHeight)));
    }

    private FrameworkElement FieldOf(FrameworkElement part) => _fields.FirstOrDefault(field => field.IsAncestorOf(part)) ?? part;

    // Shows the whole answer and the focused control with it. A control outside the answer that has no room there gives the focus
    // to the main action, because nobody may type on into a field that is out of view. A title of many lines can make even this
    // too tall. Then the start of the title stays above the page, and the focus, the amount and the status are in view.
    private void RevealAnswer() {
        UpdateLayout();
        double room = Page.ViewportHeight;
        // The focus in the header is always in view.
        FrameworkElement at = Focused is FrameworkElement focused && Board.IsAncestorOf(focused) ? focused : Summary;
        if (WithAnswer(at).Height > room && !Summary.IsAncestorOf(at)) GoTo(at = EstimateButton);
        Rect shown = WithAnswer(FieldOf(at));
        if (shown.Height > room) shown = WithAnswer(at);
        double above = Math.Max(0, shown.Height - room);
        Summary.BringIntoView(new Rect(shown.X, shown.Y + above, shown.Width, shown.Height - above));
    }

    // The answer and one more part, with room for a focus ring around both. Measured from the answer.
    private Rect WithAnswer(FrameworkElement part) {
        Rect both = Rect.Union(new Rect(Summary.RenderSize), part.TransformToVisual(Summary).TransformBounds(new Rect(part.RenderSize)));
        both.Inflate(4, 4);
        return both;
    }

    // WPF asks for this when a control gets the focus. Under a pressed mouse button nothing may move,
    // because the release would then miss the control.
    private void OnBringIntoView(object sender, RequestBringIntoViewEventArgs e) {
        if (!e.TargetRect.IsEmpty || e.TargetObject is not FrameworkElement part) return;
        if (InputManager.Current.MostRecentInputDevice is KeyboardDevice or null) Reveal(part);
        e.Handled = true;
    }

    private static void SetShown(UIElement part, bool isShown) => part.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
}
