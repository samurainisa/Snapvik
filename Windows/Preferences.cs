using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CaptureApp;

internal partial class Preferences : Window
{
    private static readonly string[] Titles = {
        "Глобальные сочетания", "Сочетания в редакторе", "Закреплённые снимки", "Действия мыши", "Панель редактора"
    };
    private static readonly string[] Descriptions = {
        "Выберите действие и нажмите сочетание с Ctrl или Alt. Можно использовать F1–F24 и PrtSc.",
        "Нажмите на сочетание, чтобы изменить его. Крестик рядом отключает сочетание.",
        "Эти клавиши работают, когда выбран снимок поверх других окон.",
        "Выберите, что произойдёт при щелчке по значку, выделению или закреплённому снимку.",
        "Стрелки меняют порядок кнопок. Скрытые инструменты доступны по горячим клавишам."
    };

    private int page;
    private Command recording;
    private Button target;
    private Action refreshTarget;
    private string filter = "";
    private StackPanel section;
    private string groupTitle;
    private int sectionPage;
    private bool Searching => filter.Length > 0;

    internal Preferences()
    {
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Navigation.SelectedIndex = 0;
        Deactivated += (_, _) => EndRecording();
    }

    private void Navigate(object sender, SelectionChangedEventArgs e)
    {
        if (Rows == null || Navigation.SelectedIndex < 0) return;
        page = Navigation.SelectedIndex;
        if (Query.Text.Length != 0) Query.Clear();
        else Populate();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (Rows == null) return;
        filter = Query.Text.Trim();
        ClearQuery.Visibility = Query.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Visibility = Query.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (Searching) Navigation.SelectedIndex = -1;
        if (!Searching && Navigation.SelectedIndex == -1) Navigation.SelectedIndex = page;
        else Populate();
    }

    private void ClearSearch(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        Query.Focus();
    }

    private void Populate(bool preserveScroll = false)
    {
        EndRecording();
        Rows.Children.Clear();
        Heading.Text = Searching ? "Результаты поиска" : Titles[page];
        Subtitle.Text = Searching ? "Совпадения во всех разделах настроек" : Descriptions[page];
        if (!preserveScroll) Scroller.ScrollToTop();
        if (page == 0 || Searching)
        {
            Shortcuts(0, "Съёмка", "global", 0, 3);
            Shortcuts(0, "Управление Snapvik", "global", 3, 6);
        }
        if (page == 1 || Searching)
        {
            Shortcuts(1, "Инструменты", "editor", 0, 11);
            Shortcuts(1, "Действия", "editor", 11, 11);
            Shortcuts(1, "Перемещение выделения", "editor", 22, 8);
        }
        if (page == 2 || Searching)
        {
            Shortcuts(2, "Действия", "pin", 0, 3);
            Shortcuts(2, "Масштаб", "pin", 3, 3);
        }
        if (page == 3 || Searching) MouseRows();
        if (page == 4 || Searching) ToolbarRows();
        if (Rows.Children.Count == 0)
        {
            Heading.Text = "Ничего не найдено";
            Subtitle.Text = "Попробуйте другое слово или очистите поиск.";
        }
    }

    private void BeginSection(int index, string title)
    {
        sectionPage = index;
        groupTitle = title;
        section = null;
    }

    private bool Matches(params string[] keywords) => !Searching ||
        keywords.Append(groupTitle).Append(Titles[sectionPage]).Any(s => s.Contains(filter, StringComparison.OrdinalIgnoreCase));

    private static TextBlock Glyph(int code, double size = 16)
    {
        var label = new TextBlock { Text = ((char)code).ToString(), FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.FontFamilyProperty, "GlyphFont");
        return label;
    }

    private static int Symbol(string id) => id switch
    {
        "area" => 0xE7A8, "window" => 0xE737, "display" or "fullscreen" => 0xE7F4,
        "menu" => 0xE700, "open" => 0xE838, "quick" => 0xE77F, "timer" => 0xE916,
        "settings" => 0xE713, "closePins" => 0xE77A, "select" => 0xE7C2, "pen" => 0xED63,
        "line" => 0xE743, "arrow" => 0xE8A7, "box" => 0xE922, "highlight" => 0xE7E6,
        "text" => 0xE8D2, "redact" => 0xED1A, "number" => 0xE8FD, "color" => 0xE790,
        "width" => 0xEDA8, "undo" => 0xE7A7, "redo" => 0xE7A6, "pin" => 0xE718,
        "save" => 0xE74E, "copy" => 0xE8C8, "cancel" => 0xE711, "clear" => 0xE74D,
        "all" => 0xE8B3, "togglebar" => 0xE8A0, "zoomin" => 0xE8A3, "zoomout" => 0xE71F,
        "zoomreset" => 0xE721, "up" or "fastup" => 0xE70E, "down" or "fastdown" => 0xE70D,
        "left" or "fastleft" => 0xE76B, "right" or "fastright" => 0xE76C, _ => 0xE765
    };

