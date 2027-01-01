using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace CaptureApp;

// Shared by the launcher and the update window. All state changes run on the WPF dispatcher.
internal sealed class UpdateMonitor : IDisposable
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(15) };
    private CancellationTokenSource pending;
    private bool automatic;
    internal event Action Changed;
    internal Release Latest { get; private set; }
    internal string Error { get; private set; }
    internal bool Checking => pending != null;

    internal UpdateMonitor()
    {
        Latest = UpdateFeed.Restore(Prefs.UpdateEnvelope);
        timer.Tick += (_, _) => CheckIfDue();
    }

    internal void Start()
    {
        if (!Prefs.AutoUpdates)
        {
            timer.Stop();
            if (automatic) pending?.Cancel();
            return;
        }
        timer.Start();
        CheckIfDue();
    }

    internal static bool IsDue(long now, long last) => last == 0 || now < last || now - last >= 86400;

    private void CheckIfDue()
    {
        if (Prefs.AutoUpdates && IsDue(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Prefs.LastCheck))
            _ = Check(true);
    }

    internal async Task Check(bool background = false)
    {
        if (Checking) return;
        using var request = new CancellationTokenSource();
        pending = request;
        automatic = background;
        Error = null;
        Prefs.LastCheck = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Changed?.Invoke();
        try
        {
            var (release, envelope) = await UpdateFeed.Check(request.Token);
            if (request.IsCancellationRequested) return;
            Latest = release;
            Prefs.CacheRelease(envelope);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Error = ex is HttpRequestException or OperationCanceledException or IOException
                ? "Не удалось связаться с GitHub. Проверьте подключение и повторите попытку."
                : "Не удалось подтвердить подлинность обновления. Загрузка недоступна.";
            Latest = null;
        }
        finally
        {
            pending = null;
            automatic = false;
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        timer.Stop();
        pending?.Cancel();
    }
}
