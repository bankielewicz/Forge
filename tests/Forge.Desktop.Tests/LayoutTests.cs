using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

public class LayoutTests {
    [Theory]
    [InlineData("Simple", Desk.Wide, Desk.Tall, "fields in one column, no stack, no details, no edit", "fields hidden, stack beside, no details, edit")]
    [InlineData("Simple", Desk.Narrow, Desk.Low, "fields in one column, no stack, no details, no edit", "fields hidden, no stack, no details, edit")]
    [InlineData("Normal", Desk.Wide, Desk.Tall, "fields in one row, stack beside, no details, no edit", "fields in one row, stack beside, no details, no edit")]
    [InlineData("Normal", Desk.Narrow, Desk.Low, "fields in one row, stack beside, no details, no edit", "fields in one row, stack beside, no details, no edit")]
    [InlineData("Developer", Desk.Wide, Desk.Tall, "fields in one row, stack beside, details beside, no edit", "fields in one row, stack beside, details beside, no edit")]
    [InlineData("Developer", Desk.Narrow, Desk.Low, "fields in one row, no stack, details below, no edit", "fields in one row, no stack, details below, no edit")]
    public void Layout_PlacesTheOneFormByWidth(string layout, double width, double height, string empty, string planned) => Desk.Use(d => {
        d.Choose(layout);
        string first = d.Shape();
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        Assert.Equal((empty, planned), (first, d.Shape()));
        Assert.Empty(d.Overlaps());
    }, width, height);

    [Fact]
    public void Normal_IsTheStartWithTheSummaryAboveTheForm() => Desk.Use(d => {
        Rect summary = d.Place(d.View.Summary), form = d.Place(d.View.Form);
        Assert.Equal((true, "fields in one row, stack beside, no details, no edit", true),
            (d.View.NormalOption.IsChecked == true, d.Shape(), summary.Bottom <= form.Top));
        Assert.Contains("See what is left to download and if it fits. Forge uses only the sizes that you type.", d.Texts());
        Assert.True(form.Bottom <= Desk.Tall, $"The form ends at {form.Bottom:F0}.");
    });

    [Theory]
    [InlineData(Desk.Wide, Desk.Tall)]
    [InlineData(Desk.Narrow, Desk.Low)]
    public void Simple_IsOneCentredReadingColumn(double width, double height) => Desk.Use(d => {
        d.Choose("Simple");
        Rect title = d.Place(d.View.Summary), form = d.Place(d.View.Form);
        double right = d.View.Page.ViewportWidth - form.Right;
        Assert.InRange(form.Width, 400, 640);
        Assert.InRange(Math.Abs(form.Left - right), 0, 2);
        Assert.Equal((title.Left, title.Width), (form.Left, form.Width));
        Assert.True(d.IsInView(d.View.EstimateButton), "The main action is not in the first view.");
    }, width, height);

    [Fact]
    public void Simple_ReturnsToTheFieldsByEditPlan() => Desk.Use(d => {
        d.Choose("Simple");
        d.Fill("4", "3", "8");
        d.Set(d.View.LabelBox, "My model");
        d.Hit(d.View.FreeBox, System.Windows.Input.Key.Enter);
        string answer = d.Answer(), after = d.Shape(), focus = d.Focus;
        d.Press(d.View.EditButton);
        Assert.Equal(("1 GiB left to download", "fields hidden, stack beside, no details, edit", "EditButton"), (answer.Split('\n')[0], after, focus));
        Assert.Equal(("4 | 3 | 8 | My model", "fields in one column, no stack, no details, no edit", "FileBox"),
            (d.Kept().Split(" | selected")[0], d.Shape(), d.Focus));
        d.Press(d.View.EstimateButton);
        Assert.Equal((answer, after), (d.Answer(), d.Shape()));
    });

