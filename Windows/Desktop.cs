using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Drawing.Size;

namespace CaptureApp;

// Monitor and selection bounds are physical desktop pixels, including negative origins.
// Convert to WPF's logical units only at a window or drawing boundary.
internal static class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Screen, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XPixelsPerMeter, YPixelsPerMeter;
        public uint UsedColors, RequiredColors;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    internal static Rectangle All => new(GetSystemMetrics(76), GetSystemMetrics(77),
                                         GetSystemMetrics(78), GetSystemMetrics(79));
    internal static Point Cursor => GetCursorPos(out var p) ? p : Point.Empty;

    internal static Rectangle Monitor(Point pixelPoint, bool work = false)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(MonitorFromPoint(pixelPoint, 2), ref info)
            ? (work ? info.Work : info.Screen).Bounds : All;
    }

    internal static double Scale(Point pixelPoint)
        => GetDpiForMonitor(MonitorFromPoint(pixelPoint, 2), 0, out uint dpi, out _) == 0 && dpi != 0
            ? dpi / 96d : 1;

    internal static Point Fit(Rectangle area, Size size, int x, int y)
        => new(Math.Max(area.Left, Math.Min(area.Right - size.Width, x)),
               Math.Max(area.Top, Math.Min(area.Bottom - size.Height, y)));

    internal static Rectangle Bounds(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        return handle != IntPtr.Zero && GetWindowRect(handle, out var r) ? r.Bounds : Rectangle.Empty;
    }

    internal static void Place(Window window, Rectangle physicalBounds)
    {
        if (physicalBounds.Width <= 0 || physicalBounds.Height <= 0) return;
        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            double scale = Scale(physicalBounds.Location);
            window.Width = physicalBounds.Width / scale;
            window.Height = physicalBounds.Height / scale;
            window.SourceInitialized += Initialize;
            return;
        }
        Apply();

        void Initialize(object sender, EventArgs e)
        {
            window.SourceInitialized -= Initialize;
            Apply();
            // The first WM_DPICHANGED can replace the requested size on a secondary display.
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (window.IsVisible && Bounds(window) != physicalBounds) Apply();
            }));
        }

        void Apply()
        {
            var r = physicalBounds;
            const uint flags = 0x0004 | 0x0010 | 0x0200; // keep Z order, activation and owner order
            if (!SetWindowPos(helper.Handle, IntPtr.Zero, r.X, r.Y, r.Width, r.Height, flags))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref DIBHeader header, uint usage,
                                                 out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height,
                                      IntPtr source, int sourceX, int sourceY, uint operation);

    internal static BitmapSource Take(Rectangle bounds)
    {
        int w = bounds.Width, h = bounds.Height;
        if (w < 1 || h < 1 || (long)w * h > 100_000_000)
            throw new InvalidOperationException("Слишком большая область. Выберите один экран.");
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new InvalidOperationException("Экран недоступен.");
        IntPtr memory = IntPtr.Zero, dib = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero) throw new InvalidOperationException("Нет памяти для снимка.");
            var header = new DIBHeader
            {
                Size = (uint)Marshal.SizeOf<DIBHeader>(), Width = w, Height = -h,
                Planes = 1, Bits = 32
            };
            dib = CreateDIBSection(screen, ref header, 0, out var pixels, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            previous = SelectObject(memory, dib);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1))
                throw new InvalidOperationException("Не удалось создать изображение.");
            const uint sourceCopyWithLayeredWindows = 0x40CC0020;
            if (!BitBlt(memory, 0, 0, w, h, screen, bounds.X, bounds.Y, sourceCopyWithLayeredWindows))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            GdiFlush();
            // GDI desktop pixels have an undefined alpha byte. Bgr32 always presents them as opaque.
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4 * h, w * 4);
            result.Freeze();
            return result;
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(memory, previous);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private delegate bool Visitor(IntPtr hwnd, IntPtr context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor, IntPtr data);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder value, int capacity);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int length);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int length);

    private static Rectangle Local(Rectangle screenRect, Rectangle desktop)
    {
        var result = Rectangle.Intersect(screenRect, desktop);
        if (result.Width <= 0 || result.Height <= 0) return Rectangle.Empty;
        result.Offset(-desktop.X, -desktop.Y);
        return result;
    }

    // Keep Z order so overlapping windows always resolve to the visible foreground one.
    internal static List<Rectangle> Windows(Rectangle desktop)
    {
        var result = new List<Rectangle>();
        var type = new StringBuilder(128);
        EnumWindows((hwnd, unused) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == Environment.ProcessId || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (DwmGetWindowAttribute(hwnd, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            type.Clear();
            GetClassName(hwnd, type, type.Capacity);
            if (type.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd"
                                   or "Shell_SecondaryTrayWnd" or "tooltips_class32") return true;
            if (DwmGetWindowAttribute(hwnd, 9, out NativeRect frame, 16) != 0 &&
                !GetWindowRect(hwnd, out frame)) return true;
            var rect = Local(frame.Bounds, desktop);
            if (rect.Width >= 24 && rect.Height >= 24) result.Add(rect);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    internal static void SelfTest()
    {
        var desktop = new Rectangle(-1920, -250, 4480, 1690);
        if (Local(new Rectangle(-1930, 25, 400, 800), desktop) != new Rectangle(0, 275, 390, 800)
            || !Local(new Rectangle(2560, 0, 100, 100), desktop).IsEmpty
            || Fit(desktop, new Size(800, 600), -2300, 1200) != new Point(-1920, 840)
            || Marshal.SizeOf<DIBHeader>() != 40 || Marshal.SizeOf<MonitorInfo>() != 40)
            throw new InvalidOperationException("Physical monitor geometry failed.");
    }
}

internal sealed class WindowPicker : Window
{
    internal Rectangle Selection { get; private set; }

    internal WindowPicker(BitmapSource desktop, Rectangle bounds)
    {
        var windows = Desktop.Windows(bounds);
        if (windows.Count == 0) throw new InvalidOperationException("Откройте окно и повторите захват.");
        Title = Prefs.Brand + " · Выберите окно";
        Topmost = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Brushes.Black;
        Cursor = Cursors.Hand;
        UseLayoutRounding = true;
        var preview = new Preview(desktop, bounds, windows);
        Content = preview;
        Desktop.Place(this, bounds);
        Loaded += (_, _) => { Activate(); preview.Update(); };
        MouseMove += (_, _) => preview.Update();
        MouseLeftButtonDown += (_, _) =>
        {
            preview.Update();
            if (preview.Highlight.IsEmpty) return;
            Selection = preview.Highlight;
            Close();
        };
        MouseRightButtonDown += (_, _) => Close();
        PreviewKeyDown += (_, e) =>
        {
            if (Prefs.Match(e, "editor") == "cancel")
            {
                e.Handled = true;
                Close();
            }
        };
    }

    private sealed class Preview : FrameworkElement
    {
        private readonly BitmapSource image;
        private readonly Rectangle desktop;
        private readonly List<Rectangle> windows;
        private readonly Brush shade = new SolidColorBrush(Color.FromArgb(110, 0, 0, 0));
        private readonly Pen outline = new(new SolidColorBrush(Color.FromRgb(99, 242, 204)), 2);
        private Rectangle monitor;
        internal Rectangle Highlight { get; private set; }

        internal Preview(BitmapSource image, Rectangle desktop, List<Rectangle> windows)
        {
            this.image = image;
            this.desktop = desktop;
            this.windows = windows;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        internal void Update()
        {
            Point p = Desktop.Cursor;
            Rectangle current = Desktop.Monitor(p);
            p.Offset(-desktop.Left, -desktop.Top);
            var next = windows.Find(r => r.Contains(p));
            if (next == Highlight && current == monitor) return;
            Highlight = next;
            monitor = current;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            var all = new Rect(RenderSize);
            double sx = ActualWidth / desktop.Width, sy = ActualHeight / desktop.Height;
            var r = new Rect(Highlight.Left * sx, Highlight.Top * sy, Highlight.Width * sx, Highlight.Height * sy);
            dc.DrawImage(image, all);
            if (Highlight.IsEmpty) dc.DrawRectangle(shade, null, all);
            else
            {
                dc.DrawGeometry(shade, null, new CombinedGeometry(GeometryCombineMode.Exclude,
                    new RectangleGeometry(all), new RectangleGeometry(r)));
                dc.DrawRectangle(null, outline, r);
            }
            if (monitor.IsEmpty) return;
            string cancel = Prefs.Label("cancel");
            if (cancel.Length == 0) cancel = "Правая кнопка";
            var hint = new FormattedText("Выберите окно    ·    " + cancel + "  Отмена", CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 14, Brushes.White,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double x = (monitor.Left - desktop.Left + monitor.Width / 2d) * sx - hint.Width / 2;
            double y = (monitor.Top - desktop.Top) * sy + 36;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(239, 30, 32, 36)), null,
                new Rect(x - 18, y - 10, hint.Width + 36, hint.Height + 20), 16, 16);
            dc.DrawText(hint, new System.Windows.Point(x, y));
        }
    }
}
