using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace CaptureApp;

internal sealed partial class Editor
{
    internal static void SelfTest()
    {
        var canvas = new PixelRect(0, 0, 192, 120);
        var area = Between(new PixelPoint(154, 91), new PixelPoint(24, 21));
        if (area != new PixelRect(24, 21, 130, 70) ||
            Resized(area, 0, new PixelPoint(4, 6)) != new PixelRect(4, 6, 150, 85) ||
            Resized(area, 4, new PixelPoint(15, 17)) != new PixelRect(15, 17, 9, 4) ||
            Moved(area, 1000, -1000, canvas) != new PixelRect(62, 0, 130, 70) ||
            Fit(canvas.Width, canvas.Height, new Size(96, 80)) != new Rect(0, 10, 96, 60) ||
            Constrain(new PixelPoint(31, 31), new PixelPoint(100, 8), true) != new PixelPoint(54, 8))
            throw new InvalidOperationException("Editor geometry failed.");

        var data = new int[canvas.Width * canvas.Height];
        Array.Fill(data, -1);
        data[area.Top * canvas.Width + area.Left] = unchecked((int)0xffff6347);
        data[(area.Bottom - 1) * canvas.Width + area.Right - 1] = unchecked((int)0xff5f9ea0);
        var photo = BitmapSource.Create(canvas.Width, canvas.Height, 192, 192, PixelFormats.Bgra32, null, data, canvas.Width * 4);
        photo.Freeze();
        var edits = new History();
        void CheckCrop(PixelRect region, PixelRect covered)
        {
            var result = Render(photo, region, edits.Marks);
            if (!result.IsFrozen || result.PixelWidth != region.Width || result.PixelHeight != region.Height)
                throw new Exception("Crop dimensions or ownership changed.");
            var pixels = new int[region.Width * region.Height];
            result.CopyPixels(pixels, region.Width * 4, 0);
            for (int y = 0; y < region.Height; y++)
            for (int x = 0; x < region.Width; x++)
            {
                int px = x + region.Left, py = y + region.Top;
                int expected = covered.Contains(px, py) ? unchecked((int)0xff000000) : data[py * canvas.Width + px];
                if (pixels[y * region.Width + x] != expected)
                    throw new Exception($"Redaction or crop origin incorrect at {px}, {py}");
            }
        }
        CheckCrop(area, PixelRect.Empty);
        var redact = new Mark("redact", new PixelPoint(103, 105), Colors.Red, 3, 1);
        redact.Extend(new PixelPoint(52, 33));
        edits.Add(redact);
        var covered = new PixelRect(52, 33, 51, 72);
        CheckCrop(area, covered);
        CheckCrop(canvas, covered);
        var badge = new Mark("number", new PixelPoint(77, 60), Colors.Red, 3, 1) { Number = edits.NextNumber };
        edits.Add(badge);
        CheckCrop(new PixelRect(60, 42, 33, 32), covered);
        edits.Clear();
        edits.Undo();
        if (edits.NextNumber != 2 || edits.Marks.Count != 2) throw new Exception("Clear undo failed.");
        edits.Redo();
        if (edits.Marks.Count != 0 || edits.NextNumber != 1) throw new Exception("Clear redo failed.");
        edits.Undo();
        edits.Undo();
        edits.Add(badge);
        if (edits.CanRedo || edits.Marks.Count != 2) throw new Exception("History branch failed.");

        foreach (string id in Tools.Where(t => t != "select"))
        {
            var mark = new Mark(id, new PixelPoint(59, 49), Colors.Red, 3, 1) { Text = "Тест", Number = 1 };
            mark.Extend(new PixelPoint(98, 68));
            var result = Render(photo, area, new() { mark });
            var interior = new int[(area.Width - 2) * (area.Height - 2)];
            result.CopyPixels(new Int32Rect(1, 1, area.Width - 2, area.Height - 2), interior, (area.Width - 2) * 4, 0);
            if (interior.All(p => p == -1)) throw new Exception("Invisible mark: " + id);
        }

        // Exercise the real editor, including its callback, off screen. Use the
        // bundled landscape so test artifacts never contain the user's desktop.
        var art = new BitmapImage(new Uri("pack://application:,,,/Art/Welcome.png"));
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            var landscape = new ImageBrush(art) { Viewbox = new Rect(0.27, 0.235, 0.46, 0.535) };
            dc.DrawRectangle(landscape, null, new Rect(0, 0, 2200, 1280));
        }
        var image = new RenderTargetBitmap(2200, 1280, 96, 96, PixelFormats.Pbgra32);
        image.Render(scene);
        image.Freeze();
        int outputs = 0;
        var editor = new Editor(image, new PixelRect(-1100, 0, 1100, 640), true, false, (id, result) =>
        {
            if (id != "save" || result.PixelWidth != 2200 || result.PixelHeight != 1280)
                throw new Exception("The preview was exported instead of the original.");
            outputs++;
        });
        void Layout(int width, int height)
        {
            editor.root.Measure(new Size(width, height));
            editor.root.Arrange(new Rect(0, 0, width, height));
            editor.LayoutCanvas();
            editor.root.UpdateLayout();
            if (editor.buttons.Count != 17 || !editor.Client.Contains(editor.barBounds) ||
                editor.barBounds.Width <= 0 || editor.barBounds.Height <= 0)
                throw new Exception("Toolbar layout failed.");
        }
        Layout(510, 410);
        Layout(1100, 640);
        editor.Dispatch("save");
        if (outputs != 1 || editor.ImagePoint(new Point(120, 55)) != new PixelPoint(240, 110))
            throw new Exception("Editor callback or image scaling failed.");
        editor.selection = new PixelRect(286, 188, 1628, 756);
        editor.Dispatch("fastleft");
        editor.Dispatch("right");
        if (editor.selection.X != 277) throw new Exception("Keyboard move failed.");
        editor.Dispatch("fastright");
        editor.Dispatch("left");
        editor.history.Add(new Mark("number", new PixelPoint(688, 348), Colors.White, 8, 2) { Number = 1 });
        var arrow = new Mark("arrow", new PixelPoint(736, 374), Colors.White, 8, 2);
        arrow.Extend(new PixelPoint(882, 492));
        editor.history.Add(arrow);
        editor.Refresh();
        TestSuite.Preview(editor.root, "Editor", 1100, 640);
        editor.Close();
    }
}
