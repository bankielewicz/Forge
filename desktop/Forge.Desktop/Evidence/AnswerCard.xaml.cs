using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Forge.Core;

namespace Forge.Desktop;

// One answer with the lines that it names. The words themselves come from the window and stay in one place here.
internal sealed partial class AnswerCard : UserControl {
    // Both cards have the same parts, so each part gets the name of its card.
    public AnswerCard(string card, FrameworkElement answer) {
        InitializeComponent();
        Name = card + "Card";
        foreach (FrameworkElement part in new FrameworkElement[] { Title, Active, Lines, PassageButton, PassageNote, Numbers, PassageText }) part.Name = card + part.Name;
        Slot.Child = answer;
    }

    public ProjectAnswer? Answer { get; private set; }

    public bool HasPassage => PassagePart.Visibility == Visibility.Visible;

    // Another answer never keeps the lines of the one before.
    public void Show(ProjectAnswer? answer, bool isActive) {
        if (answer != Answer) {
            PassagePart.Visibility = Visibility.Collapsed;
            PassageText.Text = "";
        }
        Answer = answer;
        Visibility = answer is null ? Visibility.Collapsed : Visibility.Visible;
        if (answer is null) return;
        Title.Text = $"{answer.Profile} answer";
        Lines.Text = "Names " + LinesOf(answer.FirstLine, answer.LastLine).ToLowerInvariant();
        Active.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        PassageButton.Visibility = HasPassage ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(PassageButton, $"Show the passage for the {answer.Profile} answer");
    }

    public FrameworkElement ShowPassage(ProjectAnswer answer, Passage passage) {
        string named = LinesOf(answer.FirstLine, answer.LastLine);
        PassageNote.Text = answer.FirstLine == answer.LastLine
            ? $"{named} is in the file. Check that it supports the answer."
            : $"{named} are in the file. Check that they support the answer.";
        PassageText.Text = string.Join('\n', passage.Lines.Select(line => line.Text));
        AutomationProperties.SetName(PassageText, $"{answer.Profile} answer. {LinesOf(passage.Lines[0].Number, passage.Lines[^1].Number)} of {answer.Source.Name}. " +
            $"The answer names {named.ToLowerInvariant()}.");
        Numbers.Show(PassageText, passage.Lines);
        PassagePart.Visibility = Visibility.Visible;
        return PassageText;
    }

    internal static string LinesOf(int first, int last) => first == last ? $"Line {first}" : $"Lines {first} to {last}";
}
