using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CaptureApp;

/// Hidden top-level HWND receives shell notifications, hotkeys and monitor changes.
/// It stays invisible and accepts only explicitly registered key combinations.
internal sealed class NativeTray : IDisposable
{
    private const int ShowMenu = 0x8001; // Preserve the v1.1 single-instance activation contract.
    private const int TrayEvent = 0x8021;
    private static string Caption => "CaptureApp.Show." + Prefs.Brand;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint action, ref IconData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string path, int index, IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string className, string title);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, int message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);

    private readonly HwndSource host;
    private readonly Action<string> invoke;
    private readonly uint explorerRestart;
    private readonly Dictionary<int, string> actions = new();
    private readonly DispatcherTimer retry = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly bool ownsIcon;
    private IconData data;
    private bool disposed;
    private int sequence = 1;
    private long lastMouse;
    private int lastButton;

    internal NativeTray(Action<string> invoke)
    {
        this.invoke = invoke;
        explorerRestart = RegisterWindowMessageW("TaskbarCreated");
        host = new HwndSource(new HwndSourceParameters(Caption, 1, 1)
        {
            WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80
        });
        host.AddHook(Receive);
        ExtractIconExW(Environment.ProcessPath, 0, IntPtr.Zero, out var small, 1);
        ownsIcon = small != IntPtr.Zero;
        data = new IconData
        {
            Size = (uint)Marshal.SizeOf<IconData>(),
            Window = host.Handle, Id = 1, Callback = TrayEvent,
            Flags = 1 | 2 | 4 | 0x80, // message, icon, tooltip, show standard tooltip with v4
            Icon = ownsIcon ? small : LoadIconW(IntPtr.Zero, new IntPtr(32512)),
            Tip = Prefs.Brand, Version = 4
        };
        retry.Tick += Retry;
        AddIcon();
    }

    private void Retry(object sender, EventArgs e) => AddIcon();

    private void AddIcon()
    {
        if (disposed) return;
        // Explorer can be unavailable for several seconds during login or a shell restart.
        if (!Shell_NotifyIconW(0, ref data) && !Shell_NotifyIconW(1, ref data))
        {
            retry.Start();
            return;
        }
        retry.Stop();
        data.Version = 4;
        Shell_NotifyIconW(4, ref data);
    }

    internal static void ShowExisting()
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            IntPtr target = FindWindowW(null, Caption);
            if (target != IntPtr.Zero && PostMessageW(target, ShowMenu, IntPtr.Zero, IntPtr.Zero)) return;
            System.Threading.Thread.Sleep(60);
        }
    }

    private static uint Modifiers(int key)
    {
        uint result = 0x4000; // MOD_NOREPEAT
        if ((key & Prefs.Alt) != 0) result |= 1;
        if ((key & Prefs.Control) != 0) result |= 2;
        if ((key & Prefs.Shift) != 0) result |= 4;
        return result;
    }

    internal string Register()
    {
        Unregister();
        var conflicts = new List<string>();
        foreach (var command in Prefs.Globals)
        {
            int keys = Prefs.Binding(command);
            uint vk = (uint)(keys & Prefs.KeyCode);
            if (vk == 0) continue;
            int id = sequence++;
            if (sequence >= 0xbfff) sequence = 1;
            if (RegisterHotKey(host.Handle, id, Modifiers(keys), vk)) actions.Add(id, command);
            else conflicts.Add(Prefs.Title(command) + " (" + Prefs.Label(command) + ")");
        }
        return string.Join(", ", conflicts);
    }

    internal void Unregister()
    {
        foreach (int id in actions.Keys) UnregisterHotKey(host.Handle, id);
        actions.Clear();
    }

    private IntPtr Receive(IntPtr hwnd, int message, IntPtr wp, IntPtr lp, ref bool handled)
    {
        if (disposed) return IntPtr.Zero;
        string command = null;
        switch (message)
        {
            case ShowMenu: command = "menu"; break;
            case 0x007e: command = "displayChanged"; break;
            case 0x0312: actions.TryGetValue(wp.ToInt32(), out command); break;
            case TrayEvent:
                int code = (int)(lp.ToInt64() & 0xffff);
                if (code == 0x0401) command = "menu"; // keyboard activation
                else
                {
                    int button = code switch
                    {
                        0x0202 or 0x0400 => 1,
                        0x0205 or 0x007b => 2,
                        0x0208 => 3,
                        _ => 0
                    };
                    if (button == 0) break;
                    // Some shells deliver both button-up and NIN_SELECT / WM_CONTEXTMENU.
                    long now = Environment.TickCount64;
                    if (lastButton == button && now - lastMouse < 125) break;
                    lastButton = button;
                    lastMouse = now;
                    command = button == 3 || (GetKeyState(0x10) & 0x8000) != 0
                        ? "tray" : button == 1 ? Prefs.LeftClick : Prefs.RightClick;
                }
                break;
            default:
                if (explorerRestart != 0 && message == explorerRestart) AddIcon();
                break;
        }
        if (!string.IsNullOrEmpty(command))
        {
            handled = message != 0x007e;
            // Do not open a modal window while handling a synchronous shell notification.
            host.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) invoke(command); }));
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        retry.Stop();
        retry.Tick -= Retry;
        Unregister();
        Shell_NotifyIconW(2, ref data);
        host.RemoveHook(Receive);
        host.Dispose();
        if (ownsIcon) DestroyIcon(data.Icon);
    }

    internal static void SelfTest()
    {
        if (Modifiers(0x30032) != 0x4006 || Modifiers(0x4004d) != 0x4001 ||
            Modifiers(0x00070) != 0x4000 || Marshal.SizeOf<IconData>() != (IntPtr.Size == 8 ? 976 : 956))
            throw new InvalidOperationException("Native tray layout or modifier mapping failed.");
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        // The isolated Windows runner can exercise the real native hook without taking a screenshot.
        using var tray = new NativeTray(_ => { });
        if (tray.host.Handle == IntPtr.Zero || !tray.ownsIcon)
            throw new InvalidOperationException("Missing native window or application icon.");
        if (tray.Register().Length != 0 || !tray.actions.ContainsValue("area"))
            throw new InvalidOperationException("Area shortcut did not register on the Windows runner.");
        tray.Unregister();
        if (tray.actions.Count != 0 || tray.Register().Length != 0)
            throw new InvalidOperationException("Re-registering shortcuts failed.");
    }
}
