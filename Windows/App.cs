using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;

namespace CaptureApp;

public partial class App : Application
{
    private Mutex instance;
    private NativeTray tray;
    private Launcher launcher;
    private Welcome welcome;
    private Preferences preferences;
    private UpdateMonitor monitor;
    private UpdateCenter updates;
    private Window active, toast;
    private ContextMenu context;
    private readonly List<Pin> pins = new();
    private CancellationTokenSource countdown;
    private bool exiting, modal;
    private int delay;
    private string unavailable;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Array.IndexOf(e.Args, "--self-test") >= 0)
        {
            Shutdown(TestSuite.Run());
            return;
        }

        try
        {
            var guard = new Mutex(true, @"Local\CaptureApp." + Prefs.Brand, out bool first);
            if (!first)
            {
                guard.Dispose();
                NativeTray.ShowExisting();
                Shutdown();
                return;
            }
            instance = guard;
            Theme.Refresh();
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            tray = new NativeTray(Dispatch);
            BindKeys();
            monitor = new UpdateMonitor();
            monitor.Changed += UpdateBadge;
            monitor.Start();
            if (Prefs.FirstRun && Array.IndexOf(e.Args, "--login") < 0)
            {
                welcome = new Welcome(() => Dispatch("menu"));
                welcome.Closed += (_, _) => welcome = null;
                welcome.Show();
                Prefs.FirstRun = false;
            }
        }
        catch (Exception ex) { Error(ex); Shutdown(1); }
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(Theme.Refresh);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting = true;
        if (instance != null)
        {
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            countdown?.Cancel();
            monitor?.Dispose();
            tray?.Dispose();
            instance.ReleaseMutex();
            instance.Dispose();
        }
        base.OnExit(e);
    }

    private static void Error(Exception ex) =>
        MessageBox.Show(ex.Message, Prefs.Brand, MessageBoxButton.OK, MessageBoxImage.Warning);

    private void BindKeys()
    {
        unavailable = tray.Register();
        foreach (var pin in pins) pin.RefreshButtons();
        if (unavailable.Length != 0) Notify("Сочетание занято. Откройте настройки Snapvik.");
    }

    private void Dispatch(string id)
    {
        if (exiting || string.IsNullOrEmpty(id)) return;
        try
        {
            if (id == "displayChanged")
            {
                countdown?.Cancel();
                launcher?.Close();
                if (active is WindowPicker) active.Close();
                if (active is Editor editor) editor.RefitDisplays();
                foreach (var pin in pins.ToArray()) pin.RefitDisplays();
                return;
            }
            if (modal || updates?.SelectingFile == true) return;
            if (preferences != null)
            {
                if (preferences.WindowState == WindowState.Minimized) preferences.WindowState = WindowState.Normal;
                preferences.Activate();
                return;
            }
            welcome?.Close();
            if (active != null) { active.Activate(); return; }
            if (countdown != null) { countdown.Cancel(); return; }
            if (context != null) context.IsOpen = false;
            toast?.Close();
            if (id is not ("quick" or "login" or "timer")) launcher?.Close();
            switch (id)
            {
                case "area": case "display": case "window":
                    _ = Capture(id, Desktop.Cursor);
                    break;
                case "timer":
                    delay = delay switch { 0 => 3, 3 => 5, 5 => 10, _ => 0 };
                    if (launcher == null) ShowMenu();
                    else launcher.SetTimer(delay);
                    break;
                case "open": OpenImage(); break;
                case "settings": ShowPreferences(); break;
                case "updates": ShowUpdates(); break;
                case "quick":
                    Prefs.Quick = !Prefs.Quick;
                    if (launcher == null) Notify(Prefs.Quick ? "Сразу в буфер включено" : "Разметка включена");
                    else launcher.Quick.IsChecked = Prefs.Quick;
                    break;
                case "login":
                    try { Login.Set(!Login.Enabled); }
                    finally { if (launcher != null) launcher.StartupSwitch.IsChecked = Login.Enabled; }
                    break;
                case "closePins":
                    foreach (var pin in pins.ToArray()) pin.Close();
                    break;
                case "exit": exiting = true; Shutdown(); break;
                case "tray": ShowContextMenu(); break;
                default: ShowMenu(); break;
            }
        }
        catch (Exception ex) { Error(ex); }
    }

    private void ShowUpdates()
    {
        if (updates == null)
        {
            var window = new UpdateCenter(monitor);
            updates = window;
            window.Closed += (_, _) => updates = null;
            window.Show();
        }
        if (updates.WindowState == WindowState.Minimized) updates.WindowState = WindowState.Normal;
        updates.Activate();
    }

    private void UpdateBadge()
    {
        if (launcher == null) return;
        launcher.UpdateBadge.Text = monitor.Latest?.Available == true ? $"Есть {monitor.Latest.Version}" : "";
    }

    private void ShowPreferences()
    {
        preferences = new Preferences();
        tray.Unregister();
        preferences.Closed += (_, _) =>
        {
            preferences = null;
            if (!exiting && !Dispatcher.HasShutdownStarted) BindKeys();
        };
        try { preferences.Show(); preferences.Activate(); }
        catch { preferences = null; BindKeys(); throw; }
    }

    private void ShowMenu()
    {
        var menu = new Launcher(delay, Login.Enabled, pins.Count, unavailable, Dispatch);
        launcher = menu;
        UpdateBadge();
        menu.Closed += (_, _) => { if (launcher == menu) launcher = null; };
        Position(menu, Desktop.Cursor, false);
        menu.Show();
        menu.Activate();
    }

    private void ShowContextMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        context = menu;
        foreach (string command in Prefs.Globals)
        {
            var item = new MenuItem { Header = Prefs.Title(command), InputGestureText = Prefs.Label(command) };
            item.Click += (_, _) => Dispatch(command);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var quit = new MenuItem { Header = "Завершить Snapvik" };
        quit.Click += (_, _) => Dispatch("exit");
        menu.Items.Add(quit);
        menu.Closed += (_, _) => { if (context == menu) context = null; };
        menu.IsOpen = true;
    }

    // New captures can cancel a countdown. Hide our windows before the compositor's next frame.
    private async Task Capture(string mode, Point origin)
    {
        using var request = new CancellationTokenSource();
        countdown = request;
        var remaining = delay;
        delay = 0;
        try
        {
            while (remaining > 0)
            {
                Notify($"Снимок через {remaining} с    ·    Повторное нажатие отменит", false);
                await Task.Delay(1000, request.Token);
                --remaining;
            }
            toast?.Close();
            foreach (var pin in pins) pin.Hide();
            await Task.Delay(100, request.Token);
            request.Token.ThrowIfCancellationRequested();
            var bounds = mode == "display" ? Desktop.Monitor(origin) : Desktop.All;
            var image = Desktop.Take(bounds);
            countdown = null;
            if (mode == "window") PickWindow(image, bounds);
            else Edit(image, bounds, mode == "display", Prefs.Quick);
        }
        catch (OperationCanceledException) { toast?.Close(); }
        catch (Exception ex) { Error(ex); }
        finally
        {
            countdown = null;
            RestorePins();
        }
    }

    private void RestorePins()
    {
        if (exiting || active != null || countdown != null) return;
        foreach (var pin in pins) if (!pin.IsVisible) pin.Show();
    }

    private void ShowActive(Window window, Action afterClose = null)
    {
        active = window;
        window.Closed += (_, _) =>
        {
            active = null;
            if (exiting || Dispatcher.HasShutdownStarted) return;
            try { afterClose?.Invoke(); }
            catch (Exception ex) { Error(ex); }
            finally { RestorePins(); }
        };
        try { window.Show(); window.Activate(); }
        catch { active = null; throw; }
    }

    private void PickWindow(BitmapSource desktop, Rectangle bounds)
    {
        var picker = new WindowPicker(desktop, bounds);
        ShowActive(picker, () =>
        {
            Rectangle rc = picker.Selection;
            if (rc.Width <= 0 || rc.Height <= 0) return;
            var monitor = Desktop.Monitor(new Point(bounds.Left + rc.Left + rc.Width / 2,
                                                    bounds.Top + rc.Top + rc.Height / 2));
            Edit(new CroppedBitmap(desktop, new Int32Rect(rc.X, rc.Y, rc.Width, rc.Height)), monitor, true, Prefs.Quick);
        });
    }

    private void OpenImage()
    {
        modal = true;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Открыть изображение", Multiselect = false,
                Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff;*.tif"
            };
            if (dialog.ShowDialog() == true)
                Edit(Images.Load(dialog.FileName), Desktop.Monitor(Desktop.Cursor), true, false);
        }
        finally { modal = false; }
    }

    private void Edit(BitmapSource image, Rectangle bounds, bool full, bool quick)
    {
        if (full && quick && Output("copy", image)) return;
        Editor editor = null;
        editor = new Editor(image, bounds, full, quick && !full, (id, result) =>
        {
            if (Output(id, result)) editor.Close();
        });
        ShowActive(editor);
    }

    private bool Output(string command, BitmapSource image)
    {
        if (modal) return false;
        modal = true;
        Window hidden = null;
        try
        {
            switch (command)
            {
                case "copy":
                    Images.Copy(image);
                    Notify($"Скопировано    ·    {image.PixelWidth} × {image.PixelHeight}");
                    return true;
                case "save":
                    var dialog = new SaveFileDialog
                    {
                        Filter = "Изображение PNG|*.png", DefaultExt = ".png", AddExtension = true,
                        OverwritePrompt = true, CheckPathExists = true,
                        FileName = Prefs.Brand + " " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss") + ".png"
                    };
                    if (active?.IsVisible == true) { hidden = active; hidden.Hide(); }
                    if (dialog.ShowDialog() != true) return false;
                    Images.SavePng(image, dialog.FileName);
                    hidden = null;
                    Notify("Снимок сохранён");
                    return true;
                case "pin":
                    var pin = new Pin(image, pins.Count, Output);
                    pin.Closed += (_, _) => pins.Remove(pin);
                    pins.Add(pin);
                    try { pin.Show(); }
                    catch { pins.Remove(pin); throw; }
                    return true;
                default: return false;
            }
        }
        catch (Exception ex) { Error(ex); return false; }
        finally
        {
            modal = false;
            if (hidden != null && hidden == active) { hidden.Show(); hidden.Activate(); }
        }
    }

    private static void Position(Window window, Point cursor, bool centered)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var scale = Desktop.Scale(cursor);
        var area = Desktop.Monitor(cursor, true);
        int px(double d) => (int)Math.Ceiling(d * scale);
        var size = new Size(px(content.DesiredSize.Width), px(content.DesiredSize.Height));
        int x = (centered ? area.Left + area.Width / 2 : cursor.X) - size.Width / 2;
        int y = centered ? area.Bottom - size.Height - px(64) :
            cursor.Y > area.Top + area.Height / 2 ? cursor.Y - size.Height - px(12) : cursor.Y + px(12);
        var location = Desktop.Fit(Rectangle.Inflate(area, -8, -8), size, x, y);
        Desktop.Place(window, new Rectangle(location, size));
    }

    private void Notify(string message, bool timed = true)
    {
        toast?.Close();
        var bubble = new Window
        {
            ShowInTaskbar = false, Topmost = true, ShowActivated = false,
            WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = Brushes.Transparent, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, IsHitTestVisible = false,
            Content = new Border
            {
                Background = (Brush)FindResource("Surface"), BorderBrush = (Brush)FindResource("Stroke"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Padding = new Thickness(21, 12, 21, 12),
                Child = new TextBlock { Text = message, FontSize = 14, Foreground = (Brush)FindResource("Ink") }
            }
        };
        toast = bubble;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.7) };
        timer.Tick += (_, _) => bubble.Close();
        bubble.Closed += (_, _) => { timer.Stop(); if (toast == bubble) toast = null; };
        Position(bubble, Desktop.Cursor, true);
        bubble.Show();
        if (timed) timer.Start();
    }
}

internal static class Login
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string Command => "\"" + Environment.ProcessPath + "\" --login";
    internal static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return string.Equals(key?.GetValue(Prefs.Brand) as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }
    }

    internal static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(Prefs.Brand, Command);
        else key.DeleteValue(Prefs.Brand, false);
    }
}
