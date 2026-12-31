using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Forge.Core;
using Forge.Core.Tests;
using Xunit;
using Shape = System.Windows.Shapes.Path;

namespace Forge.Desktop.Tests;

public class HomeViewTests {
    private const string First = "Choose a file, ask a local model and check the passage it used.";
    private const string Limits = "Limits: One .md or .txt file, up to 32 KiB and 400 lines. A question has up to 2000 characters.";
    private static readonly string[] Layouts = { "Simple", "Normal", "Developer" };
    private static readonly (double Width, double Height)[] Sizes = { (984, 601), (1120, 670), (1344, 861), (1920, 1080) };

    [Theory]
    [InlineData("Simple", "")]
    [InlineData("Normal", "")]
    [InlineData("Developer", "Profile: Concise\nServer: 127.0.0.1:8080, not checked\n" + Limits)]
    public void NewProject_StartsWithOneAction(string layout, string facts) => HomeHost.Home((h, home) => {
        h.Show(home, HomeSamples.Empty, layout);
        Assert.Equal("Ask about a file, Open a case, Plan a download", h.Labels());
        Assert.False(h.Sees("StartOverButton"), "There is nothing to start over.");
        Assert.Equal(("Ask about a file", First, facts), (h.Read("TitleText"), h.Read("StatusText"), h.Facts()));
        Assert.Equal("PrimaryButton", string.Join(" ", h.Buttons().Where(button => Desk.Hex(Desk.Face(button)?.Background) == h.Color("AccentBrush")).Select(button => button.Name)));
    });

    [Theory]
    [InlineData("PrimaryButton", "Project")]
    [InlineData("OpenCaseButton", "OpenCase")]
    [InlineData("PlanButton", "Calculator")]
    public void Action_GivesItsPlaceOnce(string button, string place) => HomeHost.Home((h, home) => {
        List<string> chosen = Listen(home);
        foreach (ProjectState state in new[] { HomeSamples.Empty, HomeSamples.Answered }) {
            h.Show(home, state);
            foreach (string way in new[] { "Click", "Enter", "Space" }) {
                chosen.Clear();
                h.Act(button, way);
                Assert.Equal((way, place), (way, string.Join(", ", chosen)));
            }
        }
    });

    // The window decides what happens then. Until it shows another state, the work stays as it is.
    [Theory]
    [InlineData("Click")]
    [InlineData("Enter")]
    [InlineData("Space")]
    public void StartOver_OnlyTellsTheWish(string way) => HomeHost.Home((h, home) => {
        List<string> chosen = Listen(home);
        foreach (string layout in Layouts) {
            h.Show(home, HomeSamples.Answered, layout);
            (string, string, string, string) before = (h.Labels(), h.Read("TitleText"), h.Read("StatusText"), h.Facts());
            chosen.Clear();
            h.Act("StartOverButton", way);
            Assert.Equal(new[] { "start over" }, chosen);
            Assert.Equal(before, (h.Labels(), h.Read("TitleText"), h.Read("StatusText"), h.Facts()));
            h.Act("PrimaryButton", way);
            Assert.Equal(new[] { "start over", "Project" }, chosen);
            h.Show(home, HomeSamples.Empty, layout);
            Assert.Equal(("Ask about a file, Open a case, Plan a download", 2), (h.Labels(), chosen.Count));
        }
    });

    [Fact]
    public void Redraw_ChoosesNothing() => HomeHost.Home((h, home) => {
        List<string> chosen = Listen(home);
        foreach (string layout in Layouts) {
            foreach ((double width, double height) in Sizes) {
                h.Resize(width, height);
                h.Show(home, HomeSamples.Answered, layout);
                h.FocusOn(home.EntryPoint);
            }
        }
        Assert.Empty(chosen);
        h.Act("PlanButton", "Click");
        Assert.Equal(new[] { "Calculator" }, chosen);
    });

