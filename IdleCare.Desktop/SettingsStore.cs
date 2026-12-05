using System.Text.Json;

namespace IdleCare.Desktop;

public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _directoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "temizle geçmişi");
    private readonly string _settingsPath;
    private readonly string _previousSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare", "settings.json");
    private readonly string _lastRunPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare", "last-maintenance.txt");
    private readonly string _lastHeavyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IdleCare", "last-heavy-maintenance.txt");
    private readonly string _reviewMarkerPath;
    private string? _pathBeingRead;
    private bool _settingsReadFailed;

    public string? LastLoadWarning { get; private set; }

    public SettingsStore()
    {
        _settingsPath = Path.Combine(_directoryPath, "ayarlar.json");
        _reviewMarkerPath = _settingsPath + ".needs-review";
    }

    public async Task<MaintenanceSettings> LoadAsync()
    {
        _pathBeingRead = null;
        _settingsReadFailed = false;
        LastLoadWarning = File.Exists(_reviewMarkerPath) ? SettingsReviewWarning : null;
        try
        {
            if (!File.Exists(_settingsPath))
            {
                if (File.Exists(_previousSettingsPath))
                {
                    _pathBeingRead = _previousSettingsPath;
                    await using var previousStream = File.OpenRead(_previousSettingsPath);
                    return LoadLastRun(Normalize(await JsonSerializer.DeserializeAsync<MaintenanceSettings>(previousStream, JsonOptions)
                        ?? new MaintenanceSettings()));
                }
                return LoadLastRun(new MaintenanceSettings());
            }

            _pathBeingRead = _settingsPath;
            await using var stream = File.OpenRead(_settingsPath);
            return LoadLastRun(Normalize(await JsonSerializer.DeserializeAsync<MaintenanceSettings>(stream, JsonOptions)
                ?? new MaintenanceSettings()));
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
            LastLoadWarning = backupPath is null && File.Exists(_pathBeingRead)
                ? "Ayarlar bozuk ancak yedeklenemedi. Dosyayı inceleyip kaydedene kadar bakım durduruldu."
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

    public async Task SaveAsync(MaintenanceSettings settings)
    {
        if (_settingsReadFailed)
            throw new IOException("Ayar dosyası okunamadığı için üzerine yazılması engellendi. Dosya erişimini düzeltip IdleCare'i yeniden açın.");
        Directory.CreateDirectory(_directoryPath);
        var temporaryPath = _settingsPath + ".tmp";

        await using (var stream = File.Create(temporaryPath))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions);
        }

        File.Move(temporaryPath, _settingsPath, true);
        if (settings.LastMaintenanceAt is { } lastRun)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_lastRunPath)!);
            await File.WriteAllTextAsync(_lastRunPath, lastRun.ToString("O"));
        }
        if (settings.LastHeavyMaintenanceAt is { } lastHeavy)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_lastHeavyPath)!);
            await File.WriteAllTextAsync(_lastHeavyPath, lastHeavy.ToString("O"));
        }
    }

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
        if (settings.AyarSurumu < 10)
        {
            var legacyDefaults = new HashSet<string>(["Microsoft.Outlook", "Roblox.Roblox"], StringComparer.OrdinalIgnoreCase);
            if (settings.UygulamaHaricListesi.Count == legacyDefaults.Count &&
                settings.UygulamaHaricListesi.All(legacyDefaults.Contains))
                settings.UygulamaHaricListesi.Clear();
            settings.AyarSurumu = 10;
        }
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
