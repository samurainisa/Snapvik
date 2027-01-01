using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CaptureApp;

internal static class Theme
{
    internal static void Refresh()
    {
        bool light = true;
        try
        {
            light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is not 0;
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        Apply(light, SystemParameters.HighContrast);
    }

    internal static void Apply(bool light, bool contrast = false)
    {
        void Set(string key, string dark, string bright, Brush accessible)
        {
            var brush = contrast ? accessible : new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? bright : dark));
            if (brush.CanFreeze) brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
        Set("Surface", "#191C20", "#F5F7F9", SystemColors.WindowBrush);
        Set("Tile", "#262A2F", "#FFFFFF", SystemColors.ControlBrush);
        Set("TileHover", "#343A41", "#E8EDF2", SystemColors.ControlLightBrush);
        Set("Ink", "#F7FAFC", "#14212B", SystemColors.WindowTextBrush);
        Set("Muted", "#B7C0C9", "#536371", SystemColors.ControlTextBrush);
        Set("Accent", "#63F2CC", "#00755D", SystemColors.HighlightBrush);
        Set("AccentInk", "#052B23", "#FFFFFF", SystemColors.HighlightTextBrush);
        Set("Stroke", "#3E444A", "#DBE2E7", SystemColors.WindowTextBrush);
        Set("Soft", "#193E36", "#D7F5EB", SystemColors.WindowBrush);
    }
}
