using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using Xunit;

namespace Forge.Desktop.Tests;

public class PlanTests {
    private const string Largest = "9223372036854775807 B";
    private const string Allowance = " more must be free. This includes the 2% allowance.";

    [Fact]
    public void Start_IsEmptyAndSaysWhatToDo() => Desk.Use(d => {
        Assert.Equal("", string.Concat(d.View.FileBox.Text, d.View.HereBox.Text, d.View.FreeBox.Text, d.View.LabelBox.Text));
        Assert.Equal("Plan a download", d.Read(d.View.TitleText));
        Assert.Equal("No estimate yet. Type three sizes, then choose Estimate space.", d.Status);
        Assert.Equal(("Estimate space", "no result", ""), ((string)d.View.EstimateButton.Content, d.Answer(), d.Errors));
        Assert.Contains("Type 0 for a new file.", d.Texts());
        Assert.Contains("Estimate only. No files will change.", d.Texts());
    });

    [Fact]
    public void Type_ReachesTheOneDraft() => Desk.Use(d => {
        foreach (char key in "4.7 GiB") d.TypeInto(d.View.FileBox, key.ToString());
        Assert.Equal(("4.7 GiB", "4.7 GiB"), (d.View.FileBox.Text, d.Session.FileSizeText));
    });

    [Fact]
    public void Estimate_ShowsTheWorkedExample() => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        Assert.Equal(
            "1 GiB left to download\n" +
            "Enough space. 7 GiB stays free after the download.\n" +
            "75% is already here, if it matches\n" +
            "This assumes that the 3 GiB already here is part of the same file.", d.Answer());
        Assert.Equal(
            "File: 4,294,967,296 B\n" +
            "Already here: 3,221,225,472 B\n" +
            "Counted from it: 3,221,225,472 B\n" +
            "Left to download: 1,073,741,824 B\n" +
            "2% allowance: 21,474,837 B\n" +
            "Needed to start: 1,095,216,661 B\n" +
            "Free now: 8,589,934,592 B\n" +
            "Short by: 0 B\n" +
            "Free after the download: 7,516,192,768 B", d.Details());
        Assert.Equal(0.75, ((ScaleTransform)d.View.RailFill.RenderTransform).ScaleX);
    });

    [Theory]
    [InlineData("5 B", "0", "5 B", "5 B left to download", "Not enough space. 1 B" + Allowance + " The file alone would leave 0 B free.", "Nothing is here yet", "empty")]
    [InlineData("5 B", "0", "4 B", "5 B left to download", "Not enough space. 2 B" + Allowance, "Nothing is here yet", "empty")]
    [InlineData("1 GiB", "0", "1095216661 B", "1 GiB left to download", "Enough space. At least 20.48 MiB stays free after the download.", "Nothing is here yet", "empty")]
    [InlineData("1 GiB", "0", "1095216660 B", "1 GiB left to download", "Not enough space. 1 B" + Allowance + " The file alone would leave at least 20.47 MiB free.", "Nothing is here yet", "empty")]
    [InlineData("1 GiB", "1073741823 B", "1 B", "1 B left to download", "Not enough space. 1 B" + Allowance + " The file alone would leave 0 B free.", "99% is already here, if it matches", "partly")]
    [InlineData(Largest, "9223372036854775806 B", "1 B", "1 B left to download", "Not enough space. 1 B" + Allowance + " The file alone would leave 0 B free.", "99% is already here, if it matches", "partly")]
    [InlineData("1.5", "0.25", "10", "1.25 GiB left to download", "Enough space. 8.75 GiB stays free after the download.", "16% is already here, if it matches", "partly")]
    [InlineData("8", "1 B", "100", "8 GiB left to download, rounded up", "Enough space. At least 92 GiB stays free after the download.", "Less than 1% is already here, if it matches", "partly")]
    [InlineData("2", "0", "1", "2 GiB left to download", "Not enough space. 1.05 GiB (1,116,691,497 B)" + Allowance, "Nothing is here yet", "empty")]
    [InlineData("4", "4", "0", "0 B left to download", "Nothing left to download. The file must still be checked. 0 B stays free.", "100% is here, if it matches", "full")]
    [InlineData("4", "5", "8", "4 GiB left to download", "Enough space. 4 GiB stays free after the download.", "The larger part already here is not counted", "empty")]
    [InlineData(Largest, "0", Largest, "8,589,934,592 GiB left to download, rounded up", "Not enough space. 171,798,691.85 GiB (184,467,440,737,095,517 B)" + Allowance + " The file alone would leave 0 B free.", "Nothing is here yet", "empty")]
    public void Estimate_NeverPromisesTooMuch(string file, string here, string free, string left, string status, string rail, string filled) => Desk.Use(d => {
        d.Fill(file, here, free);
        d.Press(d.View.EstimateButton);
        double share = ((ScaleTransform)d.View.RailFill.RenderTransform).ScaleX;
        string bar = share == 0 ? "empty" : share == 1 ? "full" : share is > 0 and < 1 ? "partly" : "wrong";
        Assert.Equal((left, status, rail, filled), (d.Answer().Split('\n')[0], d.Status, d.Read(d.View.RailText), bar));
    });

    // The space that stays free after the file belongs to every answer in which the file itself fits. Else no number is made up.
    [Theory]
    [InlineData("4", "4", "8", "Nothing left to download. The file must still be checked. 8 GiB stays free.")]
    [InlineData("4", "4", "0.1", "Nothing left to download. The file must still be checked. At least 102.39 MiB stays free.")]
    [InlineData("4", "3", "8", "Enough space. 7 GiB stays free after the download.")]
    [InlineData("1.5", "512 MiB", "2 GiB", "Enough space. 1 GiB stays free after the download.")]
    [InlineData("4", "0", "4.05", "Not enough space. 30.73 MiB (32,212,255 B)" + Allowance + " The file alone would leave at least 51.19 MiB free.")]
    [InlineData("4", "5", "4", "Not enough space. 81.93 MiB (85,899,346 B)" + Allowance + " The file alone would leave 0 B free.")]
    [InlineData("5 B", "0", "4 B", "Not enough space. 2 B" + Allowance)]
    public void Status_NamesTheSpaceThatStaysFree(string file, string here, string free, string status) => Desk.Use(d => {
        d.Fill(file, here, free);
        d.Press(d.View.EstimateButton);
        foreach (string layout in new[] { "Simple", "Normal", "Developer" }) {
            d.Choose(layout);
            Assert.Equal((layout, status), (layout, d.Status));
            Assert.EndsWith(d.Read(d.View.StatusDetail), Desk.Plain(d.NameOf(d.View.StatusTitle)));
        }
    });

    [Theory]
    [InlineData("0", "This plans a full new download.", "Nothing is counted, because nothing is here.")]
    [InlineData("3", "This assumes that the 3 GiB already here is part of the same file.", "Counted because the part is smaller than the file. It is only assumed to match.")]
    [InlineData("4", "The part already here has the full size, but its content is not checked. Check it before you use it.", "Counted by its size alone. The file must still be checked.")]
    [InlineData("5", "The part already here is larger than the file, so it does not count. This plans a full new download and keeps the existing bytes.", "Not counted, because the part is larger than the file. The existing bytes stay.")]
    public void Estimate_SaysWhatItAssumes(string here, string match, string reason) => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("4", here, "8");
        d.Press(d.View.EstimateButton);
        Assert.Equal((match, reason), (d.Read(d.View.MatchText), d.Read(d.View.CreditText)));
    });

    [Fact]
    public void Details_ClaimNoNegativeSpace() => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("2", "0", "1");
        d.Press(d.View.EstimateButton);
        Assert.Equal("Short by: 1,116,691,497 B\nFree after the download: Not possible", string.Join("\n", d.Details().Split('\n').TakeLast(2)));
    });

    [Theory]
    [InlineData("FileBox")]
    [InlineData("HereBox")]
    [InlineData("FreeBox")]
    public void Edit_RemovesTheResultAtOnce(string box) => Desk.Use(d => {
        d.Choose("Developer");
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        string before = d.Read(d.View.AmountText);
        d.TypeInto(d.Box(box), "1");
        Assert.Equal(("1 GiB", "no result", "The sizes changed. Choose Update estimate to see the new result.", "Update estimate", ""),
            (before, d.Answer(), d.Status, (string)d.View.EstimateButton.Content, d.Details()));
    });

    [Fact]
    public void Label_NamesThePlanAndChangesNoNumber() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        object plan = d.Session.Words;
        string label = "Qwen3-Coder-30B-A3B-Instruct-Q4_K_M-00001-of-00002 for the second computer today"[..80];
        d.Set(d.View.LabelBox, label);
        Assert.Equal((label, "1 GiB", 80), (d.Read(d.View.TitleText), d.Read(d.View.AmountText), d.View.LabelBox.MaxLength));
        Assert.Same(plan, d.Session.Words);
        Assert.Empty(d.CutTexts());
        d.Set(d.View.LabelBox, "  ");
        Assert.Equal("Plan a download", d.Read(d.View.TitleText));
    });

    [Fact]
    public void Estimate_NamesEveryFieldThatIsWrong() => Desk.Use(d => {
        d.Press(d.View.EstimateButton);
        Assert.Equal(
            "FileBox: Type the file size, for example 4.7 GiB.\n" +
            "HereBox: Type 0 for a new file, or the size that is already here.\n" +
            "FreeBox: Type the free space, for example 120 GiB.", d.Errors);
        Assert.Equal(("Check 3 fields. The reason is below each field.", "FileBox", "no result"), (d.Status, d.Focus, d.Answer()));
    });

    [Theory]
    [InlineData("0", "0", "8", "FileBox: The file size must be more than 0.")]
    [InlineData("4", " ", "8", "HereBox: Type 0 for a new file, or the size that is already here.")]
    [InlineData("4", "-1", "8", "HereBox: Type digits, such as 4.7 or 700 MiB. Use no signs and no grouping marks.")]
    [InlineData("1,024", "0", "8", "FileBox: Type digits, such as 4.7 or 700 MiB. Use no signs and no grouping marks.")]
    [InlineData("4", "0", "5 gib", "FreeBox: Use B, KiB, MiB or GiB, spelled like this.")]
    [InlineData("1.5 B", "0", "8", "FileBox: Use whole numbers for B, and at most 9 digits after the decimal sign for the other units.")]
    [InlineData("8589934592", "0", "8", "FileBox: This is too large. The limit is 9,223,372,036,854,775,807 B.")]
    [InlineData("4", "0", "00000000000000000000000000000000000000000000000000000000000000008", "FreeBox: Use at most 64 characters.")]
    public void Estimate_GivesTheReasonByTheField(string file, string here, string free, string error) => Desk.Use(d => {
        d.Fill(file, here, free);
        d.Press(d.View.EstimateButton);
        Assert.Equal((error, "Check 1 field. The reason is below the field.", error.Split(':')[0]), (d.Errors, d.Status, d.Focus));
    });

    [Fact]
    public void Retry_NeedsOnlyTheWrongField() => Desk.Use(d => {
        d.Fill("4", "", "x");
        d.Press(d.View.EstimateButton);
        string two = d.Status;
        d.Set(d.View.HereBox, "3");
        string one = d.Status;
        d.Set(d.View.FreeBox, "8");
        string none = d.Status;
        d.Hit(d.View.FreeBox, Key.Enter);
        Assert.Equal(("Check 2 fields. The reason is below each field.", "Check 1 field. The reason is below the field.", "No estimate yet. Type three sizes, then choose Estimate space.", "1 GiB", ""),
            (two, one, none, d.Read(d.View.AmountText), d.Errors));
    });

    [Fact]
    public void Clear_EmptiesThePlanAndNothingElse() => Desk.Use(d => {
        d.Choose("Developer");
        d.UseColors("Daylight", "#336699");
        d.Fill("4", "3", "8");
        d.Set(d.View.LabelBox, "My model");
        d.Press(d.View.EstimateButton);
        string look = d.Look();
        d.Press(d.View.ClearButton);
        Assert.Equal((" |  |  |  | selected 0+0 | The plan is empty | colors closed | canvas #F7F5EE", "no result", "Estimate space", "FileBox"),
            (d.Kept(), d.Answer(), (string)d.View.EstimateButton.Content, d.Focus));
        Assert.Equal((look, true), (d.Look(), d.View.DeveloperOption.IsChecked == true));
        d.TypeInto(d.View.FileBox, "4");
        Assert.Equal("No estimate yet. Type three sizes, then choose Estimate space.", d.Status);
    });

    [Theory]
    [InlineData("12\r\n34", "12 34")]
    [InlineData("12\x2028" + "34", "12 34")]
    [InlineData("700 MiB\r\n", "700 MiB")]
    [InlineData("4.7", "4.7")]
    public void Paste_NeverMakesAnotherNumber(string clip, string kept) => Desk.Use(d => {
        string file = d.Paste(d.View.FileBox, clip), here = d.Paste(d.View.HereBox, clip), free = d.Paste(d.View.FreeBox, clip);
        Assert.Equal((kept, kept, kept), (file, here, free));
        Assert.Equal((0, 0, 0), (d.View.FileBox.MaxLength, d.View.HereBox.MaxLength, d.View.FreeBox.MaxLength));
    });

    [Fact]
    public void Fields_ShowTheBytesThatForgeRead() => Desk.Use(d => {
        d.Fill("4", "3 GiB", "1.5");
        d.Press(d.View.EstimateButton);
        Assert.Equal(("Counts as 4,294,967,296 B.", "Counts as 3,221,225,472 B.", "Counts as 1,610,612,736 B."),
            (d.Read(d.View.FileNote), d.Read(d.View.HereNote), d.Read(d.View.FreeNote)));
        d.TypeInto(d.View.FreeBox, "1");
        Assert.Equal("A number alone is GiB.", d.Read(d.View.FileNote));
    });

    [Fact]
    public void Culture_TakesItsDecimalSignAndNoGrouping() => Desk.Use(d => {
        d.Fill("1.234", "0", "1,5");
        d.Press(d.View.EstimateButton);
        Assert.Equal(("Counts as 1.324.997.411 B.", "Counts as 1.610.612.736 B.", "1,24 GiB", "Enough space. At least 272,38 MiB stays free after the download."),
            (d.Read(d.View.FileNote), d.Read(d.View.FreeNote), d.Read(d.View.AmountText), d.Status));
        d.Fill("1.234,5", "0", "");
        d.Press(d.View.EstimateButton);
        Assert.Equal("FileBox: Type digits, such as 4,7 or 700 MiB. Use no signs and no grouping marks.\nFreeBox: Type the free space, for example 120 GiB.", d.Errors);
    }, culture: "de-DE");

    [Fact]
    public void Help_NamesAnyDecimalSign() {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.NumberFormat.NumberDecimalSeparator = "\x066B";
        Assert.Contains("Use a period or \x066B as the decimal sign", FieldWords.Rules(culture));
    }

    [Theory]
    [InlineData("en-US", "a period")]
    [InlineData("de-DE", "a period or a comma")]
    public void Help_StatesTheRules(string culture, string sign) => Desk.Use(d => {
        string closed = d.Read(d.View.HelpText);
        d.Press(d.View.HelpButton);
        Assert.Equal(("(hidden)",
            $"A number alone counts as GiB. You can add B, KiB, MiB or GiB, spelled like this. Use {sign} as the decimal sign, with digits on both sides, and no grouping marks. " +
            "B takes whole numbers only. Forge rounds a part of a byte up for the file, and down for the other two sizes. It adds 2% to the bytes that are left, as space to keep free at the start."),
            (closed, d.Read(d.View.HelpText)));
    }, culture: culture);
}
