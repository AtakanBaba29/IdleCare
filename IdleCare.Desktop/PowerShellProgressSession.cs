using System.Diagnostics;
using System.Text;

namespace IdleCare.Desktop;

/// <summary>Shows application-update progress in a visible PowerShell console.</summary>
internal sealed class PowerShellProgressSession
{
    private const string CompletionMarker = "__IDLECARE_UPDATE_COMPLETE__";
    private static readonly Encoding LogEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly object _sync = new();
    private readonly string _logPath;
    private readonly Process _process;
    private bool _completed;

    private PowerShellProgressSession(string logPath, Process process)
    {
        _logPath = logPath;
        _process = process;
    }

    public static PowerShellProgressSession Start()
    {
        var logPath = Path.Combine(Path.GetTempPath(), $"IdleCare-Update-{Guid.NewGuid():N}.log");
        File.WriteAllText(logPath, "", LogEncoding);

        var script = $"$ProgressFile = '{EscapePowerShellLiteral(logPath)}'; " +
            "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new(); " +
            "Write-Host 'IdleCare - uygulama güncelleme ilerlemesi' -ForegroundColor Cyan; " +
            "$stream = [System.IO.File]::Open($ProgressFile, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite); " +
            "$reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8); " +
            "try { while ($true) { $line = $reader.ReadLine(); if ($null -eq $line) { Start-Sleep -Milliseconds 250; continue }; " +
            $"if ($line -eq '{CompletionMarker}') {{ break }}; Write-Host $line }} }} finally {{ $reader.Dispose() }}; " +
            "Read-Host 'İşlem tamamlandı. Enter tuşuna basarak bu pencereyi kapatın'";

        var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WindowStyle = ProcessWindowStyle.Normal
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encodedScript);

        try
        {
            var process = Process.Start(startInfo) ?? throw new InvalidOperationException("PowerShell başlatılamadı.");
            var session = new PowerShellProgressSession(logPath, process);
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => session.DeleteLog();
            if (process.HasExited) session.DeleteLog();
            return session;
        }
        catch
        {
            TryDeleteLog(logPath);
            throw;
        }
    }

    public void Report(string message)
    {
        lock (_sync)
        {
            if (_completed || _process.HasExited) return;
            TryAppendLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        }
    }

    public void Complete(string message)
    {
        lock (_sync)
        {
            if (_completed) return;
            if (!_process.HasExited)
            {
                TryAppendLine($"[{DateTime.Now:HH:mm:ss}] {message}");
                TryAppendLine(CompletionMarker);
            }
            _completed = true;
        }
    }

    private void TryAppendLine(string line)
    {
        try { File.AppendAllText(_logPath, line + Environment.NewLine, LogEncoding); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void DeleteLog()
    {
        lock (_sync) TryDeleteLog(_logPath);
    }

    private static void TryDeleteLog(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string EscapePowerShellLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
