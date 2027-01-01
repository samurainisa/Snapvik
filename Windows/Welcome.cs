using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("Snapvik")]
[assembly: AssemblyProduct("Snapvik")]
[assembly: AssemblyCompany("Sadovikov")]
[assembly: AssemblyCopyright("© 2027 Sadovikov")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace CaptureApp
{
    internal sealed class Welcome : Form
    {
        private static Welcome current;
        private readonly Bitmap hero;
        private readonly Font heading, body;
        public static void ShowOnce()
        {
            if (!Prefs.FirstRun) return;
            current = new Welcome();
            current.FormClosed += (s, e) => current = null;
            current.Show();
            Prefs.FirstRun = false;
        }
        public static void Dismiss() { current?.Close(); }

        internal Welcome()
        {
            float scale = ShellTheme.Scale(Cursor.Position);
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            scale = Math.Min(scale, Math.Min((area.Height - 64) / 408f, (area.Width - 40) / 488f));
            int W(int value) => (int)Math.Round(value * scale);
            var areaKey = Prefs.Label("area");
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Text = Prefs.Brand;
            BackColor = ShellTheme.Graphite;
            ForeColor = Color.White;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(W(488), W(408));
            Location = ShellTheme.Fit(area, Size, area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
            heading = ShellTheme.FontAt(25 * scale, true);
            body = ShellTheme.FontAt(15 * scale);
            Font = body;
            using (var stream = typeof(Welcome).Assembly.GetManifestResourceStream("Snapvik.Welcome.png"))
            using (var image = Image.FromStream(stream)) hero = new Bitmap(image);
            Controls.Add(new PictureBox { Image = hero, SizeMode = PictureBoxSizeMode.StretchImage,
                Bounds = new Rectangle(0, 0, W(488), W(244)), AccessibleName = "Пейзаж в рамке выделения" });
            Controls.Add(new Label { Text = Prefs.Brand, Font = heading, ForeColor = Color.White,
                Bounds = new Rectangle(W(22), W(253), W(444), W(35)) });
            Controls.Add(new Label { Text = "Нажмите " + areaKey + " и выделите область. Клавиша Enter скопирует снимок. Настройки доступны в трее.",
                Bounds = new Rectangle(W(22), W(294), W(444), W(49)), ForeColor = ShellTheme.Secondary });
            var open = new ActionButton("Открыть меню", new Rectangle(W(309), W(351), W(156), W(36)), true, () =>
            {
                Close();
                HotkeyWindow.ShowExisting();
            });
            Controls.Add(open);
            Controls.Add(new ActionButton("Закрыть", new Rectangle(W(22), W(351), W(106), W(36)), false, Close));
            AcceptButton = open;
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { hero?.Dispose(); heading?.Dispose(); body?.Dispose(); }
        }
    }

    internal static class TestSuite
    {
        // Render synthetic, offscreen previews only during the Windows CI job.
        internal static void Preview(Form window, string name)
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" || !Environment.Is64BitProcess) return;
            Directory.CreateDirectory("package");
            // Hidden forms skip painting their child controls in DrawToBitmap.
            if (!window.Visible)
            {
                window.StartPosition = FormStartPosition.Manual;
                window.Location = new Point(-16000, -16000);
                window.ShowInTaskbar = false;
                window.Show();
            }
            window.PerformLayout();
            window.Update();
            using (var bmp = new Bitmap(window.Width, window.Height))
            {
                window.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                int detail = 0;
                for (int y = 44; y < bmp.Height - 12; y += 3)
                    for (int x = 12; x < bmp.Width - 12; x += 3)
                        if (bmp.GetPixel(x, y).GetBrightness() > 0.55f) detail++;
                if (detail < 40) throw new Exception("Blank preview for " + name);
                bmp.Save(Path.Combine("package", name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        internal static int Run()
        {
            try
            {
                Prefs.SelfTest();
                Program.SelfTest();
                Editor.SelfTest();
                Preferences.SelfTest();
                using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                using (var menu = new Launcher(icon, 0, false, 0, "", id => { }))
                    Preview(menu, "Menu");
                using (var intro = new Welcome())
                using (var bmp = new Bitmap(intro.Width, intro.Height))
                {
                    intro.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                    Preview(intro, "Welcome");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                    File.WriteAllText("self-test-error.txt", ex.ToString());
                return 1;
            }
        }
    }
}
