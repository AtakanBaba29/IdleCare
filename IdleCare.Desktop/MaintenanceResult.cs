namespace IdleCare.Desktop;

public sealed record MaintenanceProgress(string StepName, string StepLabel, string Info, IReadOnlyList<string> CompletedSteps)
{
    internal AppBatchProgress? Apps { get; init; }
    internal WindowsUpdateProgress? WindowsUpdate { get; init; }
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
}

public sealed class MaintenanceResult
{
    public int RecycledFiles { get; set; }
    public long RecycledBytes { get; set; }
    public int DeletedFiles { get; set; }
    public long ReclaimedBytes { get; set; }
    public int SkippedFiles { get; set; }
    internal int SharingRetryBatches { get; set; }
    private readonly Dictionary<(string Target, string Reason), int> _skips = new();
    internal IEnumerable<string> SkipDetails => _skips.Select(pair =>
        $"{pair.Key.Target} · {pair.Key.Reason} ({pair.Value:N0})");

    internal void SkipFile(string target, Exception error)
    {
        var reason = (error.HResult & 0xffff) switch
        {
            32 or 33 => "Dosya kullanımda",
            5 => "Erişim izni yok veya dosya salt okunur",
            2 or 3 => "Dosya artık mevcut değil",
            var code => $"Dosya işlemi tamamlanamadı (Windows {code})"
        };
        SkippedFiles++;
        _skips[(target, reason)] = _skips.GetValueOrDefault((target, reason)) + 1;
    }
    public string? HistoryWarning { get; set; }
    public bool SafetyStopped { get; set; }
    public bool RebootRequired { get; set; }
    internal bool RestartCancelled { get; set; }
    public DateTimeOffset? LastHeavyMaintenanceAt { get; set; }
    public List<string> Details { get; } = [];
    public List<string> CompletedSteps { get; } = [];
    public List<string> SummaryLines { get; } = [];
    internal AppBatchTracker? AppBatch { get; set; }
    internal WindowsUpdateProgress? WindowsUpdate { get; set; }
    internal bool AppUpdatesCancelled { get; set; }
    public List<AppUpdateOutcome> AppUpdateResults { get; } = [];

    public string Summary => SummaryForLanguage("tr-TR");

    public string SummaryForLanguage(string language)
    {
        return UiTranslations.Translate("{0} dosya kaldırıldı • {1} alan açıldı", language)
            .Replace("{0}", DeletedFiles.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal)
            .Replace("{1}", FormatBytes(ReclaimedBytes), StringComparison.Ordinal)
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
