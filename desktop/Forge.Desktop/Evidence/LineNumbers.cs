using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Forge.Core;

namespace Forge.Desktop;

// The numbers beside the lines of a text. They are no part of the text, so a copy holds the exact lines only. A line can take more
// than one row, so each number asks the text where its line starts.
public sealed class LineNumbers : Canvas {
    // Marks the lines that the answer names, together with the bold numbers.
    private readonly Border _bar = new() { Width = 3, CornerRadius = new CornerRadius(1.5) };
    private ImmutableArray<PassageLine> _lines = ImmutableArray<PassageLine>.Empty;
    private TextBox? _text;

    public LineNumbers() => _bar.SetResourceReference(Border.BackgroundProperty, "PickMarkBrush");

    internal void Show(TextBox text, ImmutableArray<PassageLine> lines) {
        if (_text is null) text.SizeChanged += (_, _) => Place();
        (_text, _lines) = (text, lines);
        Children.Clear();
        Children.Add(_bar);
        foreach (PassageLine line in lines) {
            var number = new TextBlock {
                Text = line.Number.ToString(CultureInfo.InvariantCulture), FontSize = 13, FontWeight = line.IsCited ? FontWeights.Bold : FontWeights.Normal
            };
            number.SetResourceReference(TextBlock.ForegroundProperty, line.IsCited ? "InkBrush" : "QuietBrush");
            Children.Add(number);
        }
        // The new text can have the size of the old one. Then only the next layout tells that its rows have places.
        LayoutUpdated -= OnLayout;
        LayoutUpdated += OnLayout;
    }

    private void OnLayout(object? sender, EventArgs e) => Place();

    private void Place() {
        TextBlock[] numbers = Children.OfType<TextBlock>().ToArray();
        double widest = numbers.Select(number => number.DesiredSize.Width).DefaultIfEmpty().Max();
        if (_text is not { IsVisible: true } text || widest == 0) return;
        Width = widest + 16;
        var toHere = text.TransformToVisual(this);
        double top = double.PositiveInfinity, bottom = 0;
        int start = 0;
        for (int i = 0; i < numbers.Length; i++) {
            Rect row = text.GetRectFromCharacterIndex(start);
            if (row.IsEmpty) return;
            row = toHere.TransformBounds(row);
            SetLeft(numbers[i], Width - 8 - numbers[i].DesiredSize.Width);
            SetTop(numbers[i], row.Top + (row.Height - numbers[i].DesiredSize.Height) / 2);
            int end = start + _lines[i].Text.Length;
            if (_lines[i].IsCited) {
                top = Math.Min(top, row.Top);
                bottom = toHere.TransformBounds(text.GetRectFromCharacterIndex(end)).Bottom;
            }
            start = end + 1;
        }
        SetTop(_bar, top);
        _bar.Height = Math.Max(0, bottom - top);
        LayoutUpdated -= OnLayout;
    }
}
