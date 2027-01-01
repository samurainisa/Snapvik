using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace CaptureApp;

internal partial class Launcher : Window
{
    private readonly Action<string> invoke;
    private bool closing;
    internal Launcher(int delay, bool login, int pinCount, string unavailable, Action<string> invoke)
    {
        this.invoke = invoke;
        InitializeComponent();
        Quick.IsChecked = Prefs.Quick;
        StartupSwitch.IsChecked = login;
        SetTimer(delay);
        KeyLabel.Text = Prefs.Label("area");
        if (KeyLabel.Text == "") KeyBadge.Visibility = Visibility.Collapsed;
        else Area.ToolTip = "Выбрать область   " + KeyLabel.Text;
        if (pinCount > 0)
        {
            ClosePins.Visibility = Visibility.Visible;
            ClosePins.Content = $"Закрыть закреплённые снимки ({pinCount})";
        }
        if (!string.IsNullOrEmpty(unavailable))
        {
            Warning.Visibility = Visibility.Visible;
            Warning.Text = "Сочетания заняты. Проверьте настройки. " + unavailable;
        }
        Closing += (_, _) => closing = true;
        Deactivated += (_, _) => { if (!closing && IsVisible) Close(); };
    }

    internal void SetTimer(int seconds)
    {
        TimerText.Text = seconds == 0 ? "Таймер" : seconds + " с";
        Timer.SetResourceReference(BackgroundProperty, seconds == 0 ? "Tile" : "Soft");
        Timer.SetResourceReference(ForegroundProperty, seconds == 0 ? "Ink" : "Accent");
    }

    private void Command(object sender, RoutedEventArgs e) => invoke((string)((ButtonBase)sender).Tag);

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
    }
}
