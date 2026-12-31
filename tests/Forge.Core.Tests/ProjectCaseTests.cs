using System;
using System.Text;
using Xunit;

namespace Forge.Core.Tests;

// The text of a case. Which files it may come from and go to is in CaseRouteTests.
public class ProjectCaseTests {
    private const string Hash = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    [Fact]
    public void Text_IsSmallAndPlain() {
        ProjectCase one = new(FileReference.ReadWsl("Ubuntu", "/home/me/Notes.md", ".md"), Hash, "How \"long\"?", "30 days.\nThen a repair.", 1, 2, AnswerProfile.Explain);
        Assert.Equal("""
            {
              "forgeCase": 1,
              "question": "How \"long\"?",
              "expectedAnswer": "30 days.\nThen a repair.",
              "source": {
                "place": "wsl",
                "distribution": "Ubuntu",
                "folder": "/home/me",
                "name": "Notes.md",
                "sha256": "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff",
                "firstLine": 1,
                "lastLine": 2
              },
              "profile": "explain"
            }

            """.ReplaceLineEndings("\n"), one.ToText());
        Assert.Equal(one.ToText(), ProjectCase.Read(Encoding.UTF8.GetBytes(one.ToText())).ToText());
    }

    // Each letter of the first text takes three bytes, and each pair of the second one is written as twelve.
    [Theory]
    [InlineData(0x20AC, 0)]
    [InlineData(0xD83D, 0xDE00)]
    public void Read_TakesTheLargestCaseAgain(int first, int second) {
        string pair = second == 0 ? new string((char)first, 2) : new string(new[] { (char)first, (char)second });
        string folder = "C:\\" + Repeat(pair, 980), text = Repeat(pair, ProjectLimits.QuestionCharacters), answer = Repeat(pair, ProjectLimits.ExpectedAnswerCharacters);
        ProjectCase large = new(FileReference.Read(folder + "\\a.md", ".md"), Hash, text, answer, 1, ProjectLimits.SourceLines, AnswerProfile.Concise);
        byte[] bytes = Encoding.UTF8.GetBytes(large.ToText());
        Assert.InRange(bytes.Length, 3 * (ProjectLimits.QuestionCharacters + ProjectLimits.ExpectedAnswerCharacters), ProjectLimits.CaseBytes);
        ProjectCase again = ProjectCase.Read(bytes);
        Assert.Equal((text, answer, folder), (again.Question, again.ExpectedAnswer, again.Source.Folder));
    }

    private static string Repeat(string pair, int characters) {
        StringBuilder all = new();
        while (all.Length < characters) all.Append(pair);
        return all.ToString();
    }
}
