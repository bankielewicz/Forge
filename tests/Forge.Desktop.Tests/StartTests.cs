using System.Reflection;
using System.Windows.Controls;
using Xunit;

namespace Forge.Desktop.Tests;

// The first moment of the window, and what a start costs.
public class StartTests {
    [Theory]
    [InlineData(Desk.Wide, Desk.Tall)]
    [InlineData(Desk.Narrow, Desk.Low)]
    public void Start_LeadsWithOneAction(double width, double height) => Desk.Start(d => {
        Button first = d.Part<Button>("PrimaryButton");
        Assert.Equal(("start page", "PrimaryButton", "PrimaryButton"), (d.At, d.MainActions(), d.Focus));
        Assert.Equal(("Ask about a file", "in view"), (d.NameOf(first), d.Where(first)));
        Assert.Equal((true, true, false), (d.Sees("OpenCaseButton"), d.Sees("PlanButton"), d.Sees("StartOverButton")));
        Assert.True(d.View.NormalOption.IsChecked, "The window does not start in the normal layout.");
    }, width, height);

    [Fact]
    public void Start_AsksTheComputerForNothing() => Desk.Start(d => {
        foreach (string layout in new[] { "Simple", "Developer", "Normal" }) d.Choose(layout);
        d.Resize(Desk.Narrow, Desk.Low);
        Assert.Equal(("start page", StandInComputer.Nothing, 1), (d.At, d.Computer.Uses, d.Computer.Projects.Count));
    });

    [Fact]
    public void CalculatorAlone_AsksTheComputerForNothing() => Desk.Use(d => {
        d.Fill("4", "3", "8");
        d.Press(d.View.EstimateButton);
        Assert.StartsWith("1 GiB", d.Answer());
        d.GoTo("HomeResult");
        Assert.Equal(("start page", "Ask about a file"), (d.At, d.NameOf(d.Part<Button>("PrimaryButton"))));
        Assert.Equal((StandInComputer.Nothing, 1), (d.Computer.Uses, d.Computer.Projects.Count));
    });

    [Fact]
    public void Version_IsTheFirstBeta() => Desk.Start(d => {
        string built = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        Assert.Equal(("0.1.0-beta.1", "Forge Desktop 0.1.0-beta.1"), (built, d.Read("VersionText")));
    });
}
