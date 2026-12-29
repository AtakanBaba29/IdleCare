namespace IdleCare.Desktop;

public sealed record MaintenanceProgress(string StepName, string StepLabel, string Info, IReadOnlyList<string> CompletedSteps)
{
    internal long ReportedTick { get; init; } = Environment.TickCount64;
    internal AppBatchProgress? Apps { get; init; }
    internal WindowsUpdateProgress? WindowsUpdate { get; init; }
    internal string[] StageOrder { get; init; } = [];
    internal bool ValidatingPlan { get; init; }
    internal IReadOnlyList<string> MeasuredSteps { get; init; } = CompletedSteps;
    public IReadOnlyList<string> UpdateSummary { get; init; } = [];
}
public sealed record PackageKey(string Id, string Source)
{
    public bool Equals(PackageKey? other) => other is not null
        && StringComparer.OrdinalIgnoreCase.Equals(Id, other.Id)
        && StringComparer.OrdinalIgnoreCase.Equals(Source, other.Source);
    public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Id), StringComparer.OrdinalIgnoreCase.GetHashCode(Source));
}

public sealed record AppUpdateOutcome(DateTimeOffset At, string Id, string Name, string CurrentVersion, string AvailableVersion, string Status, string Detail, string Source = "")
{
    public double DurationSeconds { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUpdated => Status is "Updated" or "ApplicationOpenRequired";
    internal bool IsSkipped => Status is "Skipped" or "NotAvailable";
}

public sealed class MaintenanceResult
{
    public int RecycledFiles { get; set; }
    public long RecycledBytes { get; set; }
    public int DeletedFiles { get; set; }
    public long ReclaimedBytes { get; set; }
    public long? NetBytes { get; internal set; }
    public int SkippedFiles { get; set; }
    internal int SharingRetryBatches { get; set; }
    internal CacheCleanup Caches { get; } = new();
    internal CachePolicy? AdaptiveCache { get; set; }
    internal int DeferredCaches { get; set; }
    private readonly Dictionary<(string Target, string Reason), int> _skips = new();
    internal IEnumerable<string> SkipDetails => _skips.Select(pair =>
        $"{pair.Key.Target} · {pair.Key.Reason} ({pair.Value:N0})");

    internal void SkipFile(string target, Exception error) => SkipFile(target, error.HResult & 0xffff);
    internal void SkipFile(string target, int windowsError)
    {
        var reason = windowsError switch
        {
            32 or 33 or 1224 => "Dosya kullanımda",
            5 => "Erişim izni yok veya dosya salt okunur",
            2 or 3 => "Dosya artık mevcut değil",
            var code => $"Dosya işlemi tamamlanamadı (Windows {code})"
        };
        SkippedFiles++;
        _skips[(target, reason)] = _skips.GetValueOrDefault((target, reason)) + 1;
    }
    public string? HistoryWarning { get; set; }
    public bool SafetyStopped { get; set; }
    internal string RestoreMessage { get; private set; } = "Geri yükleme noktası oluşturulamadı; bakım güvenlik için durduruldu.";

    internal void StopForRestore(string reason)
    {
        SafetyStopped = true;
        RestoreMessage = reason;
        Details.Add(reason);
        SummaryLines.Add("GeriYukleme|W|" + reason);
    }
    internal AutomaticCycle? Cycle { get; init; }
    internal string[] StageOrder { get; set; } = [];
    internal string? RestorePoint { get; set; }
    internal double ActiveSeconds { get; set; }
    public bool RebootRequired { get; set; }
    internal bool RestartCancelled { get; set; }
    public DateTimeOffset? LastHeavyMaintenanceAt { get; set; }
    public List<string> Details { get; } = [];
    public List<string> CompletedSteps { get; } = [];
    internal bool RestartPending { get; set; } // Display only. Never request a reboot on behalf of a prior session.
    internal HashSet<string> WarningSteps { get; } = new(StringComparer.Ordinal);
    internal IReadOnlyList<string> MeasuredSteps => CompletedSteps.Where(step => !WarningSteps.Contains(step)).ToArray();

