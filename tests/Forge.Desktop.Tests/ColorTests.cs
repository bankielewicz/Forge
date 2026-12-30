using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Xunit;
using Shape = System.Windows.Shapes.Path;

namespace Forge.Desktop.Tests;

public class ColorTests {
    private const string Foundry = "canvas #111317, panel #1B1E24, text #FAFAFA, action #FF8A3D with #1A1206";
    private const string Daylight = "canvas #F7F5EE, panel #FFFEFA, text #201E1B, action #FF8A3D with #1A1206";
    private const string Bench = "canvas #06121E, panel #0A2031, text #F3F9FF, action #FF8A3D with #1A1206";
    private const string NotAColor = "This is not a color. Type # and six hex digits, for example #FF8A3D. The preview keeps #336699.";

    [Fact]
    public void Ratio_AgreesWithKnownValues() {
        double Of(string a, string b) => Ratio.Of(Desk.Paint(a), Desk.Paint(b));
        Assert.Equal((21.0, 4.54, 4.61, 2.15), (System.Math.Round(Of("#000000", "#FFFFFF"), 2), System.Math.Round(Of("#767676", "#FFFFFF"), 2), System.Math.Round(Of("#757575", "#FFFFFF"), 2), System.Math.Round(Of("#FF8A3D", "#F7F5EE"), 2)));
        Assert.True(Of("#757575", "#FFFFFF") > Of("#757575", "#000000"));
        Assert.True(Of("#767676", "#000000") > Of("#767676", "#FFFFFF"));
    }

    [Theory]
    [InlineData("Simple", "Foundry", Foundry)]
    [InlineData("Simple", "Daylight", Daylight)]
    [InlineData("Simple", "Bench", Bench)]
    [InlineData("Normal", "Foundry", Foundry)]
    [InlineData("Normal", "Daylight", Daylight)]
    [InlineData("Normal", "Bench", Bench)]
    [InlineData("Developer", "Foundry", Foundry)]
    [InlineData("Developer", "Daylight", Daylight)]
    [InlineData("Developer", "Bench", Bench)]
    public void Theme_IsReadableInEveryLayoutAndState(string layout, string theme, string look) => Desk.Use(d => {
        var pale = new List<string>();
        d.Choose(layout);
        d.Press(d.View.ColorsButton);
        d.Choose(theme);
        string preview = d.Look();
        pale.AddRange(d.Pale());
        d.Press(d.View.UseColorsButton);
        string used = d.Look();
        pale.AddRange(d.Pale());
        d.Press(d.View.EstimateButton);
        pale.AddRange(d.Pale());
        d.Fill("4", "4", "8");
        d.Press(d.View.EstimateButton);
        pale.AddRange(d.Pale());
        Assert.Equal((look, look), (preview, used));
        Assert.Empty(pale);
    });

    [Theory]
    [InlineData("#FF8A3D", "#1A1206")]
    [InlineData("#ff8a3d", "#1A1206")]
    [InlineData("#000000", "#FFFFFF")]
    [InlineData("#FFFFFF", "#000000")]
    [InlineData("#757575", "#FFFFFF")]
    [InlineData("#767676", "#000000")]
    [InlineData("#1B1E24", "#FFFFFF")]
    [InlineData("#FFFEFA", "#000000")]
    [InlineData("#0A2031", "#FFFFFF")]
    [InlineData("#111317", "#FFFFFF")]
    public void Accent_HasAReadableLabelAndAVisibleEdge(string accent, string label) => Desk.Use(d => {
        var wrong = new List<string>();
        d.Press(d.View.ColorsButton);
        foreach (string theme in new[] { "Foundry", "Daylight", "Bench" }) {
            d.Choose(theme);
            d.Set(d.View.AccentBox, accent);
            string shown = d.Action(), wanted = $"{accent.ToUpperInvariant()} with {label}";
            if (shown != wanted) wrong.Add($"{theme}: {shown}, wanted {wanted}");
            foreach (string layout in new[] { "Simple", "Normal" }) {
                d.Choose(layout);
                wrong.AddRange(d.Pale().Select(p => $"{theme} {layout}: {p}"));
            }
            d.Pretend(d.View.EstimateButton, "IsMouseOver", true);
            Judge("hover");
            d.Press(d.View.EstimateButton, true);
            Judge("press");
            d.Press(d.View.EstimateButton, false);
            d.Pretend(d.View.EstimateButton, "IsMouseOver", false);

            void Judge(string state) {
                (double readable, double rim) = Desk.Contrast(d.View.EstimateButton);
                if (readable < 4.5 || rim < 3) wrong.Add($"{theme} {state}: label {readable:F2}, rim {rim:F2}");
            }
        }
        Assert.Empty(wrong);
    });

