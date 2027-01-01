using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CaptureApp
{
    internal sealed class Command
    {
        internal readonly string Id, Title, Scope, Action;
        internal readonly Keys Default;
        internal Command(string id, string title, Keys key, string scope, string action)
        {
            Id = id;
            Title = title;
            Scope = scope;
            Default = key;
            Action = action ?? id;
        }
    }

    /// Keep a stable storage path across product name changes.
    internal static class Prefs
    {
        public const string Brand = "Snapvik";
        public static readonly string[] Globals =
            { "area", "window", "display", "menu", "open", "quick", "timer", "settings", "closePins" };
        internal static readonly string[] Tools =
            { "select", "pen", "line", "arrow", "box", "highlight", "text", "redact", "number", "color", "width",
              "undo", "redo", "pin", "save", "copy", "cancel" };
        internal static readonly List<Command> Commands = new List<Command>();
        private static readonly Dictionary<string,string> values = new Dictionary<string,string>();
        private static readonly Dictionary<string,Keys> keys = new Dictionary<string,Keys>();
        private static readonly string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sadovikov", "Capture", "preferences.ini");
        private static readonly bool testMode = Environment.GetCommandLineArgs().Contains("--self-test");
        private static bool warned;

        static Prefs()
        {
            Add("area", "Снимок области", Keys.Control | Keys.Shift | Keys.D2, "global");
            Add("window", "Снимок окна", Keys.None, "global");
            Add("display", "Весь экран", Keys.None, "global");
            Add("menu", "Открыть меню", Keys.None, "global");
            Add("open", "Открыть файл", Keys.None, "global");
            Add("quick", "Сразу в буфер", Keys.None, "global");
            Add("timer", "Сменить таймер", Keys.None, "global");
            Add("settings", "Настройки", Keys.None, "global");
            Add("closePins", "Закрыть все закреплённые", Keys.None, "global");

            Add("select", "Выделение", Keys.V);
            Add("pen", "Карандаш", Keys.P);
            Add("line", "Линия", Keys.L);
            Add("arrow", "Стрелка", Keys.A);
            Add("box", "Прямоугольник", Keys.R);
            Add("highlight", "Маркер", Keys.H);
            Add("text", "Текст", Keys.T);
            Add("redact", "Скрыть данные", Keys.X);
            Add("number", "Номер", Keys.N);
            Add("color", "Цвет", Keys.None);
            Add("width", "Толщина линии", Keys.None);
            Add("undo", "Отменить", Keys.Control | Keys.Z);
            Add("redo", "Повторить", Keys.Control | Keys.Shift | Keys.Z);
            Add("pin", "Закрепить", Keys.Control | Keys.P);
            Add("save", "Сохранить PNG", Keys.Control | Keys.S);
            Add("copy", "Копировать", Keys.Control | Keys.C);
            Add("cancel", "Закрыть", Keys.Escape);
            Add("confirm", "Копировать ещё одной клавишей", Keys.Enter, "editor", "copy");
            Add("all", "Выделить всё", Keys.Control | Keys.A);
            Add("fullscreen", "Выбрать весь экран", Keys.Space, "editor", "all");
            Add("clear", "Очистить разметку", Keys.Delete);
            Add("togglebar", "Скрыть или вернуть панель", Keys.Tab);
            foreach (var direction in new[] { Keys.Left, Keys.Right, Keys.Up, Keys.Down })
            {
                string id = direction.ToString().ToLowerInvariant();
                string title = direction == Keys.Left ? "Влево" : direction == Keys.Right ? "Вправо" :
                               direction == Keys.Up ? "Вверх" : "Вниз";
                Add(id, title + " на 1 пиксель", direction);
                Add("fast" + id, title + " на 10 пикселей", Keys.Shift | direction);
            }
            Add("pin.copy", "Копировать", Keys.Control | Keys.C, "pin", "copy");
            Add("pin.save", "Сохранить PNG", Keys.Control | Keys.S, "pin", "save");
            Add("pin.cancel", "Закрыть", Keys.Escape, "pin", "cancel");
            Add("pin.zoomin", "Увеличить", Keys.Control | Keys.Oemplus, "pin", "zoomin");
            Add("pin.zoomout", "Уменьшить", Keys.Control | Keys.OemMinus, "pin", "zoomout");
            Add("pin.zoomreset", "Исходный размер", Keys.Control | Keys.D0, "pin", "zoomreset");
            if (!testMode)
            {
                try { if (File.Exists(path)) Read(File.ReadAllLines(path)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void Add(string id, string title, Keys key, string scope = "editor", string action = null)
        {
            Commands.Add(new Command(id, title, key, scope, action));
            keys[id] = key;
        }

        private static void Read(IEnumerable<string> lines)
        {
            values.Clear();
            foreach (var line in lines)
            {
                int p = line.IndexOf('=');
                if (p > 0) values[line.Substring(0, p)] = line.Substring(p + 1);
            }
            foreach (var cmd in Commands)
            {
                int key;
                keys[cmd.Id] = int.TryParse(Get("key." + cmd.Id, ""), out key) &&
                    (key == 0 || Valid((Keys)key, cmd.Scope)) ? (Keys)key : cmd.Default;
            }
        }

        private static string Get(string id, string fallback)
        {
            string value;
            return values.TryGetValue(id, out value) ? value : fallback;
        }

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
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!warned) MessageBox.Show("Не удалось записать настройки. Изменения действуют до выхода из программы.", Brand);
                warned = true;
            }
        }

        public static bool Quick { get { return Get("quick", "0") == "1"; } set { Set("quick", value ? "1" : "0"); } }
        public static bool FirstRun { get { return Get("welcome", "0") != "1"; } set { Set("welcome", value ? "0" : "1"); } }
        public static Color Ink
        {
            get
            {
                int rgb;
                return int.TryParse(Get("ink", ""), out rgb) ? Color.FromArgb(unchecked((int)0xff000000) | rgb)
                    : Color.FromArgb(255, 69, 58);
            }
            set { Set("ink", value.ToArgb().ToString()); }
        }
        public static int Stroke
        {
            get { int w; return int.TryParse(Get("stroke", ""), out w) && w >= 1 && w <= 32 ? w : 3; }
            set { Set("stroke", value.ToString()); }
        }
        public static string LeftClick { get { return Mouse("leftclick", "menu"); } set { Set("leftclick", value); } }
        public static string RightClick { get { return Mouse("rightclick", "area"); } set { Set("rightclick", value); } }
        public static string DoubleClick { get { return Get("doubleclick", "copy"); } set { Set("doubleclick", value); } }
        public static string PinDoubleClick { get { return Get("pindoubleclick", "zoomreset"); } set { Set("pindoubleclick", value); } }
        public static string PinLeft { get { return Get("pinleft", "copy"); } set { Set("pinleft", value); } }
        public static string PinRight { get { return Get("pinright", "cancel"); } set { Set("pinright", value); } }
        private static string Mouse(string id, string fallback)
        {
            string current = Get(id, fallback);
            return Globals.Contains(current) || current == "tray" ? current : fallback;
        }
        public static string Title(string id)
        {
            if (id == "tray") return "Контекстное меню";
            if (id == "") return "Без действия";
            var c = Commands.Find(x => x.Id == id);
            return c == null ? id : c.Title;
        }
        public static Keys Binding(string id) { Keys k; return keys.TryGetValue(id, out k) ? k : Keys.None; }
        public static string Label(string id) { return Format(Binding(id)); }
        public static string Format(Keys data)
        {
            var key = data & Keys.KeyCode;
            if (key == Keys.None) return "";
            string title = key.ToString();
            if ((int)key >= (int)Keys.D0 && (int)key <= (int)Keys.D9) title = ((int)key - (int)Keys.D0).ToString();
            switch (key)
            {
                case Keys.Return: title = "Enter"; break;
                case Keys.Escape: title = "Esc"; break;
                case Keys.Oemplus: title = "+"; break;
                case Keys.OemMinus: title = "−"; break;
                case Keys.Oemcomma: title = ","; break;
                case Keys.OemPeriod: title = "."; break;
                case Keys.Snapshot: title = "PrtSc"; break;
            }
            return ((data & Keys.Control) != 0 ? "Ctrl+" : "") + ((data & Keys.Alt) != 0 ? "Alt+" : "") +
                   ((data & Keys.Shift) != 0 ? "Shift+" : "") + title;
        }
        internal static bool Valid(Keys data, string scope)
        {
            Keys k = data & Keys.KeyCode;
            if ((int)k < 8 || (int)k > 254 || (data & ~(Keys.Control | Keys.Alt | Keys.Shift | Keys.KeyCode)) != 0)
                return false;
            switch (k)
            {
                case Keys.ShiftKey: case Keys.ControlKey: case Keys.Menu: case Keys.LWin: case Keys.RWin:
                case Keys.LShiftKey: case Keys.RShiftKey: case Keys.LControlKey: case Keys.RControlKey:
                case Keys.LMenu: case Keys.RMenu: case Keys.CapsLock: return false;
            }
            if (scope != "global") return true;
            return (data & (Keys.Control | Keys.Alt)) != 0 || k == Keys.PrintScreen ||
                ((int)k >= (int)Keys.F1 && (int)k <= (int)Keys.F24);
        }
        public static string Match(Keys keyData, string scope)
        {
            if (keyData == Keys.None) return "";
            var cmd = Commands.Find(c => c.Scope == scope && Binding(c.Id) == keyData);
            return cmd == null ? "" : cmd.Action;
        }
        internal static string Assign(Command command, Keys data)
        {
            if (data != Keys.None)
            {
                if (!Valid(data, command.Scope))
                    return command.Scope == "global" ? "Добавьте Ctrl или Alt либо выберите F-клавишу." : "Выберите другую клавишу.";
                var collision = Commands.Find(c => c.Id != command.Id && Binding(c.Id) == data &&
                    (c.Scope == command.Scope || c.Scope == "global" || command.Scope == "global"));
                if (collision != null) return "Уже назначено для «" + collision.Title + "».";
            }
            keys[command.Id] = data;
            Set("key." + command.Id, ((int)data).ToString());
            return "";
        }

        internal static IEnumerable<string> Ordered()
        {
            return Get("order", "").Split(',').Where(Tools.Contains).Concat(Tools).Distinct();
        }
        internal static bool Visible(string id) { return Get("hide." + id, "0") == "0"; }
        internal static void SetVisible(string id, bool visible) { Set("hide." + id, visible ? "0" : "1"); }
        public static IEnumerable<string> Toolbar() { return Ordered().Where(Visible); }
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
            foreach (string k in new[] { "order", "leftclick", "rightclick", "doubleclick", "pindoubleclick", "pinleft", "pinright" }) values.Remove(k);
            Save();
        }

        internal static void SelfTest()
        {
            if (!testMode) throw new InvalidOperationException();
            var cmd = Commands.Find(c => c.Id == "pen");
            if (Assign(cmd, Keys.A) == "" || Assign(cmd, Keys.B) != "" || Match(Keys.B, "editor") != "pen")
                throw new Exception("Conflict check failed");
            Move("copy", -1);
            SetVisible("line", false);
            var expected = Toolbar().ToArray();
            if (expected.Contains("line") || expected[expected.Length - 3] != "copy") throw new Exception("Toolbar layout");
            var snapshot = values.Select(x => x.Key + "=" + x.Value).ToArray();
            Reset();
            Read(snapshot);
            if (!expected.SequenceEqual(Toolbar()) || Binding("pen") != Keys.B) throw new Exception("Restore preferences");
            Reset();
            if (Match(Keys.P, "editor") != "pen" || !Toolbar().SequenceEqual(Tools) ||
                Match(Keys.Enter, "editor") != "copy" || Match(Keys.Control | Keys.C, "pin") != "copy")
                throw new Exception("Default bindings");
        }
    }
}
