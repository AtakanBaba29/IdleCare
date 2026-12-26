using Microsoft.Win32;
using System.Security;

namespace IdleCare.Desktop;

internal sealed class GamingSettingsException(Exception inner)
    : IOException("Windows oyun ayarları uygulanamadı. Windows izinlerini ve oyun ayarlarını kontrol edin.", inner);

// Only an explicit settings save can change these current-user preferences.
// Keep the original DWORD (or its absence) separate from portable app settings.
internal sealed class GamingSettings(Func<string, string, int?> read, Action<string, string, int?> write)
{
    private const string Dvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string Backup = @"Software\IdleCare\GamingBackup";
    private const int Missing = -1;
    private static readonly (string Path, string Name)[] Background = [(Dvr, "HistoricalCaptureEnabled")];
    private static readonly (string Path, string Name)[] GameBar =
    [
        (Dvr, "AppCaptureEnabled"),
        (@"System\GameConfigStore", "GameDVR_Enabled"),
        (@"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled")
    ];

    internal static GamingSettings CurrentUser { get; } = new(ReadDword, WriteDword);

    private static int? ReadDword(string path, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        if (key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } value) return null;
        return value is int number ? number : throw new InvalidDataException("Unexpected gaming setting type.");
    }

    private static void WriteDword(string path, string name, int? value)
    {
        if (value is int number)
        {
            using var key = Registry.CurrentUser.CreateSubKey(path, true) ?? throw new IOException();
            key.SetValue(name, number, RegistryValueKind.DWord);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, true);
            key?.DeleteValue(name, false);
        }
        if (ReadDword(path, name) != value) throw new IOException("Gaming preference was not saved.");
    }

    internal void Save(MaintenanceSettings previous, MaintenanceSettings requested, Action persist)
    {
        var undo = new Stack<(string Path, string Name, int? Value)>();
        void Change(string path, string name, int? before, int? after)
        {
            if (before == after) return;
            undo.Push((path, name, before));
            write(path, name, after);
        }

        void Apply((string Path, string Name)[] values, bool wasEnabled, bool enabled)
        {
            if (wasEnabled == enabled) return;
            foreach (var (path, name) in values)
            {
                var original = read(Backup, name);
                if (original is not (null or 0 or 1 or Missing)) throw new InvalidDataException();
                if (!enabled && original == null) continue;
                var current = read(path, name);
                if (enabled)
                {
                    if (current is not (null or 0 or 1)) throw new InvalidDataException();
                    if (current == 0) continue;
                    Change(Backup, name, original, current ?? Missing);
                    Change(path, name, current, 0);
                }
                else
                {
                    // Do not overwrite a later manual change in Windows.
                    if (current == 0) Change(path, name, current, original == Missing ? null : original);
                    Change(Backup, name, original, null);
                }
            }
        }

        bool savingProfile = false;
        try
        {
            Apply(Background, previous.ArkaPlanOyunKaydiniKapat, requested.ArkaPlanOyunKaydiniKapat);
            Apply(GameBar, previous.XboxGameBarKapat, requested.XboxGameBarKapat);
            savingProfile = true;
            persist();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or SecurityException
            or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            foreach (var (path, name, value) in undo)
            {
                try { if (read(path, name) != value) write(path, name, value); }
                catch (Exception rollback) when (rollback is IOException or InvalidDataException or SecurityException
                    or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { /* Try the other values. */ }
            }
            if (savingProfile) throw;
            throw new GamingSettingsException(error);
        }
    }
}
