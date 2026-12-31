using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    private static Task<BackupReport> RunBackupNowAsync(BackupOptions options, Action<BackupProgress> progress,
        CancellationToken token = default) => Task.Run(() => MaintenanceService.ExecuteFileOperation(
            () => BackupCoordinator.Run(options, token, progress)), token);

    private async Task RestoreBackupFileAsync(FileBackupStore.RestoreSession session, BackupOptions options, BackupSnapshot snapshot, BackupEntry entry,
        string destination, bool overwrite, CancellationToken token)
    {
        try
        {
            await Task.Run(() => MaintenanceService.ExecuteFileOperation(() =>
            {
                session.Restore(entry, destination, overwrite, token);
                return true;
            }), token);
            return;
        }
        catch (UnauthorizedAccessException)
        {
            if (IsAdministrator() || !SharedDesktopRestore.Allowed(BackupWindows.ResolveSource("PublicDesktop"),
                entry.OriginalPath, destination, overwrite))
                throw new UnauthorizedAccessException(BackupCoordinator.AccessNote);
        }

        // Do not send a writable path to an elevated process. It reconstructs the location
        // from a verified receipt and checks the OS shared desktop boundary independently.
        if (!options.Target.Equals(_settings.Backup.Target, StringComparison.Ordinal))
            throw new InvalidOperationException("Önce yedekleme ayarlarını kaydedin.");
        if (!await CanShowDialogAsync(token)) throw new OperationCanceledException();
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var arg in new[] { SharedDesktopRestore.Command, WindowsContext.CurrentUserSid(), snapshot.Id,
            SharedDesktopRestore.Key(options, entry), Path.GetFileName(destination), overwrite ? "replace" : "new" })
            start.ArgumentList.Add(arg);
        try
        {
            token.ThrowIfCancellationRequested();
            using var worker = await Task.Run(() => Process.Start(start), token) ?? throw new InvalidOperationException();
            // Let an already approved file finish atomically before accepting another request.
            await worker.WaitForExitAsync();
            if (worker.ExitCode == 2) throw new OperationCanceledException();
            if (worker.ExitCode == WindowsContext.AccountMismatch) throw new IOException(WindowsContext.AccountWarning);
            if (worker.ExitCode == 5) throw new UnauthorizedAccessException(BackupCoordinator.AccessNote);
            if (worker.ExitCode != 0) throw new IOException("Dosya geri yüklenemedi. Hedefi ve yedek ayarlarını kontrol edin.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new OperationCanceledException(); }
    }
}

internal static class SharedDesktopRestore
{
    internal const string Command = "--restore-shared-desktop";
    internal static string Key(BackupOptions options, BackupEntry entry) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(options.Target + "\0" + entry.OriginalPath + "\0" + entry.Sha256)));

    internal static bool Allowed(string root, string original, string destination, bool overwrite)
    {
        if (root.StartsWith(@"\\") || !Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(original) ||
            !Path.IsPathFullyQualified(destination) || Path.GetPathRoot(root) == root ||
            !original.Equals(Path.GetFullPath(original), StringComparison.Ordinal) ||
            !original.StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase) ||
            !destination.Equals(Path.GetFullPath(destination), StringComparison.Ordinal) ||
            !string.Equals(Path.GetDirectoryName(original), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase) ||
            destination.AsSpan(2).Contains(':') || original.AsSpan(2).Contains(':')) return false;
        if (original.Equals(destination, StringComparison.OrdinalIgnoreCase)) return true;
        if (overwrite) return false;
        var name = Path.GetFileNameWithoutExtension(original);
        var extension = Path.GetExtension(original);
        var candidate = Path.GetFileName(destination);
        if (!candidate.StartsWith(name + " (", StringComparison.Ordinal) || !candidate.EndsWith(")" + extension, StringComparison.Ordinal)) return false;
        var digits = candidate.Length - name.Length - extension.Length - 3;
        return digits is > 0 and <= 5 && int.TryParse(candidate.AsSpan(name.Length + 2, digits), out var n)
            && n is >= 2 and <= 10000 && candidate == $"{name} ({n}){extension}";
    }

    internal static void Restore(BackupOptions options, BackupSnapshot snapshot, BackupEntry entry,
        string destination, bool overwrite, CancellationToken token) => MaintenanceService.ExecuteFileOperation(() =>
    {
        FileBackupStore.Restore(options, snapshot, entry, destination, overwrite, token);
        return true;
    });

    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is not [Command, var sid, var id, var key, var name, "new" or "replace"] ||
            !WindowsContext.SameAccount(sid)) return WindowsContext.AccountMismatch;
        if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return 1;
        try
        {
            var store = new SettingsStore();
            var settings = await store.LoadAsync();
            if (store.LastLoadWarning != null) return 1;
            var options = settings.Backup;
            var snapshot = await Task.Run(() => FileBackupStore.List(options).Single(s => s.Id == id));
            var entry = snapshot.Files.Single(f => Key(options, f) == key);
            var destination = Path.Combine(Path.GetDirectoryName(entry.OriginalPath)!, name);
            var overwrite = args[5] == "replace";
            if (!Allowed(BackupWindows.ResolveSource("PublicDesktop"), entry.OriginalPath, destination, overwrite)) return 1;
            var question = overwrite ? "Ortak Masaüstü’ndeki dosyanın üzerine yazılsın mı?" :
                "Bu dosya Ortak Masaüstü’ne geri yüklensin mi?";
            if (MessageBox.Show(UiTranslations.Translate(question, settings.Language) + Environment.NewLine + destination,
                "IdleCare", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return 2;
            await Task.Run(() => Restore(options, snapshot, entry, destination, overwrite, CancellationToken.None));
            return 0;
        }
        catch (UnauthorizedAccessException) { return 5; }
        catch (Exception) { return 1; }
    }
}
