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

    // The tray and the settings editor can both change this file. A command
    // issued against an old deadline must not clear or shorten a newer pause.
    internal bool TryChange(DateTimeOffset? displayedUntil, DateTimeOffset? newUntil, DateTimeOffset now)
    {
        if (newUntil <= now || (newUntil is null && displayedUntil is null)) return false;
        var changed = false;
        SettingsStore.WithSaveLock(() =>
        {
            if (ActiveUntil(now) != displayedUntil) return;
            if (newUntil is { } until) DeferUntil(until);
            else Resume();
            changed = true;
        });
        return changed;
    }

    internal void DeferAtLeastUntil(DateTimeOffset minimum, DateTimeOffset now)
    {
        SettingsStore.WithSaveLock(() =>
        {
            if (ActiveUntil(now) is not { } existing || existing < minimum) DeferUntil(minimum);
        });
    }

    internal void DeferUntil(DateTimeOffset until)
    {
        Directory.CreateDirectory(directory);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, until.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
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