    private void Row(string title, int icon, params UIElement[] controls)
    {
        if (section == null)
        {
            var heading = new TextBlock {
                Text = Searching ? Titles[sectionPage] + "  ·  " + groupTitle : groupTitle,
                FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(1, Rows.Children.Count == 0 ? 0 : 14, 0, 7)
            };
            Rows.Children.Add(heading);
            section = new StackPanel();
            var card = new Border { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), Child = section };
            card.SetResourceReference(Border.BackgroundProperty, "Tile");
            card.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            Rows.Children.Add(card);
        }
        else
        {
            var separator = new Border { Height = 1, Margin = new Thickness(42, 0, 12, 0) };
            separator.SetResourceReference(Border.BackgroundProperty, "Stroke");
            section.Children.Add(separator);
        }
        var row = new DockPanel { MinHeight = 44, Margin = new Thickness(14, 0, 9, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) actions.Children.Add(control);
        DockPanel.SetDock(actions, Dock.Right);
        row.Children.Add(actions);
        var glyph = Glyph(icon);
        glyph.Width = 28;
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        row.Children.Add(glyph);
        row.Children.Add(new TextBlock {
            Text = title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 8, 4)
        });
        section.Children.Add(row);
    }

    private static Button IconButton(int code, string label, Action click)
    {
        var button = new Button {
            Content = Glyph(code, 13), ToolTip = label, Width = 32, Height = 32,
            Padding = new Thickness(0), Margin = new Thickness(3, 0, 0, 0)
        };
        button.SetResourceReference(Control.ForegroundProperty, "Muted");
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private void Shortcuts(int index, string heading, string scope, int start, int count)
    {
        BeginSection(index, heading);
        foreach (var cmd in Prefs.Commands.Where(c => c.Scope == scope).Skip(start).Take(count))
        {
            if (!Matches(cmd.Title, Prefs.Label(cmd.Id))) continue;
            var key = new Button {
                Width = 162, Height = 32, FontSize = 13, Padding = new Thickness(6, 2, 6, 2),
                ToolTip = "Назначить сочетание"
            };
            Button clear = null, reset = null;
            void Refresh()
            {
                string label = Prefs.Label(cmd.Id);
                key.Content = label == "" ? "Назначить" : label;
                key.SetResourceReference(Control.BackgroundProperty, "Surface");
                key.SetResourceReference(Control.BorderBrushProperty, "Stroke");
                key.SetResourceReference(Control.ForegroundProperty, label == "" ? "Muted" : "Ink");
                AutomationProperties.SetName(key, cmd.Title + ". " + key.Content);
                clear.IsEnabled = label != "";
                reset.IsEnabled = cmd.Default != Prefs.Binding(cmd.Id);
            }
            void Apply(int data)
            {
                EndRecording();
                string message = Prefs.Assign(cmd, data);
                if (message != "") Status.Text = message;
                Refresh();
            }
            clear = IconButton(0xE711, "Убрать сочетание · " + cmd.Title, () => Apply(0));
            reset = IconButton(0xE7A7, "Вернуть по умолчанию · " + cmd.Title, () => Apply(cmd.Default));
            key.Click += (_, _) =>
            {
                bool wasRecording = recording == cmd;
                EndRecording();
                if (wasRecording) return;
                recording = cmd;
                target = key;
                refreshTarget = Refresh;
                key.Content = "Нажмите клавиши…";
                key.SetResourceReference(Control.BackgroundProperty, "Soft");
                key.SetResourceReference(Control.BorderBrushProperty, "Accent");
                key.SetResourceReference(Control.ForegroundProperty, "Accent");
                Status.Text = "Чтобы отменить запись, нажмите на кнопку ещё раз.";
            };
            key.LostKeyboardFocus += (_, _) => { if (target == key) EndRecording(); };
            Refresh();
            Row(cmd.Title, Symbol(cmd.Action), key, reset, clear);
        }
    }

    private void EndRecording()
    {
        refreshTarget?.Invoke();
        recording = null;
        target = null;
        refreshTarget = null;
        Status.Text = "Изменения сохраняются автоматически";
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (recording != null)
        {
            e.Handled = true;
            int data = Prefs.Data(e);
            if (e.IsRepeat || (data & Prefs.KeyCode) is 16 or 17 or 18 or (>= 160 and <= 165)) return;
            string message = data == 0 ? "Выберите клавишу без Win." : Prefs.Assign(recording, data);
            if (message == "") EndRecording();
            else Status.Text = message;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Query.Focus();
            Query.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !e.IsRepeat && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
        {
            if (Searching) ClearSearch(sender, e);
            else Close();
            e.Handled = true;
        }
    }

    private void MouseRows()
    {
        BeginSection(3, "Значок в области уведомлений");
        MouseAction("Левая кнопка", Prefs.TrayActions, Prefs.LeftClick, id => Prefs.LeftClick = id);
        MouseAction("Правая кнопка", Prefs.TrayActions, Prefs.RightClick, id => Prefs.RightClick = id);
        BeginSection(3, "Выделенная область");
        MouseAction("Двойной щелчок", Prefs.SelectionActions, Prefs.DoubleClick, id => Prefs.DoubleClick = id);
        BeginSection(3, "Закреплённый снимок");
        MouseAction("Двойной щелчок", Prefs.PinActions, Prefs.PinDoubleClick, id => Prefs.PinDoubleClick = id);
        MouseAction("Кнопка слева над снимком", Prefs.PinButtons, Prefs.PinLeft, id => Prefs.PinLeft = id);
        MouseAction("Кнопка справа над снимком", Prefs.PinButtons, Prefs.PinRight, id => Prefs.PinRight = id);
    }

    private void MouseAction(string title, string[] ids, string value, Action<string> change)
    {
        if (!Matches(title, Prefs.Title(value))) return;
        var choices = new ComboBox {
            Width = 228, FontSize = 13, ItemsSource = ids.Select(Prefs.Title).ToArray(),
            SelectedIndex = Array.IndexOf(ids, value), Margin = new Thickness(0, 6, 3, 6)
        };
        AutomationProperties.SetName(choices, groupTitle + ". " + title);
        choices.SelectionChanged += (_, _) => { if (choices.SelectedIndex >= 0) change(ids[choices.SelectedIndex]); };
        Row(title, 0xE962, choices);
    }

    private void ToolbarRows()
    {
        BeginSection(4, "Кнопки на панели");
        var order = Prefs.Ordered().ToArray();
        foreach (string id in order)
        {
            string title = Prefs.Title(id);
            if (!Matches(title)) continue;
            var toggle = new CheckBox {
                IsChecked = Prefs.Visible(id), Style = (Style)FindResource("Switch"),
                Margin = new Thickness(0, 0, 13, 0), ToolTip = "Показывать на панели"
            };
            AutomationProperties.SetName(toggle, "Показывать на панели · " + title);
            toggle.Click += (_, _) => Prefs.SetVisible(id, toggle.IsChecked == true);
            Button Arrow(int offset)
            {
                int next = Array.IndexOf(order, id) + offset;
                string label = (offset < 0 ? "Выше" : "Ниже") + " · " + title;
                var arrow = IconButton(offset < 0 ? 0xE70E : 0xE70D, label, () =>
                {
                    Prefs.Move(id, offset);
                    Populate(true);
                    var movedRow = (DockPanel)section.Children[next * 2];
                    var buttons = (StackPanel)movedRow.Children[0];
                    int desired = offset < 0 ? 1 : 2;
                    var focus = buttons.Children[desired];
                    if (!focus.IsEnabled) focus = buttons.Children[3 - desired];
                    focus.Focus();
                    movedRow.BringIntoView();
                });
                arrow.IsEnabled = !Searching && next >= 0 && next < order.Length;
                return arrow;
            }
            Row(title, Symbol(id), toggle, Arrow(-1), Arrow(1));
        }
    }

    private void ResetAll(object sender, RoutedEventArgs e)
    {
        EndRecording();
        if (MessageBox.Show(this, "Восстановить исходные сочетания клавиш, действия мыши, видимость и порядок кнопок?",
                "Сбросить настройки управления?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;
        Prefs.Reset();
        Populate();
    }

    private void Finish(object sender, RoutedEventArgs e) => Close();

    internal static void SelfTest()
    {
        var window = new Preferences();
        try
        {
            for (int i = 0; i < Titles.Length; i++)
            {
                window.Navigation.SelectedIndex = i;
                if (window.Rows.Children.Count == 0 || window.Heading.Text != Titles[i])
                    throw new Exception("Missing preferences page " + i);
                TestSuite.Preview((FrameworkElement)window.Content, "Preferences-" + i, 920, 640);
            }
            window.Query.Text = "Копировать";
            if (window.Rows.Children.Count < 4) throw new Exception("Settings search");
            window.Query.Clear();
            if (window.Navigation.SelectedIndex != 4) throw new Exception("Settings navigation");
        }
        finally { window.Close(); }
    }
}
