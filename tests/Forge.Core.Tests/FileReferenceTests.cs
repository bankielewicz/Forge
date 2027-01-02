using System;
using System.Linq;
using Xunit;

namespace Forge.Core.Tests;

// The text of a place alone. Nothing here opens a file.
public class FileReferenceTests {
    [Theory]
    [InlineData("C:\\Shop\\Returns.md", "Windows | C:\\Shop | Returns.md | \\\\?\\C:\\Shop\\Returns.md")]
    [InlineData("c:\\Returns.TXT", "Windows | c:\\ | Returns.TXT | \\\\?\\c:\\Returns.TXT")]
    [InlineData("D:\\A b\\c.d\\.md.md", "Windows | D:\\A b\\c.d | .md.md | \\\\?\\D:\\A b\\c.d\\.md.md")]
    [InlineData("\\\\wsl.localhost\\Ubuntu\\home\\me\\Notes.md", "Ubuntu | /home/me | Notes.md | \\\\?\\UNC\\wsl.localhost\\Ubuntu\\home\\me\\Notes.md")]
    [InlineData("\\\\WSL$\\Ubuntu-24.04\\Notes.md", "Ubuntu-24.04 | / | Notes.md | \\\\?\\UNC\\wsl.localhost\\Ubuntu-24.04\\Notes.md")]
    public void Read_KeepsTheExactPlace(string text, string wanted) => Assert.Equal(wanted, Told(FileReference.Read(text, ".txt", ".md")));

    [Theory]
    [InlineData("Ubuntu", "/home/me/Notes.md", "Ubuntu | /home/me | Notes.md | \\\\?\\UNC\\wsl.localhost\\Ubuntu\\home\\me\\Notes.md")]
    [InlineData("Debian", "/a.txt", "Debian | / | a.txt | \\\\?\\UNC\\wsl.localhost\\Debian\\a.txt")]
    public void ReadWsl_KeepsTheNativePath(string distribution, string path, string wanted) =>
        Assert.Equal(wanted, Told(FileReference.ReadWsl(distribution, path, ".txt", ".md")));

    [Theory]
    [InlineData("", ProjectProblem.PathNotFull)]
    [InlineData("\\Shop\\a.md", ProjectProblem.PathNotFull)]
    [InlineData("C:/Shop/a.md", ProjectProblem.PathNotExact)]
    [InlineData("C:/a.md", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop\\", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop.\\a.md", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop\\a.md.", ProjectProblem.PathNotExact)]
    [InlineData("C:\\aux\\a.md", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop\\com1.old.md", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop\\a<b.md", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop\\a\tb.md", ProjectProblem.PathNotExact)]
    [InlineData("C:\\Shop\\a.md\\b", ProjectProblem.FileTypeNotAllowed)]
    [InlineData("C:\\Shop\\md", ProjectProblem.FileTypeNotAllowed)]
    [InlineData("//server/share/a.md", ProjectProblem.PathNotLocal)]
    [InlineData("\\\\wsl.localhost\\Ubuntu", ProjectProblem.PathNotFull)]
    [InlineData("\\\\wsl.localhost.example\\Ubuntu\\a.md", ProjectProblem.PathNotLocal)]
    [InlineData("\\\\wsl.localhost\\Ubuntu\\home\\..\\a.md", ProjectProblem.PathNotExact)]
    public void Read_NamesWhyAPlaceIsNotExact(string text, ProjectProblem wanted) =>
        Assert.Equal(wanted, Assert.Throws<ProjectRefusal>(() => FileReference.Read(text, ".txt", ".md")).Problem);

    [Fact]
    public void Read_RefusesAPathThatIsTooLong() {
        string folder = "C:\\" + string.Join('\\', Enumerable.Repeat(new string('x', 99), 9)) + "\\";
        Assert.Equal(1000, (folder + new string('y', 1000 - folder.Length - 3) + ".md").Length);
        Assert.Equal(1000 - folder.Length, FileReference.Read(folder + new string('y', 1000 - folder.Length - 3) + ".md", ".md").Name.Length);
        Assert.Equal(ProjectProblem.PathNotExact, Assert.Throws<ProjectRefusal>(() => FileReference.Read(folder + new string('y', 1001 - folder.Length - 3) + ".md", ".md")).Problem);
    }

    [Theory]
    [InlineData("C:\\A\\B\\c.md", "\\\\?\\C:\\ | \\\\?\\C:\\A | \\\\?\\C:\\A\\B")]
    [InlineData("\\\\wsl$\\Ubuntu\\home\\c.md", "\\\\?\\UNC\\wsl.localhost\\Ubuntu\\ | \\\\?\\UNC\\wsl.localhost\\Ubuntu\\home")]
    public void Folders_AreAllTheFoldersAboveTheFile(string text, string wanted) =>
        Assert.Equal(wanted, string.Join(" | ", FileReference.Read(text, ".md").Folders()));

    // Windows finds a distribution by its name in any letter case. The person still sees the name as it was given.
    [Theory]
    [InlineData("ubuntu", "Ubuntu")]
    [InlineData("Ubuntu", "ubuntu")]
    [InlineData("UBUNTU-24.04", "Ubuntu-24.04")]
    public void At_TakesTheDistributionInAnyLetterCase(string given, string answered) {
        FileReference place = FileReference.ReadWsl(given, "/shop/Notes.md", ".md");
        FileReference? found = place.At(FileReference.ReadWsl(answered, "/shop/Notes.md", ".md").OpenPath);
        Assert.NotNull(found);
        Assert.Equal(Told(place), Told(found!));
    }

    [Theory]
    [InlineData("ubuntu", "Ubuntu")]
    [InlineData("Ubuntu", "ubuntu")]
    [InlineData("UBUNTU-24.04", "Ubuntu-24.04")]
    public void IsSamePlace_TakesTheDistributionInAnyLetterCase(string one, string other) =>
        Assert.True(FileReference.ReadWsl(one, "/shop/Notes.md", ".md").IsSamePlace(FileReference.ReadWsl(other, "/shop/Notes.md", ".md")));

    [Theory]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntu-24.04\\shop\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubunt\\shop\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Debian\\shop\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntu\\Shop\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntu\\shop\\notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntu\\shop\\Notes.md\\more")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntu\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntushop\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost.example\\Ubuntu\\shop\\Notes.md")]
    [InlineData("\\\\?\\UNC\\wsl.localhost\\Ubuntu")]
    [InlineData("\\\\?\\C:\\shop\\Notes.md")]
    [InlineData("")]
    public void At_TakesNoOtherPlaceOfLinux(string answered) => Assert.Null(FileReference.ReadWsl("ubuntu", "/shop/Notes.md", ".md").At(answered));

    [Theory]
    [InlineData("Ubuntu-24.04", "/shop/Notes.md")]
    [InlineData("Debian", "/shop/Notes.md")]
    [InlineData("ubuntu", "/Shop/Notes.md")]
    [InlineData("ubuntu", "/shop/notes.md")]
    [InlineData("ubuntu", "/shop/Notes.MD")]
    [InlineData("ubuntu", "/shop/old/Notes.md")]
    public void IsSamePlace_KeepsTheLettersAndTheFoldersOfLinux(string distribution, string path) {
        FileReference place = FileReference.ReadWsl("Ubuntu", "/shop/Notes.md", ".md"), other = FileReference.ReadWsl(distribution, path, ".md");
        Assert.Equal((false, false), (place.IsSamePlace(other), other.IsSamePlace(place)));
    }

    private static string Told(FileReference place) => string.Join(" | ", place.Distribution ?? "Windows", place.Folder, place.Name, place.OpenPath);
}
