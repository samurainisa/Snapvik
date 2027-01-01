using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CaptureApp;

internal sealed partial class Editor
{
    private readonly Dictionary<string, Button> buttons = new();
    private readonly StackPanel rows = new();
    private readonly Border bar = new() {
        CornerRadius = new CornerRadius(16), Padding = new Thickness(6),
        Background = Solid(Color.FromArgb(248, 26, 29, 34)),
        BorderThickness = new Thickness(1), BorderBrush = Solid(Color.FromArgb(46, 255, 255, 255)),
        Effect = new DropShadowEffect { BlurRadius = 19, ShadowDepth = 4, Direction = 270, Opacity = 0.30 },
        Visibility = Visibility.Collapsed
    };
    private Rect barBounds;
    private double lastWidth;
    private bool copyTitle;

    private static int Group(string id) => id switch
    {
        "color" or "width" => 1,
        "undo" or "redo" => 2,
        "pin" or "save" or "copy" => 3,
        "cancel" => 4,
        _ => 0
    };

    private bool Available(string id) =>
        (id != "undo" || history.CanUndo) && (id != "redo" || history.CanRedo);

    private bool Accent(string id) => id == tool || id == "copy";

    private void PaintButton(string id, Button button)
    {
        bool on = Accent(id);
        bool hot = button.IsMouseOver && button.IsEnabled;
        button.Background = on ? (hot ? Solid(Color.FromRgb(143, 251, 221)) : Mint)
                               : (hot ? Solid(Color.FromArgb(36, 255, 255, 255)) : Brushes.Transparent);
    }

    private void MakeToolbar()
    {
        bar.Child = rows;
        AutomationProperties.SetName(bar, "Разметка снимка");
        chrome.Children.Add(bar);
        foreach (var id in Prefs.Toolbar().Where(x => Tools.Contains(x) || Actions.Contains(x)).Distinct())
        {
            string key = Prefs.Label(id);
            if (id == "copy" && !string.IsNullOrEmpty(Prefs.Label("confirm")))
                key = string.IsNullOrEmpty(key) ? Prefs.Label("confirm") : key + "  ·  " + Prefs.Label("confirm");
            var button = new Button {
                Width = 34, Height = 34, Padding = new Thickness(0), Margin = new Thickness(1, 0, 1, 0),
                ToolTip = Prefs.Title(id) + (string.IsNullOrEmpty(key) ? "" : "    " + key),
                BorderThickness = new Thickness(0), Focusable = false,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, Prefs.Title(id));
            AutomationProperties.SetAcceleratorKey(button, key ?? "");
            ToolTipService.SetInitialShowDelay(button, 320);
            ToolTipService.SetBetweenShowDelay(button, 120);
            button.Click += (_, _) => Dispatch(id);
            button.MouseEnter += (_, _) => PaintButton(id, button);
            button.MouseLeave += (_, _) => PaintButton(id, button);
            buttons.Add(id, button);
        }
    }

