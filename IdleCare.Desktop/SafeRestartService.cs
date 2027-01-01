using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace IdleCare.Desktop;

internal static class SafeRestartService
{
    private static readonly TimeSpan CancelWindow = TimeSpan.FromMinutes(5);
    internal const string CancelledMessage = "Yeniden başlatma iptal edildi.";

    internal static bool LostIdle(bool immediate, int idleMinutes, TimeSpan idle) =>
        !immediate && idle < TimeSpan.FromMinutes(Math.Clamp(idleMinutes, 1, 240));

    public static async Task<bool> HandleIfRequiredAsync(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token)
    {
        if (!result.RebootRequired) return false;
        if (!settings.GuvenliYenidenBaslat)
        {
            result.Details.Add("Windows güncellemesi yeniden başlatma istiyor. Güvenli otomatik yeniden başlatma ayarı kapalı; bilgisayarı kendin yeniden başlat.");
            result.SummaryLines.Add("WinUpdate|W|Windows yeniden başlatma istiyor; otomatik yeniden başlatma ayarı kapalı.");
            return false;
        }

        var stateDirectory = IdleCarePaths.GetWritableStateDirectory();
        var cancelPath = Path.Combine(stateDirectory, "restart.cancel");
        var ownsState = false;
        var immediate = settings.YenidenBaslatmaHemen;
        var idleMinutes = settings.BostaDakika;

        bool ShouldCancel(bool countdownStarted) =>
            token.IsCancellationRequested || File.Exists(cancelPath) ||
            (countdownStarted && !immediate && LostIdle(immediate, idleMinutes, SystemStatus.GetIdleTime()));

        bool CancelRestart()
        {
            result.RestartCancelled = true;
            result.Details.Add(CancelledMessage);
            return false;
        }

        try
        {
            token.ThrowIfCancellationRequested();
            ownsState = MaintenanceService.ExecuteWithMaintenanceLock(() =>
            {
                IdleCarePaths.ClearSignal("restart.cancel");
                WriteRestartState(stateDirectory, immediate ? "RestartCountdown" : "RestartWaiting",
                    immediate ? DateTimeOffset.Now.Add(CancelWindow) : null);
                return true;
            });
            if (!immediate)
            {
                while (LostIdle(immediate, idleMinutes, SystemStatus.GetIdleTime()))
                {
                    if (ShouldCancel(false)) return CancelRestart();
                    await Task.Delay(TimeSpan.FromSeconds(3), token);
                }
            }

            var countdown = Stopwatch.StartNew();
            if (!immediate) WriteRestartState(stateDirectory, "RestartCountdown", DateTimeOffset.Now.Add(CancelWindow));
            result.Details.Add("Windows güncellemesi sonrası yeniden başlatma planlandı. İzleme sekmesinden beş dakika içinde iptal edebilirsin.");
            while (true)
            {
                if (ShouldCancel(true)) return CancelRestart();
                var remaining = CancelWindow - countdown.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                await Task.Delay(remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), token);
            }
            var start = new ProcessStartInfo("shutdown.exe") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var argument in new[] { "/r", "/t", "0", "/c", "IdleCare Windows güncellemesi için güvenli yeniden başlatma" }) start.ArgumentList.Add(argument);
            if (ShouldCancel(true)) return CancelRestart();
            using var process = Process.Start(start);
            var commandFinished = process is not null && process.WaitForExit(5000);
            if (!commandFinished || process!.ExitCode != 0)
            {
                if (!commandFinished && process is { HasExited: false })
                {
                    try { process.Kill(true); process.WaitForExit(3000); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
                result.Details.Add("Windows yeniden başlatma sayacı başlatılamadı. Yeniden başlatmayı kendin yap.");
                result.SummaryLines.Add("WinUpdate|W|Güvenli yeniden başlatma başlatılamadı.");
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return CancelRestart();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            result.Details.Add("Güvenli yeniden başlatma durumu kaydedilemedi veya sayaç başlatılamadı: " + exception.Message);
            result.SummaryLines.Add("WinUpdate|W|Güvenli yeniden başlatma başlatılamadı.");
            return false;
        }
        finally
        {
            if (ownsState) ClearRestartState(stateDirectory);
        }
    }

    private static void WriteRestartState(string directory, string phase, DateTimeOffset? until)
    {
        var payload = new
        {
            Phase = phase,
            Until = until?.ToString("O", CultureInfo.InvariantCulture),
            Pid = Environment.ProcessId,
            Updated = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)
        };
        var path = Path.Combine(directory, "restart.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(payload));
            File.Move(temporary, path, overwrite: true);
            TrayBridge.NotifyIndicator();
        }
        finally { File.Delete(temporary); }
    }

    private static void ClearRestartState(string directory)
    {
        IdleCarePaths.ClearSignal("restart.cancel");
        try { File.Delete(Path.Combine(directory, "restart.json")); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        TrayBridge.NotifyIndicator();
    }

}
