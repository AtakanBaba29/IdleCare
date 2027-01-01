using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace IdleCare.Desktop;

internal static class MonitoringTaskInstaller
{
    private const string TaskName = "IdleCare";
    private const int InteractiveToken = 3;
    private const int CreateOrUpdate = 6;
    private const int UpdateExisting = 4;
    private const int LogonTrigger = 9;
    private const int ExecAction = 0;
    private const int HighestAvailable = 1;
    private static readonly string InstallDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "IdleCare");
    private static readonly string InstalledExecutable = Path.Combine(InstallDirectory, "IdleCare.exe");

    public static async Task<bool> InstallAsync(string currentExecutable)
    {
        if (!IsAdministrator() || !File.Exists(currentExecutable)) return false;
        Directory.CreateDirectory(InstallDirectory);
        SecureInstallDirectory();

        if (!string.Equals(Path.GetFullPath(currentExecutable), Path.GetFullPath(InstalledExecutable), StringComparison.OrdinalIgnoreCase))
        {
            var temporary = InstalledExecutable + ".new";
            try
            {
                if (File.Exists(temporary)) File.Delete(temporary);
                File.Copy(currentExecutable, temporary, overwrite: false);
                File.Move(temporary, InstalledExecutable, overwrite: true);
                File.SetLastWriteTimeUtc(InstalledExecutable, File.GetLastWriteTimeUtc(currentExecutable));
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
            }
        }

        var sid = WindowsContext.CurrentUserSid();
        dynamic service = Connect();
        dynamic folder = service.GetFolder(@"\");
        var definition = BuildDefinition((object)service, sid);
        folder.RegisterTaskDefinition(TaskName, definition, CreateOrUpdate, sid, null, InteractiveToken, null);

        var run = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        run.ArgumentList.Add("/Run");
        run.ArgumentList.Add("/TN");
        run.ArgumentList.Add(TaskName);
        return await RunCommandAsync(run);
    }

    private static object Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!;
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service;
    }

    // Only build the definition here, so tests can inspect it without registering a task.
    internal static object BuildDefinition(object scheduler, string sid)
    {
        dynamic definition = ((dynamic)scheduler).NewTask(0);
        definition.Principal.UserId = sid;
        definition.Principal.LogonType = InteractiveToken;
        definition.Principal.RunLevel = HighestAvailable;
        definition.Triggers.Create(LogonTrigger).UserId = sid;
        dynamic action = definition.Actions.Create(ExecAction);
        action.Path = InstalledExecutable;
        action.Arguments = "--background";
        SetMonitorPolicy((object)definition);
        return definition;
    }

    internal static void SetMonitorPolicy(object taskDefinition)
    {
        // The monitor must stay available to apply the user's battery threshold.
        // The scheduler's default 72-hour cap applies to logon-triggered runs.
        dynamic settings = ((dynamic)taskDefinition).Settings;
        settings.DisallowStartIfOnBatteries = false;
        settings.StopIfGoingOnBatteries = false;
        settings.ExecutionTimeLimit = "PT0S";
    }

    // An upgrade must also fix an existing stopped or disabled monitor without
    // starting it or replacing its owner's other scheduling preferences.
    internal static bool RefreshStoppedPolicy(bool? startAtLogon = null)
    {
        if (!IsAdministrator()) return false;
        dynamic service = Connect();
        dynamic folder = service.GetFolder(@"\");
        dynamic registered = folder.GetTask(TaskName);
        int state = registered.State;
        if (state is not (1 or 3)) return false;
        dynamic definition = registered.Definition;
        if (!ApplyUpgradePolicy((object)definition, startAtLogon)) return false;
        folder.RegisterTaskDefinition(TaskName, definition, UpdateExisting,
            definition.Principal.UserId, null, InteractiveToken, null);
        return true;
    }

    internal static bool ApplyUpgradePolicy(object taskDefinition, bool? startAtLogon)
    {
        dynamic definition = taskDefinition;
        if (definition.Actions.Count != 1 || definition.Principal.LogonType != InteractiveToken) return false;
        dynamic action = definition.Actions.Item(1);
        if (action.Type != ExecAction ||
            !string.Equals(((string)action.Path).Trim('"'), InstalledExecutable, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(((string?)action.Arguments)?.Trim(), "--background", StringComparison.OrdinalIgnoreCase)) return false;
        if (startAtLogon is { } enabled)
        {
            // Only change IdleCare's own single logon trigger. Keep a disabled
            // task disabled and preserve the ability to start it on demand.
            if (definition.Triggers.Count != 1 || definition.Triggers.Item(1).Type != LogonTrigger) return false;
            definition.Triggers.Item(1).Enabled = enabled;
        }
        SetMonitorPolicy((object)definition);
        return true;
    }

    private static void SecureInstallDirectory()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        AddDirectoryRule(security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        AddDirectoryRule(security, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
        AddDirectoryRule(security, new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize);
        new DirectoryInfo(InstallDirectory).SetAccessControl(security);
    }

    private static void AddDirectoryRule(DirectorySecurity security, SecurityIdentifier identity, FileSystemRights rights)
    {
        security.SetAccessRule(new FileSystemAccessRule(identity, rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
    }

    private static async Task<bool> RunCommandAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start);
        if (process is null) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (NotSupportedException) { }
            return false;
        }
        return process.ExitCode == 0;
    }

    private static bool IsAdministrator() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}
