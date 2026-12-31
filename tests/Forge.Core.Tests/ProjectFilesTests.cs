using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Forge.Core.Tests;

// The rules for one file, with a Windows that says what the test wants. Real files are in FileRouteTests and NativeFilesTests.
public class ProjectFilesTests {
    private const string Wsl = "\\\\?\\UNC\\wsl.localhost\\Ubuntu\\";
    private readonly PretendFiles _windows = new();

    [Fact]
    public void ReadSource_LooksAtEachStepOfAWslPathBeforeItReads() {
        FileReference place = FileReference.ReadWsl("Ubuntu", "/home/Me/Notes.md", ".md");
        _windows.Add(place, "One\nTwo\n");
        SourceSnapshot source = new ProjectFiles(_windows).ReadSource(place);
        Assert.Equal(("Ubuntu", "/home/Me", "Notes.md", "One|Two"), (source.Reference.Distribution, source.Reference.Folder, source.Name, string.Join('|', source.Lines)));
        Assert.Equal(new[] { "look " + Wsl, "look " + Wsl + "home", "look " + Wsl + "home\\Me", "look " + Wsl + "home\\Me\\Notes.md", "read " + Wsl + "home\\Me\\Notes.md" }, _windows.Steps);
        Assert.Equal(0, _windows.Open);
    }

