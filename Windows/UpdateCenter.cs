using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace CaptureApp;

internal partial class UpdateCenter : Window
{
    private readonly UpdateMonitor monitor;
    private CancellationTokenSource download;
    private bool closed;
    private string saved, problem;
    internal bool SelectingFile { get; private set; }

    internal UpdateCenter(UpdateMonitor monitor)
    {
        this.monitor = monitor;
        InitializeComponent();
        Daily.IsChecked = Prefs.AutoUpdates;
        monitor.Changed += Refresh;
        Loaded += (_, _) => MaxHeight = Math.Max(240, SystemParameters.WorkArea.Height - 24);
        Closed += (_, _) =>
        {
            closed = true;
            monitor.Changed -= Refresh;
            download?.Cancel();
        };
        Refresh();
    }

    private void Refresh()
    {
        if (closed || download != null) return;
        Render(monitor.Latest, monitor.Checking, monitor.Error);
    }

    internal void Render(Release release, bool checking, string error)
    {
        VersionText.Text = $"Snapvik {UpdateFeed.Current}   ·   Windows {(Environment.Is64BitProcess ? "x64" : "x86")}";
        if (release != null && Prefs.LastVerified is > 0 and <= 253402300799)
            VersionText.Text += $"   ·   Проверено {DateTimeOffset.FromUnixTimeSeconds(Prefs.LastVerified).ToLocalTime():dd.MM, HH:mm}";
        bool ready = release?.Available == true && !checking;
        bool done = saved != null;
        DownloadButton.Visibility = ready || done ? Visibility.Visible : Visibility.Collapsed;
        DownloadButton.Content = done ? "Показать файл" : "Скачать";
        Progress.Visibility = Visibility.Collapsed;
        CheckButton.IsEnabled = !checking;
        CheckButton.Style = (Style)FindResource(ready || done ? (object)typeof(System.Windows.Controls.Button) : "Primary");
        CheckButton.Content = checking ? "Проверяем…" : "Проверить";
        SizeText.Text = ready && !done ? $"{release.Size / 1048576d:0.#} МБ" : "";
        Status.Text = done ? "Файл проверен и сохранён" :
            checking ? "Ищем обновления на GitHub" :
            problem != null ? "Не удалось сохранить файл" :
            error != null ? "Проверка не завершена" :
            ready ? $"Доступен Snapvik {release.Version}" :
            release != null ? "У вас последняя версия" : "Проверить обновления";
        Notes.Text = done
            ? "Завершите Snapvik через меню в трее. Сохраните копию старого EXE и замените его новым под тем же именем в той же папке. Настройки и автозапуск сохранятся."
            : checking ? "Запрашиваем версию и проверяем подпись." :
            problem ?? error ?? (release == null
                ? "Узнайте, что нового в Snapvik. Проверка не устанавливает обновления."
                : release.Version >= UpdateFeed.Current && !string.IsNullOrWhiteSpace(release.Notes)
                    ? release.Notes.Trim() : "Более новых выпусков на GitHub пока нет.");
    }

    private async void Check(object sender, RoutedEventArgs e)
    {
        problem = saved = null;
        await monitor.Check();
    }

    private void ChangeDaily(object sender, RoutedEventArgs e)
    {
        Prefs.AutoUpdates = Daily.IsChecked == true;
        monitor.Start();
    }

    private async void Download(object sender, RoutedEventArgs e)
    {
        if (download != null) { download.Cancel(); return; }
        if (saved != null) { Reveal(); return; }
        var release = monitor.Latest;
        if (release?.Available != true || monitor.Checking) return;
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Скачать Snapvik в новый файл", FileName = release.Name,
                Filter = "Приложение Windows|*.exe", DefaultExt = ".exe", AddExtension = true,
                OverwritePrompt = false, CheckPathExists = true
            };
            SelectingFile = true;
            try { if (dialog.ShowDialog(this) != true) return; }
            finally { SelectingFile = false; }
            if (File.Exists(dialog.FileName))
            {
                problem = "Такой файл уже есть. Выберите другое имя или другую папку.";
                return;
            }

            using var request = new CancellationTokenSource();
            download = request;
            problem = null;
            Status.Text = $"Скачиваем Snapvik {release.Version}";
            Notes.Text = "Перед сохранением проверим размер и контрольную сумму файла.";
            DownloadButton.Content = "Отменить";
            CheckButton.IsEnabled = false;
            Progress.Value = 0;
            Progress.Visibility = Visibility.Visible;
            var progress = new Progress<int>(value =>
            {
                if (closed || download != request) return;
                Progress.Value = value;
                if (value == 100) Status.Text = "Проверяем файл";
            });
            await UpdateFeed.Download(release, dialog.FileName, progress, request.Token);
            saved = dialog.FileName;
            if (!closed) Reveal();
        }
        catch (OperationCanceledException) when (download?.IsCancellationRequested == true) { }
        catch (Exception ex)
        {
            problem = ex switch
            {
                InvalidDataException => "Размер или контрольная сумма не совпали. Файл отклонён.",
                IOException or UnauthorizedAccessException => "Выберите новую папку на локальном диске NTFS и проверьте свободное место.",
                _ => "Проверьте подключение к GitHub и повторите попытку."
            };
        }
        finally
        {
            download = null;
            Refresh();
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr item, uint flags, IntPtr attributes);
    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr children, uint flags);

    private void Reveal()
    {
        // Select the file in Explorer without starting it or building a command line from its path.
        if (SHParseDisplayName(saved, IntPtr.Zero, out IntPtr item, 0, IntPtr.Zero) >= 0)
        {
            try { if (SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0) >= 0) return; }
            finally { Marshal.FreeCoTaskMem(item); }
        }
        MessageBox.Show(this, saved, "Путь к файлу Snapvik");
    }

    private void Link(string path)
    {
        try { Process.Start(new ProcessStartInfo(UpdateFeed.Repository + path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception) { MessageBox.Show(this, "Не удалось открыть GitHub в браузере.", Prefs.Brand); }
    }

    private void OpenRelease(object sender, RoutedEventArgs e) =>
        Link(monitor.Latest is Release release ? $"/releases/tag/v{release.Version}" : "/releases/latest");
    private void ReportBug(object sender, RoutedEventArgs e) =>
        Link($"/issues/new?template=bug.yml&version={UpdateFeed.Current}&platform={UpdateFeed.Platform}");
    private void SuggestIdea(object sender, RoutedEventArgs e) =>
        Link($"/issues/new?template=idea.yml&version={UpdateFeed.Current}&platform={UpdateFeed.Platform}");
    private void MoveWindow(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
    private void Dismiss(object sender, RoutedEventArgs e) => Close();
    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
    }
}
