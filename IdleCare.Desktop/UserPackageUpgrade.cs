using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace IdleCare.Desktop;

internal static class UserPackageUpgrade
{
    internal const int WrongContext = unchecked((int)0x8A15007D);

    // Only the WinGet rejection specific to a user installation permits a second attempt.
    // The task runs with the same interactive user's limited token and has no triggers.
    internal static bool CanRetry(int code, WingetUpgradeEntry update)
    {
        if (code != WrongContext || !update.Source.Equals("winget", StringComparison.OrdinalIgnoreCase)
            || !Regex.IsMatch(update.Id, @"\A[A-Za-z0-9][A-Za-z0-9._+-]{1,180}\z")
            || !Regex.IsMatch(update.Available, @"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,95}\z")) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{update.Id}_Microsoft.Winget.Source_8wekyb3d8bbwe");
            return key is not null && update.Id.Equals(key.GetValue("WinGetPackageIdentifier") as string, StringComparison.OrdinalIgnoreCase)
                && update.Current.Equals(key.GetValue("DisplayVersion") as string, StringComparison.OrdinalIgnoreCase)
                && key.GetValue("WinGetInstallerType") as string == "portable";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    internal static SystemMaintenanceSteps.ProcessOutput Retry(WingetUpgradeEntry update, TimeSpan remaining, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = WindowsContext.FindWinget() ?? throw new FileNotFoundException("WinGet bulunamadı.");
        var args = $"upgrade --exact --source winget --scope user --id {update.Id} --version {update.Available} " +
            "--disable-interactivity --silent --accept-source-agreements --accept-package-agreements";
        try
        {
            var code = RunLimited(path, args, remaining, token);
            return new(code, "", code == 0 ? "" : $"Kullanıcı oturumunda WinGet çıkış kodu: 0x{code:X8}");
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(WrongContext, "", ex.Message);
        }
    }

    internal static int RunLimited(string path, string arguments, TimeSpan remaining, CancellationToken token)
    {
        if (remaining <= TimeSpan.Zero) throw new TimeoutException();
        var clock = Stopwatch.StartNew();
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Schedule.Service");
        dynamic scheduler = Activator.CreateInstance(type)!;
        scheduler.Connect();
        dynamic folder = scheduler.GetFolder(@"\");
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("Windows SID");
        const int interactive = 3, createOnly = 2;
        dynamic task = scheduler.NewTask(0);
        task.Principal.UserId = sid;
        task.Principal.LogonType = interactive;
        task.Principal.RunLevel = 0;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = XmlConvert.ToString(TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds)));
        dynamic command = task.Actions.Create(0);
        command.Path = path;
        command.Arguments = arguments;
        string name = "IdleCare-UserUpdate-" + Guid.NewGuid().ToString("N");
        dynamic registered = folder.RegisterTaskDefinition(name, task, createOnly, sid, null, interactive);
        try
        {
            token.ThrowIfCancellationRequested();
            registered.Run(null);
            while (true)
            {
                if (token.IsCancellationRequested || clock.Elapsed >= remaining)
                {
                    try { registered.Stop(0); } catch (COMException) { }
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException();
                }
                // Wait for a completed launch, not the transient Ready/HasNotRun pair.
                int state = registered.State;
                int code = registered.LastTaskResult;
                if (state == 3 && code is not (0x41301 or 0x41303)) return code;
                token.WaitHandle.WaitOne(300);
            }
        }
        finally { folder.DeleteTask(name, 0); }
    }
}
