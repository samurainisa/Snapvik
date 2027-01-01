using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace CaptureApp
{
    // All geometry and strokes live in original image pixels. The view and its
    // chrome are projected independently, so changing DPI never affects a crop.
    internal sealed class Editor : Form
    {
        private enum DragMode { None, New, Resize, Move, Draw }

        private static readonly Color Mint = Color.FromArgb(99, 242, 204);
        private static readonly Color Graphite = Color.FromArgb(27, 30, 34);
        private static readonly Color DarkInk = Color.FromArgb(7, 37, 35);
        private static readonly string[] Tools = {
            "select", "pen", "line", "arrow", "box", "highlight", "text", "redact", "number"
        };
        private static readonly string[] Actions = {
            "color", "width", "undo", "redo", "pin", "save", "copy", "cancel"
        };

        private readonly Bitmap source;
        private readonly Rectangle extent;
        private readonly Action<string, Bitmap> onResult;
        private readonly bool quick, spanDisplays;
        private readonly History history = new History();
        private readonly Dictionary<string, Rectangle> buttons = new Dictionary<string, Rectangle>();
        private readonly string[] toolbar;
        private Rectangle viewport, selection, previous, bar;
        private Point origin, textAnchor;
        private DragMode drag;
        private int handle;
        private string tool = "select", hover = "", pressed = "";
        private bool showBar = true, outputting;
        private float dpi = 1;
        private Mark draft;
        private TextBox input;
        private ContextMenuStrip menu;
        private static readonly StringFormat Centered = new StringFormat {
            Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };

        internal Editor(Bitmap image, Rectangle screenBounds, bool full, bool quick,
                        Action<string, Bitmap> onResult)
        {
            source = image ?? throw new ArgumentNullException(nameof(image));
            extent = new Rectangle(Point.Empty, image.Size);
            this.quick = quick;
            spanDisplays = !full;
            this.onResult = onResult ?? throw new ArgumentNullException(nameof(onResult));
            toolbar = Prefs.Toolbar().Where(id => Tools.Contains(id) || Actions.Contains(id)).Distinct().ToArray();
            if (full) selection = extent;
            Text = "Разметка снимка";
            AccessibleName = Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            Bounds = screenBounds;
            Cursor = Cursors.Cross;
            LayoutCanvas();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutCanvas();
            Activate();
            Focus();
        }

        // Preserve the frozen image, marks and selection if a monitor disappears.
        // Recompute the toolbar even when only the monitor origin has changed.
        internal void RefitDisplays()
        {
            if (IsDisposed || Disposing) return;
            if (menu != null) menu.Close();
            EndText(true);
            if (drag != DragMode.None) selection = previous;
            drag = DragMode.None;
            draft = null;
            hover = pressed = "";
            Capture = false;
            var target = spanDisplays ? SystemInformation.VirtualScreen : Screen.FromRectangle(Bounds).Bounds;
            if (target.Width > 0 && target.Height > 0) Bounds = target;
            LayoutCanvas();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (source != null && !IsDisposed) LayoutCanvas();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            LayoutCanvas();
        }

        private void LayoutCanvas()
        {
            if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
            dpi = Math.Max(1f, DeviceDpi / 96f);
            viewport = Fit(source.Size, ClientSize);
            LayoutTools();
            Invalidate();
        }

        private static Rectangle Fit(Size image, Size client)
        {
            double ratio = Math.Min(1, Math.Min((double)client.Width / image.Width,
                                                 (double)client.Height / image.Height));
            int w = Math.Max(1, (int)Math.Round(image.Width * ratio));
            int h = Math.Max(1, (int)Math.Round(image.Height * ratio));
            return new Rectangle((client.Width - w) / 2, (client.Height - h) / 2, w, h);
        }

        private int D(float n) { return (int)Math.Round(n * dpi); }
        private float ScaleX { get { return (float)viewport.Width / extent.Width; } }
        private float ScaleY { get { return (float)viewport.Height / extent.Height; } }
        private bool Selected { get { return selection.Width > 0 && selection.Height > 0; } }
        private bool BarVisible { get { return Selected && showBar && drag == DragMode.None && !bar.IsEmpty && input == null; } }

        private static int Clamp(int x, int min, int max) { return Math.Max(min, Math.Min(x, max)); }

        private static Point Limit(Point point, Rectangle r)
        {
            return new Point(Clamp(point.X, r.Left, r.Right), Clamp(point.Y, r.Top, r.Bottom));
        }

        private static Rectangle Between(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                                      Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        private Point ImagePoint(Point p)
        {
            return Limit(new Point((int)Math.Round((p.X - viewport.Left) / ScaleX),
                                   (int)Math.Round((p.Y - viewport.Top) / ScaleY)), extent);
        }

        private Point ViewPoint(Point p)
        {
            return new Point(viewport.Left + (int)Math.Round(p.X * ScaleX),
                             viewport.Top + (int)Math.Round(p.Y * ScaleY));
        }

        private Rectangle ViewSelection()
        {
            return Between(ViewPoint(selection.Location), ViewPoint(new Point(selection.Right, selection.Bottom)));
        }

        private static Point[] Handles(Rectangle r)
        {
            int x = r.Left + r.Width / 2, y = r.Top + r.Height / 2;
            return new[] {
                new Point(r.Left, r.Top), new Point(x, r.Top), new Point(r.Right, r.Top),
                new Point(r.Right, y), new Point(r.Right, r.Bottom), new Point(x, r.Bottom),
                new Point(r.Left, r.Bottom), new Point(r.Left, y)
            };
        }

        private int HitHandle(Point p)
        {
            if (!Selected || tool != "select") return -1;
            var handles = Handles(ViewSelection());
            int nearest = -1;
            double distance = Math.Pow(D(9), 2);
            for (int i = 0; i < handles.Length; i++)
            {
                double d = Math.Pow(handles[i].X - p.X, 2) + Math.Pow(handles[i].Y - p.Y, 2);
                if (d <= distance) { distance = d; nearest = i; }
            }
            return nearest;
        }

        private static Rectangle Resized(Rectangle r, int index, Point p)
        {
            int left = index == 0 || index >= 6 ? p.X : r.Left;
            int right = index >= 2 && index <= 4 ? p.X : r.Right;
            int top = index <= 2 ? p.Y : r.Top;
            int bottom = index >= 4 && index <= 6 ? p.Y : r.Bottom;
            return Between(new Point(left, top), new Point(right, bottom));
        }

        private static Rectangle Moved(Rectangle r, int dx, int dy, Rectangle within)
        {
            return new Rectangle(Clamp(r.X + dx, within.Left, within.Right - r.Width),
                                 Clamp(r.Y + dy, within.Top, within.Bottom - r.Height), r.Width, r.Height);
        }

        private static Point Constrain(Point from, Point to, bool square)
        {
            int dx = to.X - from.X, dy = to.Y - from.Y;
            if (square)
            {
                int side = Math.Min(Math.Abs(dx), Math.Abs(dy));
                return new Point(from.X + Math.Sign(dx) * side, from.Y + Math.Sign(dy) * side);
            }
            const double step = Math.PI / 4;
            double angle = Math.Round(Math.Atan2(dy, dx) / step) * step;
            double length = Math.Sqrt((double)dx * dx + (double)dy * dy);
            return new Point(from.X + (int)Math.Round(length * Math.Cos(angle)),
                             from.Y + (int)Math.Round(length * Math.Sin(angle)));
        }

        private Mark BeginMark(Point p)
        {
            float width = Math.Max(1, Prefs.Stroke) * dpi / ScaleX;
            return new Mark(tool, p, Prefs.Ink, width, dpi / ScaleX);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (outputting || drag != DragMode.None) return;
            if (input != null) { EndText(true); return; }
            Focus();
            if (e.Button == MouseButtons.Right) { ShowActions(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            pressed = ButtonAt(e.Location);
            if (pressed != "") { Invalidate(); return; }
            origin = ImagePoint(e.Location);
            previous = selection;
            handle = HitHandle(e.Location);
            if (handle >= 0) drag = DragMode.Resize;
            else if (!viewport.Contains(e.Location)) return;
            else if (!Selected || !selection.Contains(origin))
            {
                drag = DragMode.New;
                tool = "select";
                selection = Rectangle.Empty;
            }
            else if (tool == "select")
            {
                if (e.Clicks >= 2 && !string.IsNullOrEmpty(Prefs.DoubleClick)) { Dispatch(Prefs.DoubleClick); return; }
                drag = DragMode.Move;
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
            hover = "";
            Invalidate();
        }

        private void DragTo(Point point)
        {
            Point p = ImagePoint(point);
            bool shift = (ModifierKeys & Keys.Shift) != 0;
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
                    if (shift && (tool == "line" || tool == "arrow" || tool == "box"))
                        p = Limit(Constrain(origin, p, tool == "box"), selection);
                    draft.Extend(p);
                    break;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag != DragMode.None)
            {
                DragTo(e.Location);
                Invalidate();
                return;
            }
            string next = ButtonAt(e.Location);
            if (hover != next) { hover = next; Invalidate(); }
            int h = HitHandle(e.Location);
            if (hover != "") Cursor = Cursors.Hand;
            else if (h >= 0)
            {
                switch (h % 4)
                {
                    case 0: Cursor = Cursors.SizeNWSE; break;
                    case 1: Cursor = Cursors.SizeNS; break;
                    case 2: Cursor = Cursors.SizeNESW; break;
                    default: Cursor = Cursors.SizeWE; break;
                }
            }
            else if (Selected && ViewSelection().Contains(e.Location) && tool == "select") Cursor = Cursors.SizeAll;
            else Cursor = tool == "text" ? Cursors.IBeam : Cursors.Cross;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != "") { hover = ""; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (pressed != "")
            {
                string action = pressed;
                pressed = "";
                if (ButtonAt(e.Location) == action) Dispatch(action);
                else Invalidate();
                return;
            }
            if (drag == DragMode.None) return;
            DragTo(e.Location);
            bool send = drag == DragMode.New && quick && Selected && previous.IsEmpty;
            if (draft != null && draft.HasContent) history.Add(draft);
            if (!Selected) selection = previous;
            if (drag == DragMode.New) showBar = true;
            drag = DragMode.None;
            draft = null;
            LayoutTools();
            Invalidate();
            if (send) Dispatch("copy");
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture || (drag == DragMode.None && pressed == "")) return;
            // Windows can transfer capture to a system menu during a drag.
            if (drag != DragMode.None) selection = previous;
            drag = DragMode.None;
            pressed = "";
            draft = null;
            Invalidate();
        }

        private void BeginText(Point p)
        {
            textAnchor = p;
            Point pos = ViewPoint(p);
            int width = Math.Min(Math.Max(D(150), ViewSelection().Right - pos.X), ClientSize.Width);
            var box = new TextBox {
                BorderStyle = BorderStyle.FixedSingle, MaxLength = 1000, BackColor = Graphite,
                ForeColor = Color.White, Font = new Font("Segoe UI", Math.Max(16, 13 + Prefs.Stroke * 2) * dpi,
                                                        FontStyle.Bold, GraphicsUnit.Pixel),
                Width = width, AccessibleName = "Подпись"
            };
            box.Location = new Point(Clamp(pos.X, 0, ClientSize.Width - width),
                                     Clamp(pos.Y - box.Height / 2, 0, ClientSize.Height - box.Height));
            input = box;
            Controls.Add(box);
            box.Focus();
            Invalidate();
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
                using (var shape = mark.TextShape())
                {
                    RectangleF b = shape.GetBounds();
                    int x = Math.Max(selection.Left, Math.Min(textAnchor.X, selection.Right - (int)Math.Ceiling(b.Width) - 3));
                    int y = Math.Max(selection.Top, Math.Min(textAnchor.Y - (int)(b.Height / 2), selection.Bottom - (int)Math.Ceiling(b.Height) - 3));
                    mark.Start = new Point(x, y);
                }
                history.Add(mark);
            }
            var font = box.Font;
            Controls.Remove(box);
            box.Dispose();
            font.Dispose();
            Focus();
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (input != null)
            {
                if (keyData == Keys.Enter || keyData == Keys.Escape)
                {
                    EndText(keyData == Keys.Enter);
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            string id = Prefs.Match(keyData, "editor");
            if (id == "" && (keyData == Keys.Apps || keyData == (Keys.Shift | Keys.F10)))
            {
                ShowActions(Selected ? Middle(ViewSelection()) : Middle(viewport));
                return true;
            }
            if (id == "") return base.ProcessCmdKey(ref msg, keyData);
            Dispatch(id);
            return true;
        }

        private void Dispatch(string id)
        {
            if (outputting) return;
            if (id == "cancel") { Close(); return; }
            if (id == "gap") { Invalidate(); return; }
            if (drag != DragMode.None) return;
            if (id == "all") { selection = extent; showBar = true; }
            else if (!Selected) return;
            else if (Tools.Contains(id)) tool = id;
            else switch (id)
            {
                case "copy": case "save": case "pin":
                    outputting = true;
                    try
                    {
                        var output = Render(source, selection, history.Marks);
                        onResult(id, output);
                    }
                    catch (Exception ex)
                    {
                        if (IsDisposed || !Visible) throw;
                        MessageBox.Show(this, ex.Message, "Не удалось создать снимок",
                                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            LayoutTools();
            Invalidate();
        }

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
            internal Point Start;
            internal int Number;
            internal string Text;
            private readonly Color ink;
            private readonly float weight, unit;
            private readonly List<Point> path;
            private Point end;
            internal bool HasContent
            {
                get
                {
                    if (Kind == "pen") return true;
                    if (Kind == "line" || Kind == "arrow") return end != Start;
                    return Start.X != end.X && Start.Y != end.Y;
                }
            }

            internal Mark(string kind, Point start, Color color, float lineWidth, float unitSize)
            {
                Kind = kind;
                Start = end = start;
                ink = Color.FromArgb(255, color);
                weight = lineWidth;
                unit = unitSize;
                if (kind == "pen") path = new List<Point> { start };
            }

            internal void Extend(Point point)
            {
                if (Kind == "pen" && point != end) path.Add(point);
                end = point;
            }

            private Color Contrast
            {
                get { return (ink.R * 0.299 + ink.G * 0.587 + ink.B * 0.114) > 140 ? Color.Black : Color.White; }
            }

            internal GraphicsPath TextShape()
            {
                var outline = new GraphicsPath();
                float size = Math.Max(16 * unit, 13 * unit + 2 * weight);
                using (var font = new FontFamily("Segoe UI"))
                using (var format = new StringFormat(StringFormat.GenericTypographic))
                {
                    format.FormatFlags |= StringFormatFlags.NoWrap;
                    outline.AddString(Text, font, (int)FontStyle.Bold, size, Start, format);
                }
                // Place the top of the ink on the anchor, without font ascender padding.
                RectangleF bounds = outline.GetBounds();
                using (var translate = new Matrix())
                {
                    translate.Translate(Start.X - bounds.Left, Start.Y - bounds.Top);
                    outline.Transform(translate);
                }
                return outline;
            }

            private void Arrow(Graphics g, Pen pen, Brush brush)
            {
                float dx = end.X - Start.X, dy = end.Y - Start.Y;
                float length = (float)Math.Sqrt(dx * dx + dy * dy);
                if (length <= 0) return;
                float head = Math.Min(length, Math.Max(10 * unit, weight * 4.5f));
                float wing = head * 0.46f;
                g.TranslateTransform(end.X, end.Y);
                g.RotateTransform((float)(180 * Math.Atan2(dy, dx) / Math.PI));
                pen.Width = Math.Min(weight, head * 0.32f);
                g.DrawLine(pen, -length, 0, -head * 0.64f, 0);
                g.FillPolygon(brush, new[] {
                    new PointF(0, 0), new PointF(-head, wing), new PointF(-head * 0.78f, 0), new PointF(-head, -wing)
                });
            }

            private void Badge(Graphics g, Brush brush)
            {
                using (var font = new Font("Segoe UI", Math.Max(13 * unit, 10 * unit + weight),
                                           FontStyle.Bold, GraphicsUnit.Pixel))
                using (var border = new Pen(Color.FromArgb(200, Contrast), 1.25f * unit))
                using (var text = new SolidBrush(Contrast))
                {
                    string label = Number.ToString();
                    var measured = g.MeasureString(label, font);
                    float radius = Math.Max(measured.Width + 6 * unit, measured.Height + 7 * unit) / 2;
                    var r = new RectangleF(Start.X - radius, Start.Y - radius, radius * 2, radius * 2);
                    g.FillEllipse(brush, r);
                    g.DrawEllipse(border, r);
                    g.DrawString(label, font, text, r, Centered);
                }
            }

            internal void Draw(Graphics g)
            {
                var state = g.Save();
                try
                {
                    Rectangle r = Between(Start, end);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var brush = new SolidBrush(ink))
                    using (var pen = new Pen(ink, weight) {
                        LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round
                    })
                    {
                        switch (Kind)
                        {
                            case "pen":
                                if (path.Count == 1) g.FillEllipse(brush, Start.X - weight / 2, Start.Y - weight / 2, weight, weight);
                                else g.DrawLines(pen, path.ToArray());
                                break;
                            case "line": g.DrawLine(pen, Start, end); break;
                            case "arrow": Arrow(g, pen, brush); break;
                            case "box":
                                if (r.Width > 0 && r.Height > 0) g.DrawRectangle(pen, r);
                                break;
                            case "highlight":
                                using (var translucent = new SolidBrush(Color.FromArgb(92, ink)))
                                    g.FillRectangle(translucent, r);
                                break;
                            case "redact":
                                // The export transform is a whole-pixel translation. Disable
                                // antialiasing so every pixel inside the box is opaque black.
                                g.SmoothingMode = SmoothingMode.None;
                                g.CompositingMode = CompositingMode.SourceCopy;
                                g.FillRectangle(Brushes.Black, r);
                                break;
                            case "number": Badge(g, brush); break;
                            case "text":
                                using (var outline = TextShape())
                                using (var halo = new Pen(Color.FromArgb(220, Contrast), 2 * unit) { LineJoin = LineJoin.Round })
                                {
                                    g.DrawPath(halo, outline);
                                    g.FillPath(brush, outline);
                                }
                                break;
                        }
                    }
                }
                finally { g.Restore(state); }
            }
        }

        private static Bitmap Render(Bitmap image, Rectangle selection, IEnumerable<Mark> marks)
        {
            Rectangle crop = Rectangle.Intersect(new Rectangle(Point.Empty, image.Size), selection);
            if (crop.Width < 1 || crop.Height < 1) throw new InvalidOperationException("Выберите область для снимка.");
            var output = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (var g = Graphics.FromImage(output))
                {
                    g.PageUnit = GraphicsUnit.Pixel;
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(image, new Rectangle(Point.Empty, crop.Size), crop, GraphicsUnit.Pixel);
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.PixelOffsetMode = PixelOffsetMode.Default;
                    g.TranslateTransform(-crop.X, -crop.Y);
                    foreach (var mark in marks) mark.Draw(g);
                }
                return output;
            }
            catch { output.Dispose(); throw; }
        }

        private Rectangle MonitorAt(Point local)
        {
            Point global = new Point(Left + local.X, Top + local.Y);
            Rectangle screen = Screen.FromPoint(global).Bounds;
            screen.Offset(-Left, -Top);
            var overlap = Rectangle.Intersect(ClientRectangle, screen);
            return overlap.Width > 0 && overlap.Height > 0 ? overlap : ClientRectangle;
        }

        private static Point Middle(Rectangle r)
        {
            return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        }

        private static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            var shape = new GraphicsPath();
            shape.AddArc(r.Left, r.Top, d, d, 180, 90);
            shape.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            shape.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            shape.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            shape.CloseFigure();
            return shape;
        }

        private void Pill(Graphics g, string title, Point center, Rectangle limit, bool small)
        {
            using (var font = new Font("Segoe UI", (small ? 12 : 13) * dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var measured = g.MeasureString(title, font);
                int w = Math.Min(limit.Width, (int)Math.Ceiling(measured.Width) + D(small ? 16 : 28));
                int h = (int)Math.Ceiling(measured.Height) + D(small ? 8 : 14);
                var r = new Rectangle(Clamp(center.X - w / 2, limit.Left + D(4), limit.Right - w - D(4)),
                                      Clamp(center.Y - h / 2, limit.Top + D(4), limit.Bottom - h - D(4)), w, h);
                using (var shape = Round(r, D(small ? 8 : 16)))
                using (var bg = new SolidBrush(Color.FromArgb(238, Graphite)))
                using (var rim = new Pen(Color.FromArgb(44, Color.White)))
                {
                    g.FillPath(bg, shape);
                    g.DrawPath(rim, shape);
                    g.DrawString(title, font, Brushes.White, r, Centered);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.PageUnit = GraphicsUnit.Pixel;
            g.Clear(Graphite);
            if (viewport.Size == source.Size) g.DrawImageUnscaled(source, viewport.Location);
            else
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, viewport, extent, GraphicsUnit.Pixel);
            }
            var r = ViewSelection();
            var state = g.Save();
            if (Selected) g.ExcludeClip(r);
            using (var dim = new SolidBrush(Color.FromArgb(Selected ? 124 : 72, Color.Black)))
                g.FillRectangle(dim, viewport);
            g.Restore(state);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!Selected)
            {
                Rectangle screen = MonitorAt(PointToClient(MousePosition));
                string hint = quick ? "Выделите область для копирования" : "Выделите область";
                string all = Prefs.Label("fullscreen");
                if (string.IsNullOrEmpty(all)) all = Prefs.Label("all");
                if (!string.IsNullOrEmpty(all)) hint += "    ·    " + all + "  Весь экран";
                if (!string.IsNullOrEmpty(Prefs.Label("cancel"))) hint += "    ·    " + Prefs.Label("cancel") + "  Отмена";
                Pill(g, hint, new Point(Middle(screen).X, screen.Top + D(62)), screen, false);
                return;
            }

            state = g.Save();
            g.SetClip(r, CombineMode.Intersect);
            g.TranslateTransform(viewport.X, viewport.Y);
            g.ScaleTransform(ScaleX, ScaleY);
            foreach (var mark in history.Marks) mark.Draw(g);
            if (draft != null) draft.Draw(g);
            g.Restore(state);
            if (!showBar && drag == DragMode.None) return;
            using (var outline = new Pen(Color.FromArgb(105, Color.Black), 3 * dpi))
            using (var stroke = new Pen(Mint, 1.5f * dpi))
            {
                g.DrawRectangle(outline, r);
                g.DrawRectangle(stroke, r);
            }
            if (tool == "select" && drag == DragMode.None)
            {
                using (var rim = new Pen(Color.FromArgb(150, Color.Black), dpi))
                foreach (var p in Handles(r))
                {
                    var dot = new RectangleF(p.X - 3.5f * dpi, p.Y - 3.5f * dpi, 7 * dpi, 7 * dpi);
                    g.FillEllipse(Brushes.White, dot);
                    g.DrawEllipse(rim, dot);
                }
            }
            if (selection != extent || drag != DragMode.None)
            {
                var screen = MonitorAt(r.Location);
                int y = r.Top - D(21);
                if (y < screen.Top + D(15) || (BarVisible && y >= bar.Top && y <= bar.Bottom)) y = r.Top + D(21);
                Pill(g, selection.Width + " × " + selection.Height, new Point(r.Left + D(52), y), screen, true);
            }
            if (BarVisible) DrawToolbar(g);
        }

        private static int Group(string id)
        {
            if (Tools.Contains(id)) return 0;
            if (id == "color" || id == "width") return 1;
            if (id == "undo" || id == "redo") return 2;
            return id == "cancel" ? 4 : 3;
        }

        private void LayoutTools()
        {
            buttons.Clear();
            bar = Rectangle.Empty;
            if (!Selected || toolbar.Length == 0) return;
            Rectangle r = ViewSelection();
            Rectangle screen = MonitorAt(Middle(r));
            int margin = D(12), pad = D(6), cell = D(35), gap = D(9), row = D(39);
            int room = Math.Max(cell, screen.Width - 2 * margin - 2 * pad);
            int gaps = 0;
            for (int i = 1; i < toolbar.Length; i++)
                if (Group(toolbar[i]) != Group(toolbar[i - 1])) gaps++;
            bool label = toolbar.Length * cell + gaps * gap + D(86) <= room;
            int x = 0, y = 0, widest = 0;
            string last = "";
            foreach (string id in toolbar)
            {
                if (x != 0 && Group(id) != Group(last)) x += gap;
                int width = cell + (id == "copy" && label ? D(86) : 0);
                if (x + width > room) { x = 0; y += row; }
                buttons[id] = new Rectangle(x + pad, y + pad, width, cell);
                x += width;
                widest = Math.Max(widest, x);
                last = id;
            }
            int w = widest + 2 * pad, h = y + cell + 2 * pad;
            int left = Clamp(Middle(r).X - w / 2, screen.Left + margin, screen.Right - margin - w);
            int top = r.Bottom + D(14);
            if (top + h + margin > screen.Bottom)
            {
                top = r.Top - h - D(14);
                if (top < screen.Top + margin) top = screen.Bottom - h - margin;
            }
            bar = new Rectangle(left, top, w, h);
            foreach (string id in toolbar)
            {
                Rectangle b = buttons[id];
                b.Offset(left, top);
                buttons[id] = b;
            }
        }

        private string ButtonAt(Point p)
        {
            if (BarVisible && bar.Contains(p))
            {
                foreach (var b in buttons) if (b.Value.Contains(p)) return b.Key;
                return "gap"; // Consume clicks in the panel padding.
            }
            return "";
        }

        private bool Available(string id)
        {
            return (id != "undo" || history.CanUndo) && (id != "redo" || history.CanRedo);
        }

        private void DrawToolbar(Graphics g)
        {
            var shadow = bar;
            shadow.Offset(0, D(3));
            shadow.Inflate(D(3), D(3));
            using (var shade = new SolidBrush(Color.FromArgb(42, Color.Black)))
            using (var soft = Round(shadow, D(19)))
            using (var shape = Round(bar, D(16)))
            using (var bg = new SolidBrush(Color.FromArgb(248, Graphite)))
            using (var rim = new Pen(Color.FromArgb(48, Color.White), dpi))
            {
                g.FillPath(shade, soft);
                g.FillPath(bg, shape);
                g.DrawPath(rim, shape);
                Rectangle previousBox = Rectangle.Empty;
                foreach (string id in toolbar)
                {
                    var r = buttons[id];
                    if (!previousBox.IsEmpty && previousBox.Top == r.Top && r.Left > previousBox.Right)
                    {
                        int cx = (previousBox.Right + r.Left) / 2;
                        g.DrawLine(rim, cx, r.Top + D(7), cx, r.Bottom - D(7));
                    }
                    previousBox = r;
                    bool active = id == tool || id == "copy";
                    bool hot = id == hover && Available(id);
                    if (active || hot)
                    {
                        Color fill = active ? (hot ? Color.FromArgb(134, 249, 218) : Mint) : Color.FromArgb(31, Color.White);
                        if (pressed == id) fill = active ? Color.FromArgb(70, 207, 177) : Color.FromArgb(54, Color.White);
                        r.Inflate(-D(1), -D(1));
                        using (var path = Round(r, D(10)))
                        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                    }
                    Color foreground = active ? DarkInk : Color.FromArgb(Available(id) ? 238 : 80, Color.White);
                    bool named = id == "copy" && r.Width > D(70);
                    var center = Middle(r);
                    if (named)
                    {
                        center.X = r.X + D(19);
                        using (var font = new Font("Segoe UI", 12.5f * dpi, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var ink = new SolidBrush(foreground))
                        {
                            var text = Rectangle.FromLTRB(r.Left + D(28), r.Top, r.Right - D(3), r.Bottom);
                            g.DrawString("Копировать", font, ink, text, Centered);
                        }
                    }
                    Glyph(g, id, center, foreground);
                }
            }

            Rectangle button;
            if (hover == "" || !buttons.TryGetValue(hover, out button)) return;
            var screen = MonitorAt(Middle(button));
            string keys = Prefs.Label(hover);
            string hint = Prefs.Title(hover) + (string.IsNullOrEmpty(keys) ? "" : "    " + keys);
            int y = bar.Bottom + D(37) <= screen.Bottom ? bar.Bottom + D(20) : bar.Top - D(20);
            Pill(g, hint, new Point(Middle(button).X, y), screen, true);
        }

        private void Glyph(Graphics g, string id, Point center, Color color)
        {
            var state = g.Save();
            g.TranslateTransform(center.X - 10 * dpi, center.Y - 10 * dpi);
            g.ScaleTransform(dpi, dpi);
            using (var pen = new Pen(color, 1.65f) {
                LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round
            })
            using (var brush = new SolidBrush(color))
            {
                switch (id)
                {
                    case "select":
                        g.FillPolygon(brush, new[] {
                            new Point(4, 2), new Point(17, 12), new Point(11, 12),
                            new Point(14, 18), new Point(11, 19), new Point(8, 13), new Point(4, 17)
                        });
                        break;
                    case "pen":
                        g.DrawPolygon(pen, new[] { new Point(3, 17), new Point(4, 13), new Point(14, 3),
                                                  new Point(17, 6), new Point(7, 16) });
                        g.DrawLine(pen, 11, 6, 14, 9);
                        break;
                    case "line": g.DrawLine(pen, 3, 17, 17, 3); break;
                    case "arrow":
                        g.DrawLine(pen, 3, 17, 16, 4);
                        g.DrawLines(pen, new[] { new Point(7, 4), new Point(16, 4), new Point(16, 13) });
                        break;
                    case "box":
                        using (var box = Round(new Rectangle(2, 4, 16, 12), 2)) g.DrawPath(pen, box);
                        break;
                    case "highlight":
                        g.DrawPolygon(pen, new[] { new Point(5, 11), new Point(14, 2), new Point(18, 6),
                                                  new Point(9, 15), new Point(6, 14) });
                        g.DrawLine(pen, 3, 16, 6, 13);
                        g.DrawLine(pen, 2, 18, 16, 18);
                        break;
                    case "text":
                    case "number":
                        if (id == "number") g.DrawEllipse(pen, 2, 2, 16, 16);
                        using (var f = new Font("Segoe UI", id == "number" ? 11 : 13, FontStyle.Bold, GraphicsUnit.Pixel))
                            g.DrawString(id == "number" ? "1" : "Aa", f, brush, new RectangleF(-3, -1, 26, 21), Centered);
                        break;
                    case "redact":
                        g.DrawBezier(pen, 1, 10, 6, 3, 14, 3, 19, 10);
                        g.DrawBezier(pen, 1, 10, 6, 17, 14, 17, 19, 10);
                        g.DrawEllipse(pen, 7, 7, 6, 6);
                        using (var mask = new Pen(Graphite, 4)) g.DrawLine(mask, 3, 3, 17, 17);
                        g.DrawLine(pen, 3, 3, 17, 17);
                        break;
                    case "color":
                        using (var ink = new SolidBrush(Prefs.Ink)) g.FillEllipse(ink, 3, 3, 14, 14);
                        g.DrawEllipse(pen, 1, 1, 18, 18);
                        break;
                    case "width":
                        g.DrawLine(pen, 3, 4, 17, 4);
                        pen.Width = 2.5f;
                        g.DrawLine(pen, 3, 10, 17, 10);
                        pen.Width = 4;
                        g.DrawLine(pen, 3, 16, 17, 16);
                        break;
                    case "undo": case "redo":
                        if (id == "redo") { g.TranslateTransform(20, 0); g.ScaleTransform(-1, 1); }
                        g.DrawLines(pen, new[] { new Point(8, 3), new Point(3, 8), new Point(8, 13) });
                        g.DrawLine(pen, 3, 8, 13, 8);
                        g.DrawArc(pen, 9, 8, 8, 8, 270, 180);
                        g.DrawLine(pen, 13, 16, 10, 16);
                        break;
                    case "pin":
                        g.DrawLine(pen, 6, 2, 14, 2);
                        g.DrawLines(pen, new[] { new Point(7, 2), new Point(7, 8), new Point(4, 12),
                            new Point(16, 12), new Point(13, 8), new Point(13, 2) });
                        g.DrawLine(pen, 10, 12, 10, 18);
                        break;
                    case "save":
                        g.DrawLine(pen, 10, 2, 10, 12);
                        g.DrawLines(pen, new[] { new Point(6, 8), new Point(10, 12), new Point(14, 8) });
                        g.DrawLines(pen, new[] { new Point(3, 10), new Point(3, 17), new Point(17, 17), new Point(17, 10) });
                        break;
                    case "copy":
                        using (var copy = Round(new Rectangle(3, 6, 10, 12), 2)) g.DrawPath(pen, copy);
                        g.DrawLines(pen, new[] { new Point(7, 3), new Point(7, 2), new Point(17, 2),
                                                new Point(17, 14), new Point(16, 14) });
                        break;
                    case "cancel":
                        g.DrawLine(pen, 4, 4, 16, 16);
                        g.DrawLine(pen, 16, 4, 4, 16);
                        break;
                }
            }
            g.Restore(state);
        }

        private ContextMenuStrip CreateMenu()
        {
            var popup = new ContextMenuStrip { ShowImageMargin = true, ShowCheckMargin = true };
            popup.Closed += (s, e) =>
            {
                if (menu == popup) menu = null;
                if (!IsDisposed && IsHandleCreated && !Disposing)
                {
                    hover = "";
                    Invalidate();
                    // Let the menu finish dispatching its click before releasing the items.
                    BeginInvoke((Action)popup.Dispose);
                }
                else popup.Dispose();
            };
            menu = popup;
            return popup;
        }

        private void ShowActions(Point point)
        {
            var popup = CreateMenu();
            if (Selected)
            {
                foreach (string id in Tools.Concat(Actions).Concat(new[] { "all", "clear", "togglebar" }))
                {
                    if (id == "color" || id == "undo" || id == "pin" || id == "cancel")
                        popup.Items.Add(new ToolStripSeparator());
                    AddAction(popup, id);
                }
            }
            else
            {
                AddAction(popup, "all");
                AddAction(popup, "cancel");
            }
            popup.Show(this, point);
        }

        private void AddAction(ContextMenuStrip popup, string id)
        {
            var item = new ToolStripMenuItem(Prefs.Title(id)) {
                Enabled = Available(id), Checked = tool == id, ShortcutKeyDisplayString = Prefs.Label(id)
            };
            item.Click += delegate { BeginInvoke((Action)(() => { if (!IsDisposed) Dispatch(id); })); };
            popup.Items.Add(item);
        }

        private void ShowOptions(string id)
        {
            var popup = CreateMenu();
            if (id == "color")
            {
                Color[] colors = {
                    Color.FromArgb(255, 69, 58), Color.Orange, Color.Gold, Color.LimeGreen, Mint,
                    Color.DeepSkyBlue, Color.RoyalBlue, Color.MediumPurple, Color.HotPink, Color.White, Color.Black
                };
                string[] names = { "Красный", "Оранжевый", "Жёлтый", "Зелёный", "Мятный",
                                   "Голубой", "Синий", "Фиолетовый", "Розовый", "Белый", "Чёрный" };
                for (int i = 0; i < colors.Length; i++)
                {
                    var tint = colors[i];
                    var item = new ToolStripMenuItem(names[i]) { Checked = tint.ToArgb() == Prefs.Ink.ToArgb() };
                    item.Paint += (sender, e) => {
                        using (var swatch = new SolidBrush(tint))
                        {
                            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                            var spot = new Rectangle(item.Width - D(22), (item.Height - D(12)) / 2, D(12), D(12));
                            e.Graphics.FillEllipse(swatch, spot);
                            e.Graphics.DrawEllipse(Pens.Gray, spot);
                        }
                    };
                    item.Click += delegate { Prefs.Ink = tint; };
                    popup.Items.Add(item);
                }
                popup.Items.Add(new ToolStripSeparator());
                popup.Items.Add("Другой цвет…", null, (s, e) => BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    using (var dialog = new ColorDialog { Color = Prefs.Ink, FullOpen = true })
                    {
                        if (dialog.ShowDialog(this) == DialogResult.OK) Prefs.Ink = dialog.Color;
                    }
                    Invalidate();
                })));
            }
            else
            {
                foreach (int value in new[] { 2, 3, 5, 8, 12 })
                {
                    var item = new ToolStripMenuItem(value + " пт") { Checked = Prefs.Stroke == value };
                    item.Click += delegate { Prefs.Stroke = value; };
                    popup.Items.Add(item);
                }
            }
            Rectangle anchor;
            Point point = BarVisible && buttons.TryGetValue(id, out anchor)
                ? new Point(anchor.Left, anchor.Bottom + D(4)) : PointToClient(MousePosition);
            popup.Show(this, point);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (input != null) { var font = input.Font; input.Dispose(); input = null; font.Dispose(); }
                if (menu != null) { menu.Dispose(); menu = null; }
                if (source != null) source.Dispose();
            }
            base.Dispose(disposing);
        }

        // The release test runs on a Windows desktop without opening a capture
        // overlay, asking for screen contents, or touching the system clipboard.
        internal static void SelfTest()
        {
            var canvas = new Rectangle(0, 0, 192, 120);
            Rectangle selection = Between(new Point(154, 91), new Point(24, 21));
            if (selection != new Rectangle(24, 21, 130, 70) ||
                Resized(selection, 0, new Point(4, 6)) != new Rectangle(4, 6, 150, 85) ||
                Moved(selection, 1000, -1000, canvas) != new Rectangle(62, 0, 130, 70) ||
                Fit(canvas.Size, new Size(96, 80)) != new Rectangle(0, 10, 96, 60) ||
                Constrain(new Point(31, 31), new Point(100, 8), true) != new Point(54, 8))
                throw new InvalidOperationException("Editor geometry failed.");

            using (var photo = new Bitmap(canvas.Width, canvas.Height))
            {
                using (var g = Graphics.FromImage(photo)) g.Clear(Color.White);
                photo.SetPixel(selection.Left, selection.Top, Color.Tomato);
                photo.SetPixel(selection.Right - 1, selection.Bottom - 1, Color.CadetBlue);
                var edits = new History();
                var redact = new Mark("redact", new Point(83, 68), Color.Red, 3, 1);
                redact.Extend(new Point(52, 33));
                edits.Add(redact);
                using (var crop = Render(photo, selection, edits.Marks))
                {
                    if (crop.Size != selection.Size) throw new Exception("Crop size changed.");
                    var covered = new Rectangle(52, 33, 31, 35);
                    for (int y = 0; y < crop.Height; y++)
                    for (int x = 0; x < crop.Width; x++)
                    {
                        int px = x + selection.X, py = y + selection.Y;
                        Color expected = covered.Contains(px, py) ? Color.Black : photo.GetPixel(px, py);
                        if (crop.GetPixel(x, y).ToArgb() != expected.ToArgb())
                            throw new Exception("Redaction or crop origin incorrect at " + x + ", " + y);
                    }
                }
                var badge = new Mark("number", new Point(71, 48), Color.Red, 3, 1) { Number = edits.NextNumber };
                edits.Add(badge);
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
                    var mark = new Mark(id, new Point(59, 49), Color.Red, 3, 1) { Text = "Тест", Number = 1 };
                    mark.Extend(new Point(98, 68));
                    using (var crop = Render(photo, selection, new[] { mark }))
                    {
                        bool visible = false;
                        for (int y = 1; y < crop.Height - 1 && !visible; y++)
                        for (int x = 1; x < crop.Width - 1; x++)
                            if (crop.GetPixel(x, y).ToArgb() != Color.White.ToArgb()) { visible = true; break; }
                        if (!visible) throw new Exception("Invisible mark: " + id);
                    }
                }
            }

            // Preview at a different scale and dispatch through the real callback.
            int outputs = 0;
            using (var editor = new Editor(new Bitmap(1600, 1000), new Rectangle(0, 0, 720, 480), true, false,
                    (id, result) =>
                    {
                        using (result)
                        {
                            if (id != "save" || result.Size != new Size(1600, 1000))
                                throw new Exception("The preview was exported instead of the original.");
                            outputs++;
                        }
                    }))
            {
                foreach (var b in editor.buttons.Values)
                    if (!editor.ClientRectangle.Contains(b)) throw new Exception("Toolbar control out of bounds.");
                using (var image = new Bitmap(editor.ClientSize.Width, editor.ClientSize.Height))
                using (var g = Graphics.FromImage(image))
                using (var args = new PaintEventArgs(g, editor.ClientRectangle)) editor.OnPaint(args);
                editor.Dispatch("save");
                if (outputs != 1) throw new Exception("Editor callback failed.");
            }
        }
    }
}
