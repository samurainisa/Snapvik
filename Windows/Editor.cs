using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace CaptureApp;

// Geometry is stored in image pixels. WPF device-independent units are used
// only for the viewport and controls, so zoom and DPI cannot alter the crop.
internal sealed partial class Editor : Window
{
    private enum DragMode { None, New, Resize, Move, Draw }

    private static readonly string[] Tools = {
        "select", "pen", "line", "arrow", "box", "highlight", "text", "redact", "number"
    };
    private static readonly string[] Actions = {
        "color", "width", "undo", "redo", "pin", "save", "copy", "cancel"
    };

    private readonly BitmapSource source;
    private readonly PixelRect extent;
    private readonly Action<string, BitmapSource> onResult;
    private readonly bool quick, spanDisplays;
    private readonly History history = new();
    private readonly Grid root = new() { ClipToBounds = true, Background = Graphite };
    private readonly Canvas chrome = new();
    private readonly Surface surface;
    private PixelRect screen, selection, previous;
    private Rect viewport;
    private PixelPoint origin, textAnchor;
    private DragMode drag;
    private int handle;
    private string tool = "select";
    private bool showBar = true, outputting, closed;
    private Mark draft;
    private TextBox input;
    private ContextMenu popup;

    internal Editor(BitmapSource image, PixelRect screenBounds, bool full, bool quick,
                    Action<string, BitmapSource> onResult)
    {
        source = image ?? throw new ArgumentNullException(nameof(image));
        extent = new PixelRect(0, 0, image.PixelWidth, image.PixelHeight);
        this.quick = quick;
        spanDisplays = !full;
        this.onResult = onResult ?? throw new ArgumentNullException(nameof(onResult));
        screen = screenBounds;
        if (full) selection = extent;
        Title = Prefs.Brand + " · Разметка снимка";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Graphite;
        UseLayoutRounding = true;
        surface = new Surface(this) { Cursor = Cursors.Cross, Focusable = true, FocusVisualStyle = null };
        root.Children.Add(surface);
        root.Children.Add(chrome);
        Content = root;
        MakeToolbar();
        surface.MouseLeftButtonDown += StartDrag;
        surface.MouseMove += MoveDrag;
        surface.MouseLeftButtonUp += EndDrag;
        surface.LostMouseCapture += (_, _) => CancelDrag();
        surface.MouseRightButtonUp += (_, e) =>
        {
            if (drag == DragMode.None) { EndText(true); ShowActions(); e.Handled = true; }
        };
        root.SizeChanged += (_, _) => LayoutCanvas();
        Desktop.Place(this, screen);
        Loaded += (_, _) =>
        {
            LayoutCanvas();
            Activate();
            surface.Focus();
        };
        Closed += (_, _) =>
        {
            closed = true;
            if (popup != null) popup.IsOpen = false;
            surface.ReleaseMouseCapture();
        };
    }

    // Reproject the existing selection rather than recapturing changed displays.
    internal void RefitDisplays()
    {
        if (closed) return;
        if (popup != null) popup.IsOpen = false;
        EndText(true);
        CancelDrag();
        var bounds = spanDisplays ? Desktop.All : Desktop.Monitor(
            new PixelPoint(screen.Left + screen.Width / 2, screen.Top + screen.Height / 2));
        if (bounds.Width < 1 || bounds.Height < 1) return;
        screen = bounds;
        Desktop.Place(this, screen);
        LayoutCanvas();
    }

