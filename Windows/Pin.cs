using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Drawing.Size;

namespace CaptureApp;

/// The preview changes size independently of the original full-resolution bitmap.
internal sealed class Pin : Window
{
    private readonly BitmapSource image;
    private readonly Func<string, BitmapSource, bool> output;
    private readonly Image preview;
    private readonly Grid surface;
    private readonly Border overlay;
    private readonly StackPanel buttons;
    private double zoom = 1;

    internal Pin(BitmapSource image, int count, Func<string, BitmapSource, bool> output)
    {
        ArgumentNullException.ThrowIfNull(image);
        this.image = Isolate(image);
        this.output = output ?? throw new ArgumentNullException(nameof(output));
        Title = Prefs.Brand + " · Закреплённый снимок";
        AutomationProperties.SetName(this, Title);
        ShowActivated = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        surface = new Grid { Background = new SolidColorBrush(Color.FromRgb(25, 28, 32)) };
        surface.SizeChanged += (_, e) =>
        {
            surface.Clip = new RectangleGeometry(new Rect(e.NewSize), 10, 10);
        };
        preview = new Image { Source = this.image, Stretch = Stretch.Uniform };
        surface.Children.Add(preview);
        surface.Children.Add(new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(86, 255, 255, 255)),
            CornerRadius = new CornerRadius(10), IsHitTestVisible = false
        });
        buttons = new StackPanel { Orientation = Orientation.Horizontal };
        overlay = new Border
        {
            Child = buttons, Padding = new Thickness(3),
            CornerRadius = new CornerRadius(12), Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed
        };
        overlay.SetResourceReference(Border.BackgroundProperty, "Surface");
        overlay.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        overlay.BorderThickness = new Thickness(1);
        surface.Children.Add(overlay);
        Content = surface;

        var menu = new ContextMenu();
        foreach (var id in new [] { "copy", "save", "zoomin", "zoomout", "zoomreset", "cancel" })
        {
            var entry = new MenuItem { Header = Prefs.Title("pin." + id), Tag = id };
            entry.Click += (_, _) => Execute(id);
            menu.Items.Add(entry);
        }
        menu.Opened += (_, _) =>
        {
            foreach (MenuItem item in menu.Items)
                item.InputGestureText = Prefs.Label("pin." + item.Tag);
        };
        ContextMenu = menu;
        MouseEnter += (_, _) => UpdateOverlay();
        MouseLeave += (_, _) => UpdateOverlay();
        MouseLeftButtonDown += StartDrag;
        PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            Zoom(zoom * Math.Pow(1.13, e.Delta / 120d), Desktop.Cursor);
        };
        PreviewKeyDown += (_, e) =>
        {
            var action = Prefs.Match(e, "pin");
            if (string.IsNullOrEmpty(action)) return;
            e.Handled = true;
            Execute(action);
        };
        RefreshButtons();

        var cursor = Desktop.Cursor;
        var area = Desktop.Monitor(cursor, true);
        double scale = Desktop.Scale(cursor);
        var size = Fit(SourceSize, area.Size, scale, ref zoom, 0.62);
        int pad = (int)Math.Round((16 + (count % 7) * 18) * scale);
        var start = Desktop.Fit(area, size, area.Right - size.Width - pad, area.Top + pad);
        Place(new Rectangle(start, size));
    }

    // A CroppedBitmap references its entire source. Keep just the selected pixels while a pin is open.
    private static BitmapSource Isolate(BitmapSource image)
    {
        BitmapSource original = image;
        while (original is CroppedBitmap crop) original = crop.Source;
        if (image.PixelWidth == original.PixelWidth && image.PixelHeight == original.PixelHeight) return image;
        var copy = new WriteableBitmap(image);
        copy.Freeze();
        return copy;
    }

    private Size SourceSize => new(image.PixelWidth, image.PixelHeight);

    private void Place(Rectangle target)
    {
        RenderOptions.SetBitmapScalingMode(preview, zoom >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        Desktop.Place(this, target);
    }

    private static Point Center(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private static string Glyph(string id) => id switch
    {
        "copy" => "\uE8C8", "save" => "\uE74E", "cancel" => "\uE711",
        "zoomreset" => "\uE9A6", "zoomin" => "\uE8A3", "zoomout" => "\uE71F",
        _ => ""
    };

    internal void RefreshButtons()
    {
        buttons.Children.Clear();
        foreach (var id in new [] { Prefs.PinLeft, Prefs.PinRight })
        {
            string glyph = Glyph(id);
            if (glyph.Length == 0) continue;
            var symbol = new TextBlock
            {
                Text = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            symbol.SetResourceReference(TextBlock.FontFamilyProperty, "GlyphFont");
            string title = Prefs.Title("pin." + id);
            string label = Prefs.Label("pin." + id);
            var button = new Button
            {
                Content = symbol, Padding = new Thickness(0), Margin = new Thickness(1, 0, 1, 0),
                Width = 30, Height = 30, ToolTip = label.Length > 0 ? title + "   " + label : title,
                Cursor = Cursors.Hand
            };
            AutomationProperties.SetName(button, title);
            button.MouseEnter += (_, _) => button.SetResourceReference(ForegroundProperty, "Accent");
            button.MouseLeave += (_, _) => button.ClearValue(ForegroundProperty);
            button.Click += (_, _) => Execute(id);
            buttons.Children.Add(button);
        }
        UpdateOverlay();
    }

    private void UpdateOverlay() => overlay.Visibility = IsMouseOver && buttons.Children.Count > 0
        ? Visibility.Visible : Visibility.Collapsed;

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (overlay.IsMouseOver) return;
        e.Handled = true;
        Activate();
        if (e.ClickCount == 2 && !string.IsNullOrEmpty(Prefs.PinDoubleClick))
        {
            Execute(Prefs.PinDoubleClick);
            return;
        }
        if (Mouse.LeftButton != MouseButtonState.Pressed) return;
        overlay.Visibility = Visibility.Collapsed;
        DragMove();
        if (IsVisible) { RefitDisplays(); UpdateOverlay(); }
    }

    private void Execute(string id)
    {
        switch (id)
        {
            case "save":
            case "copy": output(id, image); break;
            case "zoomin": Zoom(zoom * 1.2, Center(Desktop.Bounds(this))); break;
            case "zoomout": Zoom(zoom / 1.2, Center(Desktop.Bounds(this))); break;
            case "zoomreset": Zoom(1, Center(Desktop.Bounds(this))); break;
            case "cancel": Close(); break;
        }
    }

    // Constrain the preview, not the source. Panoramas and thin strips are letterboxed.
    private static Size Fit(Size source, Size area, double scale, ref double factor, double portion = 1)
    {
        double max = Math.Min((double)area.Width / source.Width, (double)area.Height / source.Height) * portion;
        double min = Math.Min(112 * scale / source.Width, 58 * scale / source.Height);
        factor = Math.Min(max, Math.Max(min, factor));
        return new Size(Math.Min(area.Width, (int)Math.Round(Math.Max(112 * scale, source.Width * factor))),
                        Math.Min(area.Height, (int)Math.Round(Math.Max(52 * scale, source.Height * factor))));
    }

    internal void RefitDisplays()
    {
        var old = Desktop.Bounds(this);
        if (old.IsEmpty) return;
        Point center = Center(old);
        var area = Desktop.Monitor(center, true);
        var size = Fit(SourceSize, area.Size, Desktop.Scale(center), ref zoom);
        Place(new Rectangle(Desktop.Fit(area, size, old.Left, old.Top), size));
    }

    private void Zoom(double factor, Point pivot)
    {
        var old = Desktop.Bounds(this);
        if (old.Width <= 0 || old.Height <= 0) return;
        var area = Desktop.Monitor(pivot, true);
        zoom = factor;
        var size = Fit(SourceSize, area.Size, Desktop.Scale(pivot), ref zoom);
        // Keep the source pixel beneath the pointer fixed, unless a screen edge prevents it.
        int x = pivot.X - (int)Math.Round((double)(pivot.X - old.X) * size.Width / old.Width);
        int y = pivot.Y - (int)Math.Round((double)(pivot.Y - old.Y) * size.Height / old.Height);
        Place(new Rectangle(Desktop.Fit(area, size, x, y), size));
    }

    internal static void SelfTest()
    {
        var area = new Size(1920, 1080);
        foreach (var source in new [] { new Size(1, 1), new Size(6000, 20), new Size(20, 6000), new Size(4096, 2160) })
        {
            double factor = 1;
            var fit = Fit(source, area, 1.5, ref factor, 0.62);
            if (fit.Width > area.Width || fit.Height > area.Height || fit.Width < 168 || fit.Height < 78 ||
                source.Width * factor > fit.Width + 1 || source.Height * factor > fit.Height + 1)
                throw new InvalidOperationException("Invalid pin preview size.");
        }

        var sample = BitmapSource.Create(4, 2, 96, 96, PixelFormats.Bgr32, null, new byte[32], 16);
        sample.Freeze();
        var crop = Isolate(new CroppedBitmap(sample, new Int32Rect(1, 0, 2, 1)));
        if (!crop.IsFrozen || crop is CroppedBitmap || crop.PixelWidth != 2 || crop.PixelHeight != 1)
            throw new InvalidOperationException("Pin retained the full source image.");
        bool copied = false;
        var window = new Pin(sample, 0, (id, image) => copied = id == "copy" && ReferenceEquals(image, sample));
        try
        {
            window.Execute("copy");
            if (!copied || window.buttons.Children.Count != 2 || window.ContextMenu.Items.Count != 6)
                throw new InvalidOperationException("Invalid pin commands.");
        }
        finally { window.Close(); }
    }
}
