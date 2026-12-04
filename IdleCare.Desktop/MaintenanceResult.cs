namespace IdleCare.Desktop;

public sealed record MaintenanceProgress(string StepName, string StepLabel, string Info, IReadOnlyList<string> CompletedSteps);
public sealed record AppUpdateOutcome(DateTimeOffset At, string Id, string Name, string CurrentVersion, string AvailableVersion, string Status, string Detail);

public sealed class MaintenanceResult
{
    public int DeletedFiles { get; set; }
    public long ReclaimedBytes { get; set; }
    public int SkippedFiles { get; set; }
    public bool SafetyStopped { get; set; }
    public bool RebootRequired { get; set; }
    public DateTimeOffset? LastHeavyMaintenanceAt { get; set; }
    public List<string> Details { get; } = [];
    public List<string> CompletedSteps { get; } = [];
    public List<string> SummaryLines { get; } = [];
    public List<AppUpdateOutcome> AppUpdateResults { get; } = [];

    public string Summary => $"{DeletedFiles:N0} dosya kaldırıldı • {FormatBytes(ReclaimedBytes)} alan açıldı";

    public string SummaryForLanguage(string language)
    {
        return UiTranslations.Translate("{0} dosya kaldırıldı • {1} alan açıldı", language)
            .Replace("{0}", DeletedFiles.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal)
            .Replace("{1}", FormatBytes(ReclaimedBytes), StringComparison.Ordinal);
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
