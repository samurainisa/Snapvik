using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CaptureApp
{
    internal static class Program
    {
        [STAThread]
        internal static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (Array.IndexOf(args, "--self-test") >= 0) return TestSuite.Run();

            bool first;
            using (var mutex = new System.Threading.Mutex(true, @"Local\CaptureApp." + Prefs.Brand, out first))
            {
                if (!first)
                {
                    HotkeyWindow.ShowExisting();
                    return 0;
                }
                try
                {
                    Application.ThreadException += (s, e) => Error(e.Exception);
                    using (var shell = new TrayApp()) Application.Run(shell);
                    return 0;
                }
                catch (Exception e) { Error(e); return 1; }
                finally { mutex.ReleaseMutex(); }
            }
        }

        internal static void Error(Exception e)
        {
            MessageBox.Show(Form.ActiveForm, e.Message, Prefs.Brand, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        internal static void SelfTest()
        {
            var desktop = new Rectangle(-1920, -250, 4480, 1690);
            var clipped = DesktopShot.Local(new Rectangle(-1930, 25, 400, 800), desktop);
            if (clipped != new Rectangle(0, 275, 390, 800)) throw new Exception("Monitor clipping failed.");
            if (HotkeyWindow.ModifierBits(Keys.Control | Keys.Shift | Keys.D2) != 0x4006)
                throw new Exception("Invalid hotkey modifiers.");
            using (var sample = new Bitmap(100, 50))
            {
                sample.SetPixel(20, 10, Color.Tomato);
                using (var crop = DesktopShot.Crop(sample, new Rectangle(20, 10, 7, 4)))
                    if (crop.Size != new Size(7, 4) || crop.GetPixel(0, 0).ToArgb() != Color.Tomato.ToArgb())
                        throw new Exception("Crop lost source pixels.");
            }
            Pin.SelfTest();
            // Exercise the real WinForms layout offscreen, including active timer and pin rows.
            using (var menu = new Launcher(SystemIcons.Application, 5, false, 2, "Ctrl+Alt+F9", id => { }))
            using (var bitmap = new Bitmap(menu.Width, menu.Height))
            {
                if (menu.Controls.Count != 10) throw new Exception("Launcher actions missing.");
                var occupied = new List<Rectangle>();
                foreach (Control control in menu.Controls)
                {
                    if (!menu.ClientRectangle.Contains(control.Bounds) || string.IsNullOrEmpty(control.AccessibleName)
                        || occupied.Exists(r => control.Bounds.IntersectsWith(r)))
                        throw new Exception("Invalid launcher button layout.");
                    occupied.Add(control.Bounds);
                }
                menu.DrawToBitmap(bitmap, menu.ClientRectangle);
            }
        }
    }

    // RegisterHotKey posts only the requested combinations to our own hidden window.
    internal sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int ShowMenuMessage = 0x8001;
        private static string Caption => "CaptureApp.Show." + Prefs.Brand;
        private readonly Dictionary<int, string> actions = new Dictionary<int, string>();
        private readonly Action<string> dispatch;
        private int sequence = 1;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string caption);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wp, IntPtr lp);

        internal HotkeyWindow(Action<string> handler)
        {
            dispatch = handler;
            CreateHandle(new CreateParams { Caption = Caption, ExStyle = 0x80 });
        }

        internal static void ShowExisting()
        {
            for (int retry = 0; retry < 10; retry++)
            {
                var hwnd = FindWindow(null, Caption);
                if (hwnd != IntPtr.Zero && PostMessage(hwnd, ShowMenuMessage, IntPtr.Zero, IntPtr.Zero)) return;
                System.Threading.Thread.Sleep(60);
            }
        }

        internal static uint ModifierBits(Keys keys)
        {
            uint result = 0x4000; // MOD_NOREPEAT
            if ((keys & Keys.Alt) != 0) result |= 1;
            if ((keys & Keys.Control) != 0) result |= 2;
            if ((keys & Keys.Shift) != 0) result |= 4;
            return result;
        }

        internal string Register()
        {
            Reset();
            var unavailable = new List<string>();
            foreach (string command in Prefs.Globals)
            {
                Keys keys = Prefs.Binding(command);
                if ((keys & Keys.KeyCode) == Keys.None) continue;
                int id = sequence++;
                if (sequence >= 0xBFFF) sequence = 1;
                if (RegisterHotKey(Handle, id, ModifierBits(keys), (uint)(keys & Keys.KeyCode)))
                    actions.Add(id, command);
                else unavailable.Add(Prefs.Label(command));
            }
            return string.Join(", ", unavailable);
        }

        internal void Reset()
        {
            foreach (int id in actions.Keys) UnregisterHotKey(Handle, id);
            actions.Clear();
        }

        protected override void WndProc(ref Message m)
        {
            string action;
            if (m.Msg == 0x312 && actions.TryGetValue(m.WParam.ToInt32(), out action)) dispatch(action);
            else if (m.Msg == ShowMenuMessage) dispatch("menu");
            else if (m.Msg == 0x007E) dispatch("displayChanged");
            else base.WndProc(ref m);
        }

        public void Dispose() { Reset(); DestroyHandle(); }
    }

    internal sealed class TrayApp : ApplicationContext
    {
        private readonly NotifyIcon tray;
        private readonly Icon icon;
        private readonly HotkeyWindow keys;
        private readonly List<Pin> pins = new List<Pin>();
        private readonly Timer timer = new Timer();
        private Launcher menu;
        private ContextMenuStrip trayMenu;
        private Form active;
        private StatusBubble bubble;
        private int delay, remaining;
        private string pending;
        private Point origin;
        private bool modal, stopping;
        private string unavailable;

        internal TrayApp()
        {
            icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
            tray = new NotifyIcon { Icon = icon, Text = Prefs.Brand, Visible = true };
            tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Middle || (Control.ModifierKeys & Keys.Shift) != 0)
                    RunCommand("tray");
                else if (e.Button == MouseButtons.Left) RunCommand(Prefs.LeftClick);
                else if (e.Button == MouseButtons.Right) RunCommand(Prefs.RightClick);
            };
            tray.BalloonTipClicked += (s, e) => RunCommand("settings");
            timer.Tick += Advance;
            keys = new HotkeyWindow(RunCommand);
            BindKeys();
            Application.Idle += OnReady;
        }

        private void OnReady(object sender, EventArgs e)
        {
            Application.Idle -= OnReady;
            Welcome.ShowOnce();
        }

        private void BindKeys()
        {
            unavailable = keys.Register();
            foreach (var pin in pins) pin.RefreshButtons();
            if (unavailable.Length != 0)
                tray.ShowBalloonTip(4500, Prefs.Brand, "Сочетания недоступны: " + unavailable +
                    ". Нажмите здесь, чтобы выбрать другие.", ToolTipIcon.Warning);
        }

        private void RunCommand(string id)
        {
            if (stopping || (modal && id != "displayChanged") || string.IsNullOrEmpty(id)) return;
            try
            {
                if (id == "displayChanged")
                {
                    StopTimer();
                    if (menu != null) menu.Close();
                    if (active is WindowPicker) active.Close();
                    else if (active is Editor editor) editor.RefitDisplays();
                    foreach (var pin in pins) pin.KeepVisible();
                    return;
                }
                Welcome.Dismiss();
                if (active != null) { active.Activate(); return; }
                if (pending != null) { StopTimer(); return; }
                if (menu != null) menu.Close();
                if (trayMenu != null) trayMenu.Close();
                Dismiss();
                switch (id)
                {
                    case "area":
                    case "display":
                    case "window":
                        origin = Cursor.Position;
                        pending = id;
                        remaining = delay;
                        delay = 0;
                        Advance(this, EventArgs.Empty);
                        break;
                    case "timer":
                        delay = delay == 0 ? 3 : delay == 3 ? 5 : delay == 5 ? 10 : 0;
                        ShowMenu();
                        break;
                    case "open":
                        OpenImage();
                        break;
                    case "settings":
                        modal = true;
                        keys.Reset();
                        try { Preferences.ShowSettings(); }
                        finally { modal = false; BindKeys(); }
                        break;
                    case "quick":
                        Prefs.Quick = !Prefs.Quick;
                        Notify(Prefs.Quick ? "Сразу в буфер включено" : "Разметка включена");
                        break;
                    case "login":
                        Login.Set(!Login.Enabled);
                        ShowMenu();
                        break;
                    case "closePins":
                        foreach (var pin in pins.ToArray()) pin.Close();
                        break;
                    case "exit":
                        ExitThread();
                        break;
                    case "tray": ShowTrayMenu(); break;
                    default: ShowMenu(); break;
                }
            }
            catch (Exception ex) { StopTimer(); Program.Error(ex); }
        }

        private void ShowMenu()
        {
            menu = new Launcher(icon, delay, Login.Enabled, pins.Count, unavailable, RunCommand);
            menu.FormClosed += (s, e) => { if (ReferenceEquals(s, menu)) menu = null; };
            menu.Show();
            menu.Activate();
        }

        private void ShowTrayMenu()
        {
            var context = new ContextMenuStrip { ShowImageMargin = false };
            trayMenu = context;
            foreach (var id in new [] { "area", "window", "display", "open", "menu", "settings" })
            {
                var entry = new ToolStripMenuItem(Prefs.Title(id)) { ShortcutKeyDisplayString = Prefs.Label(id) };
                entry.Click += (s, e) => RunCommand(id);
                context.Items.Add(entry);
            }
            context.Items.Add(new ToolStripSeparator());
            context.Items.Add("Завершить " + Prefs.Brand, null, (s, e) => RunCommand("exit"));
            context.Closed += (s, e) =>
            {
                if (ReferenceEquals(s, trayMenu)) trayMenu = null;
                context.Dispose();
            };
            context.Show(Cursor.Position);
        }

        // Hide tray UI before sampling pixels. Even zero-delay capture waits a compositor frame.
        private void Advance(object sender, EventArgs args)
        {
            timer.Stop();
            Dismiss();
            if (pending == null) return;
            if (remaining > 0)
            {
                Notify("Снимок через " + remaining + " с   ·   Повторное нажатие отменит", false);
                remaining--;
                timer.Interval = 1000;
                timer.Start();
                return;
            }
            if (remaining == 0)
            {
                remaining--;
                foreach (var pin in pins) pin.Hide();
                timer.Interval = 100;
                timer.Start();
                return;
            }
            string mode = pending;
            pending = null;
            try
            {
                Screen screen = Screen.FromPoint(origin);
                Rectangle bounds = mode == "display" ? screen.Bounds : SystemInformation.VirtualScreen;
                Bitmap image = DesktopShot.Take(bounds);
                if (mode == "window") PickWindow(image, bounds);
                else Edit(image, bounds, mode == "display", Prefs.Quick);
            }
            catch (Exception ex) { Program.Error(ex); }
            finally { RestorePins(); }
        }

        private void StopTimer()
        {
            timer.Stop();
            pending = null;
            Dismiss();
            RestorePins();
        }

        private void RestorePins()
        {
            if (active != null || stopping) return;
            foreach (var pin in pins) if (!pin.Visible) pin.Show();
        }

        private void PickWindow(Bitmap desktop, Rectangle bounds)
        {
            WindowPicker picker;
            try { picker = new WindowPicker(desktop, bounds); }
            catch { desktop.Dispose(); throw; }
            active = picker;
            picker.FormClosed += (s, e) =>
            {
                active = null;
                try
                {
                    if (picker.Selection.HasValue)
                    {
                        var local = picker.Selection.Value;
                        var monitor = Screen.FromPoint(new Point(bounds.Left + local.Left + local.Width / 2,
                                                                  bounds.Top + local.Top + local.Height / 2));
                        Edit(DesktopShot.Crop(desktop, local), monitor.Bounds, true, Prefs.Quick);
                    }
                }
                catch (Exception ex) { Program.Error(ex); }
                finally { desktop.Dispose(); RestorePins(); }
            };
            try { picker.Show(); picker.Activate(); }
            catch { active = null; desktop.Dispose(); picker.Dispose(); throw; }
        }

        private void OpenImage()
        {
            modal = true;
            try
            {
                using (var dialog = new OpenFileDialog
                {
                    Title = "Открыть изображение", Multiselect = false, RestoreDirectory = true,
                    Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff;*.tif"
                })
                {
                    if (dialog.ShowDialog() != DialogResult.OK) return;
                    using (var source = Image.FromFile(dialog.FileName))
                    {
                        if ((long)source.Width * source.Height > 100000000)
                            throw new InvalidDataException("Слишком большое изображение. Выберите файл до 100 Мп.");
                        if (Array.IndexOf(source.PropertyIdList, 0x112) >= 0)
                        {
                            int orientation = source.GetPropertyItem(0x112).Value[0];
                            var orders = new [] { 0, 0, 4, 2, 6, 5, 1, 7, 3 };
                            if (orientation < orders.Length) source.RotateFlip((RotateFlipType)orders[orientation]);
                        }
                        Edit(new Bitmap(source), Screen.FromPoint(Cursor.Position).Bounds, true, false);
                    }
                }
            }
            finally { modal = false; }
        }

        private void Edit(Bitmap image, Rectangle bounds, bool full, bool quick)
        {
            if (full && quick && Output("copy", image))
            {
                image.Dispose();
                return;
            }
            Editor editor = null;
            try
            {
                editor = new Editor(image, bounds, full, quick && !full, (id, result) =>
                {
                    using (result)
                    {
                        if (!Output(id, result)) return;
                        editor.Close();
                    }
                });
                active = editor;
                editor.FormClosed += (s, e) => { active = null; RestorePins(); };
                editor.Show();
                editor.Activate();
            }
            catch
            {
                active = null;
                if (editor != null) editor.Dispose(); else image.Dispose();
                throw;
            }
        }

        private bool Output(string command, Bitmap image)
        {
            if (modal) return false;
            modal = true;
            bool hidden = false;
            try
            {
                switch (command)
                {
                    case "copy":
                        using (var png = new MemoryStream())
                        {
                            image.Save(png, ImageFormat.Png);
                            png.Position = 0;
                            var data = new DataObject();
                            data.SetImage(image);
                            data.SetData("PNG", false, png);
                            Clipboard.SetDataObject(data, true, 6, 50);
                        }
                        Notify("Скопировано   ·   " + image.Width + " × " + image.Height);
                        return true;
                    case "save":
                        using (var dialog = new SaveFileDialog
                        {
                            Filter = "Изображение PNG|*.png", DefaultExt = "png", RestoreDirectory = true,
                            AddExtension = true, OverwritePrompt = true, CheckPathExists = true,
                            FileName = Prefs.Brand + " " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + ".png"
                        })
                        {
                            if (active != null && active.Visible) { hidden = true; active.Hide(); }
                            if (dialog.ShowDialog() != DialogResult.OK) return false;
                            SavePng(image, dialog.FileName);
                            hidden = false;
                        }
                        Notify("Снимок сохранён");
                        return true;
                    case "pin":
                        var pin = new Pin(new Bitmap(image), pins.Count, Output);
                        pins.Add(pin);
                        pin.FormClosed += (s, e) => pins.Remove(pin);
                        pin.Show();
                        return true;
                    default: return false;
                }
            }
            catch (Exception e) { Program.Error(e); return false; }
            finally
            {
                modal = false;
                if (hidden && active != null && !active.IsDisposed) { active.Show(); active.Activate(); }
            }
        }

        private static void SavePng(Bitmap image, string path)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    image.Save(stream, ImageFormat.Png);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private void Notify(string text, bool timed = true)
        {
            Dismiss();
            bubble = new StatusBubble(text, timed);
            bubble.Show();
        }

        private void Dismiss()
        {
            if (bubble != null && !bubble.IsDisposed) bubble.Close();
            bubble = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !stopping)
            {
                stopping = true;
                Application.Idle -= OnReady;
                StopTimer();
                timer.Dispose();
                keys.Dispose();
                tray.Visible = false;
                tray.Dispose();
                if (menu != null) menu.Dispose();
                if (trayMenu != null) trayMenu.Dispose();
                foreach (var pin in pins.ToArray()) pin.Dispose();
                if (active != null) active.Dispose();
                icon.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Login
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static string Command => "\"" + Application.ExecutablePath + "\" --login";
        internal static bool Enabled
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                        return key != null && string.Equals((string)key.GetValue(Prefs.Brand), Command,
                            StringComparison.OrdinalIgnoreCase);
                }
                catch { return false; }
            }
        }

        // Requested explicitly via the menu. Portable copies never register themselves on startup.
        internal static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(Prefs.Brand, Command);
                else key.DeleteValue(Prefs.Brand, false);
            }
        }
    }

    internal static class DesktopShot
    {
        internal static Rectangle Local(Rectangle screenRect, Rectangle desktop)
        {
            Rectangle result = Rectangle.Intersect(screenRect, desktop);
            if (result.Width <= 0 || result.Height <= 0) return Rectangle.Empty;
            result.Offset(-desktop.X, -desktop.Y);
            return result;
        }

        internal static Bitmap Take(Rectangle bounds)
        {
            if (bounds.Width < 1 || bounds.Height < 1 || (long)bounds.Width * bounds.Height > 100000000)
                throw new InvalidOperationException("Слишком большая область. Выберите один экран.");
            var image = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (var g = Graphics.FromImage(image))
                    g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        internal static Bitmap Crop(Bitmap image, Rectangle region)
        {
            return image.Clone(region, image.PixelFormat);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        private delegate bool Visitor(IntPtr hwnd, IntPtr context);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder value, int capacity);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int length);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int length);

        // Query window frames in stacking order, then crop the visible pixels from the same frozen frame.
        internal static List<Rectangle> Windows(Rectangle desktop)
        {
            var result = new List<Rectangle>();
            uint own;
            using (var process = System.Diagnostics.Process.GetCurrentProcess()) own = (uint)process.Id;
            EnumWindows((hwnd, unused) =>
            {
                uint pid;
                int cloaked;
                Rect frame;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == own || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                if (DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                var type = new System.Text.StringBuilder(128);
                GetClassName(hwnd, type, type.Capacity);
                switch (type.ToString())
                {
                    case "Progman": case "WorkerW": case "Shell_TrayWnd":
                    case "Shell_SecondaryTrayWnd": case "tooltips_class32": return true;
                }
                if (DwmGetWindowAttribute(hwnd, 9, out frame, 16) != 0 && !GetWindowRect(hwnd, out frame)) return true;
                var rect = Local(Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom), desktop);
                if (rect.Width >= 24 && rect.Height >= 24) result.Add(rect);
                return true;
            }, IntPtr.Zero);
            return result;
        }
    }

    internal sealed class WindowPicker : Form
    {
        private readonly Bitmap desktop;
        private readonly List<Rectangle> windows;
        private readonly Rectangle virtualBounds;
        private Rectangle highlight;
        internal Rectangle? Selection { get; private set; }

        internal WindowPicker(Bitmap image, Rectangle bounds)
        {
            desktop = image;
            virtualBounds = bounds;
            windows = DesktopShot.Windows(bounds);
            if (windows.Count == 0) throw new InvalidOperationException("Откройте окно и повторите захват.");
            Text = Prefs.Brand + " · Выберите окно";
            ShowInTaskbar = false;
            DoubleBuffered = true;
            TopMost = true;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            Cursor = Cursors.Hand;
            KeyPreview = true;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = virtualBounds;
            highlight = Hit(PointToClient(Cursor.Position));
            Invalidate();
        }

        private Rectangle Hit(Point point) => windows.Find(rect => rect.Contains(point));
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var next = Hit(e.Location);
            if (next != highlight) { highlight = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { Close(); return; }
            var rect = Hit(e.Location);
            if (e.Button != MouseButtons.Left || rect.IsEmpty) return;
            Selection = rect;
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (keys == Keys.Escape || Prefs.Match(keys, "editor") == "cancel") { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keys);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(desktop, Point.Empty);
            using (var shade = new SolidBrush(Color.FromArgb(110, Color.Black)))
            {
                var state = g.Save();
                if (!highlight.IsEmpty) g.ExcludeClip(highlight);
                g.FillRectangle(shade, ClientRectangle);
                g.Restore(state);
            }
            if (!highlight.IsEmpty)
            {
                using (var fill = new SolidBrush(Color.FromArgb(24, ShellTheme.Mint))) g.FillRectangle(fill, highlight);
                using (var pen = new Pen(ShellTheme.Mint, 3)) g.DrawRectangle(pen, Rectangle.Inflate(highlight, -1, -1));
            }
            foreach (var screen in Screen.AllScreens)
            {
                var bounds = screen.Bounds;
                float scale = ShellTheme.Scale(bounds.Location);
                var rect = new Rectangle(bounds.Left - virtualBounds.Left + (bounds.Width - (int)(325 * scale)) / 2,
                    bounds.Top - virtualBounds.Top + (int)(30 * scale), (int)(325 * scale), (int)(38 * scale));
                using (var path = ShellTheme.Rounded(rect, 14 * scale))
                using (var brush = new SolidBrush(ShellTheme.Graphite))
                using (var font = ShellTheme.FontAt(13 * scale))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(brush, path);
                    ShellTheme.Label(g, "Выберите окно    ·    Esc  Отмена", rect, font, Color.White);
                }
            }
        }
    }

    internal static class ShellTheme
    {
        internal static readonly Color Graphite = Color.FromArgb(30, 32, 36);
        internal static readonly Color Tile = Color.FromArgb(46, 49, 55);
        internal static readonly Color Mint = Color.FromArgb(99, 242, 204);
        internal static readonly Color Secondary = Color.FromArgb(192, 198, 208);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point p, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr m, int kind, out uint x, out uint y);

        internal static float Scale(Point p)
        {
            uint x, y;
            if (GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out x, out y) != 0) return 1f;
            return Math.Max(1f, Math.Min(5f, x / 96f));
        }

        internal static GraphicsPath Rounded(Rectangle bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static Font FontAt(float px, bool bold = false)
            => new Font(bold ? "Segoe UI Semibold" : "Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);

        internal static void Label(Graphics g, string title, Rectangle rect, Font font, Color ink,
                                   TextFormatFlags align = TextFormatFlags.HorizontalCenter)
        {
            TextRenderer.DrawText(g, title, font, rect, ink, align | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding);
        }

        internal static Point Fit(Rectangle area, Size size, int x, int y)
            => new Point(Math.Max(area.Left, Math.Min(area.Right - size.Width, x)),
                         Math.Max(area.Top, Math.Min(area.Bottom - size.Height, y)));
    }

    internal sealed class StatusBubble : Form
    {
        private readonly Timer timer = new Timer { Interval = 1450 };
        private readonly Font label;

        internal StatusBubble(string title, bool timed)
        {
            var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale = ShellTheme.Scale(Cursor.Position);
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            Text = title;
            BackColor = ShellTheme.Graphite;
            label = ShellTheme.FontAt(13 * scale, true);
            ClientSize = new Size(Math.Min(screen.Width, TextRenderer.MeasureText(title, label).Width + (int)(40 * scale)),
                                  (int)(42 * scale));
            Location = new Point(screen.Left + (screen.Width - Width) / 2, screen.Bottom - Height - (int)(32 * scale));
            using (var path = ShellTheme.Rounded(ClientRectangle, Height / 2f)) Region = new Region(path);
            timer.Tick += (s, e) => Close();
            if (timed) timer.Start();
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80 | 0x20; return p; }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            ShellTheme.Label(e.Graphics, Text, ClientRectangle, label, ShellTheme.Mint);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); label?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class Launcher : Form
    {
        private readonly Icon brand;
        private readonly float scale;
        private readonly Action<string> invoke;
        private readonly ToolTip hint = new ToolTip { InitialDelay = 350, ReshowDelay = 100 };
        private readonly string unavailable;
        private readonly int footer;
        private bool closing;
        private int Px(int units) => (int)Math.Round(units * scale);

        internal Launcher(Icon icon, int delay, bool login, int pinCount, string unavailable, Action<string> invoke)
        {
            this.invoke = invoke;
            this.unavailable = unavailable;
            brand = icon;
            var at = Cursor.Position;
            var area = Screen.FromPoint(at).WorkingArea;
            scale = Math.Min(ShellTheme.Scale(at), Math.Min(area.Width / 364f, area.Height / 400f));
            scale = Math.Max(0.7f, scale);
            var pad = Px(10);
            Text = Prefs.Brand;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = ShellTheme.Graphite;
            footer = 276 + (pinCount > 0 ? 36 : 0);
            Size = new Size(Px(344), Px(footer + (string.IsNullOrEmpty(unavailable) ? 0 : 30)));
            Location = ShellTheme.Fit(Rectangle.Inflate(area, -pad, -pad), Size, at.X - Width / 2,
                at.Y > area.Top + area.Height / 2 ? at.Y - Height - pad : at.Y + pad);
            using (var shape = ShellTheme.Rounded(ClientRectangle, Px(17))) Region = new Region(shape);

            Add("timer", delay == 0 ? "Таймер" : delay + " с", 185, 13, 100, 34, "\uE916", delay > 0);
            Add("exit", "", 292, 13, 36, 34, "\uE7E8");
            Add("area", "Выбрать область", 16, 61, 312, 50, "\uE7A8", true);
            Add("window", "Окно", 16, 119, 152, 43, "\uE923");
            Add("display", "Весь экран", 176, 119, 152, 43, "\uE7F4");
            Add("open", "Открыть файл", 16, 170, 152, 36, "\uEB9F");
            Add("quick", "Сразу в буфер", 176, 170, 152, 36, "", Prefs.Quick, true);
            Add("settings", "Настройки", 16, 222, 130, 36, "\uE713");
            Add("login", "Запуск при входе", 154, 222, 174, 36, "", login, true);
            if (pinCount > 0) Add("closePins", "Закрыть закреплённые снимки (" + pinCount + ")", 16, 264, 312, 32, "");
        }

        private void Add(string id, string caption, int x, int y, int w, int h, string symbol, bool on = false, bool toggle = false)
        {
            string shortcut = Prefs.Label(id);
            string title = id == "exit" ? "Завершить " + Prefs.Brand :
                id == "login" ? "Запускать при входе в Windows" : Prefs.Title(id);
            var button = new ShellButton(scale, symbol, id == "area" ? shortcut : "", on, toggle)
            {
                Bounds = new Rectangle(Px(x), Px(y), Px(w), Px(h)),
                AccessibleName = title, Text = caption, TabIndex = Controls.Count
            };
            if (toggle) button.AccessibleDescription = on ? "Включено" : "Выключено";
            if (id == "timer") title += " · 0, 3, 5, 10 с";
            hint.SetToolTip(button, title + (shortcut == "" ? "" : "   " + shortcut));
            button.Click += (s, e) => invoke(id);
            Controls.Add(button);
        }

        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ClassStyle |= 0x20000; p.ExStyle |= 0x80; return p; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawIcon(brand, new Rectangle(Px(16), Px(13), Px(34), Px(34)));
            using (var font = ShellTheme.FontAt(Px(19), true))
                ShellTheme.Label(g, Text, new Rectangle(Px(59), Px(12), Px(118), Px(36)), font,
                                 Color.White, TextFormatFlags.Left);
            using (var pen = new Pen(Color.FromArgb(58, 60, 65)))
                g.DrawLine(pen, Px(18), Px(214), Px(326), Px(214));
            if (!string.IsNullOrEmpty(unavailable))
                using (var font = ShellTheme.FontAt(Px(12)))
                    ShellTheme.Label(g, "Недоступно: " + unavailable,
                        new Rectangle(Px(16), Px(footer - 6), Px(312), Px(24)), font, Color.FromArgb(255, 190, 130));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            closing = true;
            base.OnFormClosing(e);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!closing && !IsDisposed && !Disposing && Visible) Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys data)
        {
            if (data == Keys.Escape) { Close(); return true; }
            var action = Prefs.Match(data, "global");
            if (action != "") { invoke(action); return true; }
            return base.ProcessCmdKey(ref msg, data);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hint.Dispose();
            base.Dispose(disposing);
        }
    }

    /// Native buttons retain keyboard focus and MSAA names even with a custom surface.
    internal sealed class ShellButton : Button
    {
        private readonly float scale;
        private readonly string symbol, shortcut;
        private readonly bool on, toggle;
        private bool hover, pressed;
        private int Px(int size) => (int)Math.Round(size * scale);

        internal ShellButton(float scale, string symbol, string shortcut, bool on, bool toggle)
        {
            this.scale = scale;
            this.symbol = symbol;
            this.shortcut = shortcut;
            this.on = on;
            this.toggle = toggle;
            BackColor = ShellTheme.Graphite;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            bool primary = on && !toggle;
            var fill = primary ? ShellTheme.Mint : ShellTheme.Tile;
            var ink = primary ? Color.FromArgb(5, 42, 37) : Color.WhiteSmoke;
            using (var path = ShellTheme.Rounded(Rectangle.Inflate(ClientRectangle, -1, -1), Px(11)))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
                if (pressed || hover)
                    using (var veil = new SolidBrush(Color.FromArgb(pressed ? 37 : 18, pressed ? Color.Black : Color.White)))
                        g.FillPath(veil, path);
                if (Focused && ShowFocusCues)
                    using (var pen = new Pen(primary ? Color.White : ShellTheme.Mint, 2)) g.DrawPath(pen, path);
            }

            var rect = ClientRectangle;
            bool main = Height > Px(46);
            int pad = Px(main ? 14 : 9);
            rect.Inflate(-pad, 0);
            if (toggle)
            {
                var track = new Rectangle(rect.Right - Px(28), (Height - Px(17)) / 2, Px(28), Px(17));
                using (var path = ShellTheme.Rounded(track, track.Height / 2f))
                using (var brush = new SolidBrush(on ? ShellTheme.Mint : Color.FromArgb(101, 105, 117)))
                    g.FillPath(brush, path);
                int d = track.Height - Px(4);
                using (var dot = new SolidBrush(on ? ShellTheme.Graphite : Color.White))
                    g.FillEllipse(dot, on ? track.Right - Px(2) - d : track.Left + Px(2), track.Top + Px(2), d, d);
                rect.Width -= Px(32);
            }

            if (!string.IsNullOrEmpty(symbol))
            {
                using (var glyph = new Font("Segoe MDL2 Assets", Px(main ? 19 : 15), FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    if (Text.Length == 0) { ShellTheme.Label(g, symbol, ClientRectangle, glyph, ShellTheme.Secondary); return; }
                    ShellTheme.Label(g, symbol, new Rectangle(rect.Left, 0, Px(20), Height),
                                     glyph, primary ? ink : ShellTheme.Secondary);
                    rect.X += Px(26);
                    rect.Width -= Px(26);
                }
            }

            if (shortcut.Length > 0)
            {
                using (var font = ShellTheme.FontAt(Px(12), true))
                {
                    var badge = new Rectangle(rect.Right - Px(106), (Height - Px(26)) / 2, Px(106), Px(26));
                    using (var path = ShellTheme.Rounded(badge, Px(7)))
                    using (var brush = new SolidBrush(Color.FromArgb(20, Color.Black))) g.FillPath(brush, path);
                    ShellTheme.Label(g, shortcut, Rectangle.Inflate(badge, -Px(4), 0), font, ink);
                    rect.Width -= badge.Width + Px(3);
                }
            }
            using (var font = ShellTheme.FontAt(Px(main ? 15 : 13), true))
                ShellTheme.Label(g, Text, rect, font, ink,
                    symbol.Length == 0 && !toggle ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
        }
    }
}
