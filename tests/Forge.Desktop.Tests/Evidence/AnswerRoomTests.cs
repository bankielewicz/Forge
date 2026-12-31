using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Forge.Core;
using Xunit;

namespace Forge.Desktop.Tests;

// The room that the labels above two answers really get, against the room that their words need.
public class AnswerRoomTests {
    // The tolerance of the other layout checks. Layout rounding can take a part of a pixel.
    private const double Slack = 1;

    [Theory]
    [InlineData(false, "FirstActive", "SecondActive")]
    [InlineData(true, "SecondActive", "FirstActive")]
    public void Labels_HaveTheirWholeWidthBesideTheButton(bool usesOther, string active, string inactive) {
        EvidenceProject project = new EvidenceProject().Ask().Review();
        SavedCase saved = project.Save();
        Assert.Null(project.Second());
        if (usesOther) Assert.Null(project.Session.UseOtherProfile());
        EvidenceHost.Use(project, h => {
            h.Saved = saved;
            h.Show();
            Assert.Equal((true, false), (h.IsShown(active), h.IsShown(inactive)));

            // Below each other, the narrowest cards beside each other, a wide page, and the way back.
            foreach ((double width, double height, bool beside) in new[] { (984.0, 601.0, false), (1024, 670, true), (1920, 1080, true), (1024, 670, true), (984, 601, false) }) {
                h.Resize(width, height);
                Rect first = h.Place("FirstCard"), second = h.Place("SecondCard");
                Assert.True(beside ? second.Left >= first.Right : second.Top >= first.Bottom, $"The cards have another order at {width}.");
                Assert.Equal(("Concise answer", "Explain answer"), (h.Read("FirstTitle"), h.Read("SecondTitle")));
                Assert.Equal(("Active profile", "(hidden)"), (h.Read(active), h.Read(inactive)));
                Assert.Empty(Faults(h, "First", width).Concat(Faults(h, "Second", width)));
                Assert.Empty(h.TakeIntents());
                h.Press("FirstPassageButton");
                h.Press("SecondPassageButton");
                Assert.Equal(new object[] { project.State.Answer!, project.State.OtherAnswer! }, h.TakeIntents());
            }
        });
    }

    // Labels with too little room, parts outside their card or the page, and parts on top of each other.
    private static List<string> Faults(EvidenceHost h, string card, double width) {
        var faults = new List<string>();
        Rect edge = h.Place(card + "Card");
        if (edge.Left < -Slack || edge.Right > width + Slack) faults.Add($"{card}Card leaves the page at {width}.");

        Button button = h.Get<Button>(card + "PassageButton");
        TextBlock words = Assert.Single(Desk.All<TextBlock>(button), Desk.Shown);
        var parts = new List<(string Name, Rect Place)> { (button.Name, h.Place(button)) };
        var labels = new List<(string Name, TextBlock Text)> { (button.Name, words) };
        foreach (string name in new[] { card + "Title", card + "Active" }.Where(h.IsShown)) {
            TextBlock text = h.Get<TextBlock>(name);
            Rect at = h.Place(text);
            // The words can reach farther than the box of a label that is too narrow.
            parts.Add((name, new Rect(at.Left, at.Top, Math.Max(at.Width, Natural(text).Width), at.Height)));
            labels.Add((name, text));
        }

        foreach ((string name, TextBlock text) in labels) {
            Size need = Natural(text);
            Rect slot = LayoutInformation.GetLayoutSlot(text);
            double room = slot.Width - text.Margin.Left - text.Margin.Right - text.Padding.Left - text.Padding.Right;
            double tall = slot.Height - text.Margin.Top - text.Margin.Bottom - text.Padding.Top - text.Padding.Bottom;
            if (room < need.Width - Slack || tall < need.Height - Slack) faults.Add($"{name} has {room:0.0} by {tall:0.0} at {width} and needs {need.Width:0.0} by {need.Height:0.0}.");
        }
        for (int i = 0; i < parts.Count; i++) {
            Rect at = parts[i].Place;
            if (at.Left < edge.Left - Slack || at.Right > edge.Right + Slack || at.Top < edge.Top - Slack || at.Bottom > edge.Bottom + Slack) faults.Add($"{parts[i].Name} leaves its card at {width}.");
            foreach ((string name, Rect other) in parts.Skip(i + 1)) {
                Rect both = Rect.Intersect(at, other);
                if (!both.IsEmpty && both.Width > Slack && both.Height > Slack) faults.Add($"{parts[i].Name} and {name} overlap at {width}.");
            }
        }
        return faults;
    }

    // The words in one row with the real font of the label, and without its margin.
    private static Size Natural(TextBlock text) {
        var alone = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontStyle = text.FontStyle, FontWeight = text.FontWeight, FontStretch = text.FontStretch };
        alone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return alone.DesiredSize;
    }
}
