using System.Globalization;
using System.Text.Json;

namespace IdleCare.Desktop;

public sealed class SettingsStore
{
    private const string SaveMutexName = @"Local\IdleCare.SettingsStore";
    public static JsonSerializerOptions JsonOptions => Serializer.Options;
    private static class Serializer
    {
        internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    }
    private readonly string _directoryPath;
    private readonly string _settingsPath;
    private readonly string _previousSettingsPath;
    private readonly string _legacyDesktopSettingsPath;
    private readonly string _lastRunPath;
    private readonly string _lastHeavyPath;
    private readonly string _reviewMarkerPath;
    private bool _settingsReadFailed;
    private string? _migrationWarning;

    public string? LastLoadWarning { get; private set; }

    private readonly GamingSettings? _gaming;
    public SettingsStore() : this(null, GamingSettings.CurrentUser) { }

    internal SettingsStore(string? directory, GamingSettings? gaming = null)
    {
        _gaming = gaming;
        _directoryPath = directory ?? IdleCarePaths.UserStateDirectory;
        _lastRunPath = Path.Combine(_directoryPath, "last-maintenance.txt");
        _lastHeavyPath = Path.Combine(_directoryPath, "last-heavy-maintenance.txt");
        _legacyDesktopSettingsPath = Path.Combine(directory ?? IdleCarePaths.LegacyDesktopDirectory, "ayarlar.json");
        _settingsPath = Path.Combine(_directoryPath, "settings.json");
        _previousSettingsPath = Path.Combine(directory ?? IdleCarePaths.LogDirectory, "ayarlar.json");
        _reviewMarkerPath = _settingsPath + ".needs-review";
        if (directory is not null) return;
        try { IdleCarePaths.MigrateLegacyDesktopData(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _migrationWarning = "Masaüstündeki IdleCare verileri uygulama klasörüne taşınamadı; mevcut ayarlar korunuyor. " + exception.Message;
        }
    }

    // Include the permissions used by the pending shader queue between runs.
    // Always load and validate the complete settings before a new maintenance run.
    internal Task<MaintenanceSettings> LoadMonitorAsync() => Task.FromResult(LoadLocked(monitorOnly: true));

    private MaintenanceSettings? TryLoadPlan()
    {
        if (LastLoadWarning != null || !File.Exists(_settingsPath)) return null;
        try
        {
            using var stream = File.OpenRead(_settingsPath);
            if (stream.Length > 128 * 1024) return null;
            using var doc = JsonDocument.Parse(stream);
            var plan = ReadMonitorPlan(doc.RootElement);
            LoadRunTime(plan);
            return plan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or FormatException) { return null; }
    }

    internal static MaintenanceSettings ReadMonitorPlan(JsonElement root)
    {
        var plan = new MaintenanceSettings();
        foreach (var item in root.EnumerateObject())
        {
            var name = item.Name;
            bool Is(string field) => name.Equals(field, StringComparison.OrdinalIgnoreCase);
            if (Is(nameof(plan.Language))) plan.Language = item.Value.GetString() ?? "tr-TR";
            else if (Is(nameof(plan.TrayIconStyle)))
                plan.TrayIconStyle = item.Value.ValueKind == JsonValueKind.String ? item.Value.GetString()! : "tile";
            else if (Is(nameof(plan.BostaDakika))) plan.BostaDakika = item.Value.GetInt32();
            else if (Is(nameof(plan.BakimAraligiSaat))) plan.BakimAraligiSaat = item.Value.GetInt32();
            else if (Is(nameof(plan.CpuEsigiYuzde))) plan.CpuEsigiYuzde = item.Value.GetInt32();
            else if (Is(nameof(plan.AgEsigiKBs))) plan.AgEsigiKBs = item.Value.GetInt32();
            else if (Is(nameof(plan.DusukPildeBakimiErtele))) plan.DusukPildeBakimiErtele = item.Value.GetBoolean();
            else if (Is(nameof(plan.MinimumPilYuzdesi))) plan.MinimumPilYuzdesi = item.Value.GetInt32();
            else if (Is(nameof(plan.OyunModuAcikTut))) plan.OyunModuAcikTut = item.Value.GetBoolean();
            else if (Is(nameof(plan.DirectXShaderOnbellegiTemizle))) plan.DirectXShaderOnbellegiTemizle = item.Value.GetBoolean();
            else if (Is(nameof(plan.EkUygulamaOnbellegiTemizle))) plan.EkUygulamaOnbellegiTemizle = item.Value.GetBoolean();
            else if (Is(nameof(plan.KucukResimOnbellegiTemizle))) plan.KucukResimOnbellegiTemizle = item.Value.GetBoolean();
        }
        NormalizeMonitorPlan(plan);
        return plan;
    }

    // On Windows an open reader can prevent replacement of settings.json. Keep
    // selection, reading and any recovery under the writer's mutex on one thread.
    public Task<MaintenanceSettings> LoadAsync() => Task.Run(() => LoadLocked(monitorOnly: false));

    private MaintenanceSettings LoadLocked(bool monitorOnly)
    {
        MaintenanceSettings? loaded = null;
        try
        {
            WithSaveLock(() =>
            {
                _settingsReadFailed = false;
                LastLoadWarning = _migrationWarning ?? (File.Exists(_reviewMarkerPath) ? SettingsReviewWarning : null);
                if (monitorOnly && TryLoadPlan() is { } plan)
                {
                    loaded = plan;
                    return;
                }
                var path = CurrentSettingsPath();
                try { loaded = ReadSettings(path); }
                catch (JsonException)
                {
                    if (!TryCreateReviewMarker())
                    {
                        _settingsReadFailed = true;
                        LastLoadWarning = "Ayarlar dosyası bozuk ve kurtarma işareti yazılamadı; bakım durduruldu, ayarların üzerine yazılması engellendi.";
                        return;
                    }
                    var backupPath = PreserveInvalidSettingsFile(path);
                    _settingsReadFailed = backupPath is null && File.Exists(path);
                    LastLoadWarning = _settingsReadFailed
                        ? "Ayarlar dosyası bozuk ve yedeklenemedi; dosyanın üzerine yazılmasını önlemek için kaydetme engellendi."
                        : SettingsReviewWarning;
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _settingsReadFailed = true;
            LastLoadWarning = "Ayarlar dosyası okunamadı. Dosya kurtarılana kadar ayarların üzerine yazılması engellendi.";
        }
        return loaded ?? LoadLastRun(Normalize(new MaintenanceSettings()));
    }

    private string? CurrentSettingsPath() =>
        File.Exists(_settingsPath) ? _settingsPath :
        File.Exists(_previousSettingsPath) ? _previousSettingsPath :
        File.Exists(_legacyDesktopSettingsPath) ? _legacyDesktopSettingsPath : null;

    private MaintenanceSettings ReadSettings(string? path)
    {
        if (path == null) return LoadLastRun(Normalize(new MaintenanceSettings()));
        using var stream = File.OpenRead(path);
        var settings = JsonSerializer.Deserialize<MaintenanceSettings>(stream, JsonOptions)
            ?? throw new JsonException("Expected a settings object.");
        return LoadLastRun(Normalize(settings));
    }

    // A live ETA needs the full set of enabled steps, whereas the idle
    // monitor reads only scheduling fields. Never migrate or repair files here.
    internal static MaintenanceSettings ReadTraySettings()
    {
        var store = new SettingsStore(IdleCarePaths.UserStateDirectory);
        var path = store.CurrentSettingsPath();
        if (path == null) return store.LoadLastRun(new MaintenanceSettings());
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var settings = JsonSerializer.Deserialize<MaintenanceSettings>(input, JsonOptions) ?? throw new JsonException();
        return store.LoadLastRun(Normalize(settings));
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

    internal List<SkippedVersion> SaveVersionPreferences(IReadOnlyList<InstalledAppEntry> changes)
    {
        List<SkippedVersion>? saved = null;
        WithSaveLock(() =>
        {
            if (_settingsReadFailed || LastLoadWarning is not null || File.Exists(_reviewMarkerPath))
                throw new IOException(LastLoadWarning ?? SettingsReviewWarning);
            var latest = ReadCurrentSettingsForSave();
            VersionSkips.Apply(latest, changes);
            PersistSettings(latest);
            saved = latest.AtlananSurumler;
        });
        return saved!;
    }

    public Task SaveAsync(MaintenanceSettings settings, IReadOnlyList<InstalledAppEntry>? versionChanges = null,
        bool resetVersions = false)
    {
        if (_settingsReadFailed)
            throw new IOException("Ayar dosyası okunamadığı için üzerine yazılması engellendi. Dosya erişimini düzeltip IdleCare'i yeniden açın.");
        WithSaveLock(() =>
        {
            // Only an explicit change in preview owns a skip. Other windows may have
            // changed the saved list since this editor loaded.
            var previous = ReadCurrentSettingsForSave();
            if (settings.SavedLanguage is { } language && settings.Language == language)
                settings.Language = previous.Language;
            if (settings.SavedTrayIconStyle is { } style && settings.TrayIconStyle == style)
                settings.TrayIconStyle = previous.TrayIconStyle;
            if (settings.SavedGaming is { } saved)
            {
                if (settings.ArkaPlanOyunKaydiniKapat == saved.Recording)
                    settings.ArkaPlanOyunKaydiniKapat = previous.ArkaPlanOyunKaydiniKapat;
                if (settings.XboxGameBarKapat == saved.GameBar)
                    settings.XboxGameBarKapat = previous.XboxGameBarKapat;
            }
            settings.AtlananSurumler = resetVersions ? [] : previous.AtlananSurumler;
            if (versionChanges is not null) VersionSkips.Apply(settings, versionChanges);
            // The editor does not own these timestamps. A background run may have
            // finished or repaired a bad timestamp while this window was open.
            LoadRunTime(settings);
            settings.LastHeavyMaintenanceAt = ReadTimestamp(_lastHeavyPath);
            if (_gaming is null) PersistSettings(settings);
            else _gaming.Save(previous, settings, () => PersistSettings(settings));
            settings.RememberEditorValues();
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
            var now = DateTimeOffset.Now;
            latest.LastMaintenanceAt = MergeCompletion(ReadTimestamp(_lastRunPath), lastRun, now);
            latest.InvalidMaintenanceTimestamp = false;
            latest.LastHeavyMaintenanceAt = MergeCompletion(ReadTimestamp(_lastHeavyPath), lastHeavy, now);
            PersistSettings(latest);
            saved = latest;
        });
        return Task.FromResult(saved!);
    }

    private MaintenanceSettings ReadCurrentSettingsForSave()
    {
        try { return ReadSettings(CurrentSettingsPath()); }
        catch (JsonException exception)
        {
            _settingsReadFailed = true;
            throw new IOException("Ayarlar dosyası bozuk; bakım durumu kaydedilmedi ve mevcut ayarlar korunuyor.", exception);
        }
    }

    private void PersistSettings(MaintenanceSettings settings)
    {
        Directory.CreateDirectory(_directoryPath);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
        if (!ContentMatches(_settingsPath, bytes))
        {
            var temporaryPath = _settingsPath + ".tmp";
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporaryPath, _settingsPath, true);
        }
        WriteTimestampIfChanged(_lastRunPath, settings.LastMaintenanceAt);
        WriteTimestampIfChanged(_lastHeavyPath, settings.LastHeavyMaintenanceAt);
    }

    private static bool ContentMatches(string path, byte[] data)
    {
        if (data.Length > 128 * 1024 || !File.Exists(path)) return false;
        using var existing = File.OpenRead(path);
        if (existing.Length != data.Length) return false;
        Span<byte> block = stackalloc byte[1024];
        for (var i = 0; i < data.Length; i += block.Length)
        {
            var part = block[..Math.Min(block.Length, data.Length - i)];
            existing.ReadExactly(part);
            if (!part.SequenceEqual(data.AsSpan(i, part.Length))) return false;
        }
        return true;
    }

    private static void WriteTimestampIfChanged(string path, DateTimeOffset? time)
    {
        if (time is not { } value || ReadTimestamp(path) == value) return;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, value.ToString("O", CultureInfo.InvariantCulture));
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    internal static void WithSaveLock(Action action)
    {
        using var mutex = new Mutex(false, SaveMutexName);
        var ownsMutex = false;
        try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(30)); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) throw new IOException("Ayarlar başka bir IdleCare işlemi tarafından kaydediliyor. Biraz bekleyip yeniden deneyin.");
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }

    private static DateTimeOffset? ReadTimestamp(string path) => ReadTimestamp(path, out _);

    private static DateTimeOffset? ReadTimestamp(string path, out bool invalid)
    {
        invalid = false;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length <= 1024)
            {
                using var reader = new StreamReader(file);
                var value = ParseTimestamp(reader.ReadToEnd().Trim());
                if (value.HasValue) return value;
            }
            invalid = true;
            return null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static DateTimeOffset? ParseTimestamp(string text)
    {
        if (DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return value;
        // Older installations used the local culture. Never infer a missing time or date.
        // A UTC offset such as +03:00 also contains a colon, but is not a time of day.
        if (!System.Text.RegularExpressions.Regex.IsMatch(text, @"(?:^|[Tt\s])\d{1,2}:\d{1,2}(?!\d)") ||
            !System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<!\d)\d{1,4}([./-])\d{1,2}\1\d{1,4}(?!\d)")) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out value)
            || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out value) ? value : null;
    }

    internal static DateTimeOffset? MergeCompletion(DateTimeOffset? stored, DateTimeOffset? completed, DateTimeOffset now)
    {
        if (completed is null || completed > now) return stored;
        return stored > completed && stored <= now ? stored : completed;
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

    private void LoadRunTime(MaintenanceSettings settings)
    {
        settings.LastMaintenanceAt = ReadTimestamp(_lastRunPath, out var invalid);
        settings.InvalidMaintenanceTimestamp = invalid;
    }

    private MaintenanceSettings LoadLastRun(MaintenanceSettings settings)
    {
        settings.RememberEditorValues();
        try { LoadRunTime(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings.InvalidMaintenanceTimestamp = true;
        }
        try { settings.LastHeavyMaintenanceAt = ReadTimestamp(_lastHeavyPath); }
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

    private static void NormalizeMonitorPlan(MaintenanceSettings settings)
    {
        if (settings.TrayIconStyle is not ("tile" or "ring" or "digits" or "classic")) settings.TrayIconStyle = "tile";
        if (settings.Language == "en-GB") settings.Language = "en-US";
        if (settings.Language is not ("tr-TR" or "en-US" or "ru-RU")) settings.Language = "tr-TR";
        settings.BostaDakika = Math.Clamp(settings.BostaDakika, 1, 240);
        settings.BakimAraligiSaat = Math.Clamp(settings.BakimAraligiSaat, 1, 720);
        settings.CpuEsigiYuzde = Math.Clamp(settings.CpuEsigiYuzde, 5, 100);
        settings.AgEsigiKBs = Math.Clamp(settings.AgEsigiKBs, 50, 100000);
        settings.MinimumPilYuzdesi = Math.Clamp(settings.MinimumPilYuzdesi, 10, 60);
    }

    private static MaintenanceSettings Normalize(MaintenanceSettings settings)
    {
        NormalizeMonitorPlan(settings);
        // Never silently downgrade a damaged file-backup policy to Standard.
        if (settings.Backup is not { Sources: not null, Target: not null, Keep: >= 1 and <= 30 } backup ||
            backup.Sources.Any(string.IsNullOrWhiteSpace) ||
            (backup.Enabled && (backup.Sources.Count == 0 || string.IsNullOrWhiteSpace(backup.Target))))
            throw new JsonException("Invalid file backup settings.");
        // Case-sensitive shares may have two different directories with the same folded name.
        backup.Sources = backup.Sources.Distinct(StringComparer.Ordinal).ToList();
        settings.TempEskiGun = Math.Clamp(settings.TempEskiGun, 1, 365);
        settings.UygulamaZamanAsimiDakika = Math.Clamp(settings.UygulamaZamanAsimiDakika, 1, 120);
        settings.GeriDonusumGun = Math.Clamp(settings.GeriDonusumGun, 0, 365);
        settings.IndirilenlerGun = Math.Clamp(settings.IndirilenlerGun, 0, 3650);
        settings.GeriYuklemeAraligiGun = Math.Clamp(settings.GeriYuklemeAraligiGun, 1, 90);
        settings.KullanilmayanUygulamaGun = Math.Clamp(settings.KullanilmayanUygulamaGun, 0, 365);
        settings.WindowsGuncelle = NormalizeMode(settings.WindowsGuncelle);
        settings.SurucuGuncelle = NormalizeMode(settings.SurucuGuncelle);
        settings.UygulamaHaricListesi ??= [];
        settings.AtlananSurumler = VersionSkips.Normalize(settings.AtlananSurumler);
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
        settings.YenidenBaslatmaHemen &= settings.GuvenliYenidenBaslat;
        settings.GeriYuklemeNoktasi = true;
        return settings;
    }

    private static string NormalizeMode(string? mode)
    {
        // Missing properties keep the profile defaults. An unreadable choice must
        // never grant installation permission for Windows or driver updates.
        return mode?.Trim().Replace('İ', 'I').ToLowerInvariant() switch
        {
            "kur" => "kur",
            "listele" or "sadece listele" => "listele",
            _ => "kapali"
        };
    }
}
