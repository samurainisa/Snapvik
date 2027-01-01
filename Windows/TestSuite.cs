using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CaptureApp;

internal static class TestSuite
{
    private static readonly bool ci = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
    private static readonly bool preview = ci && Environment.Is64BitProcess;

    internal static int Run()
    {
        try
        {
            var references = typeof(App).Assembly.GetReferencedAssemblies();
            if (references.Any(x => x.Name == "System.Windows.Forms" || x.Name == "System.Drawing.Common"))
                throw new Exception("Unexpected Windows UI dependency.");
            Theme.Apply(false);
            Prefs.SelfTest();
            UpdateFeed.SelfTest();
            if (UpdateMonitor.IsDue(90000, 3601) || !UpdateMonitor.IsDue(90000, 3600) || !UpdateMonitor.IsDue(100, 0))
                throw new Exception("Update schedule.");
            Images.SelfTest();
            NativeTray.SelfTest();
            Desktop.SelfTest();
            Pin.SelfTest();
            Editor.SelfTest();
            Preferences.SelfTest();
            Shell(false);
            Shell(true);
            return 0;
        }
        catch (Exception ex)
        {
            if (ci) File.WriteAllText("self-test-error.txt", ex.ToString());
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Shell(bool light)
    {
        Theme.Apply(light);
        string suffix = light ? "-light" : "";
        string invoked = null;
        var menu = new Launcher(0, false, 0, "", command => invoked = command);
        var content = (FrameworkElement)menu.Content;
        if (menu.KeyLabel.Text != "Ctrl+Shift+2") throw new Exception("Missing area shortcut.");
        Preview(content, "Menu" + suffix, 388, 0);
        menu.Area.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (invoked != "area") throw new Exception("Invalid capture action.");
        if (ci && new System.Windows.Interop.WindowInteropHelper(menu).EnsureHandle() == IntPtr.Zero)
            throw new Exception("Native launcher creation failed.");
        menu.Close();
        var expanded = new Launcher(5, true, 2, "Ctrl+Alt+F9", command => invoked = command);
        if (expanded.ClosePins.Visibility != Visibility.Visible || expanded.StartupSwitch.IsChecked != true ||
            expanded.Warning.Visibility != Visibility.Visible) throw new Exception("Missing expanded menu actions.");
        expanded.UpdateButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (invoked != "updates") throw new Exception("Invalid update action.");
        expanded.UpdateBadge.Text = "Есть 1.4.0";
        Preview((FrameworkElement)expanded.Content, "Menu-more" + suffix, 388, 0);
        expanded.Close();
        var welcome = new Welcome(() => { });
        Preview((FrameworkElement)welcome.Content, "Welcome" + suffix, 494, 0);
        welcome.Close();
        using var monitor = new UpdateMonitor();
        var update = new UpdateCenter(monitor);
        if (update.Daily.IsChecked != false || update.DownloadButton.Visibility != Visibility.Collapsed)
            throw new Exception("Unexpected update UI defaults.");
        var version = UpdateFeed.Current;
        var simulated = new Release(new Version(version.Major, version.Minor + 1, 0),
            "Быстрее открывается редактор снимков. Улучшено выделение области на нескольких мониторах.", 68313673, new string('0', 64));
        update.Render(simulated, false, null);
        if (update.DownloadButton.Visibility != Visibility.Visible) throw new Exception("Missing update action.");
        Preview((FrameworkElement)update.Content, "Update" + suffix, 514, 0);
        update.Close();
    }

    // Render synthetic WPF visuals without opening a desktop or touching the system clipboard.
    internal static void Preview(FrameworkElement element, string name, int width, int height)
    {
        element.Measure(new Size(width, height == 0 ? double.PositiveInfinity : height));
        if (height == 0) height = (int)Math.Ceiling(element.DesiredSize.Height);
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(element);
        var bytes = new byte[width * height * 4];
        rendered.CopyPixels(bytes, width * 4, 0);
        int details = 0;
        for (int i = 16; i < bytes.Length; i += 16)
            if (Math.Abs(bytes[i + 1] - bytes[i - 15]) > 25) details++;
        if (details < 80) throw new InvalidOperationException("Empty visual: " + name);
        if (!preview) return;
        Directory.CreateDirectory("package");
        Images.SavePng(rendered, Path.Combine("package", name + ".png"));
    }
}