    [Fact]
    public void Developer_GivesAThirdToTheDetails() => Desk.Use(d => {
        d.Choose("Developer");
        Rect form = d.Place(d.View.Form), details = d.Place(d.View.Details);
        Assert.InRange(details.Width / (details.Right - form.Left), 0.28, 0.38);
        Assert.Contains("Exact bytes from the sizes that you type. Forge reads no file and no disk.", d.Texts());
        Assert.Contains("No numbers yet. Choose Estimate space to see the exact bytes.", d.Texts());
    });

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Text_HasTheAgreedSizesAndFonts(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        Assert.InRange(d.View.TitleText.FontSize, 28, 34);
        Assert.InRange(d.View.AmountText.FontSize, 36, 52);
        Assert.InRange(d.View.StatusDetail.FontSize, 15, 16);
        Assert.InRange(d.View.MatchText.FontSize, 15, 16);
        foreach (TextBlock text in Desk.All<TextBlock>(d.View).Where(Desk.Shown)) {
            bool isExact = d.View.DetailsRows.IsAncestorOf(text) && Desk.Plain(text.Text).EndsWith(" B", StringComparison.Ordinal);
            Assert.True(text.FontSize >= 13, text.Text);
            Assert.Equal((text.Text, isExact ? "Consolas" : "Segoe UI"), (text.Text, text.FontFamily.Source));
        }
    });

    [Theory]
    [InlineData("Normal", 1904, 1001)]
    [InlineData("Normal", Desk.Wide, Desk.Tall)]
    [InlineData("Normal", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", 1904, 1001)]
    [InlineData("Developer", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", Desk.Narrow, Desk.Low)]
    public void Cards_ShareTheirEdges(string layout, double width, double height) => Desk.Use(d => {
        d.Choose(layout);
        d.Press(d.View.ColorsButton);
        Rect colors = d.Place(d.View.ColorsPanel), summary = d.Place(d.View.Summary), form = d.Place(d.View.Form);
        Rect details = layout == "Developer" ? d.Place(d.View.Details) : form;
        Assert.Equal((colors.Left, colors.Left, colors.Right), (summary.Left, form.Left, details.Right));
        Assert.Equal((summary.Right, width - colors.Right), (form.Right, colors.Left));
        Assert.True(colors.Left is >= 24 and <= 40 || colors.Width == 1360, $"The edge is {colors.Left:F0} wide.");
        if (d.Shape().Contains("details beside")) Assert.Equal((summary.Top, form.Bottom), (details.Top, details.Bottom));
        if (Desk.Shown(d.View.Art)) Assert.True(summary.Contains(d.Place(d.View.Art)), "The stack leaves its card.");
    }, width, height);

    [Theory]
    [InlineData(Desk.Wide, Desk.Tall, 1)]
    [InlineData(Desk.Narrow, Desk.Low, 2)]
    public void Developer_UsesTheWidthOfTheDetails(double width, double height, int columns) => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        var labels = Desk.All<TextBlock>(d.View.DetailsRows).Where((_, i) => i % 2 == 0).Select(d.Place).ToList();
        Assert.Equal((9, columns), (labels.Count, labels.Select(at => Math.Round(at.Left)).Distinct().Count()));
    }, width, height);

    [Fact]
    public void Switch_KeepsTheWholeTask() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Set(d.View.LabelBox, "My model");
        d.Press(d.View.EstimateButton);
        d.View.FileBox.Select(0, 1);
        d.Press(d.View.ColorsButton);
        d.Choose("Bench");
        d.Set(d.View.AccentBox, "#336699");
        object plan = d.Session.Words;
        foreach (string layout in new[] { "Simple", "Developer", "Normal", "Simple", "Normal" }) {
            d.Choose(layout);
            Assert.Equal((layout, "4 | 3 | 8 | My model | selected 0+1 | Enough space | colors open with #336699 | canvas #06121E", "1 GiB"),
                (d.Session.Layout.ToString(), d.Kept(), d.Read(d.View.AmountText)));
            Assert.Same(plan, d.Session.Words);
        }
    });

    [Fact]
    public void Switch_KeepsTheErrors() => Desk.Use(d => {
        d.Fill("4", "", "8");
        d.Press(d.View.EstimateButton);
        const string error = "HereBox: Type 0 for a new file, or the size that is already here.";
        foreach (string layout in new[] { "Simple", "Developer", "Normal" }) {
            d.Choose(layout);
            Assert.Equal((layout, error, "Check 1 field. The reason is below the field."), (d.Session.Layout.ToString(), d.Errors, d.Status));
        }
    });

    [Fact]
    public void Switch_NeverLeavesTheFocusOnAHiddenField() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        d.FocusOn(d.View.FreeBox);
        d.Choose("Simple");
        Assert.Equal(("fields hidden, stack beside, no details, edit", "EditButton"), (d.Shape(), d.Focus));
    });

    [Theory]
    [InlineData("Normal", Desk.Wide, Desk.Tall)]
    [InlineData("Normal", Desk.Narrow, Desk.Low)]
    [InlineData("Developer", Desk.Wide, Desk.Tall)]
    [InlineData("Developer", Desk.Narrow, Desk.Low)]
    public void Result_MovesNoField(string layout, double width, double height) => Desk.Use(d => {
        d.Choose(layout);
        double before = Top();
        var after = new List<(string, double)>();
        (string, string, string)[] plans = {
            ("4", "0", "8"), ("4", "3", "8"), ("4", "3", "0"), ("4", "4", "8"), ("4", "5", "8"), ("4", "0", "4.05"),
            // This has the longest status.
            ("9000000000000000000 B", "0", "9100000000000000000 B") };
        foreach ((string file, string here, string free) in plans) {
            d.Fill(file, here, free);
            d.Press(d.View.EstimateButton);
            after.Add((d.Read(d.View.AmountText), Top()));
        }
        Assert.Equal(new[] { ("4 GiB", before), ("1 GiB", before), ("1 GiB", before), ("0 B", before), ("4 GiB", before), ("4 GiB", before), ("8,381,903,171.54 GiB", before) }, after);

        double Top() => d.Place(d.View.FileBox).Top + d.View.Page.VerticalOffset;
    }, width, height);

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Resize_GoesSmallAndLargeWithoutALoss(string layout) => Desk.Use(d => {
        d.Choose(layout);
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        d.View.FileBox.Select(0, 1);
        (string, string, string, string) Now() => (d.Shape(), d.Kept(), d.Answer(), d.Details());
        var before = Now();
        d.Resize(Desk.Narrow, Desk.Low);
        var small = Now();
        d.Resize(1904, 1001);
        d.Resize(Desk.Narrow, Desk.Low);
        Assert.Equal(small, Now());
        d.Resize(Desk.Wide, Desk.Tall);
        Assert.Equal("1 GiB left to download", before.Item3.Split('\n')[0]);
        Assert.Equal((before.Item2, before.Item3, before.Item4), (small.Item2, small.Item3, small.Item4));
        Assert.Equal(before, Now());
    });

    // One byte is much less than a pixel. The words count it, so the rail shows it too: a small gap before the last byte
    // and a small start after the first one.
    [Theory]
    [InlineData("4", "4294967295 B")]
    [InlineData("9223372036854775807 B", "9223372036854775806 B")]
    [InlineData("4", "1 B")]
    public void Rail_ShowsEvenOneByte(string file, string here) => Desk.Use(d => {
        d.Fill(file, here, "8");
        d.Press(d.View.EstimateButton);
        var unclear = new List<string>();
        foreach ((double width, double height) in new[] { (Desk.Wide, Desk.Tall), (Desk.Narrow, Desk.Low) }) {
            d.Resize(width, height);
            foreach (string layout in new[] { "Simple", "Normal", "Developer" }) {
                d.Choose(layout);
                double whole = d.View.RailFill.ActualWidth, filled = d.Place(d.View.RailFill).Width;
                if (filled < 4 || whole - filled < 4) unclear.Add(FormattableString.Invariant($"{layout} at {width}: {filled:0.###} of {whole:0.###}"));
            }
        }
        Assert.Empty(unclear);
    });

    [Theory]
    [InlineData("100", "0", 0)]
    [InlineData("100", "1", 0.01)]
    [InlineData("100", "2", 0.02)]
    [InlineData("4", "3", 0.75)]
    [InlineData("100", "98", 0.98)]
    [InlineData("100", "99", 0.99)]
    [InlineData("100", "100", 1)]
    [InlineData("100", "101", 0)]
    public void Rail_KeepsEveryOtherPartExact(string file, string here, double share) => Desk.Use(d => {
        d.Fill(file, here, "200");
        d.Press(d.View.EstimateButton);
        Assert.Equal(share, ((ScaleTransform)d.View.RailFill.RenderTransform).ScaleX, 12);
    });
}
