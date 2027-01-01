using System;
using System.Windows;
using System.Windows.Input;

namespace CaptureApp;

internal partial class Welcome : Window
{
    private readonly Action open;
    internal Welcome(Action open)
    {
        InitializeComponent();
        this.open = open;
        string keys = Prefs.Label("area");
        Hint.Text = (keys.Length > 0 ? $"Нажмите {keys} и выделите область." : "Выберите область через меню Snapvik.") +
                    " Добавьте пометки и нажмите Enter, чтобы скопировать снимок.";
    }
    private void OpenMenu(object sender, RoutedEventArgs e) { Close(); open(); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
