namespace IdleCare.Desktop;

// The OS can redirect a known folder, and a cache path can itself be a junction.
// Never start recursive deletion at a volume root, a profile root or a linked ancestor.
internal static class CleanupScope
{
    private static readonly string TemporaryPath = Path.TrimEndingDirectorySeparator(Path.GetTempPath());

    private static IEnumerable<string> WithParents(string path)
    {
        for (DirectoryInfo? cursor = new DirectoryInfo(path); cursor != null; cursor = cursor.Parent)
            yield return Path.TrimEndingDirectorySeparator(cursor.FullName);
    }

    private static readonly HashSet<string> Protected = new[]
    {
        Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData,
        Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
        Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos,
        Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.System
    }.Select(folder => Environment.GetFolderPath(folder)).Where(path => !string.IsNullOrEmpty(path))
     .SelectMany(WithParents).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static bool InBackupStore(string path) =>
        path.Contains(FileBackupStore.FolderName, StringComparison.OrdinalIgnoreCase) &&
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Contains(FileBackupStore.FolderName, StringComparer.OrdinalIgnoreCase);

    // A user may redirect Downloads into a tree otherwise treated as a cache.
    // Only its own stage applies the download age and backup checks.
    internal static bool InDownloads(string path, string downloads)
    {
        if (string.IsNullOrEmpty(downloads)) return false;
        var root = Path.TrimEndingDirectorySeparator(downloads);
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
            (path.Length == root.Length || Path.EndsInDirectorySeparator(root) || path[root.Length] == '\\');
    }

    internal static bool CanScan(string path, bool downloadStage = false)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var target = new DirectoryInfo(path);
            if (!downloadStage && InDownloads(target.FullName, IdleCarePaths.DownloadsDirectory)) return false;
            if (target.Parent is null || InBackupStore(target.FullName) || Protected.Contains(Path.TrimEndingDirectorySeparator(target.FullName))) return false;
            for (var cursor = target; cursor?.Parent != null; cursor = cursor.Parent)
                if ((cursor.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.Security.SecurityException or NotSupportedException) { return false; }
    }

    internal static bool IsCandidate(FileInfo file, DateTime before, bool downloads = false)
    {
        if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
        if (downloads && file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return false;
        if (before == DateTime.MinValue) return true;
        // A copy can retain an older LastWriteTime even when it was downloaded today.
        return file.CreationTime < before && file.LastWriteTime < before;
    }

    // Generic cache discovery and recursive scans must both leave browser data
    // to the dedicated profile checks, including separate preview channels.
    private static bool IsBrowserDataPath(string path)
    {
        var folder = path + Path.DirectorySeparatorChar;
        return folder.Contains(@"\Google\Chrome\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Google\Chrome Beta\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Google\Chrome Dev\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Google\Chrome SxS\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Microsoft\Edge\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Microsoft\Edge Beta\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Microsoft\Edge Dev\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Microsoft\Edge SxS\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\BraveSoftware\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Opera Software\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Mozilla\Firefox\", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(@"\Mozilla.Firefox_", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool SkipAppFolder(string folder, MaintenanceSettings settings)
    {
        if (InBackupStore(folder) || IsBrowserDataPath(folder) || WindowsWebCache.IsDatabase(folder)) return true;
        var name = Path.GetFileName(folder).ToLowerInvariant();
        // Respect the retention period even for a cache or log inside a temporary folder.
        if (name == "temp" || Path.TrimEndingDirectorySeparator(folder).Equals(
            TemporaryPath, StringComparison.OrdinalIgnoreCase)) return true;
        if (!settings.DirectXShaderOnbellegiTemizle &&
            name is "gpucache" or "gpu cache" or "shadercache" or "grshadercache" or "dawncache" or "dxcache" or "glcache" or "nv_cache" or "d3dscache")
            return true;
        if (!settings.KucukResimOnbellegiTemizle && name == "thumbnails") return true;
        // The dedicated Store cleaner owns this entire package. Generic scans must not
        // remove nested Cache or Logs directories when its switch is off.
        return name == "microsoft.windowsstore_8wekyb3d8bbwe" || name == "idlecare";
    }
}
