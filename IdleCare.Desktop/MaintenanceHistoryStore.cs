using System.Text.Json;
using System.Text;

namespace IdleCare.Desktop;

internal sealed record MaintenanceHistoryEntry(
    DateTimeOffset At,
    string Status,
    int DeletedFiles,
    long ReclaimedBytes,
    int SkippedFiles,
    string Summary,
    IReadOnlyList<string> Details,
    bool Legacy = false)
{
    public string DateDisplay
    {
        get
        {
            if (!Legacy) return At.ToLocalTime().ToString("g");
            var stamp = Summary.Split("  ", 2)[0].Trim();
            if (DateTimeOffset.TryParseExact(stamp, "O", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var full)) return full.ToLocalTime().ToString("g");
            return TimeOnly.TryParseExact(stamp, "HH:mm:ss", out _) ? stamp : "—";
        }
    }
    public string DeletedFilesDisplay => Legacy ? "—" : DeletedFiles.ToString("N0");
    public string ReclaimedSpaceDisplay => Legacy ? "—" : MaintenanceResult.FormatBytes(ReclaimedBytes);
    public string SkippedFilesDisplay => Legacy ? "—" : SkippedFiles.ToString("N0");
}

internal static class MaintenanceHistoryStore
{
    private const int MaximumEntries = 500;
    private const long MaximumBytes = 2 * 1024 * 1024;
    private const string MutexName = @"Local\IdleCare.MaintenanceHistory";
    private static string HistoryPath => Path.Combine(IdleCarePaths.LogDirectory, "temizlik-gecmisi.jsonl");

    public static void Append(MaintenanceResult result, string? status = null)
    {
        try
        {
            Directory.CreateDirectory(IdleCarePaths.LogDirectory);
            var entry = new MaintenanceHistoryEntry(
                DateTimeOffset.Now,
                status ?? (result.SafetyStopped ? "Güvenlik için durduruldu" : result.SummaryLines.Any(line => line.Contains("|W|") || line.Contains("|E|")) ? "Uyarılarla tamamlandı" : "Tamamlandı"),
                result.DeletedFiles,
                result.ReclaimedBytes,
                result.SkippedFiles,
                result.SummaryForLanguage("tr-TR"),
                result.SummaryLines.Where(line => line.Contains("|W|") || line.Contains("|E|") || line.StartsWith("Uygulamalar|S|", StringComparison.Ordinal)).Select(line => line.Split('|', 3).Last()).Concat(result.SkipDetails).Concat(result.Details).Distinct().Take(250).ToArray());
            WithLock(() =>
            {
                var existing = ReadRawEntries();
                if (existing.Count == 0)
                    existing.AddRange(ReadLegacyLogEntries().Reverse().Select(entry => JsonSerializer.Serialize(entry)));
                existing.Add(JsonSerializer.Serialize(entry));
                var retained = existing.TakeLast(MaximumEntries).ToList();
                while (retained.Count > 1 && Encoding.UTF8.GetByteCount(string.Join(Environment.NewLine, retained)) > MaximumBytes)
                    retained.RemoveAt(0);
                var temporary = HistoryPath + ".tmp";
                File.WriteAllLines(temporary, retained, Encoding.UTF8);
                File.Move(temporary, HistoryPath, overwrite: true);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.HistoryWarning = "Temizlik geçmişi kaydedilemedi.";
            result.Details.Add(result.HistoryWarning + " " + ex.Message);
        }
    }

    public static IReadOnlyList<MaintenanceHistoryEntry> ReadLatest(int maximum = 200)
    {
        try
        {
            if (!File.Exists(HistoryPath)) return ReadLegacyLogEntries().Take(Math.Clamp(maximum, 1, MaximumEntries)).ToArray();
            var rows = File.ReadLines(HistoryPath, Encoding.UTF8)
                .Select(line =>
                {
                    try { return JsonSerializer.Deserialize<MaintenanceHistoryEntry>(line); }
                    catch (JsonException) { return null; }
                })
                .Where(entry => entry is { Summary: not null, Status: not null, Details: not null })
                .Cast<MaintenanceHistoryEntry>()
                .Reverse()
                .OrderByDescending(entry => entry.At)
                .Take(Math.Clamp(maximum, 1, MaximumEntries))
                .ToArray();
            return rows.Length == 0 ? ReadLegacyLogEntries().Take(Math.Clamp(maximum, 1, MaximumEntries)).ToArray() : rows;
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static IReadOnlyList<MaintenanceHistoryEntry> ReadLegacyLogEntries()
    {
        var logPath = Path.Combine(IdleCarePaths.LogDirectory, "idlecare.log");
        if (!File.Exists(logPath)) return [];
        try
        {
            return File.ReadLines(logPath, Encoding.UTF8)
                .Where(line => line.Contains("dosya kaldırıldı", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("Bakım geri yükleme noktası oluşturulamadığı için durduruldu", StringComparison.OrdinalIgnoreCase))
                .TakeLast(200)
                .Reverse()
                .Select(line => new MaintenanceHistoryEntry(DateTimeOffset.MinValue, "Önceki kayıt", -1, 0, -1,
                    line.Trim(), [line.Trim()], Legacy: true))
                .ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static List<string> ReadRawEntries()
    {
        if (!File.Exists(HistoryPath)) return [];
        return File.ReadLines(HistoryPath, Encoding.UTF8).Where(line => !string.IsNullOrWhiteSpace(line)).TakeLast(MaximumEntries).ToList();
    }

    private static void WithLock(Action action)
    {
        using var mutex = new Mutex(false, MutexName);
        var ownsMutex = false;
        try { ownsMutex = mutex.WaitOne(TimeSpan.FromSeconds(15)); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) throw new IOException("Geçmiş kilidi alınamadı.");
        try { action(); }
        finally { mutex.ReleaseMutex(); }
    }
}