    private sealed class Surface(Editor editor) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc) => editor.DrawCanvas(dc);
    }

    private bool Selected => selection.Width > 0 && selection.Height > 0;
    private double Scale => viewport.Width / extent.Width;
    private Rect Client => new(0, 0, root.ActualWidth, root.ActualHeight);
    private Rect ViewSelection => new(viewport.Left + selection.Left * Scale, viewport.Top + selection.Top * Scale,
                                       selection.Width * Scale, selection.Height * Scale);
    private static Point Middle(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);
    private static Point Logical(PixelPoint p) => new(p.X, p.Y);
    private static PixelPoint Limit(PixelPoint p, PixelRect r) =>
        new(Math.Clamp(p.X, r.Left, r.Right), Math.Clamp(p.Y, r.Top, r.Bottom));

    private static Rect Fit(int width, int height, Size client)
    {
        double ratio = Math.Min(1, Math.Min(client.Width / width, client.Height / height));
        double w = width * ratio, h = height * ratio;
        return new Rect((client.Width - w) / 2, (client.Height - h) / 2, w, h);
    }

    private void LayoutCanvas()
    {
        if (Client.Width < 1 || Client.Height < 1 || closed) return;
        viewport = Fit(extent.Width, extent.Height, Client.Size);
        Refresh();
    }

    private void Refresh()
    {
        if (closed) return;
        LayoutTools();
        surface.InvalidateVisual();
    }

    private Rect MonitorAt(Point local)
    {
        if (!spanDisplays || !IsVisible || Client.Width == 0 || Client.Height == 0) return Client;
        double sx = screen.Width / Client.Width, sy = screen.Height / Client.Height;
        var global = new PixelPoint(screen.Left + (int)(local.X * sx), screen.Top + (int)(local.Y * sy));
        var display = Desktop.Monitor(global);
        var bounds = new Rect((display.Left - screen.Left) / sx, (display.Top - screen.Top) / sy,
                              display.Width / sx, display.Height / sy);
        var overlap = Rect.Intersect(Client, bounds);
        return overlap.IsEmpty ? Client : overlap;
    }

    private PixelPoint ImagePoint(Point p) =>
        Limit(new PixelPoint((int)Math.Round((p.X - viewport.Left) / Scale),
                             (int)Math.Round((p.Y - viewport.Top) / Scale)), extent);

    private static PixelRect Between(PixelPoint a, PixelPoint b) =>
        PixelRect.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    private static Point[] Handles(Rect r)
    {
        Point center = Middle(r);
        return new[] { r.TopLeft, new Point(center.X, r.Top), r.TopRight, new Point(r.Right, center.Y),
                       r.BottomRight, new Point(center.X, r.Bottom), r.BottomLeft, new Point(r.Left, center.Y) };
    }

    private int HitHandle(Point p)
    {
        if (!Selected || tool != "select") return -1;
        var points = Handles(ViewSelection);
        double distance = 81;
        int closest = -1;
        for (int i = 0; i < points.Length; i++)
        {
            double d = (points[i] - p).LengthSquared;
            if (d <= distance) { distance = d; closest = i; }
        }
        return closest;
    }

    private static PixelRect Resized(PixelRect r, int index, PixelPoint p)
    {
        int left = index == 0 || index >= 6 ? p.X : r.Left;
        int right = index >= 2 && index <= 4 ? p.X : r.Right;
        int top = index <= 2 ? p.Y : r.Top;
        int bottom = index >= 4 && index <= 6 ? p.Y : r.Bottom;
        return Between(new PixelPoint(left, top), new PixelPoint(right, bottom));
    }

    private static PixelRect Moved(PixelRect r, int dx, int dy, PixelRect within) =>
        new(Math.Clamp(r.X + dx, within.Left, within.Right - r.Width),
            Math.Clamp(r.Y + dy, within.Top, within.Bottom - r.Height), r.Width, r.Height);

    private static PixelPoint Constrain(PixelPoint from, PixelPoint to, bool square)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y;
        if (square)
        {
            int side = Math.Min(Math.Abs(dx), Math.Abs(dy));
            return new PixelPoint(from.X + Math.Sign(dx) * side, from.Y + Math.Sign(dy) * side);
        }
        const double step = Math.PI / 4;
        double angle = Math.Round(Math.Atan2(dy, dx) / step) * step;
        double length = Math.Sqrt((double)dx * dx + (double)dy * dy);
        return new PixelPoint(from.X + (int)Math.Round(length * Math.Cos(angle)),
                              from.Y + (int)Math.Round(length * Math.Sin(angle)));
    }

    private Mark BeginMark(PixelPoint p) => new(tool, p, Prefs.Ink, Math.Max(1, Prefs.Stroke) / Scale, 1 / Scale);

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (outputting || drag != DragMode.None || Scale <= 0) return;
        if (input != null) { EndText(true); return; }
        surface.Focus();
        var point = e.GetPosition(surface);
        origin = ImagePoint(point);
        previous = selection;
        handle = HitHandle(point);
        if (handle >= 0) drag = DragMode.Resize;
        else if (!viewport.Contains(point)) return;
        else if (!Selected || !selection.Contains(origin))
        {
            drag = DragMode.New;
            tool = "select";
            selection = PixelRect.Empty;
        }
        else if (tool == "select")
        {
            if (e.ClickCount == 2 && !string.IsNullOrEmpty(Prefs.DoubleClick)) { Dispatch(Prefs.DoubleClick); return; }
            // A full-image selection has nowhere to move. Let a drag crop it
            // directly and preserve the original selection on a simple click.
            drag = selection == extent ? DragMode.New : DragMode.Move;
        }
        else if (tool == "text") { BeginText(origin); return; }
        else if (tool == "number")
        {
            var badge = BeginMark(origin);
            badge.Number = history.NextNumber;
            history.Add(badge);
        }
        else
        {
            drag = DragMode.Draw;
            draft = BeginMark(origin);
        }
        if (drag != DragMode.None && !surface.CaptureMouse()) CancelDrag();
        Refresh();
    }

    private void DragTo(Point point)
    {
        PixelPoint p = ImagePoint(point);
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        switch (drag)
        {
            case DragMode.New:
                selection = Between(origin, shift ? Constrain(origin, p, true) : p);
                break;
            case DragMode.Move:
                selection = Moved(previous, p.X - origin.X, p.Y - origin.Y, extent);
                break;
            case DragMode.Resize:
                selection = Resized(previous, handle, p);
                break;
            case DragMode.Draw:
                p = Limit(p, selection);
                if (shift && tool is "line" or "arrow" or "box")
                    p = Limit(Constrain(origin, p, tool == "box"), selection);
                draft.Extend(p);
                break;
        }
    }

    private void MoveDrag(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(surface);
        if (drag != DragMode.None)
        {
            DragTo(p);
            surface.InvalidateVisual();
            return;
        }
        surface.Cursor = HitHandle(p) switch
        {
            0 or 4 => Cursors.SizeNWSE,
            1 or 5 => Cursors.SizeNS,
            2 or 6 => Cursors.SizeNESW,
            3 or 7 => Cursors.SizeWE,
            _ when Selected && ViewSelection.Contains(p) && tool == "select" => Cursors.SizeAll,
            _ when tool == "text" => Cursors.IBeam,
            _ => Cursors.Cross
        };
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (drag == DragMode.None) return;
        e.Handled = true;
        DragTo(e.GetPosition(surface));
        bool send = drag == DragMode.New && quick && Selected && previous.IsEmpty;
        if (draft != null && draft.HasContent) history.Add(draft);
        if (!Selected) selection = previous;
        if (drag == DragMode.New) showBar = true;
        drag = DragMode.None;
        draft = null;
        surface.ReleaseMouseCapture();
        Refresh();
        if (send) Dispatch("copy");
    }

    private void CancelDrag()
    {
        if (drag == DragMode.None) return;
        selection = previous;
        drag = DragMode.None;
        draft = null;
        surface.ReleaseMouseCapture();
        Refresh();
    }

    private void BeginText(PixelPoint p)
    {
        textAnchor = p;
        double size = Math.Max(16, 13 + Prefs.Stroke * 2);
        Point pos = new(viewport.Left + p.X * Scale, viewport.Top + p.Y * Scale);
        double width = Math.Min(Math.Max(150, ViewSelection.Right - pos.X), Client.Width);
        var box = new TextBox {
            Background = Graphite, Foreground = Brushes.White, CaretBrush = Mint,
            BorderBrush = Mint, BorderThickness = new Thickness(1), MaxLength = 1000,
            Padding = new Thickness(6, 3, 6, 3), FontSize = size, FontFamily = Face,
            FontWeight = FontWeights.SemiBold, VerticalContentAlignment = VerticalAlignment.Center,
            Width = width, Height = size + 18
        };
        Canvas.SetLeft(box, Math.Clamp(pos.X, 0, Math.Max(0, Client.Width - width)));
        Canvas.SetTop(box, Math.Clamp(pos.Y - box.Height / 2, 0, Math.Max(0, Client.Height - box.Height)));
        System.Windows.Automation.AutomationProperties.SetName(box, "Подпись");
        input = box;
        chrome.Children.Add(box);
        box.Focus();
        Refresh();
    }

    private void EndText(bool commit)
    {
        var box = input;
        if (box == null) return;
        input = null;
        if (commit && !string.IsNullOrWhiteSpace(box.Text))
        {
            var mark = BeginMark(textAnchor);
            mark.Text = box.Text;
            var bounds = mark.TextShape().Bounds;
            int x = Math.Max(selection.Left, Math.Min(textAnchor.X, selection.Right - (int)Math.Ceiling(bounds.Width) - 3));
            int y = Math.Max(selection.Top, Math.Min(textAnchor.Y - (int)(bounds.Height / 2),
                                                     selection.Bottom - (int)Math.Ceiling(bounds.Height) - 3));
            mark.Start = new PixelPoint(x, y);
            history.Add(mark);
        }
        chrome.Children.Remove(box);
        surface.Focus();
        Refresh();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (popup?.IsOpen == true || e.Handled || outputting) return;
        if (input != null)
        {
            if (e.Key is Key.Return or Key.Escape)
            {
                EndText(e.Key == Key.Return);
                e.Handled = true;
            }
            return;
        }
        string id = Prefs.Match(e, "editor");
        if (string.IsNullOrEmpty(id))
        {
            if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
            {
                ShowActions();
                e.Handled = true;
            }
            return;
        }
        e.Handled = true;
        if (e.IsRepeat && id is "copy" or "pin" or "save" or "togglebar" or "color" or "width") return;
        Dispatch(id);
    }

    private void Dispatch(string id)
    {
        if (outputting || closed) return;
        if (id == "cancel") { Close(); return; }
        if (drag != DragMode.None) return;
        if (id == "all") { selection = extent; showBar = true; }
        else if (!Selected) return;
        else if (Tools.Contains(id)) tool = id;
        else switch (id)
        {
            case "copy": case "save": case "pin":
                outputting = true;
                try { onResult(id, Render(source, selection, history.Marks)); }
                catch (Exception ex) when (IsVisible && !closed)
                {
                    MessageBox.Show(this, ex.Message, "Не удалось создать снимок",
                                    MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally { outputting = false; }
                return;
            case "undo": history.Undo(); break;
            case "redo": history.Redo(); break;
            case "clear": history.Clear(); break;
            case "color": case "width": ShowOptions(id); return;
            case "togglebar": showBar = !showBar; break;
            case "left": case "right": case "up": case "down":
            case "fastleft": case "fastright": case "fastup": case "fastdown":
                int n = id.StartsWith("fast", StringComparison.Ordinal) ? 10 : 1;
                int dx = id.EndsWith("left", StringComparison.Ordinal) ? -n : id.EndsWith("right", StringComparison.Ordinal) ? n : 0;
                int dy = id.EndsWith("up", StringComparison.Ordinal) ? -n : id.EndsWith("down", StringComparison.Ordinal) ? n : 0;
                selection = Moved(selection, dx, dy, extent);
                break;
        }
        Refresh();
    }
}
