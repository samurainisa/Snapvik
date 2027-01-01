using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CaptureApp
{
    /// A pin owns its independent full-resolution bitmap. Zoom changes only the preview.
    internal sealed class Pin : Form
    {
        private readonly Bitmap image;
        private readonly Func<string, Bitmap, bool> output;
        private readonly ContextMenuStrip commands = new ContextMenuStrip();
        private readonly ToolTip hint = new ToolTip { InitialDelay = 300 };
        private string[] buttons = new string[0];
        private static string Glyph(string id)
        {
            switch (id)
            {
                case "copy": return "\uE8C8";
                case "save": return "\uE74E";
                case "cancel": return "\uE711";
                case "zoomreset": return "\uE9A6";
                case "zoomin": return "\uE8A3";
                case "zoomout": return "\uE71F";
                default: return "";
            }
        }

        internal void RefreshButtons()
        {
            buttons = Array.FindAll(new [] { Prefs.PinLeft, Prefs.PinRight }, id => Glyph(id).Length > 0);
            hot = -1;
            hint.RemoveAll();
            Cursor = Cursors.Default;
            Invalidate();
        }
        private Point downPoint, downOrigin;
        private bool moving, hover;
        private int hot = -1;
        private float dpi;
        private double zoom = 1;
        private int Px(int units) => (int)Math.Round(units * dpi);

        internal Pin(Bitmap image, int count, Func<string, Bitmap, bool> output)
        {
            this.image = image;
            this.output = output;
            Text = Prefs.Brand + " · Закреплённый снимок";
            AccessibleName = Text;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            BackColor = ShellTheme.Graphite;
            dpi = ShellTheme.Scale(Cursor.Position);
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            var size = Fit(image.Size, area.Size, dpi, ref zoom, 0.62);
            int pad = Px(16 + count % 7 * 18);
            Bounds = new Rectangle(ShellTheme.Fit(area, size, area.Right - size.Width - pad,
                                                area.Top + pad), size);
            commands.Opening += (s, e) =>
            {
                foreach (ToolStripMenuItem item in commands.Items)
                    item.ShortcutKeyDisplayString = Prefs.Label("pin." + item.Name);
            };
            foreach (var id in new [] { "copy", "save", "zoomin", "zoomout", "zoomreset", "cancel" })
            {
                var item = new ToolStripMenuItem(Prefs.Title("pin." + id)) { Name = id };
                item.Click += (s, e) => InvokeAction(id);
                commands.Items.Add(item);
            }
            ContextMenuStrip = commands;
            RefreshButtons();
        }

        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ClassStyle |= 0x20000; p.ExStyle |= 0x80; return p; }
        }

        protected override bool ShowWithoutActivation => true;

        // Extreme aspect ratios get letterboxing rather than stretched pixels.
        private static Size Fit(Size source, Size area, float scale, ref double factor, double fraction = 1)
        {
            double max = Math.Min((double)area.Width / source.Width, (double)area.Height / source.Height) * fraction;
            double min = Math.Min(112.0 * scale / source.Width, 58.0 * scale / source.Height);
            factor = Math.Min(max, Math.Max(min, factor));
            return new Size(Math.Min(area.Width, (int)Math.Round(Math.Max(112 * scale, source.Width * factor))),
                            Math.Min(area.Height, (int)Math.Round(Math.Max(52 * scale, source.Height * factor))));
        }

        internal static void SelfTest()
        {
            var area = new Size(1920, 1080);
            foreach (var source in new [] { new Size(1, 1), new Size(6000, 20), new Size(20, 6000), new Size(4096, 2160) })
            {
                double factor = 1;
                Size fit = Fit(source, area, 1.5f, ref factor, 0.62);
                if (fit.Width > area.Width || fit.Height > area.Height || fit.Width < 168 || fit.Height < 78 ||
                    source.Width * factor > fit.Width + 1 || source.Height * factor > fit.Height + 1)
                    throw new Exception("Invalid pinned preview bounds.");
            }
            var sample = new Bitmap(400, 200);
            using (var g = Graphics.FromImage(sample)) g.Clear(Color.Turquoise);
            using (var pin = new Pin(sample, 0, (id, shot) => true))
            using (var bitmap = new Bitmap(pin.Width, pin.Height))
            {
                pin.DrawToBitmap(bitmap, pin.ClientRectangle);
                if (bitmap.GetPixel(pin.Width / 2, pin.Height / 2).G < 150)
                    throw new Exception("Pinned bitmap was not rendered.");
            }
        }

        internal void KeepVisible()
        {
            var area = Screen.FromRectangle(Bounds).WorkingArea;
            dpi = ShellTheme.Scale(area.Location);
            var size = Fit(image.Size, area.Size, dpi, ref zoom);
            Bounds = new Rectangle(ShellTheme.Fit(area, size, Left, Top), size);
            Invalidate();
        }

        private void Zoom(double factor, Point pivot)
        {
            var area = Screen.FromRectangle(Bounds).WorkingArea;
            dpi = ShellTheme.Scale(area.Location);
            zoom = factor;
            var size = Fit(image.Size, area.Size, dpi, ref zoom);
            int x = Left + pivot.X - (int)Math.Round((double)pivot.X * size.Width / Width);
            int y = Top + pivot.Y - (int)Math.Round((double)pivot.Y * size.Height / Height);
            Bounds = new Rectangle(ShellTheme.Fit(area, size, x, y), size);
            Invalidate();
        }

        private void InvokeAction(string id)
        {
            var center = new Point(Width / 2, Height / 2);
            switch (id)
            {
                case "copy":
                case "save": output(id, image); break;
                case "zoomin": Zoom(zoom * 1.2, center); break;
                case "zoomout": Zoom(zoom / 1.2, center); break;
                case "zoomreset": Zoom(1, center); break;
                case "cancel": Close(); break;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            string id = Prefs.Match(keys, "pin");
            if (string.IsNullOrEmpty(id)) return base.ProcessCmdKey(ref msg, keys);
            InvokeAction(id);
            return true;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (ClientSize.Width < 1 || ClientSize.Height < 1 || dpi <= 0) return;
            using (var path = ShellTheme.Rounded(ClientRectangle, Px(8))) Region = new Region(path);
            Invalidate();
        }

        private Rectangle Tools => new Rectangle(Width - Px(6 + buttons.Length * 31), Px(6),
                                                    Px(buttons.Length * 31), Px(31));

        private int Hit(Point p)
        {
            if (!hover || buttons.Length == 0 || !Tools.Contains(p)) return -1;
            return Math.Min(buttons.Length - 1, (p.X - Tools.Left) * buttons.Length / Tools.Width);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            hot = -1;
            hint.RemoveAll();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            Activate();
            int target = Hit(e.Location);
            if (target >= 0) { InvokeAction(buttons[target]); return; }
            if (e.Clicks >= 2 && !string.IsNullOrEmpty(Prefs.PinDoubleClick))
            {
                InvokeAction(Prefs.PinDoubleClick);
                return;
            }
            downOrigin = Location;
            downPoint = Cursor.Position;
            moving = true;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (moving)
            {
                var p = Cursor.Position;
                Location = new Point(downOrigin.X + p.X - downPoint.X, downOrigin.Y + p.Y - downPoint.Y);
                return;
            }
            int next = Hit(e.Location);
            if (next == hot) return;
            hot = next;
            Cursor = hot >= 0 ? Cursors.Hand : Cursors.Default;
            hint.RemoveAll();
            if (hot >= 0)
            {
                var command = "pin." + buttons[hot];
                hint.SetToolTip(this, Prefs.Title(command) + "   " + Prefs.Label(command));
            }
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (moving && !Capture) { moving = false; KeepVisible(); }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!moving) return;
            moving = false;
            Capture = false;
            KeepVisible();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Zoom(zoom * Math.Pow(1.13, e.Delta / 120.0), e.Location);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.InterpolationMode = zoom > 2 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            int w = Math.Max(1, (int)Math.Round(image.Width * zoom));
            int h = Math.Max(1, (int)Math.Round(image.Height * zoom));
            g.DrawImage(image, new Rectangle((Width - w) / 2, (Height - h) / 2, w, h),
                        new Rectangle(Point.Empty, image.Size), GraphicsUnit.Pixel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var outline = ShellTheme.Rounded(Rectangle.Inflate(ClientRectangle, -1, -1), Px(8)))
            using (var pen = new Pen(Color.FromArgb(95, Color.White)))
                g.DrawPath(pen, outline);
            if (!hover || moving || buttons.Length == 0) return;
            var bar = Tools;
            using (var shape = ShellTheme.Rounded(bar, Px(10)))
            using (var brush = new SolidBrush(Color.FromArgb(235, ShellTheme.Graphite))) g.FillPath(brush, shape);
            using (var font = new Font("Segoe MDL2 Assets", Px(14), FontStyle.Regular, GraphicsUnit.Pixel))
                for (int i = 0; i < buttons.Length; i++)
                {
                    var r = new Rectangle(bar.Left + bar.Width * i / buttons.Length, bar.Top,
                                          bar.Width / buttons.Length, bar.Height);
                    ShellTheme.Label(g, Glyph(buttons[i]), r, font, hot == i ? ShellTheme.Mint : Color.White);
                }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { commands.Dispose(); hint.Dispose(); image.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
