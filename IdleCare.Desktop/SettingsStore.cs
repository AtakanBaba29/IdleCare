using System.Globalization;
using System.Text.Json;

namespace IdleCare.Desktop;

public sealed class SettingsStore
{
    private const string SaveMutexName = @"Local\IdleCare.SettingsStore";
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _directoryPath = IdleCarePaths.UserStateDirectory;
    private readonly string _settingsPath;
    private readonly string _previousSettingsPath;
    private readonly string _legacyDesktopSettingsPath = Path.Combine(IdleCarePaths.LegacyDesktopDirectory, "ayarlar.json");
    private readonly string _lastRunPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare", "last-maintenance.txt");
    private readonly string _lastHeavyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare", "last-heavy-maintenance.txt");
    private readonly string _reviewMarkerPath;
    private string? _pathBeingRead;
    private bool _settingsReadFailed;
    private string? _migrationWarning;

    public string? LastLoadWarning { get; private set; }

    public SettingsStore()
    {
        _settingsPath = Path.Combine(_directoryPath, "settings.json");
        _previousSettingsPath = Path.Combine(IdleCarePaths.LogDirectory, "ayarlar.json");
        _reviewMarkerPath = _settingsPath + ".needs-review";
        try { IdleCarePaths.MigrateLegacyDesktopData(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _migrationWarning = "Masaüstündeki IdleCare verileri uygulama klasörüne taşınamadı; mevcut ayarlar korunuyor. " + exception.Message;
        }
    }

    public async Task<MaintenanceSettings> LoadAsync()
    {
        _pathBeingRead = null;
        _settingsReadFailed = false;
        LastLoadWarning = _migrationWarning ?? (File.Exists(_reviewMarkerPath) ? SettingsReviewWarning : null);
        try
        {
            if (!File.Exists(_settingsPath))
            {
                if (File.Exists(_previousSettingsPath))
                {
                    _pathBeingRead = _previousSettingsPath;
                    await using var previousStream = File.OpenRead(_previousSettingsPath);
                    return LoadLastRun(Normalize(await JsonSerializer.DeserializeAsync<MaintenanceSettings>(previousStream, JsonOptions)
                        ?? throw new JsonException("Expected a settings object.")));
                }
                if (File.Exists(_legacyDesktopSettingsPath))
                {
                    _pathBeingRead = _legacyDesktopSettingsPath;
                    await using var legacyStream = File.OpenRead(_legacyDesktopSettingsPath);
                    return LoadLastRun(Normalize(await JsonSerializer.DeserializeAsync<MaintenanceSettings>(legacyStream, JsonOptions)
                        ?? throw new JsonException("Expected a settings object.")));
                }
                return LoadLastRun(new MaintenanceSettings());
            }

            _pathBeingRead = _settingsPath;
            await using var stream = File.OpenRead(_settingsPath);
            return LoadLastRun(Normalize(await JsonSerializer.DeserializeAsync<MaintenanceSettings>(stream, JsonOptions)
                ?? throw new JsonException("Expected a settings object.")));
        }
        catch (JsonException)
        {
            if (!TryCreateReviewMarker())
            {
                _settingsReadFailed = true;
                LastLoadWarning = "Ayarlar dosyası bozuk ve kurtarma işareti yazılamadı; bakım durduruldu, ayarların üzerine yazılması engellendi.";
                return LoadLastRun(Normalize(new MaintenanceSettings()));
            }
            var backupPath = PreserveInvalidSettingsFile(_pathBeingRead);
            _settingsReadFailed = backupPath is null && File.Exists(_pathBeingRead);
            LastLoadWarning = _settingsReadFailed
                ? "Ayarlar dosyası bozuk ve yedeklenemedi; dosyanın üzerine yazılmasını önlemek için kaydetme engellendi."
                : SettingsReviewWarning;
            return LoadLastRun(Normalize(new MaintenanceSettings()));
        }
        catch (IOException)
        {
            _settingsReadFailed = true;
            LastLoadWarning = "Ayarlar dosyası okunamadı. Dosya kurtarılana kadar ayarların üzerine yazılması engellendi.";
            return LoadLastRun(Normalize(new MaintenanceSettings()));
        }
        catch (UnauthorizedAccessException)
        {
            _settingsReadFailed = true;
            LastLoadWarning = "Ayarlar dosyası okunamadı. Dosya kurtarılana kadar ayarların üzerine yazılması engellendi.";
            return LoadLastRun(Normalize(new MaintenanceSettings()));
        }
    }

    public Task SaveLanguageAsync(string language)
    {
        WithSaveLock(() =>
        {
            if (_settingsReadFailed || LastLoadWarning is not null || File.Exists(_reviewMarkerPath))
                throw new IOException(LastLoadWarning ?? SettingsReviewWarning);
            var latest = ReadCurrentSettingsForSave();
            latest.Language = language;
            PersistSettings(latest);
        });
        return Task.CompletedTask;
    }

    public Task SaveAsync(MaintenanceSettings settings)
    {
        if (_settingsReadFailed)
            throw new IOException("Ayar dosyası okunamadığı için üzerine yazılması engellendi. Dosya erişimini düzeltip IdleCare'i yeniden açın.");
        WithSaveLock(() =>
        {
            settings.LastMaintenanceAt = Later(settings.LastMaintenanceAt, ReadTimestamp(_lastRunPath));
            settings.LastHeavyMaintenanceAt = Later(settings.LastHeavyMaintenanceAt, ReadTimestamp(_lastHeavyPath));
            PersistSettings(settings);
        });
        return Task.CompletedTask;
    }

    public Task<MaintenanceSettings> SaveMaintenanceStateAsync(DateTimeOffset lastRun, DateTimeOffset? lastHeavy)
    {
        if (_settingsReadFailed)
            throw new IOException("Ayar dosyası okunamadığı için üzerine yazılması engellendi. Dosya erişimini düzeltip IdleCare'i yeniden açın.");

        MaintenanceSettings? saved = null;
        WithSaveLock(() =>
        {
            var latest = ReadCurrentSettingsForSave();
            latest.LastMaintenanceAt = Later(Later(latest.LastMaintenanceAt, ReadTimestamp(_lastRunPath)), lastRun);
            latest.LastHeavyMaintenanceAt = Later(Later(latest.LastHeavyMaintenanceAt, ReadTimestamp(_lastHeavyPath)), lastHeavy);
            PersistSettings(latest);
            saved = latest;
        });
        return Task.FromResult(saved!);
    }

    private MaintenanceSettings ReadCurrentSettingsForSave()
    {
        try
        {
            MaintenanceSettings settings;
            if (File.Exists(_settingsPath))
            {
                using var stream = File.OpenRead(_settingsPath);
                settings = JsonSerializer.Deserialize<MaintenanceSettings>(stream, JsonOptions) ?? throw new JsonException("Expected a settings object.");
            }
            else if (File.Exists(_previousSettingsPath))
            {
                using var stream = File.OpenRead(_previousSettingsPath);
                settings = JsonSerializer.Deserialize<MaintenanceSettings>(stream, JsonOptions) ?? throw new JsonException("Expected a settings object.");
            }
            else if (File.Exists(_legacyDesktopSettingsPath))
            {
                using var stream = File.OpenRead(_legacyDesktopSettingsPath);
                settings = JsonSerializer.Deserialize<MaintenanceSettings>(stream, JsonOptions) ?? throw new JsonException("Expected a settings object.");
            }
            else settings = new MaintenanceSettings();

            return LoadLastRun(Normalize(settings));
        }
        catch (JsonException exception)
        {
            _settingsReadFailed = true;
            throw new IOException("Ayarlar dosyası bozuk; bakım durumu kaydedilmedi ve mevcut ayarlar korunuyor.", exception);
        }
    }

    private void PersistSettings(MaintenanceSettings settings)
    {
        Directory.CreateDirectory(_directoryPath);
        var temporaryPath = _settingsPath + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
        using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(temporaryPath, _settingsPath, true);

        var stateDirectory = Path.GetDirectoryName(_lastRunPath)!;
        Directory.CreateDirectory(stateDirectory);
        if (settings.LastMaintenanceAt is { } lastRun) File.WriteAllText(_lastRunPath, lastRun.ToString("O", CultureInfo.InvariantCulture));
        if (settings.LastHeavyMaintenanceAt is { } lastHeavy) File.WriteAllText(_lastHeavyPath, lastHeavy.ToString("O", CultureInfo.InvariantCulture));
    }

    private static void WithSaveLock(Action action)
    {
        using var mutex = new Mutex(false, SaveMutexName);
        var ownsMutex = false;
        try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) throw new IOException("Ayarlar başka bir IdleCare işlemi tarafından kaydediliyor. Biraz bekleyip yeniden deneyin.");
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static DateTimeOffset? ReadTimestamp(string path)
    {
        if (!File.Exists(path)) return null;
        return DateTimeOffset.TryParse(File.ReadAllText(path), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            ? value
            : null;
    }

    private static DateTimeOffset? Later(DateTimeOffset? first, DateTimeOffset? second)
        => first is null ? second : second is null || first.Value >= second.Value ? first : second;

    public bool AcknowledgeSettingsReview()
    {
        if (_settingsReadFailed) return false;
        try
        {
            if (File.Exists(_reviewMarkerPath)) File.Delete(_reviewMarkerPath);
            LastLoadWarning = null;
            return true;
        }
        catch (IOException)
        {
            LastLoadWarning = "Ayar kurtarma uyarısı kaldırılamadı. Klasör izinlerini kontrol edin.";
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            LastLoadWarning = "Ayar kurtarma uyarısı kaldırılamadı. Klasör izinlerini kontrol edin.";
            return false;
        }
    }

    private const string SettingsReviewWarning = "Ayarlar bozuk bir yedekten kurtarıldı. İnceleyip açıkça kaydedene kadar bakım durduruldu.";

    private bool TryCreateReviewMarker()
    {
        try
        {
            Directory.CreateDirectory(_directoryPath);
            using var marker = new FileStream(_reviewMarkerPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            return true;
        }
        catch (IOException)
        {
            return File.Exists(_reviewMarkerPath);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private MaintenanceSettings LoadLastRun(MaintenanceSettings settings)
    {
        try
        {
            if (DateTimeOffset.TryParse(File.ReadAllText(_lastRunPath), out var lastRun)) settings.LastMaintenanceAt = lastRun;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        try
        {
            if (DateTimeOffset.TryParse(File.ReadAllText(_lastHeavyPath), out var lastHeavy)) settings.LastHeavyMaintenanceAt = lastHeavy;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return settings;
    }

    private static string? PreserveInvalidSettingsFile(string? sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;
        try
        {
            var directory = Path.GetDirectoryName(sourcePath);
            if (string.IsNullOrWhiteSpace(directory)) return null;
            var backupPath = Path.Combine(directory, Path.GetFileName(sourcePath) + $".corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.bak");
            File.Move(sourcePath, backupPath);
            return backupPath;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static MaintenanceSettings Normalize(MaintenanceSettings settings)
    {
        settings.BostaDakika = Math.Clamp(settings.BostaDakika, 1, 240);
        settings.BakimAraligiSaat = Math.Clamp(settings.BakimAraligiSaat, 1, 720);
        settings.CpuEsigiYuzde = Math.Clamp(settings.CpuEsigiYuzde, 5, 100);
        settings.AgEsigiKBs = Math.Clamp(settings.AgEsigiKBs, 50, 100000);
        settings.TempEskiGun = Math.Clamp(settings.TempEskiGun, 1, 365);
        settings.UygulamaZamanAsimiDakika = Math.Clamp(settings.UygulamaZamanAsimiDakika, 1, 120);
        settings.GeriDonusumGun = Math.Clamp(settings.GeriDonusumGun, 0, 365);
        settings.IndirilenlerGun = Math.Clamp(settings.IndirilenlerGun, 0, 3650);
        settings.GeriYuklemeAraligiGun = Math.Clamp(settings.GeriYuklemeAraligiGun, 1, 90);
        settings.KullanilmayanUygulamaGun = Math.Clamp(settings.KullanilmayanUygulamaGun, 0, 365);
        settings.MinimumPilYuzdesi = Math.Clamp(settings.MinimumPilYuzdesi, 10, 60);
        settings.WindowsGuncelle = NormalizeMode(settings.WindowsGuncelle);
        settings.SurucuGuncelle = NormalizeMode(settings.SurucuGuncelle);
        settings.UygulamaHaricListesi ??= [];
        settings.KapatilmayacakUygulamalar ??= [];
        settings.EkOlculuAglar ??= [];
        settings.UygulamaHaricListesi = settings.UygulamaHaricListesi.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.KapatilmayacakUygulamalar = settings.KapatilmayacakUygulamalar.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.EkOlculuAglar = settings.EkOlculuAglar.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (settings.AyarSurumu < 8)
        {
            settings.ResetBase = false;
            settings.AyarSurumu = 9;
        }
        // An old exclusion list may match a previous default. Never discard an explicit choice.
        if (settings.AyarSurumu < 10) settings.AyarSurumu = 10;
        if (!settings.EskiBilesenleriTemizle) settings.ResetBase = false;
        if (settings.Language == "en-GB") settings.Language = "en-US";
        if (settings.Language is not ("tr-TR" or "en-US" or "ru-RU")) settings.Language = "tr-TR";
        settings.YenidenBaslatmaHemen &= settings.GuvenliYenidenBaslat;
        settings.GeriYuklemeNoktasi = true;
        return settings;
    }

    private static string NormalizeMode(string? mode)
    {
        var normalized = mode?.Trim().ToLowerInvariant();
        return normalized is "kur" or "listele" or "kapali" ? normalized : "kur";
    }
}