    private void ArrangeRows(double width)
    {
        foreach (StackPanel group in rows.Children) group.Children.Clear();
        rows.Children.Clear();
        var ids = buttons.Keys.ToArray();
        int gaps = 0;
        for (int i = 1; i < ids.Length; i++) if (Group(ids[i]) != Group(ids[i - 1])) gaps++;
        copyTitle = ids.Length * 36 + gaps * 11 + 88 <= width;
        StackPanel row = null;
        double used = 0;
        int previousGroup = -1;
        foreach (string id in ids)
        {
            Button button = buttons[id];
            button.Width = id == "copy" && copyTitle ? 122 : 34;
            double size = button.Width + 2;
            bool separate = previousGroup >= 0 && Group(id) != previousGroup;
            if (row == null || used + size + (separate ? 11 : 0) > width)
            {
                row = new StackPanel {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, row == null ? 0 : 4, 0, 0)
                };
                rows.Children.Add(row);
                used = 0;
                separate = false;
            }
            if (separate)
            {
                row.Children.Add(new Border {
                    Width = 1, Height = 19, Margin = new Thickness(5, 0, 5, 0),
                    Background = Solid(Color.FromArgb(44, 255, 255, 255))
                });
                used += 11;
            }
            row.Children.Add(button);
            used += size;
            previousGroup = Group(id);
        }
        lastWidth = width;
    }

    private void LayoutTools()
    {
        if (!Selected || !showBar || drag != DragMode.None || buttons.Count == 0 || input != null || Scale <= 0)
        {
            bar.Visibility = Visibility.Collapsed;
            return;
        }
        var r = ViewSelection;
        var monitor = MonitorAt(Middle(r));
        double room = Math.Max(36, monitor.Width - 42);
        if (lastWidth != room) ArrangeRows(room);
        foreach (var entry in buttons)
        {
            string id = entry.Key;
            var button = entry.Value;
            bool selected = Accent(id);
            button.IsEnabled = Available(id);
            PaintButton(id, button);
            var appearance = (selected, id == "copy" && copyTitle, id == "color" ? Prefs.Ink : Colors.Transparent);
            if (Equals(button.Tag, appearance)) continue;
            button.Tag = appearance;
            var ink = selected ? DarkInk : Brushes.WhiteSmoke;
            var glyph = ToolIcons.Create(id, ink);
            if (id == "copy" && copyTitle)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(glyph);
                content.Children.Add(new TextBlock {
                    Text = "Копировать", FontSize = 13, FontFamily = Face, FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = ink, Margin = new Thickness(6, 0, 0, 0)
                });
                button.Content = content;
            }
            else button.Content = glyph;
        }
        bar.Visibility = Visibility.Visible;
        bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = bar.DesiredSize.Width, h = bar.DesiredSize.Height;
        double left = Math.Max(monitor.Left + 12, Math.Min(Middle(r).X - w / 2, monitor.Right - w - 12));
        double top = r.Bottom + 14;
        if (top + h + 12 > monitor.Bottom)
        {
            top = r.Top - h - 14;
            if (top < monitor.Top + 12) top = monitor.Bottom - h - 18;
        }
        barBounds = new Rect(Math.Round(left), Math.Round(top), w, h);
        Canvas.SetLeft(bar, barBounds.X);
        Canvas.SetTop(bar, barBounds.Y);
    }

    private ContextMenu OpenMenu(string anchor = null)
    {
        if (popup != null) popup.IsOpen = false;
        var menu = new ContextMenu();
        if (anchor != null && bar.Visibility == Visibility.Visible && buttons.TryGetValue(anchor, out var button))
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
        }
        else
        {
            menu.PlacementTarget = surface;
            menu.Placement = PlacementMode.MousePoint;
        }
        popup = menu;
        menu.Closed += (_, _) =>
        {
            if (popup == menu) popup = null;
            if (!closed) surface.Focus();
        };
        return menu;
    }

    private void ShowActions()
    {
        if (drag != DragMode.None) return;
        var menu = OpenMenu();
        var ids = Selected ? Tools.Concat(Actions).Concat(new[] { "all", "clear", "togglebar" }) : new[] { "all", "cancel" };
        foreach (string id in ids)
        {
            if (id is "color" or "undo" or "pin" || (Selected && id == "cancel")) menu.Items.Add(new Separator());
            var item = new MenuItem {
                Header = Prefs.Title(id), InputGestureText = Prefs.Label(id), IsEnabled = Available(id), IsChecked = tool == id
            };
            item.Click += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Dispatch(id)));
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ShowOptions(string id)
    {
        var menu = OpenMenu(id);
        if (id == "color")
        {
            (string, Color)[] swatches = {
                ("Красный", Color.FromRgb(255, 69, 58)), ("Оранжевый", Colors.Orange),
                ("Жёлтый", Colors.Gold), ("Зелёный", Colors.LimeGreen), ("Мятный", Mint.Color),
                ("Голубой", Colors.DeepSkyBlue), ("Синий", Colors.RoyalBlue),
                ("Фиолетовый", Colors.MediumPurple), ("Розовый", Colors.HotPink),
                ("Белый", Colors.White), ("Чёрный", Colors.Black)
            };
            foreach (var (name, color) in swatches)
            {
                var item = new MenuItem {
                    Header = name, IsChecked = color == Prefs.Ink,
                    Icon = new Ellipse { Width = 14, Height = 14, Fill = Solid(color), Stroke = Brushes.Gray, StrokeThickness = 0.5 }
                };
                item.Click += (_, _) => { Prefs.Ink = color; Refresh(); };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var custom = new MenuItem { Header = "Другой цвет…" };
            custom.Click += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(CustomColor));
            menu.Items.Add(custom);
        }
        else
        {
            foreach (int value in new[] { 2, 3, 5, 8, 12 })
            {
                var item = new MenuItem {
                    Header = value + " пт", IsChecked = value == Prefs.Stroke,
                    Icon = new Border { Width = 16, Height = value, CornerRadius = new CornerRadius(value / 2d),
                                        Background = SystemColors.MenuTextBrush }
                };
                item.Click += (_, _) => { Prefs.Stroke = value; Refresh(); };
                menu.Items.Add(item);
            }
        }
        menu.IsOpen = true;
    }

    private void CustomColor()
    {
        if (closed) return;
        var dialog = new Window {
            Owner = this, Title = "Цвет разметки", SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true
        };
        var layout = new StackPanel { Width = 320, Margin = new Thickness(18) };
        dialog.Content = layout;
        var preview = new Border { Height = 52, Background = Solid(Prefs.Ink), CornerRadius = new CornerRadius(10) };
        layout.Children.Add(preview);
        var channels = new[] { Prefs.Ink.R, Prefs.Ink.G, Prefs.Ink.B };
        var sliders = new List<Slider>();
        var hex = new TextBox { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 12, 0, 0) };
        AutomationProperties.SetName(hex, "Цвет HEX");
        var apply = new Button { Content = "Применить", IsDefault = true, Margin = new Thickness(10, 0, 0, 0) };
        bool changing = false;
        Color chosen = Prefs.Ink;
        void Sync()
        {
            chosen = Color.FromRgb(channels[0], channels[1], channels[2]);
            preview.Background = Solid(chosen);
            apply.IsEnabled = true;
        }
        for (int i = 0; i < channels.Length; i++)
        {
            int channel = i;
            var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            row.Children.Add(new TextBlock { Text = "RGB"[i].ToString(), Width = 24, FontWeight = FontWeights.SemiBold });
            var slider = new Slider { Minimum = 0, Maximum = 255, Value = channels[i], IsSnapToTickEnabled = true };
            sliders.Add(slider);
            row.Children.Add(slider);
            layout.Children.Add(row);
            slider.ValueChanged += (_, _) =>
            {
                if (changing) return;
                channels[channel] = (byte)slider.Value;
                Sync();
                hex.Text = $"#{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
            };
        }
        hex.Text = $"#{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
        hex.TextChanged += (_, _) =>
        {
            string value = hex.Text.Trim().TrimStart('#');
            if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int color))
            {
                apply.IsEnabled = false;
                return;
            }
            changing = true;
            for (int i = 0; i < 3; i++)
            {
                channels[i] = (byte)((color >> ((2 - i) * 8)) & 255);
                sliders[i].Value = channels[i];
            }
            changing = false;
            Sync();
        };
        layout.Children.Add(hex);
        var footer = new StackPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        footer.Children.Add(new Button { Content = "Отмена", IsCancel = true });
        footer.Children.Add(apply);
        layout.Children.Add(footer);
        apply.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() == true) { Prefs.Ink = chosen; Refresh(); }
    }
}