    // Every seventeenth value of red, green and blue, so 4096 accents, in each theme.
    [Theory]
    [InlineData("#111317", "#1B1E24")]
    [InlineData("#F7F5EE", "#FFFEFA")]
    [InlineData("#06121E", "#0A2031")]
    public void Accent_StaysReadableForAnyColor(string canvas, string panel) {
        var theme = new[] { "#111317", "#F7F5EE", "#06121E" }.ToList().IndexOf(canvas);
        SystemLook system = new StandInLook().Read();
        var wrong = new List<string>();
        for (int i = 0; i < 4096; i++) {
            Color accent = Color.FromRgb((byte)((i >> 8) * 17), (byte)((i >> 4 & 15) * 17), (byte)((i & 15) * 17));
            ResourceDictionary brushes = Palette.Brushes(new Look((Theme)theme, accent), system);
            Color Of(string role) => ((SolidColorBrush)brushes[role + "Brush"]).Color;
            double label = new[] { "Accent", "AccentHover", "AccentPress" }.Min(state => Ratio.Of(Of("AccentInk"), Of(state)));
            double rim = new[] { canvas, panel }.Min(under => Ratio.Of(Of("AccentRim"), Desk.Paint(under)));
            bool moves = new[] { Of("Accent"), Of("AccentHover"), Of("AccentPress") }.Distinct().Count() == 3;
            if (Of("Accent") != accent || label < 4.5 || rim < 3 || !moves) wrong.Add($"{accent}: label {label:F2}, rim {rim:F2}, moves {moves}");
        }
        Assert.Empty(wrong);
    }

