using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WhiteboardPro.Core.Board;

namespace WhiteboardPro.App.Board;

/// <summary>hangman.tsx's HangmanView: the gallows person, the masked word and the letter keyboard.</summary>
internal static class HangmanView
{
    public static FrameworkElement Build(HmPublic? state, bool canGuess, Action<string>? onGuess, string? answer)
    {
        if (state is null) return Theme.Text("Waiting for a word…", 13, color: Theme.MutedForeground);
        var col = Ui.Column(16);
        var people = Ui.Row(12);
        people.Height = 224;
        people.HorizontalAlignment = HorizontalAlignment.Center;
        if (state.Deaths > 0)
        {
            var dead = Ui.Row(4);
            dead.Opacity = 0.4;
            dead.VerticalAlignment = VerticalAlignment.Bottom;
            ToolTipService.SetToolTip(dead, $"{state.Deaths} out");
            for (int i = 0; i < state.Deaths; i++) dead.Children.Add(Person(Hangman.Parts, 48, 56));
            people.Children.Add(dead);
        }
        people.Children.Add(Person(state.Misses, 192, 224));
        col.Children.Add(people);
        if (state.Deaths > 0) col.Children.Add(Center(Theme.Text($"Person {state.Deaths + 1}", 12, bold: true, color: Theme.MutedForeground)));
        var word = new TextBlock
        {
            Text = state.Pattern, FontFamily = new FontFamily("Consolas"), FontSize = 30, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            CharacterSpacing = 350, Foreground = Theme.Brush(Theme.Foreground), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        col.Children.Add(Center(word));
        if (answer is not null && !state.Done)
            col.Children.Add(Center(new TextBlock
            {
                FontSize = 12, Foreground = Theme.Brush(Theme.MutedForeground),
                Inlines = { new Microsoft.UI.Xaml.Documents.Run { Text = "Answer (only you see this): " }, new Microsoft.UI.Xaml.Documents.Bold { Inlines = { new Microsoft.UI.Xaml.Documents.Run { Text = answer } } } },
            }));
        if (state.Done)
            col.Children.Add(Center(new Border
            {
                Child = Theme.Text("Well done!", 14, bold: true, color: Theme.Rgb(0x06, 0x5f, 0x46)), Background = Theme.Brush(Theme.Rgb(0xd1, 0xfa, 0xe5)),
                CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 6, 16, 6),
            }));
        var kb = Ui.Column(6);
        foreach (var row in Hangman.KeyboardRows)
        {
            var r = Ui.Row(6);
            r.HorizontalAlignment = HorizontalAlignment.Center;
            foreach (var ch in row)
            {
                var l = ch.ToString();
                bool wrong = state.Wrong.Contains(l), used = wrong || state.Guessed.Contains(l);
                var b = new Button
                {
                    Content = Theme.Text(l, 14, bold: true, color: used ? (wrong ? Theme.Rgb(0xf8, 0x71, 0x71) : Theme.Emerald700) : Theme.Foreground),
                    Width = 40, Height = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Background = Theme.Brush(used ? (wrong ? Theme.Rgb(0xfe, 0xe2, 0xe2) : Theme.Rgb(0xd1, 0xfa, 0xe5)) : Theme.Muted),
                    IsEnabled = canGuess && !used && !state.Done,
                };
                b.Click += (_, _) => onGuess?.Invoke(l);
                r.Children.Add(b);
            }
            kb.Children.Add(r);
        }
        col.Children.Add(kb);
        return new Border
        {
            Child = col, Background = Theme.Brush(Microsoft.UI.Colors.White), CornerRadius = new CornerRadius(16), Padding = new Thickness(20), MaxWidth = 576,
            Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 8),
        };
    }

    private static FrameworkElement Center(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; return e; }

    /// <summary>The person, drawn part by part in a 120×140 box.</summary>
    private static FrameworkElement Person(int parts, double w, double h)
    {
        var c = new Canvas { Width = 120, Height = 140 };
        var ink = Theme.Brush(Theme.Slate900);
        void L(int n, double x1, double y1, double x2, double y2, double t)
        {
            if (parts >= n) c.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = ink, StrokeThickness = t, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        }
        L(1, 10, 132, 70, 132, 4);
        L(2, 25, 132, 25, 10, 4);
        L(3, 25, 10, 85, 10, 4);
        L(4, 85, 10, 85, 28, 3);
        if (parts >= 5) { var e = new Ellipse { Width = 24, Height = 24, Stroke = ink, StrokeThickness = 3 }; Canvas.SetLeft(e, 73); Canvas.SetTop(e, 28); c.Children.Add(e); }
        L(6, 85, 52, 85, 90, 3);
        L(7, 85, 62, 70, 78, 3);
        L(8, 85, 62, 100, 78, 3);
        L(9, 85, 90, 72, 112, 3);
        L(10, 85, 90, 98, 112, 3);
        return new Viewbox { Child = c, Width = w * 120 / 140, Height = h, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom };
    }
}
