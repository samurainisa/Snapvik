using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace CaptureApp;

internal sealed partial class Editor
{
    private static readonly FontFamily Face = new("Segoe UI");
    private static readonly Typeface Semibold = new(Face, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly SolidColorBrush Mint = Solid(Color.FromRgb(99, 242, 204));
    private static readonly SolidColorBrush Graphite = Solid(Color.FromRgb(27, 30, 34));
    private static readonly SolidColorBrush DarkInk = Solid(Color.FromRgb(7, 37, 35));

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static FormattedText LabelText(string title, double size, Brush brush, double pixelsPerDip = 1) =>
        new(title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Semibold, size, brush, pixelsPerDip);

    private static Pen Line(Brush brush, double width) => new(brush, width) {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };

    private sealed class History
    {
        // A clear is reversible without copying a bitmap or duplicating the whole
        // list for each pen stroke. Discard the redo branch on the next edit.
        private sealed class Edit
        {
            internal Mark Added;
            internal Mark[] Removed;
        }

        internal readonly List<Mark> Marks = new List<Mark>();
        private readonly Stack<Edit> undo = new Stack<Edit>();
        private readonly Stack<Edit> redo = new Stack<Edit>();
        internal bool CanUndo { get { return undo.Count > 0; } }
        internal bool CanRedo { get { return redo.Count > 0; } }
        internal int NextNumber { get { return (Marks.LastOrDefault(m => m.Kind == "number")?.Number ?? 0) + 1; } }

        internal void Add(Mark mark)
        {
            Marks.Add(mark);
            undo.Push(new Edit { Added = mark });
            redo.Clear();
        }

        internal void Clear()
        {
            if (Marks.Count == 0) return;
            undo.Push(new Edit { Removed = Marks.ToArray() });
            Marks.Clear();
            redo.Clear();
        }

        internal void Undo()
        {
            if (!CanUndo) return;
            Edit edit = undo.Pop();
            if (edit.Removed != null) Marks.AddRange(edit.Removed);
            else Marks.RemoveAt(Marks.Count - 1);
            redo.Push(edit);
        }

        internal void Redo()
        {
            if (!CanRedo) return;
            Edit edit = redo.Pop();
            if (edit.Removed != null) Marks.Clear();
            else Marks.Add(edit.Added);
            undo.Push(edit);
        }
    }

    private sealed class Mark
    {
        internal readonly string Kind;
        internal PixelPoint Start;
        internal int Number;
        internal string Text;
        private readonly SolidColorBrush ink;
        private readonly double weight, unit;
        private readonly List<Point> path;
        private PixelPoint end;
        internal PixelRect Area => Between(Start, end);
        internal bool HasContent => Kind switch
        {
            "pen" => true,
            "line" or "arrow" => end != Start,
            _ => Start.X != end.X && Start.Y != end.Y
        };

        internal Mark(string kind, PixelPoint start, Color color, double lineWidth, double unitSize)
        {
            Kind = kind;
            Start = end = start;
            ink = Solid(Color.FromRgb(color.R, color.G, color.B));
            weight = lineWidth;
            unit = unitSize;
            if (kind == "pen") path = new List<Point>();
        }

        internal void Extend(PixelPoint point)
        {
            if (Kind == "pen" && point != end) path.Add(Logical(point));
            end = point;
        }

        private Brush Contrast
        {
            get
            {
                var rgb = ink.Color;
                return rgb.R * 0.299 + rgb.G * 0.587 + rgb.B * 0.114 > 140 ? Brushes.Black : Brushes.White;
            }
        }

        internal Geometry TextShape() =>
            LabelText(Text, Math.Max(16 * unit, 13 * unit + 2 * weight), ink).BuildGeometry(new Point());

        private void Arrow(DrawingContext dc)
        {
            var vector = Logical(end) - Logical(Start);
            double length = vector.Length;
            if (length <= 0) return;
            double head = Math.Min(length, Math.Max(10 * unit, weight * 4.5));
            double wing = head * 0.46;
            dc.PushTransform(new TranslateTransform(end.X, end.Y));
            dc.PushTransform(new RotateTransform(180 * Math.Atan2(vector.Y, vector.X) / Math.PI));
            dc.DrawLine(Line(ink, Math.Min(weight, head * 0.32)), new Point(-length, 0), new Point(-head * 0.64, 0));
            var shape = new StreamGeometry();
            using (var ctx = shape.Open())
            {
                ctx.BeginFigure(new Point(), true, true);
                ctx.LineTo(new Point(-head, wing), true, false);
                ctx.LineTo(new Point(-head * 0.78, 0), true, false);
                ctx.LineTo(new Point(-head, -wing), true, false);
            }
            dc.DrawGeometry(ink, null, shape);
            dc.Pop();
            dc.Pop();
        }

        private void Badge(DrawingContext dc)
        {
            var label = LabelText(Number.ToString(), Math.Max(13 * unit, 10 * unit + weight), Contrast);
            double radius = Math.Max(label.Width + 10 * unit, label.Height + 7 * unit) / 2;
            dc.DrawEllipse(ink, new Pen(Contrast, 1.25 * unit), Logical(Start), radius, radius);
            dc.DrawText(label, new Point(Start.X - label.Width / 2, Start.Y - label.Height / 2));
        }

        internal void Draw(DrawingContext dc)
        {
            Point a = Logical(Start), b = Logical(end);
            var r = new Rect(a, b);
            switch (Kind)
            {
                case "pen":
                    if (path.Count == 0) { dc.DrawEllipse(ink, null, a, weight / 2, weight / 2); return; }
                    var curve = new StreamGeometry();
                    using (var ctx = curve.Open())
                    {
                        ctx.BeginFigure(a, false, false);
                        for (int i = 0; i < path.Count - 1; i++)
                            ctx.QuadraticBezierTo(path[i], path[i] + (path[i + 1] - path[i]) / 2, true, true);
                        ctx.LineTo(path[^1], true, true);
                    }
                    dc.DrawGeometry(null, Line(ink, weight), curve);
                    break;
                case "line": dc.DrawLine(Line(ink, weight), a, b); break;
                case "arrow": Arrow(dc); break;
                case "box": dc.DrawRectangle(null, Line(ink, weight), r); break;
                case "highlight":
                    dc.PushOpacity(0.36);
                    dc.DrawRectangle(ink, null, r);
                    dc.Pop();
                    break;
                case "redact": dc.DrawRectangle(Brushes.Black, null, r); break;
                case "number": Badge(dc); break;
                case "text":
                    var outline = TextShape();
                    if (outline.Bounds.IsEmpty) return;
                    dc.PushTransform(new TranslateTransform(a.X - outline.Bounds.Left, a.Y - outline.Bounds.Top));
                    dc.DrawGeometry(ink, Line(Contrast, 2 * unit), outline);
                    dc.DrawGeometry(ink, null, outline);
                    dc.Pop();
                    break;
            }
        }
    }

    private static void DrawMarks(DrawingContext dc, List<Mark> marks, Mark preview = null)
    {
        foreach (var mark in marks) if (mark.Kind != "redact") mark.Draw(dc);
        preview?.Draw(dc);
        // Keep the preview consistent with the final opaque overwrite.
        foreach (var mark in marks) if (mark.Kind == "redact") mark.Draw(dc);
    }

    private static BitmapSource Render(BitmapSource image, PixelRect area, List<Mark> marks)
    {
        var crop = PixelRect.Intersect(new PixelRect(0, 0, image.PixelWidth, image.PixelHeight), area);
        if (crop.Width < 1 || crop.Height < 1) throw new InvalidOperationException("Выберите область для снимка.");
        var pixels = new CroppedBitmap(image, new Int32Rect(crop.X, crop.Y, crop.Width, crop.Height));
        pixels.Freeze();
        if (marks.Count == 0) return pixels;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(pixels, new Rect(0, 0, crop.Width, crop.Height));
            dc.PushTransform(new TranslateTransform(-crop.X, -crop.Y));
            DrawMarks(dc, marks);
            dc.Pop();
        }
        var rendered = new RenderTargetBitmap(crop.Width, crop.Height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        if (!marks.Any(m => m.Kind == "redact")) { rendered.Freeze(); return rendered; }

        // Redaction is a final pixel overwrite. Neither antialiasing nor a later
        // translucent annotation can reveal any part of the covered region.
        var result = new WriteableBitmap(rendered);
        foreach (var mark in marks)
        {
            if (mark.Kind != "redact") continue;
            var r = PixelRect.Intersect(crop, mark.Area);
            if (r.Width < 1 || r.Height < 1) continue;
            int rows = Math.Min(64, r.Height);
            var opaque = new int[r.Width * rows];
            Array.Fill(opaque, unchecked((int)0xff000000));
            for (int y = r.Top; y < r.Bottom; y += rows)
            {
                int n = Math.Min(rows, r.Bottom - y);
                result.WritePixels(new Int32Rect(0, 0, r.Width, n), opaque, r.Width * 4, r.X - crop.X, y - crop.Y);
            }
        }
        result.Freeze();
        return result;
    }

    private void Pill(DrawingContext dc, string title, Point center, Rect bounds, bool small)
    {
        var label = LabelText(title, small ? 12 : 13, Brushes.White, VisualTreeHelper.GetDpi(surface).PixelsPerDip);
        double width = label.Width + (small ? 20 : 32), height = label.Height + (small ? 10 : 16);
        double x = Math.Max(bounds.Left + 4, Math.Min(center.X - width / 2, bounds.Right - width - 4));
        double y = Math.Max(bounds.Top + 4, Math.Min(center.Y - height / 2, bounds.Bottom - height - 4));
        double radius = small ? 9 : 18;
        dc.DrawRoundedRectangle(Solid(Color.FromArgb(239, 23, 25, 29)),
            new Pen(Solid(Color.FromArgb(48, 255, 255, 255)), 1), new Rect(x, y, width, height), radius, radius);
        dc.DrawText(label, new Point(x + (width - label.Width) / 2, y + (height - label.Height) / 2));
    }

    private void DrawCanvas(DrawingContext dc)
    {
        dc.DrawRectangle(Graphite, null, Client);
        if (viewport.Width <= 0) return;
        dc.DrawImage(source, viewport);
        var r = ViewSelection;
        var shade = new GeometryGroup { FillRule = FillRule.EvenOdd };
        shade.Children.Add(new RectangleGeometry(viewport));
        if (Selected) shade.Children.Add(new RectangleGeometry(r));
        dc.DrawGeometry(Solid(Color.FromArgb(Selected ? (byte)124 : (byte)72, 0, 0, 0)), null, shade);
        if (!Selected)
        {
            Rect monitor = MonitorAt(Mouse.GetPosition(surface));
            string hint = quick ? "Выделите область для копирования" : "Выделите область";
            string all = Prefs.Label("fullscreen");
            if (string.IsNullOrEmpty(all)) all = Prefs.Label("all");
            if (!string.IsNullOrEmpty(all)) hint += "    ·    " + all + "  Весь экран";
            if (!string.IsNullOrEmpty(Prefs.Label("cancel"))) hint += "    ·    " + Prefs.Label("cancel") + "  Отмена";
            Pill(dc, hint, new Point(Middle(monitor).X, monitor.Top + 62), monitor, false);
            return;
        }
        dc.PushClip(new RectangleGeometry(r));
        dc.PushTransform(new TranslateTransform(viewport.X, viewport.Y));
        dc.PushTransform(new ScaleTransform(Scale, Scale));
        DrawMarks(dc, history.Marks, draft);
        dc.Pop();
        dc.Pop();
        dc.Pop();

        if (!showBar && drag == DragMode.None) return;
        dc.DrawRectangle(null, new Pen(Solid(Color.FromArgb(105, 0, 0, 0)), 3), r);
        dc.DrawRectangle(null, new Pen(Mint, 1.5), r);
        if (tool == "select" && drag == DragMode.None)
        {
            var rim = new Pen(Solid(Color.FromArgb(150, 0, 0, 0)), 1);
            foreach (var p in Handles(r)) dc.DrawEllipse(Brushes.White, rim, p, 3.5, 3.5);
        }
        if (selection != extent || drag != DragMode.None)
        {
            var monitor = MonitorAt(r.TopLeft);
            double y = r.Top - 21;
            if (y < monitor.Top + 15 || (bar.IsVisible && y >= barBounds.Top && y <= barBounds.Bottom)) y = r.Top + 21;
            Pill(dc, selection.Width + " × " + selection.Height, new Point(r.Left + 52, y), monitor, true);
        }
    }
}
