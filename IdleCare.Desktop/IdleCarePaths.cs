namespace IdleCare.Desktop;

public static class IdleCarePaths
{
    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string DownloadsDirectory
    {
        get
        {
            var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            var hr = SHGetKnownFolderPath(in downloads, 0, IntPtr.Zero, out var path);
            try { return hr == 0 ? System.Runtime.InteropServices.Marshal.PtrToStringUni(path) ?? "" : ""; }
            finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(path); }
        }
    }

    public static string UserStateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare");

    public static string SharedStateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IdleCare");

    public static string LogDirectory => Path.Combine(
        UserStateDirectory, "temizle geçmişi");

    public static string LegacyDesktopDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "temizle geçmişi");

    // The UI and its elevated worker run as the same account. Other accounts
    // have independent maintenance, cancellation and restart state.
    public static IReadOnlyList<string> StateDirectories => [UserStateDirectory];

    public static IEnumerable<string> FindStateFiles(string name)
    {
        var path = Path.Combine(UserStateDirectory, name);
        if (File.Exists(path)) yield return path;
    }

    public static string GetWritableStateDirectory()
    {
        Directory.CreateDirectory(UserStateDirectory);
        return UserStateDirectory;
    }

    public static void MigrateLegacyDesktopData()
    {
        using var mutex = new Mutex(false, @"Local\IdleCare.LegacyDataMigration");
        var ownsMutex = false;
        try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) throw new IOException("IdleCare masaüstü verileri taşınırken zaman aşımı oluştu.");

        try
        {
            Directory.CreateDirectory(UserStateDirectory);
            var destination = LogDirectory;
            if (Directory.Exists(LegacyDesktopDirectory))
            {
                Directory.CreateDirectory(destination);
                foreach (var file in Directory.EnumerateFiles(LegacyDesktopDirectory))
                {
                    var fileName = Path.GetFileName(file);
                    var target = Path.Combine(destination, fileName);
                    if (File.Exists(target) && fileName.Equals("idlecare.log", StringComparison.OrdinalIgnoreCase))
                    {
                        File.AppendAllText(target, Environment.NewLine + "--- Taşınan eski masaüstü günlüğü ---" + Environment.NewLine + File.ReadAllText(file));
                        File.Delete(file);
                    }
                    else
                    {
                        if (File.Exists(target)) target = UniquePath(target);
                        File.Move(file, target);
                    }
                }
                foreach (var directory in Directory.EnumerateDirectories(LegacyDesktopDirectory))
                {
                    var target = Path.Combine(destination, Path.GetFileName(directory));
                    if (Directory.Exists(target)) target = UniquePath(target);
                    Directory.Move(directory, target);
                }
                if (!Directory.EnumerateFileSystemEntries(LegacyDesktopDirectory).Any())
                    Directory.Delete(LegacyDesktopDirectory);
            }

            var currentSettings = Path.Combine(UserStateDirectory, "settings.json");
            if (!File.Exists(currentSettings) && Directory.Exists(destination))
            {
                var legacySettings = Directory.EnumerateFiles(destination, "ayarlar*.json", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (legacySettings is not null) File.Move(legacySettings, currentSettings);
            }

            var currentMarker = currentSettings + ".needs-review";
            if (!File.Exists(currentMarker) && Directory.Exists(destination))
            {
                var legacyMarker = Directory.EnumerateFiles(destination, "ayarlar*.json.needs-review", SearchOption.TopDirectoryOnly).FirstOrDefault();
                if (legacyMarker is not null) File.Move(legacyMarker, currentMarker);
            }
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static string UniquePath(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        var candidate = path;
        var index = 1;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = Path.Combine(directory, $"{name}.migrated-{index++}{extension}");
        return candidate;
    }

    public static void WriteSignal(string name)
    {
        File.WriteAllText(Path.Combine(GetWritableStateDirectory(), name), DateTimeOffset.Now.ToString("O"));
    }

    public static void ClearSignal(string name)
    {
        try { File.Delete(Path.Combine(UserStateDirectory, name)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
