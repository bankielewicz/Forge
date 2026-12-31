using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;

namespace Forge.Desktop.Tests;

public class AnswerDocumentTests {
    private const string Hostile = "</main></body><script>alert(1)</script><style>*{display:none}</style>"
        + "<img src=\"https://example.invalid/a.png\" onerror='x()'> <a href=\"file:///C:/a.txt\">open</a> &lt;b&gt; &amp; <!-- x";

    private static readonly AnswerColors Colors = new(Color.FromRgb(0xFA, 0xFA, 0xFA), Color.FromRgb(0x1B, 0x1E, 0x24), Color.FromRgb(0x9F, 0xD4, 0xFF));

    // The page is also well-formed XML, so another reader than the browser can say what is text and what is markup.
    private static XElement Read(string text) {
        string document = AnswerDocument.Write(text, Colors);
        Assert.StartsWith("<!DOCTYPE html>", document);
        return XDocument.Parse(document, LoadOptions.PreserveWhitespace).Root!;
    }

    private static XElement Answer(XElement page) => page.Descendants().Single(part => (string?)part.Attribute("id") == "answer");

    // Every element with its attributes, without the text.
    private static string[] Parts(XElement page) =>
        page.DescendantsAndSelf().Select(part => $"{part.Name} {string.Join(" ", part.Attributes())}").ToArray();

    [Theory]
    [InlineData("Assign urgent priority.", "Assign urgent priority.")]
    [InlineData("one\r\ntwo\rthree\nfour", "one\ntwo\nthree\nfour")]
    [InlineData("\n  first\tcolumn  \n\n", "\n  first\tcolumn  \n\n")]
    [InlineData("\u00A0\u00FC \u65E5\u672C \U0001F642", "\u00A0\u00FC \u65E5\u672C \U0001F642")]
    [InlineData(Hostile, Hostile)]
    public void Page_HoldsTheExactWordsAsText(string text, string expected) {
        XElement answer = Answer(Read(text));
        Assert.Equal(expected, answer.Value);
        Assert.Empty(answer.Elements());
        // HTML drops the first line end of these two.
        Assert.DoesNotContain(answer.Name.LocalName, new[] { "pre", "textarea" });
    }

    [Fact]
    public void Page_WithMarkupInTheWords_GetsNoNewPart() => Assert.Equal(Parts(Read("Assign urgent priority.")), Parts(Read(Hostile)));

    [Fact]
    public void Page_AllowsNoResourceAndNoScript() {
        XElement page = Read(Hostile);
        XElement rule = page.Descendants("meta").Single(part => (string?)part.Attribute("http-equiv") == "Content-Security-Policy");
        string[] parts = ((string)rule.Attribute("content")!).Split(';').Select(part => part.Trim()).Where(part => part.Length > 0).Order().ToArray();
        Assert.Equal(new[] { "base-uri 'none'", "default-src 'none'", "form-action 'none'", "style-src 'unsafe-inline'" }, parts);
        Assert.Empty(page.Descendants("script"));
    }

    [Fact]
    public void Page_TakesItsColorsAndWrapsLongWords() {
        string style = Read("Assign urgent priority.").Descendants("style").Single().Value;
        Assert.All(new[] { "#FAFAFA", "#1B1E24", "#9FD4FF", "white-space: pre-wrap", "overflow-wrap: anywhere" }, part => Assert.Contains(part, style));
        Assert.Equal(style, Read(Hostile).Descendants("style").Single().Value);
    }

    // A browser takes a page of at most 2 MiB. The largest reply fits in it, also when every letter needs an escape.
    [Fact]
    public void Page_WithTheLargestReply_IsWholeAndSmallEnough() {
        string text = new('"', 64 * 1024);
        Assert.Equal(text, Answer(Read(text)).Value);
        Assert.True(Encoding.Unicode.GetByteCount(AnswerDocument.Write(text, Colors)) < 2 * 1024 * 1024);
    }
}
