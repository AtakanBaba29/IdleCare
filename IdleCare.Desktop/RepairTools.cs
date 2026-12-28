using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO.Pipes;
using System.Security.Principal;

namespace IdleCare.Desktop;

internal sealed record RepairLine(string Step, string Status, int? Code = null);

internal static class RepairTools
{
    private const string Prefix = "IdleCare-Tools-";
    private const string Running = "Çalışıyor…";
    private const string Restart = "Windows yeniden başlatılmalı.";

    internal static void UpdateRows(Dictionary<string, RepairLine> rows, RepairLine line)
    {
        // A disconnected worker reports a global error. Replace the unfinished row
        // instead of leaving it marked as running after the buttons are unlocked.
        if (line.Step.Length == 0 && rows.Values.LastOrDefault(row => row.Status == Running) is { } active)
            line = line with { Step = active.Step };
        rows[line.Step] = line;
    }

    internal static Task RunAsync(bool fullScan, Action<RepairLine> report) => RunAsync(fullScan, report, Process.Start);

    internal static async Task RunAsync(bool fullScan, Action<RepairLine> report, Func<ProcessStartInfo, Process?> launch)
    {
        var id = Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(Prefix + id, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--diagnostics-action", fullScan ? "full" : "repair", WindowsContext.CurrentUserSid(), id }
        };
        using var deadline = new CancellationTokenSource();
        var connected = pipe.WaitForConnectionAsync(deadline.Token);
        using var process = launch(start) ?? throw new InvalidOperationException();
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var exited = process.WaitForExitAsync();
        await Task.WhenAny(connected, exited);
        if (!connected.IsCompleted && exited.IsCompleted)
        {
            await deadline.CancelAsync();
            if (process.ExitCode == WindowsContext.AccountMismatch)
                throw new MaintenanceBlockedException(WindowsContext.AccountWarning);
            throw new InvalidOperationException();
        }
        await connected;
        if (!DiagnosticsService.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != process.Id)
            throw new InvalidOperationException();
        using var reader = new StreamReader(pipe);
        RepairLine? last = null;
        while (await reader.ReadLineAsync() is { } line)
        {
            last = JsonSerializer.Deserialize<RepairLine>(line) ?? throw new InvalidDataException();
            report(last);
        }
        await exited;
        if (process.ExitCode != 0 || last is null || last.Status == Running) throw new InvalidOperationException();
    }

    internal static int Worker(string[] args)
    {
        if (args is not ["--diagnostics-action", "full" or "repair", var sid, var id] ||
            !Guid.TryParseExact(id, "N", out _)) return 1;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!WindowsContext.SameAccount(sid)) return WindowsContext.AccountMismatch;
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 1;
            using var pipe = new NamedPipeClientStream(".", Prefix + id, PipeDirection.Out,
                PipeOptions.None, TokenImpersonationLevel.Identification);
            pipe.Connect(10000);
            using var writer = new StreamWriter(pipe) { AutoFlush = true };
            // The pipe only sends progress. Closing the UI must not abort Windows servicing.
            void Report(RepairLine line)
            {
                try { writer.WriteLine(JsonSerializer.Serialize(line)); }
                catch (IOException) { }
            }
            try
            {
                return MaintenanceService.ExecuteWithMaintenanceLock(() =>
                {
                    if (args[1] == "full")
                    {
                        Report(new("Defender Tam Tarama", Running));
                        var result = DefenderScan.Run(true, CancellationToken.None);
                        Report(new("Defender Tam Tarama", result.Message));
                    }
                    else RunRepair(Execute, SystemMaintenanceSteps.IsRebootPending, Report);
                    return 0;
                });
            }
            catch (MaintenanceBlockedException ex) { Report(new("", ex.Message)); return 0; }
            catch (TimeoutException) { Report(new("", "İşlem zaman aşımına uğradı. Sonuç doğrulanamadı.")); return 0; }
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or UnauthorizedAccessException or
            InvalidOperationException or TimeoutException) { return 1; }
    }

    private static int Execute(string file, string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        process.WaitForExit();
        return process.ExitCode;
    }

    internal static void RunRepair(Func<string, string[], int> run, Func<bool> pending, Action<RepairLine> report)
    {
        var drive = WindowsContext.SystemVolume(Environment.SystemDirectory)[..2];
        (string Step, string File, string[] Args)[] steps =
        [
            ("DISM · CheckHealth", "dism.exe", ["/Online", "/Cleanup-Image", "/CheckHealth", "/NoRestart"]),
            ("DISM · ScanHealth", "dism.exe", ["/Online", "/Cleanup-Image", "/ScanHealth", "/NoRestart"]),
            ("DISM · RestoreHealth", "dism.exe", ["/Online", "/Cleanup-Image", "/RestoreHealth", "/NoRestart"]),
            ("SFC", "sfc.exe", ["/scannow"]),
            ("CHKDSK " + drive, "chkdsk.exe", [drive, "/scan"]),
            ("DISM · StartComponentCleanup", "dism.exe", ["/Online", "/Cleanup-Image", "/StartComponentCleanup", "/NoRestart"]),
            ("DNS", "ipconfig.exe", ["/flushdns"])
        ];
        var failed = false;
        foreach (var (step, file, args) in steps)
        {
            if (pending()) { report(new("", Restart)); return; }
            if (failed && args.Contains("/StartComponentCleanup"))
            {
                report(new(step, "Önceki hata nedeniyle temizlik atlandı."));
                continue;
            }
            report(new(step, Running));
            int code;
            try { code = run(file, args); }
            catch (Win32Exception ex) { code = ex.NativeErrorCode; }
            if (code is 3010 or 1641) { report(new(step, Restart, code)); return; }
            if (code == 0) report(new(step, "Komut tamamlandı."));
            else
            {
                failed = true;
                report(new(step, "Komut hata döndürdü.", code));
                // A failed repair is not a suitable starting point for component cleanup.
                if (args.Contains("/RestoreHealth")) { report(new("", "Onarım başarısız. Kalan işlemler durduruldu.")); return; }
            }
        }
        if (pending()) report(new("", Restart));
    }

    internal static string? LastMemoryTest()
    {
        try
        {
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-MemoryDiagnostics-Results']]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            if (record == null) return null;
            return $"{record.TimeCreated:g} · ID {record.Id} · {record.FormatDescription()?.Trim()}";
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or System.Security.SecurityException
            or InvalidOperationException or Win32Exception) { return null; }
    }
}