    [Theory]
    [InlineData("a link", ProjectProblem.NotAPlainFile)]
    [InlineData("a link of Linux", ProjectProblem.NotAPlainFile)]
    [InlineData("a pipe", ProjectProblem.NotAPlainFile)]
    [InlineData("a device", ProjectProblem.NotAPlainFile)]
    [InlineData("a link above", ProjectProblem.FolderIsLink)]
    [InlineData("only online", ProjectProblem.FileNotOnComputer)]
    [InlineData("a second name", ProjectProblem.FileHasOtherNames)]
    [InlineData("no identity", ProjectProblem.FileNotVerified)]
    [InlineData("no final place", ProjectProblem.FileNotVerified)]
    [InlineData("no owner", ProjectProblem.FileNotVerified)]
    [InlineData("another place", ProjectProblem.PathNotExact)]
    [InlineData("another file", ProjectProblem.FileNotVerified)]
    [InlineData("it grew", ProjectProblem.FileInUse)]
    [InlineData("it was written", ProjectProblem.FileInUse)]
    [InlineData("a new owner", ProjectProblem.FileInUse)]
    [InlineData("a network drive", ProjectProblem.PathNotLocal)]
    [InlineData("no drive", ProjectProblem.FileNotFound)]
    [InlineData("an unknown drive", ProjectProblem.FileNotVerified)]
    [InlineData("no access", ProjectProblem.FileNotAllowed)]
    [InlineData("an error", ProjectProblem.FileNotVerified)]
    public void ReadSource_NamesWhatWindowsDoesNotProve(string kind, ProjectProblem wanted) {
        FileReference place = FileReference.Read("C:\\Shop\\Returns.md", ".md");
        PretendFile file = _windows.Add(place, "One\n");
        var files = new ProjectFiles(_windows);
        Assert.Equal("One", Assert.Single(files.ReadSource(place).Lines));
        switch (kind) {
            case "a link": file.Facts = file.Facts with { Attributes = FileAttributes.ReparsePoint, Tag = 0xA000000C }; break;
            case "a link of Linux": file.Facts = file.Facts with { Attributes = FileAttributes.ReparsePoint, Tag = 0xA000001D }; break;
            case "a pipe": file.Facts = file.Facts with { Attributes = FileAttributes.ReparsePoint, Tag = 0x80000024 }; break;
            case "a device": file.Facts = file.Facts with { IsDisk = false }; break;
            case "a link above": Change(@"\\?\C:\Shop", facts => facts with { Attributes = FileAttributes.Directory | FileAttributes.ReparsePoint, Tag = 0xA0000003 }); break;
            case "only online": file.Facts = file.Facts with { Attributes = FileAttributes.ReparsePoint | (FileAttributes)0x400000, Tag = 0x9000601A }; break;
            case "a second name": file.Facts = file.Facts with { Links = 2 }; break;
            case "no identity": file.Facts = file.Facts with { Identity = "" }; break;
            case "no final place": file.Facts = file.Facts with { FinalPath = "" }; break;
            case "no owner": file.Facts = file.Facts with { Owner = "" }; break;
            case "a new owner": file.When = step => { if (step == "bytes") file.Facts = file.Facts with { Owner = "owner 2" }; }; break;
            case "another place": file.Facts = file.Facts with { FinalPath = "\\\\?\\D:\\Shop\\Returns.md" }; break;
            case "another file": file.When = step => { if (step == "read") file.Facts = file.Facts with { Identity = "volume 1, another file" }; }; break;
            case "it grew": file.When = step => { if (step == "bytes") file.Facts = file.Facts with { Size = 5 }; }; break;
            case "it was written": file.When = step => { if (step == "bytes") file.Facts = file.Facts with { Written = 101 }; }; break;
            case "a network drive": _windows.Drive = DriveType.Network; break;
            case "no drive": _windows.Drive = DriveType.NoRootDirectory; break;
            case "an unknown drive": _windows.Drive = DriveType.Unknown; break;
            case "no access": file.Error = 5; break;
            case "an error": file.Error = 1117; break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        Assert.Equal((wanted, 0), (Refused(() => files.ReadSource(place)), _windows.Open));
    }

    [Theory]
    [InlineData(53)]
    [InlineData(67)]
    public void ReadSource_NamesAMissingDistribution(int error) {
        FileReference place = FileReference.ReadWsl("Ubuntu", "/Notes.md", ".md");
        _windows.Add(place, "One\n");
        _windows[Wsl].Error = error;
        Assert.Equal(ProjectProblem.DistributionNotFound, Refused(() => new ProjectFiles(_windows).ReadSource(place)));
    }

    [Fact]
    public void ReadSource_TakesAFileThatACloudFolderKeepsHere() {
        FileReference place = FileReference.Read("C:\\Shop\\Returns.md", ".md");
        PretendFile file = _windows.Add(place, "One\n");
        file.Facts = file.Facts with { Attributes = FileAttributes.ReparsePoint, Tag = 0x9000601A };
        Change(@"\\?\C:\Shop", facts => facts with { Attributes = FileAttributes.Directory | FileAttributes.ReparsePoint, Tag = 0x9000601A });
        Assert.Equal("One", Assert.Single(new ProjectFiles(_windows).ReadSource(place).Lines));
    }

    [Fact]
    public void ReadSource_KeepsTheNameAsItIsOnTheDisk() {
        FileReference typed = FileReference.Read("c:\\shop\\returns.md", ".md"), linux = FileReference.ReadWsl("Ubuntu", "/shop/returns.md", ".md");
        PretendFile file = _windows.Add(typed, "One\n"), other = _windows.Add(linux, "One\n");
        file.Facts = file.Facts with { FinalPath = "\\\\?\\C:\\Shop\\Returns.md" };
        other.Facts = other.Facts with { FinalPath = Wsl + "shop\\Returns.md" };
        FileReference kept = new ProjectFiles(_windows).ReadSource(typed).Reference;
        Assert.Equal(("C:\\Shop", "Returns.md"), (kept.Folder, kept.Name));
        Assert.Equal(ProjectProblem.PathNotExact, Refused(() => new ProjectFiles(_windows).ReadSource(linux)));
    }

    [Theory]
    [InlineData("no room", ProjectProblem.CaseNotSaved)]
    [InlineData("other bytes", ProjectProblem.CaseNotSaved)]
    [InlineData("another place", ProjectProblem.PathNotExact)]
    [InlineData("no access", ProjectProblem.FileNotAllowed)]
    [InlineData("nothing", null)]
    public void SaveCase_KeepsAWholeFileOrNone(string kind, ProjectProblem? wanted) {
        FileReference place = FileReference.Read("C:\\Shop\\lamp.forgecase", ".forgecase");
        _windows.AddFolders(place);
        _windows.Made = file => {
            if (kind == "another place") file.Facts = file.Facts with { FinalPath = "\\\\?\\D:\\lamp.forgecase" };
            if (kind == "no access") file.Error = 5;
            file.When = step => {
                if (step != "written") return;
                if (kind == "no room") throw new IOException("There is no room.");
                if (kind == "other bytes") file.Bytes[0]++;
            };
        };
        ProjectProblem? problem = null;
        try {
            new ProjectFiles(_windows).SaveCase(place, "{ }");
        } catch (ProjectRefusal refusal) {
            problem = refusal.Problem;
        }
        Assert.Equal((wanted, wanted is null, 0), (problem, _windows.Has(place.OpenPath), _windows.Open));
        if (wanted is null) Assert.Equal("{ }", string.Concat(_windows[place.OpenPath].Bytes.Select(b => (char)b)));
    }

    private void Change(string path, Func<NativeFacts, NativeFacts> change) => _windows[path].Facts = change(_windows[path].Facts);

    private static ProjectProblem Refused(Action step) => Assert.Throws<ProjectRefusal>(step).Problem;
}