    // Only the second field is a severity. Package names and messages may contain pipes.
    internal static char SummaryLevel(string line)
    {
        var start = line.IndexOf('|');
        return start > 0 && start + 2 < line.Length && line[start + 2] == '|' ? line[start + 1] : '\0';
    }

    internal void CompleteStep(string name, int summaryStart)
    {
        CompletedSteps.Add(name);
        if (SummaryLines.Skip(summaryStart).Any(line => SummaryLevel(line) is 'W' or 'E'))
            WarningSteps.Add(name);
    }
    public List<string> SummaryLines { get; } = [];
    internal AppBatchTracker? AppBatch { get; set; }
    internal WindowsUpdateProgress? WindowsUpdate { get; set; }
    internal bool AppUpdatesCancelled { get; set; }
    public List<AppUpdateOutcome> AppUpdateResults { get; } = [];
    internal string Outcome => OutcomeWithPrevious([]);

    internal string OutcomeWithPrevious(IReadOnlyList<AppUpdateOutcome> previous)
    {
        if (SafetyStopped) return "SafetyStopped";
        if (AppUpdatesCancelled) return "Cancelled";
        var apps = new AppUpdateSummary(previous.Concat(AppUpdateResults));
        if (SummaryLines.Any(line => SummaryLevel(line) == 'E')) return "Failed";
        if (RebootRequired || RestartPending || apps.Restart > 0) return "RestartRequired";
        // A skipped or no-longer-listed package was never attempted.
        if (apps.Failed > 0 && apps.Failed == apps.Latest.Length - apps.Skipped &&
            !CompletedSteps.Any(s => s is not ("Uygulamalar" or "GeriYukleme"))) return "Failed";
        if (HistoryWarning is { Length: > 0 } || apps.Failed + apps.Unverified + apps.Skipped + apps.Reopen > 0 || WarningSteps.Count > 0 ||
            SummaryLines.Any(line => SummaryLevel(line) == 'W')) return "Warnings";
        return "Completed";
    }

    internal string StatusPhase => Outcome == "Completed" ? "Tamamlandi" : Outcome;

    internal static string Title(string? outcome, bool appsOnly = false) => outcome switch
    {
        "Completed" or "Tamamlandi" => appsOnly ? "Uygulama güncelleme adımı tamamlandı." : "Bakım tamamlandı",
        "RestartRequired" => "Yeniden başlatma bekleniyor.",
        "SafetyStopped" => "Bakım güvenlik için durduruldu",
        "Cancelled" => appsOnly ? "Uygulama güncellemesi iptal edildi." : "Bakım iptal edildi",
        "PlanClosed" => "Önceki bakım planı kapatıldı.",
        "Failed" => appsOnly ? "Uygulama güncellemesi başarısız." : "Bakım tamamlanamadı",
        "Warnings" => appsOnly ? "Uygulama güncellemesi uyarılarla sonuçlandı." : "Bakım uyarılarla tamamlandı.",
        _ => "Bakım sonucu doğrulanamadı"
    };

    public string Summary => SummaryForLanguage("tr-TR");

    public string SummaryForLanguage(string language)
    {
        string T(string key) => UiTranslations.Translate(key, language);
        return $"{T("Silinen dosya")}: {DeletedFiles:N0} • {T("Silinen boyut")}: {FormatBytes(ReclaimedBytes)}"
            + $" • {T("Net boş alan değişimi")}: {DiskSpaceSnapshot.Format(NetBytes)}"
            + (RecycledFiles > 0 ? $" • {UiTranslations.Translate("Kutuya taşınan", language)}: {RecycledFiles:N0} ({FormatBytes(RecycledBytes)})" : "")
            + $" • {UiTranslations.Translate("Atlanan dosya", language)}: {SkippedFiles:N0}"
            + (HistoryWarning is null ? "" : " • " + UiTranslations.Translate(HistoryWarning, language))
            + (RestartCancelled ? " • " + UiTranslations.Translate(SafeRestartService.CancelledMessage, language) : "");
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(bytes, 0);
        var unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:N1} {units[unitIndex]}";
    }
}
