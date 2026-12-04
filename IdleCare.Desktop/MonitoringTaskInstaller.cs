using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace IdleCare.Desktop;

internal static class MonitoringTaskInstaller
{
    private const string TaskName = "IdleCare";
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

        var create = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var argument in new[] { "/Create", "/SC", "ONLOGON", "/TN", TaskName, "/TR", $"\"{InstalledExecutable}\" --background", "/RL", "HIGHEST", "/IT", "/F" })
            create.ArgumentList.Add(argument);
        if (!await RunCommandAsync(create)) return false;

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
