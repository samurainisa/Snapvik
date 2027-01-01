using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CaptureApp
{
    internal sealed class ActionButton : Button
    {
        internal bool Primary;
        internal ActionButton(string text, Rectangle rect, bool primary, Action click)
        {
            Text = text;
            AccessibleName = text;
            Bounds = rect;
            Primary = primary;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            Click += (s, e) => click();
            MouseEnter += (s, e) => Invalidate();
            MouseLeave += (s, e) => Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            bool hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
            var color = Primary ? (hover ? Color.FromArgb(141, 252, 224) : ShellTheme.Mint)
                                : (hover ? Color.FromArgb(62, 66, 75) : ShellTheme.Tile);
            using (var path = ShellTheme.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Height * 0.27f))
            using (var brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
                if (Focused && ShowFocusCues) g.DrawPath(Pens.White, path);
            }
            ShellTheme.Label(g, Text, ClientRectangle, Font, Primary ? Color.FromArgb(10, 40, 35) : Color.White);
        }
    }

    internal sealed class Preferences : Form
    {
        private readonly float scale;
        private readonly Font normal, heading;
        private readonly Panel content;
        private readonly Label info, subtitle;
        private readonly List<ActionButton> tabs = new List<ActionButton>();
        private readonly string[] pages = { "Основные", "Редактор", "Закреплённые", "Мышь", "Панель" };
        private readonly string[] descriptions = {
            "Глобальные команды. Нажмите на сочетание и введите новое.",
            "Эти команды работают в редакторе, кроме режима ввода текста.",
            "Команды действуют в активном окне закреплённого снимка.",
            "Назначьте действия кнопкам мыши. Shift + щелчок по значку открывает меню.",
            "Скройте лишнее или поменяйте порядок. Горячие клавиши продолжат работать." };
        private int page;
        private Command recording;
        private Button target;
        private int Px(int n) { return (int)Math.Round(n * scale); }
        private Rectangle Box(int x, int y, int w, int h) { return new Rectangle(Px(x), Px(y), Px(w), Px(h)); }

        public static void ShowSettings()
        {
            using (var dialog = new Preferences()) dialog.ShowDialog();
        }

        private Preferences()
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            scale = Math.Min(ShellTheme.Scale(Cursor.Position), Math.Min(area.Width / 668f, area.Height / 440f));
            int height = Math.Max(360, Math.Min(590, (int)(area.Height / scale) - 70));
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(Px(640), Px(height));
            StartPosition = FormStartPosition.Manual;
            Location = ShellTheme.Fit(area, Size, area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            Text = Prefs.Brand + "  ·  Управление";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = ShellTheme.Graphite;
            ForeColor = Color.White;
            normal = ShellTheme.FontAt(14 * scale);
            heading = ShellTheme.FontAt(21 * scale, true);
            Font = normal;
            DoubleBuffered = true;
            Controls.Add(Caption("Управление", Box(22, 12, 340, 34), heading));
            int x = 22;
            int[] widths = { 114, 110, 142, 90, 106 };
            for (int i = 0; i < pages.Length; i++)
            {
                int index = i;
                var tab = new ActionButton(pages[i], Box(x, 58, widths[i], 34), false, () => Switch(index));
                Controls.Add(tab);
                tabs.Add(tab);
                x += widths[i] + 8;
            }
            subtitle = Caption("", Box(22, 97, 600, 33), normal);
            subtitle.ForeColor = ShellTheme.Secondary;
            Controls.Add(subtitle);
            content = new Panel { Bounds = Box(20, 138, 600, height - 232), BackColor = Color.FromArgb(36, 39, 44), AutoScroll = true };
            Controls.Add(content);
            info = Caption("", Box(22, height - 90, 598, 30), normal);
            info.ForeColor = ShellTheme.Mint;
            Controls.Add(info);
            Controls.Add(new ActionButton("Восстановить по умолчанию", Box(20, height - 52, 227, 34), false, ResetAll));
            Controls.Add(new ActionButton("Готово", Box(509, height - 52, 111, 34), true, Close));
            Deactivate += (s, e) => StopRecording();
            Switch(0);
        }

        private Label Caption(string text, Rectangle bounds, Font font)
        {
            return new Label { Text = text, Bounds = bounds, TextAlign = ContentAlignment.MiddleLeft,
                Font = font, ForeColor = Color.White, AutoEllipsis = true, UseMnemonic = false };
        }

        private void StopRecording()
        {
            if (recording != null && target != null && !target.IsDisposed)
                target.Text = KeyText(recording.Id);
            recording = null;
            target = null;
            info.Text = "";
        }

        private void Switch(int index, int scroll = 0)
        {
            StopRecording();
            page = index;
            for (int i = 0; i < tabs.Count; i++)
            {
                tabs[i].Primary = i == page;
                tabs[i].Invalidate();
            }
            subtitle.Text = descriptions[index];
            content.SuspendLayout();
            content.AutoScrollPosition = Point.Empty;
            while (content.Controls.Count > 0) content.Controls[0].Dispose();
            if (index == 3) MouseRows();
            else if (index == 4) ToolRows();
            else
            {
                string scope = index == 0 ? "global" : index == 1 ? "editor" : "pin";
                int y = 6;
                foreach (Command item in Prefs.Commands.Where(c => c.Scope == scope))
                {
                    var c = item;
                    var row = Row(y);
                    row.Controls.Add(Caption(c.Title, Box(12, 0, 275, 40), normal));
                    var key = new ActionButton(KeyText(c.Id), Box(292, 4, 192, 32), false, () => {});
                    key.AccessibleName = c.Title + ". Назначить сочетание";
                    key.Click += (s, e) =>
                    {
                        bool toggle = recording == c;
                        StopRecording();
                        if (toggle) return;
                        recording = c;
                        target = key;
                        key.Text = "Нажмите клавиши…";
                        info.Text = "Для отмены ещё раз нажмите на кнопку записи.";
                    };
                    row.Controls.Add(key);
                    var clear = new ActionButton("Снять", Box(491, 4, 78, 32), false, () =>
                    {
                        StopRecording();
                        Prefs.Assign(c, Keys.None);
                        key.Text = KeyText(c.Id);
                    });
                    clear.AccessibleName = c.Title + ". Снять сочетание";
                    row.Controls.Add(clear);
                    y += 42;
                }
            }
            content.ResumeLayout(true);
            content.AutoScrollPosition = new Point(0, scroll);
        }

        private string KeyText(string id) { return Prefs.Binding(id) == Keys.None ? "Назначить" : Prefs.Label(id); }

        private Panel Row(int y)
        {
            var row = new Panel { Bounds = Box(4, y, 574, 40) };
            content.Controls.Add(row);
            return row;
        }

        private void ToolRows()
        {
            int y = 6;
            foreach (string item in Prefs.Ordered())
            {
                string id = item;
                var row = Row(y);
                var visible = new CheckBox { Text = Prefs.Title(id), Bounds = Box(12, 0, 385, 40),
                                             Checked = Prefs.Visible(id), ForeColor = Color.White };
                visible.CheckedChanged += (s, e) => Prefs.SetVisible(id, visible.Checked);
                row.Controls.Add(visible);
                for (int i = 0; i < 2; i++)
                {
                    int offset = i == 0 ? -1 : 1;
                    var change = new ActionButton(i == 0 ? "Выше" : "Ниже", Box(403 + 85 * i, 4, 80, 32), false, () =>
                    {
                        int scroll = -content.AutoScrollPosition.Y;
                        Prefs.Move(id, offset);
                        Switch(page, scroll);
                    });
                    change.AccessibleName = Prefs.Title(id) + " · " + change.Text;
                    row.Controls.Add(change);
                }
                y += 42;
            }
        }

        private void MouseRows()
        {
            var tray = Prefs.Globals.Concat(new [] { "tray" }).ToArray();
            AddMouse(8, "Значок в трее · левая кнопка", tray, Prefs.LeftClick, id => Prefs.LeftClick = id);
            AddMouse(58, "Значок в трее · правая кнопка", tray, Prefs.RightClick, id => Prefs.RightClick = id);
            AddMouse(108, "Двойной щелчок по выделению", new [] { "copy", "save", "pin", "" },
                Prefs.DoubleClick, id => Prefs.DoubleClick = id);
            AddMouse(158, "Двойной щелчок по снимку", new [] { "zoomreset", "copy", "save", "cancel", "" },
                Prefs.PinDoubleClick, id => Prefs.PinDoubleClick = id);
            var buttons = new [] { "copy", "save", "cancel", "zoomreset", "zoomin", "zoomout", "" };
            AddMouse(208, "Левая кнопка над снимком", buttons, Prefs.PinLeft, id => Prefs.PinLeft = id);
            AddMouse(258, "Правая кнопка над снимком", buttons, Prefs.PinRight, id => Prefs.PinRight = id);
        }

        private void AddMouse(int y, string title, string[] ids, string value, Action<string> change)
        {
            var row = Row(y);
            row.Controls.Add(Caption(title, Box(12, 0, 300, 40), normal));
            var list = new ComboBox { Bounds = Box(310, 8, 253, 30), DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat, BackColor = ShellTheme.Tile, ForeColor = Color.White, AccessibleName = title };
            foreach (string id in ids) list.Items.Add(Prefs.Title(id.StartsWith("zoom") ? "pin." + id : id));
            list.SelectedIndex = Math.Max(0, Array.IndexOf(ids, value));
            list.SelectedIndexChanged += (s, e) => { if (list.SelectedIndex >= 0) change(ids[list.SelectedIndex]); };
            row.Controls.Add(list);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (recording != null)
            {
                var key = keyData & Keys.KeyCode;
                if (key == Keys.ControlKey || key == Keys.Menu || key == Keys.ShiftKey) return true;
                string result = Prefs.Assign(recording, keyData);
                if (result.Length == 0) StopRecording();
                else info.Text = result;
                return true;
            }
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ResetAll()
        {
            StopRecording();
            if (MessageBox.Show(this, "Восстановить сочетания, действия мыши и порядок кнопок?", Prefs.Brand,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                Prefs.Reset();
                Switch(page);
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { normal?.Dispose(); heading?.Dispose(); }
        }

        internal static void SelfTest()
        {
            using (var p = new Preferences())
            {
                for (int i = 0; i < p.pages.Length; i++)
                {
                    p.Switch(i);
                    TestSuite.Preview(p, "Preferences-" + i);
                    if (p.content.Controls.Count == 0) throw new Exception("Empty controls page");
                    foreach (Control row in p.content.Controls)
                        foreach (Control child in row.Controls)
                            if (child.Right > row.Width || child.Bottom > row.Height)
                                throw new Exception("Overflow in " + p.pages[i]);
                }
            }
        }
    }
}
