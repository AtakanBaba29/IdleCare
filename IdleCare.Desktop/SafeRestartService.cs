using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace IdleCare.Desktop;

internal static class SafeRestartService
{
    private static readonly TimeSpan CancelWindow = TimeSpan.FromMinutes(5);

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
        IdleCarePaths.ClearSignal("restart.cancel");

        try
        {
            if (!settings.YenidenBaslatmaHemen)
            {
                WriteRestartState(stateDirectory, "RestartWaiting", null);
                while (SystemStatus.GetIdleTime() < TimeSpan.FromMinutes(settings.BostaDakika))
                {
                    token.ThrowIfCancellationRequested();
                    if (ConsumeCancellation(cancelPath, stateDirectory)) return false;
                    await Task.Delay(TimeSpan.FromSeconds(3), token);
                }
            }

            var countdown = Stopwatch.StartNew();
            var until = DateTimeOffset.Now.Add(CancelWindow);
            WriteRestartState(stateDirectory, "RestartCountdown", until);
            result.Details.Add("Windows güncellemesi sonrası yeniden başlatma planlandı. İzleme sekmesinden beş dakika içinde iptal edebilirsin.");
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (ConsumeCancellation(cancelPath, stateDirectory))
                {
                    result.Details.Add("Güvenli yeniden başlatma iptal edildi.");
                    return false;
                }
                var remaining = CancelWindow - countdown.Elapsed;
                if (remaining <= TimeSpan.Zero) break;
                await Task.Delay(remaining < TimeSpan.FromSeconds(1) ? remaining : TimeSpan.FromSeconds(1), token);
            }
            var start = new ProcessStartInfo("shutdown.exe") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var argument in new[] { "/r", "/t", "0", "/c", "IdleCare Windows güncellemesi için güvenli yeniden başlatma" }) start.ArgumentList.Add(argument);
            token.ThrowIfCancellationRequested();
            if (ConsumeCancellation(cancelPath, stateDirectory)) return false;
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
                ClearRestartState(stateDirectory);
                result.Details.Add("Windows yeniden başlatma sayacı başlatılamadı. Yeniden başlatmayı kendin yap.");
                result.SummaryLines.Add("WinUpdate|W|Güvenli yeniden başlatma başlatılamadı.");
                return false;
            }

            ClearRestartState(stateDirectory);
            return true;
        }
        catch (OperationCanceledException)
        {

            ClearRestartState(stateDirectory);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {

            ClearRestartState(stateDirectory);
            result.Details.Add("Güvenli yeniden başlatma durumu kaydedilemedi veya sayaç başlatılamadı: " + exception.Message);
            result.SummaryLines.Add("WinUpdate|W|Güvenli yeniden başlatma başlatılamadı.");
            return false;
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
        File.WriteAllText(Path.Combine(directory, "restart.json"), JsonSerializer.Serialize(payload));
    }

    private static bool ConsumeCancellation(string signalPath, string directory)
    {
        var sharedSignal = Path.Combine(IdleCarePaths.SharedStateDirectory, "restart.cancel");
        var signaled = File.Exists(signalPath) || File.Exists(sharedSignal);
        if (!signaled) return false;
        try { File.Delete(signalPath); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        try { File.Delete(sharedSignal); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        ClearRestartState(directory);
        return true;
    }

    private static void ClearRestartState(string directory)
    {
        try { File.Delete(Path.Combine(directory, "restart.json")); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        try { File.Delete(Path.Combine(directory, "restart.cancel")); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

}