    [Fact]
    public void Work_TurnsTheSameButtonIntoResume() => HomeHost.Home((h, home) => {
        (string What, ProjectState State, bool Other, string Label)[] cases = {
            ("nothing", HomeSamples.Empty, false, "Ask about a file"),
            ("a blank question", new() { Question = " \r\n" }, false, "Ask about a file"),
            ("only a checked server", new() { Server = HomeSamples.Server() }, false, "Ask about a file"),
            ("a question", new() { Question = "Why?" }, false, "Resume project"),
            ("a typed path", HomeSamples.Empty, true, "Resume project"),
            ("a file", new() { Source = HomeSamples.Source() }, false, "Resume project"),
            ("a case", new() { Case = HomeSamples.Case(), Question = HomeSamples.Question }, false, "Resume project"),
            ("an answer", new() { Answer = HomeSamples.Answer() }, false, "Resume project"),
            ("a running step", new() { Work = ProjectWork.Checking }, false, "Resume project")
        };
        foreach ((string what, ProjectState state, bool other, string label) in cases) {
            h.Show(home, HomeSamples.Empty);
            h.FocusOn(home.EntryPoint);
            Button before = h.Get<Button>("PrimaryButton");
            h.Show(home, state, hasOtherInput: other);
            Button after = h.Get<Button>("PrimaryButton");
            Assert.Equal((what, label, "PrimaryButton", true), (what, h.NameOf(after), h.Focus, before == after && after == home.EntryPoint));
            bool isWork = label == "Resume project";
            Assert.Equal((what, isWork ? "Your project" : "Ask about a file", isWork), (what, h.Read("TitleText"), h.Sees("StartOverButton")));
        }
    });

    [Fact]
    public void Status_SaysWhatIsTrueNow() => HomeHost.Home((h, home) => {
        ProjectState asked = new() { Source = HomeSamples.Source(), Question = HomeSamples.Question }, answered = HomeSamples.Answered;
        ProjectState opened = new() { Case = HomeSamples.Case(), Question = HomeSamples.Question };
        CaseDraft draft = new(HomeSamples.Case());
        (ProjectState State, string Status)[] cases = {
            (answered with { Work = ProjectWork.Choosing }, "Forge is reading the file."),
            (answered with { Work = ProjectWork.Checking }, "Forge is checking the local server."),
            (answered with { Work = ProjectWork.Reviewing }, "Forge is preparing the review."),
            (answered with { Work = ProjectWork.Sending }, "Forge is asking the local model. Open the project to stop it."),
            (answered with { Work = ProjectWork.Saving }, "Forge is saving the case."),
            (answered with { Work = ProjectWork.Opening }, "Forge is opening the case."),
            (new() { Question = "Why?" }, "Your work is kept. Choose a file next."),
            (new() { Source = HomeSamples.Source() }, "The file is ready. Write a question next."),
            (new() { Source = HomeSamples.Source(), Question = "  " }, "The file is ready. Write a question next."),
            (asked, "Check the local server next."),
            (asked with { Server = HomeSamples.Server() }, "Ready to review the request."),
            (asked with { ToSend = HomeSamples.Review() }, "A request waits for your decision."),
            (answered, "An answer is ready. Check the passage it used."),
            (answered with { PassageSeen = true }, "You opened the passage of the answer."),
            (answered with { PassageSeen = true, ToSave = draft, CaseReviewed = true }, "A case waits for you to save it."),
            (answered with { PassageSeen = true, CaseReviewed = true }, "You reviewed a case for the answer."),
            (answered with { OtherAnswer = HomeSamples.Answer(profile: AnswerProfile.Explain) }, "Two answers are ready to compare."),
            (answered with { Source = null }, "The file changed. Choose it again before you ask again."),
            (opened, "A case is open. Choose its file again to ask."),
            (opened with { Source = HomeSamples.Source() }, "The chosen file has the same content as in the case."),
            (opened with { Source = HomeSamples.Source(text: "Other\n") }, "The chosen file changed since the case."),
            (opened with { Source = HomeSamples.Source(@"C:\Shop\Other.md") }, "The chosen file is not the file of the case.")
        };
        List<string> shown = new();
        foreach ((ProjectState state, _) in cases) {
            h.Show(home, state);
            shown.Add(h.Read("StatusText"));
        }
        Assert.Equal(cases.Select(each => each.Status), shown);
        h.Show(home, HomeSamples.Empty, hasOtherInput: true);
        Assert.Equal("Your work is kept. Choose a file next.", h.Read("StatusText"));
    });

