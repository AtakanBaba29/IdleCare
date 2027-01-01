using System.Security.Cryptography;
using System.Text.Json.Serialization.Metadata;

namespace IdleCare.Desktop;

// Only a return to the keyboard pauses an automatic cycle. A checkpoint contains
// step identifiers, never commands, paths to clean, or instructions to reboot.
internal sealed record CycleCheckpoint(DateTimeOffset Created, string Settings, string[] Completed, string? RestorePoint,
    string[]? WarningSteps = null, bool RestartReported = false, DateTimeOffset? HeavyCompletedAt = null,
    bool DownloadsChanged = false);

internal sealed class AutomaticCycle(string directory, IReadOnlyDictionary<string, double> durations)
{
    private const string FileName = "maintenance-resume.json";
    private readonly string _path = Path.Combine(directory, FileName);
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private CycleCheckpoint? _previous;
    private bool _repeatBackup;
    private string _signature = "";
    internal bool DownloadsChanged { get; set; }
    internal volatile bool UserReturned;
    internal bool Paused { get; private set; }
    internal bool Resuming => _previous is not null;
    internal bool ExplicitCancel => File.Exists(Path.Combine(directory, "cancel.request"));
    internal const string PausedMessage = "Bakım duraklatıldı. Bilgisayar yeniden boşta kaldığında kalan adımlar çalışacak.";

