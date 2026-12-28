using System.ComponentModel;
using System.Diagnostics;
using static IdleCare.Desktop.SystemMaintenanceSteps;

namespace IdleCare.Desktop;

internal sealed record DefenderScan(bool Success, string Message, string Detail = "")
{
    private const string TimedOut = "Defender taraması zaman aşımına uğradı. Windows Güvenliği’nde tarama durumunu kontrol edin.";
    internal static DefenderScan Run(bool full, CancellationToken token) =>
        Run(full, FindDefenderTool(), (path, args, timeout) => RunCapture(path, args, timeout, token));

    internal static DefenderScan Run(bool full, string? tool, Func<string, IReadOnlyList<string>, TimeSpan, ProcessOutput> run)
    {
        var budget = full ? TimeSpan.FromHours(12) : TimeSpan.FromMinutes(45);
        var clock = Stopwatch.StartNew();
        var completed = full ? "Defender tam taraması tamamlandı." : "Defender hızlı taraması tamamlandı.";
        var detail = "";
        uint? code = null;
        if (tool != null)
        {
            try
            {
                var result = run(tool, ["-Scan", "-ScanType", full ? "2" : "1"], budget);
                detail = (result.Output + "\n" + result.Error).Trim();
                if (result.ExitCode == 0) return new(true, completed, detail);
                code = DefenderCode(result.ExitCode, detail);
                // A threat, denied access or a disabled service must not trigger a second scan.
                if (code != 0x80004005)
                    return new(false, DefenderFailure(result.ExitCode, detail, full), detail);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
            {
                // Defender platform updates can replace the versioned directory between lookup and launch.
                code = (uint)ex.NativeErrorCode;
            }
            catch (Win32Exception ex)
            {
                return new(false, DefenderLaunchFailure(ex.NativeErrorCode, full));
            }
            catch (TimeoutException)
            {
                return new(false, TimedOut);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return new(false, DefenderFailure(ex.HResult, "", full), ex.Message);
            }
        }

        var suffix = code is null ? "" : $" (0x{code:X8})";
        const string unknown = "Defender taraması doğrulanamadı. Windows Güvenliği’nde son taramayı kontrol edin.";
        var remaining = budget - clock.Elapsed;
        if (remaining <= TimeSpan.Zero) return new(false, TimedOut + suffix, detail);
        try
        {
            var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var script = Fallback.Replace("QuickScan", full ? "FullScan" : "QuickScan", StringComparison.Ordinal);
            var retry = run(shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script], remaining);
            detail += suffix + "\n" + retry.Error;
            return (retry.ExitCode, retry.Output.Trim()) switch
            {
                (0, "VERIFIED") => new(true, completed, detail.Trim()),
                (_, "OFF") => new(false, "Defender hizmeti kullanılamıyor. Windows Güvenliği’nde etkin antivirüsü kontrol edin." + suffix, detail),
                (_, "ACTIVE") => new(false, "Defender taraması zaten sürüyor. Windows Güvenliği’nde ilerlemeyi kontrol edin." + suffix, detail),
                _ => new(false, unknown + suffix, detail)
            };
        }
        catch (TimeoutException)
        {
            return new(false, TimedOut + suffix, detail);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new(false, unknown + suffix, detail + "\n" + ex.Message);
        }
    }

    // Start-MpScan can return before the service posts completion. Accept only a new,
    // matching scan interval. Never infer success from PowerShell's exit code alone.
    private const string Fallback = """
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        $before = Get-MpComputerStatus -ErrorAction Stop
        if (!$before.AMServiceEnabled -or !$before.AntivirusEnabled -or $before.AMRunningMode -like '*Passive*') {
            'OFF'; exit 1
        }
        foreach ($type in 'Quick','Full') {
            $s = $before.($type+'ScanStartTime')
            $e = $before.($type+'ScanEndTime')
            if ($s -and (!$e -or $s -gt $e) -and $s -gt (Get-Date).AddHours(-24)) { 'ACTIVE'; exit 1 }
        }
        $requested = (Get-Date).AddSeconds(-1)
        Start-MpScan -ScanType QuickScan -ErrorAction Stop | Out-Null
        $wait = [Diagnostics.Stopwatch]::StartNew()
        do {
            $state = Get-MpComputerStatus -ErrorAction Stop
            $start = $state.QuickScanStartTime
            $end = $state.QuickScanEndTime
            $newScan = $start -and $start -ge $requested -and $start -gt $before.QuickScanStartTime
            if ($newScan -and $end -and $end -ge $start -and $end -gt $before.QuickScanEndTime) {
                'VERIFIED'; exit 0
            }
            if (!$newScan -and $wait.Elapsed.TotalSeconds -ge 30) { exit 1 }
            Start-Sleep -Seconds 3
        } while ($true)
        """;
}