    // Real steps of a session with files and a server that exist only in this test.
    [Fact]
    public async Task Status_FollowsARealProject() {
        PretendFiles files = new();
        PretendLlama llama = new();
        FileReference place = ProjectFiles.Source(HomeSamples.PolicyPath);
        PretendFile file = files.Add(place, HomeSamples.Text);
        TimeSpan time = TimeSpan.FromSeconds(10);
        ProjectSession session = new(new ProjectFiles(files), new ModelServer(llama.Connect, time, time), time);
        List<ProjectState> states = new();
        session.Changed += (_, _) => states.Add(session.State);

        List<ProjectProblem?> problems = new() { await session.ChooseFileAsync(HomeSamples.PolicyPath) };
        session.SetQuestion(HomeSamples.Question);
        problems.Add(await session.CheckServerAsync());
        problems.Add(await session.ReviewAsync());
        problems.Add(await session.SendAsync(session.State.ToSend));
        file.Bytes = Encoding.UTF8.GetBytes(HomeSamples.Text.Replace("Five", "Nine"));
        problems.Add(await session.ReviewAsync());
        Assert.Equal(new ProjectProblem?[] { null, null, null, null, ProjectProblem.SourceChanged }, problems);

        (int, int) before = (files.Steps.Count, llama.Asked.Count);
        HomeHost.Home((h, home) => {
            List<string> shown = new();
            foreach (ProjectState state in states) {
                h.Show(home, state);
                shown.Add(h.Read("StatusText"));
            }
            Assert.Equal(new[] {
                "Forge is reading the file.", "The file is ready. Write a question next.", "Check the local server next.",
                "Forge is checking the local server.", "Ready to review the request.",
                "Forge is preparing the review.", "A request waits for your decision.",
                "Forge is asking the local model. Open the project to stop it.", "An answer is ready. Check the passage it used.",
                "Forge is preparing the review.", "The file changed. Choose it again before you ask again." }, shown);
        });
        Assert.Equal(before, (files.Steps.Count, llama.Asked.Count));
    }

    [Fact]
    public void Facts_GrowWithTheLayout() => HomeHost.Home((h, home) => {
        string hash = HomeSamples.Source().Sha256;
        h.Show(home, HomeSamples.Answered, "Simple");
        Assert.Equal("File: Policy.md", h.Facts());
        h.Show(home, HomeSamples.Answered, "Normal");
        Assert.Equal($"File: Policy.md\nQuestion: {HomeSamples.Question}\nModel: lamp-7b\nAnswer: Lines 3 to 4 of Policy.md", h.Facts());
        h.Show(home, HomeSamples.Answered, "Developer");
        Assert.Equal(
            $"File: Policy.md\nPlace: Windows\nFolder: C:\\Shop\nLength: 5 lines, 24 bytes\nFingerprint: {hash}\nQuestion: {HomeSamples.Question}\nProfile: Concise\n" +
            $"Server: 127.0.0.1:8080, checked\nModel: lamp-7b\nBuild: b8000-0a1b2c3d\nContext: 8192 tokens\nAnswer: Lines 3 to 4 of Policy.md\n{Limits}", h.Facts());
        h.Show(home, new() { Source = HomeSamples.WslSource(), Profile = AnswerProfile.Explain, Port = 9000 }, "Developer");
        Assert.Equal(
            $"File: Policy.md\nPlace: WSL, Ubuntu-D\nFolder: /home/me\nLength: 5 lines, 24 bytes\nFingerprint: {hash}\nProfile: Explain\n" +
            $"Server: 127.0.0.1:9000, not checked\n{Limits}", h.Facts());
    });

