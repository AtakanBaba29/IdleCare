using System.Globalization;

namespace IdleCare.Desktop;

internal sealed class AutomaticMaintenancePause(string directory)
{
    public const string WaitingMessage = "Otomatik bakım kullanıcı tarafından ertelendi.";
    private readonly string _path = Path.Combine(directory, "automatic-maintenance-pause.txt");
    internal string FilePath => _path;

    public DateTimeOffset? ActiveUntil(DateTimeOffset now)
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return DateTimeOffset.TryParseExact(reader.ReadLine(), "O", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var until) && until > now ? until : null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public void DeferOneHour(DateTimeOffset now)
    {
        Directory.CreateDirectory(directory);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, now.ToUniversalTime().AddHours(1).ToString("O", CultureInfo.InvariantCulture));
            File.Move(temp, _path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public void Resume()
    {
        try { File.Delete(_path); }
        catch (DirectoryNotFoundException) { }
    }
}
