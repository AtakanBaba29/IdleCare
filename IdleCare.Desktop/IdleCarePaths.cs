namespace IdleCare.Desktop;

public static class IdleCarePaths
{
    public static string UserStateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare");

    public static string SharedStateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IdleCare");

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "temizle geçmişi");

    public static IReadOnlyList<string> StateDirectories => [SharedStateDirectory, UserStateDirectory];

    public static IEnumerable<string> FindStateFiles(string name) => StateDirectories
        .Select(directory => Path.Combine(directory, name))
        .Where(File.Exists)
        .OrderByDescending(path => File.GetLastWriteTimeUtc(path));

    public static string GetWritableStateDirectory()
    {
        Directory.CreateDirectory(UserStateDirectory);
        return UserStateDirectory;
    }

    public static void WriteSignal(string name)
    {
        foreach (var directory in StateDirectories)
        {
            try
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, name), DateTimeOffset.Now.ToString("O"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static void ClearSignal(string name)
    {
        foreach (var directory in StateDirectories)
        {
            try { File.Delete(Path.Combine(directory, name)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