    [Fact]
    public void Accent_ColorsTheMainActionAlone() => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.Set(d.View.AccentBox, "#336699");
        string first = d.Action();
        List<string> others = d.OtherPaint();
        d.Set(d.View.AccentBox, "#FFFFFF");
        Assert.Equal(("#336699 with #FFFFFF", "#FFFFFF with #000000"), (first, d.Action()));
        Assert.Equal(others, d.OtherPaint());
        Assert.Equal("#FFFFFF", Desk.Hex(d.View.AccentSample.Background));
        Assert.Contains("These colors last until you close this prototype. The accent changes only the main action.", d.Texts());
    });

    [Theory]
    [InlineData("")]
    [InlineData("#FF8A3")]
    [InlineData("#FF8A3DF")]
    [InlineData("#80FF8A3D")]
    [InlineData("FF8A3D")]
    [InlineData("#GG8A3D")]
    [InlineData("#FFF")]
    [InlineData("red")]
    public void Accent_RefusesWhatIsNotAColor(string text) => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.Set(d.View.AccentBox, "#336699");
        d.Set(d.View.AccentBox, text);
        string during = d.Action();
        d.Press(d.View.UseColorsButton);
        Assert.Equal(("#336699 with #FFFFFF", NotAColor, true, "AccentBox", text),
            (during, d.Read(d.View.AccentNote), Desk.Shown(d.View.ColorsPanel), d.Focus, d.View.AccentBox.Text));
        d.Press(d.View.CancelColorsButton);
        Assert.Equal((Foundry, 0), (d.Look(), d.View.AccentBox.MaxLength));
    });

    [Fact]
    public void Accent_KeepsAPasteOfTwoLinesWhole() => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        Assert.Equal("#336699 #000000", d.Paste(d.View.AccentBox, "#336699\r\n#000000"));
        Assert.Equal(("#336699", "#336699 with #FFFFFF"), (d.Paste(d.View.AccentBox, "#336699\r\n"), d.Action()));
        d.Set(d.View.AccentBox, " #4EA1FF ");
        Assert.Equal("#4EA1FF with #000000", d.Action());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preview_EndsWithoutATrace(bool byEscape) => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.FocusOn(d.View.HereBox);
        string before = d.Look();
        d.Press(d.View.ColorsButton);
        string start = d.Focus;
        d.Choose("Daylight");
        d.Set(d.View.AccentBox, "#336699");
        string preview = d.Look();
        if (byEscape) d.Hit(d.View.AccentBox, Key.Escape);
        else d.Press(d.View.CancelColorsButton);
        Assert.Equal((Foundry, "FoundryOption", "canvas #F7F5EE, panel #FFFEFA, text #201E1B, action #336699 with #FFFFFF", Foundry, "HereBox", "colors closed"),
            (before, start, preview, d.Look(), d.Focus, d.Kept().Split(" | ")[6]));
        d.Press(d.View.ColorsButton);
        Assert.Equal((true, "#FF8A3D"), (d.View.FoundryOption.IsChecked == true, d.View.AccentBox.Text));
    });

    [Fact]
    public void Preview_IsUsedAndOpensAgainAsUsed() => Desk.Use(d => {
        d.UseColors("Bench", "#336699");
        const string used = "canvas #06121E, panel #0A2031, text #F3F9FF, action #336699 with #FFFFFF";
        Assert.Equal((used, false), (d.Look(), Desk.Shown(d.View.ColorsPanel)));
        d.Press(d.View.ColorsButton);
        Assert.Equal((true, "#336699"), (d.View.BenchOption.IsChecked == true, d.View.AccentBox.Text));
        d.Choose("Foundry");
        d.Press(d.View.CancelColorsButton);
        Assert.Equal(used, d.Look());
    });

    [Fact]
    public void Accent_HasPresetsAndAReset() => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.Choose("Daylight");
        var seen = new List<string>();
        foreach (Button preset in new[] { d.View.BluePreset, d.View.GreenPreset, d.View.VioletPreset, d.View.CopperPreset }) {
            d.Press(preset);
            seen.Add($"{d.NameOf(preset)} {d.View.AccentBox.Text} {d.Action()}");
        }
        Assert.Equal(new[] {
            "Blue accent #4EA1FF #4EA1FF with #000000", "Green accent #3DBE7B #3DBE7B with #000000",
            "Violet accent #B48CFF #B48CFF with #000000", "Copper accent #FF8A3D #FF8A3D with #1A1206" }, seen);
        d.Set(d.View.AccentBox, "#12");
        d.Press(d.View.ResetAccentButton);
        Assert.Equal((Daylight, "#FF8A3D", false), (d.Look(), d.View.AccentBox.Text, Validation.GetHasError(d.View.AccentBox)));
    });

    [Fact]
    public void HighContrast_ComesFirstAndGivesTheColorsBack() => Desk.Use(d => {
        d.UseColors("Daylight", "#336699");
        d.Fill("4", "3", "8");
        d.Pc.Turn(true);
        d.Settle();
        const string high = "canvas #000000, panel #000000, text #FFFFFF, action #1AEBFF with #000000";
        string during = d.Look();
        d.Press(d.View.ColorsButton);
        Assert.Contains("Windows high contrast is on, so Windows chooses the colors now.", d.Texts());
        List<string> pale = d.Pale();
        d.Choose("Bench");
        d.Press(d.View.UseColorsButton);
        string still = d.Look();
        d.Press(d.View.EstimateButton);
        pale.AddRange(d.Pale());
        d.Pc.Turn(false);
        d.Settle();
        Assert.Equal((high, high, "canvas #06121E, panel #0A2031, text #F3F9FF, action #336699 with #FFFFFF"), (during, still, d.Look()));
        Assert.Empty(pale);
    });

    [Theory]
    [InlineData("Foundry", "#9FD4FF")]
    [InlineData("Daylight", "#005D89")]
    [InlineData("Bench", "#87EFF7")]
    public void States_ShowFocusHoverAndChoice(string theme, string focus) => Desk.Use(d => {
        d.Press(d.View.ColorsButton);
        d.Choose(theme);
        Control[] controls = {
            d.View.FileBox, d.View.LabelBox, d.View.AccentBox, d.View.EstimateButton, d.View.ClearButton, d.View.HelpButton, d.View.ColorsButton,
            d.View.NormalOption, d.Option(theme), d.View.UseColorsButton, d.View.ResetAccentButton, d.View.BluePreset };
        var wrong = new List<string>();
        foreach (Control control in controls) {
            if (d.HasRing(control, focus)) wrong.Add($"{control.Name}: a ring without the focus");
            d.Pretend(control, "IsKeyboardFocused", true);
            if (!d.HasRing(control, focus)) wrong.Add($"{control.Name}: no ring");
            d.Pretend(control, "IsMouseOver", true);
            if (control is ButtonBase and not RadioButton) d.Press(control, true);
            if (!d.HasRing(control, focus)) wrong.Add($"{control.Name}: no ring while it is used");
            if (control is ButtonBase and not RadioButton) d.Press(control, false);
            d.Pretend(control, "IsMouseOver", false);
            d.Pretend(control, "IsKeyboardFocused", false);
            string calm = Paint(control);
            d.Pretend(control, "IsMouseOver", true);
            if (Paint(control) == calm && control is not RadioButton) wrong.Add($"{control.Name}: no hover");
            wrong.AddRange(d.Pale().Select(p => $"hover on {control.Name}: {p}"));
            if (control is ButtonBase and not RadioButton) {
                d.Press(control, true);
                wrong.AddRange(d.Pale().Select(p => $"press on {control.Name}: {p}"));
                d.Press(control, false);
            }
            d.Pretend(control, "IsMouseOver", false);
        }
        foreach (string name in new[] { "Simple", "Normal", "Developer", "Foundry", "Daylight", "Bench" }) {
            bool chosen = d.Option(name).IsChecked == true, marked = Desk.All<Shape>(d.Option(name)).Any(Desk.Shown);
            if (chosen != marked) wrong.Add($"{name}: chosen {chosen}, marked {marked}");
        }
        Assert.True(d.Option(theme).IsChecked);
        Assert.Empty(wrong);

        static string Paint(Control control) => string.Join(" ", Desk.All<Border>(control).Select(b => Desk.Hex(b.Background) + Desk.Hex(b.BorderBrush))) + Desk.Hex(control.Foreground);
    });

    [Fact]
    public void Status_DiffersInShapeAndNotOnlyInColor() => Desk.Use(d => {
        var marks = new List<string> { Mark() };
        foreach (string free in new[] { "8", "0", "x" }) {
            d.Fill("4", "3", free);
            d.Press(d.View.EstimateButton);
            marks.Add(Mark());
        }
        d.Fill("4", "4", "8");
        d.Press(d.View.EstimateButton);
        marks.Add(Mark());
        Assert.Equal(4, marks.Distinct().Count());
        Assert.Equal(marks[2], marks[3]);

        string Mark() => d.View.StatusMark.Data?.ToString() ?? "";
    });
}