    // The next file and question can be there while the last answer still stands.
    [Fact]
    public void Facts_KeepTheAnswerWithItsOwnFile() => HomeHost.Home((h, home) => {
        h.Show(home, HomeSamples.Answered with { Source = HomeSamples.Source(@"C:\Shop\Next.md", "One"), Question = "And now?", Answer = HomeSamples.Answer(4, 4) });
        Assert.Equal("File: Next.md\nQuestion: And now?\nModel: lamp-7b\nAnswer: Line 4 of Policy.md", h.Facts());
        h.Show(home, new() { Case = HomeSamples.Case(), Question = HomeSamples.Question });
        Assert.Equal($"File: Policy.md, named by the case and not chosen yet\nQuestion: {HomeSamples.Question}", h.Facts());
    });

    // After a review the person can type a new question. Home must not call that one saved, and no answer correct.
    [Fact]
    public void Texts_ClaimNothingAboutASaveOrTheTruth() => HomeHost.Home((h, home) => {
        foreach (string layout in Layouts) {
            h.Show(home, HomeSamples.Answered with { PassageSeen = true, CaseReviewed = true, Question = "A new question" }, layout);
            Assert.Equal("You reviewed a case for the answer.", h.Read("StatusText"));
            string all = string.Join("\n", h.Texts().Select(text => text.Text));
            Assert.DoesNotContain("saved", all, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("correct", all, StringComparison.OrdinalIgnoreCase);
        }
    });

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void LongValues_StayWhole(string layout) => HomeHost.Home((h, home) => {
        string name = new string('w', 197) + ".md", model = new('m', 500), question = string.Concat(Enumerable.Repeat("Why is it so? ", 142)) + "Tell me now.";
        ProjectState state = new() { Source = HomeSamples.Source(@"C:\Shop\" + name), Question = question, Server = HomeSamples.Server(model) };
        foreach ((double width, double height) in Sizes) {
            h.Resize(width, height);
            h.Show(home, state, layout);
            string[] facts = h.Facts().Split('\n');
            Assert.Contains("File: " + name, facts);
            if (layout != "Simple") {
                Assert.Contains("Question: " + question, facts);
                Assert.Contains("Model: " + model, facts);
            }
            Assert.Empty(h.Misplaced());
        }
    });

    [Theory]
    [InlineData("Simple")]
    [InlineData("Normal")]
    [InlineData("Developer")]
    public void Actions_StayInPlaceAtEverySize(string layout) => HomeHost.Home((h, home) => {
        foreach (ProjectState state in new[] { HomeSamples.Empty, HomeSamples.Answered }) {
            List<string> trip = new();
            foreach ((double width, double height) in Sizes.Concat(Enumerable.Reverse(Sizes))) {
                h.Resize(width, height);
                h.Show(home, state, layout);
                Assert.Empty(h.Misplaced());
                double left = h.Place(h.Get<TextBlock>("TitleText")).Left;
                foreach (FrameworkElement part in new FrameworkElement[] { h.Get<TextBlock>("StatusText") }.Concat(h.Buttons())) Assert.Equal(left, h.Place(part).Left, 1.0);
                Assert.All(h.Buttons(), button => Assert.InRange(h.Place(button).Bottom + 4, 0, h.PageHeight));
                Assert.Equal(48, h.Get<Button>("PrimaryButton").ActualHeight, 1.0);
                Assert.All(h.Buttons(), button => Assert.True(button.ActualHeight >= 40, button.Name + " is too low."));
                trip.Add(string.Join(" ", h.Buttons().Select(button => h.Place(button).ToString(CultureInfo.InvariantCulture))));
            }
            Assert.Equal(trip, Enumerable.Reverse(trip));
        }
    });

    [Fact]
    public void Plates_GiveWayToTheActions() => HomeHost.Home((h, home) => {
        foreach (string layout in Layouts) {
            foreach ((double width, double plates) in new[] { (860.0, 0.0), (984, 260), (1344, 400), (984, 260), (860, 0) }) {
                h.Resize(width, 670);
                h.Show(home, HomeSamples.Empty, layout);
                Assert.Equal("PrimaryButton", h.Buttons().Select(button => button.Name).FirstOrDefault());
                Assert.Equal((width, plates > 0), (width, h.Sees("Art")));
                if (plates == 0) continue;
                Viewbox art = h.Get<Viewbox>("Art");
                Assert.Equal(plates, art.ActualWidth, 1.0);
                Assert.Contains(Desk.All<Shape>(art), path => Desk.Hex(path.Stroke) == h.Color("CopperBrush"));
                Assert.False(art.IsHitTestVisible);
            }
        }
    });

    [Fact]
    public void Keyboard_FollowsTheReadingOrder() => HomeHost.Home((h, home) => {
        foreach (string layout in Layouts) {
            h.Show(home, HomeSamples.Answered, layout);
            Button first = h.Get<Button>("PrimaryButton");
            Assert.Equal(("StartOverButton OpenCaseButton PlanButton", "PlanButton OpenCaseButton StartOverButton"), (h.Route(first, false), h.Route(first, true)));
            foreach (Button button in h.Buttons()) {
                bool before = h.HasRing(button);
                h.Pretend(button, "IsKeyboardFocused", true);
                Assert.Equal((button.Name, false, true), (button.Name, before, h.HasRing(button)));
                h.Pretend(button, "IsKeyboardFocused", false);
            }
            h.Show(home, HomeSamples.Empty, layout);
            Assert.Equal(("OpenCaseButton PlanButton", "PlanButton OpenCaseButton"), (h.Route(first, false), h.Route(first, true)));
        }
    });

    [Fact]
    public void Names_ExplainEachPart() => HomeHost.Home((h, home) => {
        const string open = "Read the facts of a reviewed case.", plan = "See if one download fits on your drive.";
        foreach (string layout in Layouts) {
            h.Show(home, HomeSamples.Answered, layout);
            Assert.Equal("Resume project, Start over, Open a case, Plan a download", h.Labels());
            Assert.Equal("Forge asks you before it lets this project go.", h.HelpOf(h.Get<Button>("StartOverButton")));
            Assert.Equal((open, plan), (h.HelpOf(h.Get<Button>("OpenCaseButton")), h.HelpOf(h.Get<Button>("PlanButton"))));
            Assert.Equal(layout == "Simple" ? ("(hidden)", "(hidden)") : (open, plan), (h.Read("OpenCaseNote"), h.Read("PlanNote")));
            Assert.Equal(AutomationHeadingLevel.Level1, AutomationProperties.GetHeadingLevel(h.Get<TextBlock>("TitleText")));
            TextBlock file = h.Texts().Single(text => text.Text == "Policy.md");
            Assert.Equal("File: Policy.md", h.NameOf(file));
        }
    });

    [Theory]
    [InlineData("Foundry", false)]
    [InlineData("Daylight", false)]
    [InlineData("Bench", false)]
    [InlineData("Foundry", true)]
    public void Colors_KeepEveryPartReadable(string theme, bool isHighContrast) => HomeHost.Home((h, home) => {
        h.Paint(Enum.Parse<Theme>(theme), isHighContrast);
        foreach (string layout in Layouts) {
            h.Show(home, HomeSamples.Answered, layout);
            Assert.Equal(4, h.Buttons().Count);
            Assert.Empty(h.Pale());
            foreach (Button button in h.Buttons()) {
                h.Pretend(button, "IsMouseOver", true);
                Assert.Empty(h.Pale());
                h.Pretend(button, "IsMouseOver", false);
            }
        }
    });

    private static List<string> Listen(HomeView home) {
        List<string> chosen = new();
        home.Chosen += target => chosen.Add(target.ToString());
        home.StartOverRequested += () => chosen.Add("start over");
        return chosen;
    }
}