    // Preserve pre-style checkpoints and ignore changes to the tray while a run is paused.
    private static readonly JsonSerializerOptions CheckpointOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { info =>
            {
                if (info.Type == typeof(MaintenanceSettings))
                    info.Properties.Remove(info.Properties.Single(property => property.Name == nameof(MaintenanceSettings.TrayIconStyle)));
            } }
        }
    };

    internal static string Signature(MaintenanceSettings settings) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = typeof(AutomaticCycle).Assembly.GetName().Version?.ToString(),
            Settings = settings, settings.LastMaintenanceAt, settings.LastHeavyMaintenanceAt
        }, CheckpointOptions)));

    internal static bool CanResume(CycleCheckpoint? item, string signature, DateTimeOffset now) =>
        item is { Completed.Length: > 0 and <= 32 } && item.Settings == signature &&
        item.Created <= now && now - item.Created < TimeSpan.FromHours(24) &&
        (item.HeavyCompletedAt is not { } heavy ||
            (heavy >= item.Created && heavy <= now && item.Completed.Contains("AgirIsler"))) &&
        item.Completed.Distinct(StringComparer.Ordinal).Count() == item.Completed.Length &&
        (item.WarningSteps is null || (item.WarningSteps.Length <= item.Completed.Length && item.WarningSteps.All(item.Completed.Contains))) &&
        item.Completed.All(name => MonitorStatusReader.Steps.Any(step => step.Name == name));

    internal static CycleCheckpoint? Pending(string directory, MaintenanceSettings settings)
    {
        var path = Path.Combine(directory, FileName);
        return File.Exists(path) ? Read(path, Signature(settings), DateTimeOffset.UtcNow) : null;
    }

    private static CycleCheckpoint? Read(string path, string signature, DateTimeOffset now)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= 16384)
            {
                var candidate = JsonSerializer.Deserialize<CycleCheckpoint>(File.ReadAllBytes(path));
                if (CanResume(candidate, signature, now)) return candidate;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    internal void Begin(MaintenanceSettings settings)
    {
        _signature = Signature(settings);
        _previous = Read(_path, _signature, _started);
        DownloadsChanged = settings.Backup.Enabled && _previous?.DownloadsChanged == true;
        // Refresh protection before pending deletions, but never rotate away the
        // pre-cleanup version after Downloads changed (even midway through a step).
        // A completed step conveys no deletion permission to the new BackupGuard.
        _repeatBackup = settings.Backup.Enabled && _previous is { } previous && !DownloadsChanged &&
            !previous.Completed.Contains("Indirilenler") &&
            (settings.IndirilenlerGun > 0 || settings.GeriDonusumGun > 0 && !previous.Completed.Contains("Temp"));
        // Consume once. Another genuine interruption writes a new snapshot with the original expiry.
        Clear(directory);
    }

    internal static void Clear(string directory)
    {
        try { File.Delete(Path.Combine(directory, FileName)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void CancelPlan(string directory, MaintenanceSettings settings, DateTimeOffset now)
    {
        // Persist the normal wait even if the user signs out or stops the monitor.
        new AutomaticMaintenancePause(directory).DeferAtLeastUntil(now.AddHours(settings.MinimumHoursBetweenRuns), now);
        File.Delete(Path.Combine(directory, FileName));
    }

    internal string[] InitialOrder() => (_previous?.Completed ?? [])
        .Where(x => x != "GeriYukleme" && (!_repeatBackup || x != "DosyaYedegi")).Append("GeriYukleme").ToArray();

    internal void Pause(MaintenanceResult result)
    {
        if (!UserReturned || ExplicitCancel || result.SafetyStopped) return;
        var done = (_previous?.Completed ?? []).Concat(result.CompletedSteps).Distinct().ToArray();
        var warnings = (_previous?.WarningSteps ?? []).Union(result.WarningSteps).Intersect(done).ToArray();
        // LastHeavyMaintenanceAt initially holds the previous run's date, even on a failed scan.
        var heavy = _previous?.HeavyCompletedAt;
        if (result.CompletedSteps.Contains("AgirIsler") && result.LastHeavyMaintenanceAt is { } finished &&
            finished >= _started && finished <= DateTimeOffset.UtcNow)
            heavy = finished;
        var saved = new CycleCheckpoint(_previous?.Created ?? _started, _signature, done,
            result.RestorePoint ?? _previous?.RestorePoint, warnings,
            result.Outcome == "RestartRequired" || _previous?.RestartReported == true, heavy, DownloadsChanged);
        Paused = SaveCheckpoint(saved, result);
    }

    internal void PreserveAfterSafetyStop(MaintenanceResult result)
    {
        // A failed safety check occurs before any resumed work. Keep only the
        // original checkpoint, including its expiry. Protection is checked again on retry.
        if (result.SafetyStopped && _previous is not null)
            SaveCheckpoint(_previous, result);
    }

    private bool SaveCheckpoint(CycleCheckpoint saved, MaintenanceResult result)
    {
        if (ExplicitCancel || !CanResume(saved, _signature, DateTimeOffset.UtcNow)) return false;
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(saved));
            if (ExplicitCancel) return false;
            File.Move(temporary, _path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Details.Add("Bakımın kaldığı adım kaydedilemedi.");
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal bool ReuseRestorePoint(MaintenanceResult result)
    {
        if (_previous is not { RestorePoint: { } point } || !_previous.Completed.Contains("GeriYukleme")
            || !SystemMaintenanceSteps.HasRestorePoint(point)) return false;
        result.RestorePoint = point;
        result.SummaryLines.Add("GeriYukleme|S|Mevcut geri yükleme noktası doğrulandı.");
        return true;
    }

    internal string[] Prepare(MaintenanceSettings settings, MaintenanceResult result, string[] candidates,
        CancellationToken token)
    {
        var prior = _previous?.Completed.Intersect(candidates).ToList() ?? [];
        if (_repeatBackup) prior.Remove("DosyaYedegi");
        if (_previous is { } previous)
        {
            if (previous.RestartReported)
            {
                // The checkpoint may only ask for a fresh check, never authorize a restart.
                try { result.RestartPending = SystemMaintenanceSteps.IsRebootPending(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    result.SummaryLines.Add("Plan|W|Yeniden başlatma durumu doğrulanamadı.");
                }
            }
            // A resumed cycle must not rely on an old package catalogue.
            foreach (var step in prior.ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (SystemMaintenanceSteps.NeedsUpdatePass(step, settings, result, token)) prior.Remove(step);
            }
            // Only carry warnings for work that was actually reused. A rerun
            // contributes its own result if another interruption occurs.
            var retainedWarnings = (previous.WarningSteps ?? []).Intersect(prior).ToArray();
            var heavy = prior.Contains("AgirIsler") ? previous.HeavyCompletedAt : null;
            _previous = previous with { Completed = prior.ToArray(), WarningSteps = retainedWarnings, HeavyCompletedAt = heavy };
            if (heavy is { } completed && (result.LastHeavyMaintenanceAt is null || result.LastHeavyMaintenanceAt < completed))
                result.LastHeavyMaintenanceAt = completed;
            result.CompletedSteps.AddRange(prior);
            result.WarningSteps.UnionWith(retainedWarnings);
            if (retainedWarnings.Length > 0)
                result.SummaryLines.Add("Plan|W|Önceki bakım oturumunda uyarı veren adımlar var.");
            var savedCount = prior.Count + (result.RestorePoint == previous.RestorePoint && result.RestorePoint is not null ? 1 : 0);
            if (savedCount > 0)
            {
                var note = "Önceki oturumda tamamlanan adım sayısı: " + savedCount;
                result.Details.Add(note);
                result.SummaryLines.Add("Plan|I|" + note);
            }
        }
        var pending = Order(candidates.Except(prior), durations);
        result.StageOrder = result.CompletedSteps.Concat(pending).ToArray();
        return pending;
    }

    internal static string[] Order(IEnumerable<string> pending, IReadOnlyDictionary<string, double> learned)
    {
        var left = pending.Distinct().ToList();
        var ordered = new List<string>();
        double Cost(string id) => learned.TryGetValue(id, out var seconds) && seconds is >= 3 and <= 86400
            ? seconds : MonitorStatusReader.Steps.First(s => s.Name == id).ExpectedSeconds;
        while (left.Count > 0)
        {
            // Restore protection is established separately. Leave component cleanup last.
            bool Ready(string name) => name switch
            {
                "Suruculer" => !left.Contains("WinUpdate") && !left.Contains("Disk"),
                "WinUpdate" or "Uygulamalar" => !left.Contains("Disk"),
                "DefenderTarama" => !left.Contains("DefenderGuncelle"),
                "AgirIsler" => left.Count == 1,
                _ => true
            };
            var next = left.Contains("DosyaYedegi") ? "DosyaYedegi" : left.Where(Ready).MinBy(Cost)!;
            ordered.Add(next);
            left.Remove(next);
        }
        return ordered.ToArray();
    }
}
