using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace CaptureApp;

internal sealed record Command(string Id, string Title, int Default, string Scope, string Action);

internal static class Prefs
{
    internal const string Brand = "Snapvik";

    // Profiles created by 1.1 store Win32 virtual keys with modifier bits above the low word.
    // These are also used by the hotkey registrar. They are NOT WPF's Key/ModifierKeys values.
    internal const int KeyCode = 0xffff, Shift = 0x10000, Control = 0x20000, Alt = 0x40000;
    internal static readonly string[] Globals =
        { "area", "window", "display", "menu", "open", "quick", "timer", "settings", "updates", "closePins" };
    internal static readonly string[] Tools =
        { "select", "pen", "line", "arrow", "box", "highlight", "text", "redact", "number", "color", "width",
          "undo", "redo", "pin", "save", "copy", "cancel" };
    internal static readonly string[] TrayActions = Globals.Append("tray").ToArray();
    internal static readonly string[] SelectionActions = { "copy", "save", "pin", "" };
    internal static readonly string[] PinActions = { "zoomreset", "copy", "save", "cancel", "" };
    internal static readonly string[] PinButtons = { "copy", "save", "cancel", "zoomreset", "zoomin", "zoomout", "" };
    internal static readonly List<Command> Commands = new();
    private static readonly Dictionary<string, string> values = new();
    private static readonly Dictionary<string, int> keys = new();
    private static readonly string path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sadovikov", "Capture", "preferences.ini");
    private static readonly bool testMode = Environment.GetCommandLineArgs().Contains("--self-test");
    private static bool warned;

