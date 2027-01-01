using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CaptureApp;

internal static class ToolIcons
{
    private static readonly Dictionary<string, string> Glyphs = new() {
        ["select"] = "M 4,2 L 17,12 11,12 14,18 11,19 8,13 4,17 Z",
        ["pen"] = "M 3,17 L 4,13 14,3 17,6 7,16 Z M 11,6 L 14,9",
        ["line"] = "M 3,17 L 17,3",
        ["arrow"] = "M 3,17 L 16,4 M 7,4 H 16 V 13",
        ["box"] = "M 4,4 H 16 Q 18,4 18,6 V 14 Q 18,16 16,16 H 4 Q 2,16 2,14 V 6 Q 2,4 4,4 Z",
        ["highlight"] = "M 5,11 L 14,2 18,6 9,15 6,14 Z M 3,16 L 6,13 M 2,18 H 16",
        ["text"] = "M 1,16 L 6,4 11,16 M 3,12 H 9 M 13,9 C 21,5 18,12 18,16 M 18,11 C 8,10 12,20 18,14",
        ["redact"] = "M 2,3 L 18,17 M 4,7 Q 2,8 1,10 Q 6,17 13,15 M 8,5 Q 15,4 19,10 Q 18,12 16,13 M 7,9 Q 6,13 11,13",
        ["number"] = "M 2,10 A 8,8 0 1 1 18,10 A 8,8 0 1 1 2,10 M 8,8 L 10,6 V 14",
        ["undo"] = "M 8,3 L 3,8 8,13 M 3,8 H 13 A 4,4 0 0 1 13,16 H 10",
        ["redo"] = "M 12,3 L 17,8 12,13 M 17,8 H 7 A 4,4 0 0 0 7,16 H 10",
        ["pin"] = "M 6,2 H 14 M 7,2 V 8 L 4,12 H 16 L 13,8 V 2 M 10,12 V 18",
        ["save"] = "M 10,2 V 12 M 6,8 L 10,12 14,8 M 3,10 V 17 H 17 V 10",
        ["copy"] = "M 5,6 H 11 Q 13,6 13,8 V 16 Q 13,18 11,18 H 5 Q 3,18 3,16 V 8 Q 3,6 5,6 Z M 7,3 Q 7,2 9,2 H 15 Q 17,2 17,4 V 12 Q 17,14 16,14",
        ["cancel"] = "M 4,4 L 16,16 M 16,4 L 4,16"
    };

    internal static UIElement Create(string id, Brush ink)
    {
        if (id == "color")
            return new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(Prefs.Ink), Stroke = Brushes.White, StrokeThickness = 1.4 };
        if (id == "width")
        {
            var sample = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (int weight in new[] { 1, 2, 4 })
                sample.Children.Add(new Border { Background = ink, Width = 16, Height = weight,
                    CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 1.5, 0, 1.5) });
            return sample;
        }
        // A common 20×20 coordinate system keeps strokes and optical margins consistent.
        var shape = new Path {
            Data = Geometry.Parse(Glyphs[id]), Width = 20, Height = 20,
            Stretch = Stretch.None, Stroke = ink, StrokeThickness = id == "select" ? 0.5 : 1.65,
            Fill = id == "select" ? ink : null, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        return shape;
    }
}