    static Prefs()
    {
        Add("area", "Снимок области", Key.D2, "global", Control | Shift);
        Add("window", "Снимок окна", Key.None, "global");
        Add("display", "Весь экран", Key.None, "global");
        Add("menu", "Открыть меню", Key.None, "global");
        Add("open", "Открыть файл", Key.None, "global");
        Add("quick", "Сразу в буфер", Key.None, "global");
        Add("timer", "Сменить таймер", Key.None, "global");
        Add("settings", "Настройки", Key.None, "global");
        Add("updates", "Обновления и отзыв", Key.None, "global");
        Add("closePins", "Закрыть все закреплённые", Key.None, "global");

        Add("select", "Выделение", Key.V);
        Add("pen", "Карандаш", Key.P);
        Add("line", "Линия", Key.L);
        Add("arrow", "Стрелка", Key.A);
        Add("box", "Прямоугольник", Key.R);
        Add("highlight", "Маркер", Key.H);
        Add("text", "Текст", Key.T);
        Add("redact", "Скрыть данные", Key.X);
        Add("number", "Номер", Key.N);
        Add("color", "Цвет", Key.None);
        Add("width", "Толщина линии", Key.None);
        Add("undo", "Отменить", Key.Z, modifiers: Control);
        Add("redo", "Повторить", Key.Z, modifiers: Control | Shift);
        Add("pin", "Закрепить", Key.P, modifiers: Control);
        Add("save", "Сохранить PNG", Key.S, modifiers: Control);
        Add("copy", "Копировать", Key.C, modifiers: Control);
        Add("cancel", "Закрыть", Key.Escape);
        Add("confirm", "Копировать · второе сочетание", Key.Enter, action: "copy");
        Add("all", "Выделить всё", Key.A, modifiers: Control);
        Add("fullscreen", "Выбрать весь экран", Key.Space, action: "all");
        Add("clear", "Очистить разметку", Key.Delete);
        Add("togglebar", "Скрыть или вернуть панель", Key.Tab);
        foreach (var (key, title) in new[] { (Key.Left, "Влево"), (Key.Right, "Вправо"), (Key.Up, "Вверх"), (Key.Down, "Вниз") })
        {
            string id = key.ToString().ToLowerInvariant();
            Add(id, title + " на 1 пиксель", key);
            Add("fast" + id, title + " на 10 пикселей", key, modifiers: Shift);
        }

        Add("pin.copy", "Копировать", Key.C, "pin", Control, "copy");
        Add("pin.save", "Сохранить PNG", Key.S, "pin", Control, "save");
        Add("pin.cancel", "Закрыть", Key.Escape, "pin", action: "cancel");
        Add("pin.zoomin", "Увеличить", Key.OemPlus, "pin", Control, "zoomin");
        Add("pin.zoomout", "Уменьшить", Key.OemMinus, "pin", Control, "zoomout");
        Add("pin.zoomreset", "Исходный размер", Key.D0, "pin", Control, "zoomreset");
        if (testMode) return;
        try { if (File.Exists(path)) Read(File.ReadAllLines(path)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Add(string id, string title, Key key, string scope = "editor", int modifiers = 0, string action = null)
    {
        int data = key == Key.None ? 0 : KeyInterop.VirtualKeyFromKey(key) | modifiers;
        Commands.Add(new Command(id, title, data, scope, action ?? id));
        keys[id] = data;
    }

    private static void Read(IEnumerable<string> lines)
    {
        values.Clear();
        foreach (var line in lines)
        {
            int p = line.IndexOf('=');
            if (p > 0) values[line[..p]] = line[(p + 1)..];
        }
        foreach (var command in Commands)
        {
            int value = Number("key." + command.Id, command.Default);
            keys[command.Id] = value == 0 || Valid(value, command.Scope) ? value : command.Default;
        }
    }

    private static string Get(string id, string fallback) => values.GetValueOrDefault(id, fallback);
    private static int Number(string id, int fallback) =>
        int.TryParse(Get(id, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

    private static void Set(string id, string value)
    {
        if (Get(id, null) == value) return;
        values[id] = value;
        Save();
    }

    private static void Save()
    {
        if (testMode) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllLines(temp, values.Select(pair => pair.Key + "=" + pair.Value));
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            if (!warned) MessageBox.Show("Не удалось записать настройки. Изменения действуют до выхода из программы.", Brand);
            warned = true;
        }
    }

    internal static bool AutoUpdates { get => Get("autoUpdates", "0") == "1"; set => Set("autoUpdates", value ? "1" : "0"); }
    internal static string UpdateEnvelope => Get("updateEnvelope", "");
    internal static long LastVerified => Timestamp("updateVerified");
    private static long Timestamp(string key) =>
        long.TryParse(Get(key, ""), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) ? seconds : 0;

    internal static void CacheRelease(string envelope)
    {
        values["updateEnvelope"] = envelope;
        values["updateVerified"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        Save();
    }

    internal static long LastCheck
    {
        get => Timestamp("updateCheck");
        set => Set("updateCheck", value.ToString(CultureInfo.InvariantCulture));
    }

    internal static bool Quick { get => Get("quick", "0") == "1"; set => Set("quick", value ? "1" : "0"); }
    internal static bool FirstRun { get => Get("welcome", "0") != "1"; set => Set("welcome", value ? "0" : "1"); }
    internal static Color Ink
    {
        get
        {
            int rgb = Number("ink", 0xff453a);
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        set => Set("ink", (unchecked((int)0xff000000) | value.R << 16 | value.G << 8 | value.B).ToString(CultureInfo.InvariantCulture));
    }

    internal static int Stroke
    {
        get { int width = Number("stroke", 3); return width is >= 1 and <= 32 ? width : 3; }
        set => Set("stroke", value.ToString(CultureInfo.InvariantCulture));
    }

    private static string Mouse(string id, string[] allowed, string fallback)
    {
        string action = Get(id, fallback);
        return allowed.Contains(action) ? action : fallback;
    }
    internal static string LeftClick { get => Mouse("leftclick", TrayActions, "menu"); set => Set("leftclick", value); }
    internal static string RightClick { get => Mouse("rightclick", TrayActions, "area"); set => Set("rightclick", value); }
    internal static string DoubleClick { get => Mouse("doubleclick", SelectionActions, "copy"); set => Set("doubleclick", value); }
    internal static string PinDoubleClick { get => Mouse("pindoubleclick", PinActions, "zoomreset"); set => Set("pindoubleclick", value); }
    internal static string PinLeft { get => Mouse("pinleft", PinButtons, "copy"); set => Set("pinleft", value); }
    internal static string PinRight { get => Mouse("pinright", PinButtons, "cancel"); set => Set("pinright", value); }

    internal static string Title(string id) => id switch
    {
        "tray" => "Контекстное меню",
        "" => "Без действия",
        "zoomin" or "zoomout" or "zoomreset" => Title("pin." + id),
        _ => Commands.Find(c => c.Id == id)?.Title ?? id
    };

    internal static int Binding(string id) => keys.GetValueOrDefault(id);
    internal static string Label(string id) => Format(Binding(id));
    internal static string Format(int data)
    {
        int vk = data & KeyCode;
        if (vk == 0) return "";
        string title = vk switch
        {
            >= 48 and <= 57 => ((char)vk).ToString(),
            >= 96 and <= 105 => "Num " + (vk - 96),
            8 => "Backspace", 13 => "Enter", 27 => "Esc", 32 => "Пробел", 44 => "PrtSc",
            37 => "←", 38 => "↑", 39 => "→", 40 => "↓",
            186 => ";", 187 => "+", 188 => ",", 189 => "−", 190 => ".", 191 => "/", 192 => "`",
            219 => "[", 220 => "\\", 221 => "]", 222 => "'",
            _ => KeyInterop.KeyFromVirtualKey(vk).ToString()
        };
        return ((data & Control) != 0 ? "Ctrl+" : "") + ((data & Alt) != 0 ? "Alt+" : "") +
               ((data & Shift) != 0 ? "Shift+" : "") + title;
    }

    internal static int Data(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key
        };
        return Encode(key, e.KeyboardDevice.Modifiers);
    }

    private static int Encode(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Windows) != 0) return 0;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return 0;
        return vk | ((modifiers & ModifierKeys.Control) != 0 ? Control : 0)
                  | ((modifiers & ModifierKeys.Alt) != 0 ? Alt : 0)
                  | ((modifiers & ModifierKeys.Shift) != 0 ? Shift : 0);
    }

    internal static bool Valid(int data, string scope)
    {
        int vk = data & KeyCode;
        if (vk is < 8 or > 254 or 16 or 17 or 18 or 20 or 91 or 92 or (>= 160 and <= 165) ||
            (data & ~(Control | Alt | Shift | KeyCode)) != 0 || KeyInterop.KeyFromVirtualKey(vk) == Key.None)
            return false;
        return scope != "global" || (data & (Control | Alt)) != 0 || vk == 44 || vk is >= 112 and <= 135;
    }

    internal static string Match(KeyEventArgs e, string scope) => Match(Data(e), scope);
    internal static string Match(int data, string scope) =>
        data == 0 ? "" : Commands.Find(c => c.Scope == scope && Binding(c.Id) == data)?.Action ?? "";

    internal static string Assign(Command command, int data)
    {
        if (data != 0)
        {
            if (!Valid(data, command.Scope))
                return command.Scope == "global" ? "Добавьте Ctrl или Alt либо выберите F-клавишу или PrtSc." : "Выберите другую клавишу.";
            var collision = Commands.Find(c => c.Id != command.Id && Binding(c.Id) == data &&
                (c.Scope == command.Scope || c.Scope == "global" || command.Scope == "global"));
            if (collision != null) return "Уже назначено для «" + collision.Title + "».";
        }
        keys[command.Id] = data;
        Set("key." + command.Id, data.ToString(CultureInfo.InvariantCulture));
        return "";
    }

    internal static IEnumerable<string> Ordered() => Get("order", "").Split(',').Where(Tools.Contains).Concat(Tools).Distinct();
    internal static bool Visible(string id) => Get("hide." + id, "0") == "0";
    internal static void SetVisible(string id, bool visible) => Set("hide." + id, visible ? "0" : "1");
    internal static IEnumerable<string> Toolbar() => Ordered().Where(Visible);

    internal static void Move(string id, int offset)
    {
        var order = Ordered().ToList();
        int idx = order.IndexOf(id), next = idx + offset;
        if (idx < 0 || next < 0 || next >= order.Count) return;
        order.RemoveAt(idx);
        order.Insert(next, id);
        Set("order", string.Join(",", order));
    }

    internal static void Reset()
    {
        foreach (var cmd in Commands)
        {
            keys[cmd.Id] = cmd.Default;
            values.Remove("key." + cmd.Id);
            values.Remove("hide." + cmd.Id);
        }
        foreach (string k in new[] { "order", "leftclick", "rightclick", "doubleclick", "pindoubleclick", "pinleft", "pinright" })
            values.Remove(k);
        Save();
    }

    internal static void SelfTest()
    {
        if (!testMode) throw new InvalidOperationException();
        if (Commands.Count != 46 || Commands.Select(c => c.Id).Distinct().Count() != 46 ||
            Tools.Length != 17 || !Tools.All(id => Commands.Any(c => c.Id == id)))
            throw new Exception("Incomplete controls");
        if (AutoUpdates || LastCheck != 0 || Binding("updates") != 0) throw new Exception("Unexpected update opt-in");
        AutoUpdates = true;
        LastCheck = 1819200000;
        if (!AutoUpdates || LastCheck != 1819200000) throw new Exception("Update preferences");
        if (Binding("area") != 196658 || Match(Encode(Key.Enter, ModifierKeys.None), "editor") != "copy" ||
            Match(Encode(Key.C, ModifierKeys.Control), "pin") != "copy" || Format(196658) != "Ctrl+Shift+2")
            throw new Exception("Default virtual key translation");
        Read(new[] { "key.area=393299", "key.pen=66", "key.line=0", "key.pin.cancel=27", "ink=-65536", "stroke=8",
                     "welcome=1", "quick=1", "leftclick=timer", "rightclick=tray", "doubleclick=pin", "pinleft=zoomout",
                     "pinright=", "pindoubleclick=save", "order=copy,copy,bogus,pen", "hide.box=1" });
        if (Binding("area") != Encode(Key.S, ModifierKeys.Control | ModifierKeys.Alt) ||
            Match(66, "editor") != "pen" || Match(76, "editor") != "" || Match(27, "pin") != "cancel" ||
            Ink != Colors.Red || Stroke != 8 || FirstRun || !Quick || LeftClick != "timer" || RightClick != "tray" ||
            DoubleClick != "pin" || PinLeft != "zoomout" || PinRight != "" || PinDoubleClick != "save" ||
            Toolbar().Count() != 16 || Toolbar().First() != "copy" || Visible("box"))
            throw new Exception("Legacy profile migration");
        var cmd = Commands.Find(c => c.Id == "pen");
        if (Assign(cmd, 65) == "" || Assign(cmd, 393299) == "" || Assign(cmd, 66) != "")
            throw new Exception("Conflict validation");
        Move("copy", 1);
        SetVisible("line", false);
        Ink = Color.FromRgb(11, 92, 250);
        var expected = Toolbar().ToArray();
        if (expected.Contains("line") || expected[1] != "copy") throw new Exception("Toolbar layout");
        var snapshot = values.Select(x => x.Key + "=" + x.Value).ToArray();
        Reset();
        Read(snapshot);
        if (!expected.SequenceEqual(Toolbar()) || Binding("pen") != 66 || Ink != Color.FromRgb(11, 92, 250))
            throw new Exception("Restore preferences");
        Reset();
        if (Match(80, "editor") != "pen" || !Toolbar().SequenceEqual(Tools) ||
            LeftClick != "menu" || PinRight != "cancel" || !Quick || Stroke != 8)
            throw new Exception("Reset preferences");
        Read(Array.Empty<string>());
    }
}
