using System.Text.Json;
using System.Text.Json.Serialization;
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
    bool Legacy = false,
    double? ActiveSeconds = null,
    long? NetBytes = null)
{
    [JsonIgnore]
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
    [JsonIgnore] public string DeletedFilesDisplay => Legacy ? "—" : DeletedFiles.ToString("N0");
    [JsonIgnore] public string ReclaimedSpaceDisplay => Legacy ? "—" : MaintenanceResult.FormatBytes(ReclaimedBytes);
    [JsonIgnore] public string NetDisplay => Legacy ? "—" : DiskSpaceSnapshot.Format(NetBytes);
    [JsonIgnore] public string SkippedFilesDisplay => Legacy ? "—" : SkippedFiles.ToString("N0");
}

internal sealed record MaintenanceReport(int Completed, long Bytes, int Measured, int Sessions, TimeSpan Active,
    long? NetBytes, int NetSessions)
{
    internal static MaintenanceReport Create(IEnumerable<MaintenanceHistoryEntry> records, DateTimeOffset now)
    {
        var rows = records.Where(r => !r.Legacy && r.At <= now && now - r.At < TimeSpan.FromDays(30)).ToArray();
        var measured = rows.Where(r => r.ActiveSeconds is > 0 and <= 2592000).ToArray();
        var net = rows.Where(r => r.NetBytes.HasValue).ToArray();
        return new(rows.Count(r => r.Status is "Tamamlandı" or "Uyarılarla tamamlandı"),
            (long)Math.Min(long.MaxValue, rows.Sum(r => (decimal)Math.Max(0, r.ReclaimedBytes))),
            measured.Length, rows.Length, TimeSpan.FromSeconds(Math.Round(measured.Sum(r => r.ActiveSeconds!.Value))),
            net.Length == 0 ? null : (long)Math.Clamp(net.Sum(r => (decimal)r.NetBytes!.Value), long.MinValue, long.MaxValue),
            net.Length);
    }
}

internal static class MaintenanceHistoryStore
{
    private const int MaximumEntries = 500;
    private const string MutexName = @"Local\IdleCare.MaintenanceHistory";
    private static string HistoryPath => Path.Combine(IdleCarePaths.LogDirectory, "temizlik-gecmisi.jsonl");

    internal static MaintenanceHistoryEntry CreateEntry(MaintenanceResult result, string? status = null)
    {
        var details = result.SummaryLines
            .Where(line => MaintenanceResult.SummaryLevel(line) is 'W' or 'E' || line.StartsWith("Uygulamalar|S|", StringComparison.Ordinal))
            .Select(line => line.Split('|', 3).Last())
            .Concat(result.SkipDetails).Concat(result.Details).Distinct().Take(250);
        return new MaintenanceHistoryEntry(
            DateTimeOffset.Now,
            status ?? (result.Outcome switch
            {
                "Completed" => "Tamamlandı",
                "Warnings" => "Uyarılarla tamamlandı",
                "Failed" => "Başarısız",
                "Cancelled" => "İptal edildi",
                "SafetyStopped" => "Güvenlik için durduruldu",
                "RestartRequired" => "Yeniden başlatma bekleniyor.",
                _ => "Durum belirlenemedi"
            }),
            result.DeletedFiles,
            result.ReclaimedBytes,
            result.SkippedFiles,
            result.SummaryForLanguage("tr-TR"),
            HistoryFile.LimitDetails(details).ToArray(),
            ActiveSeconds: result.ActiveSeconds > 0 ? result.ActiveSeconds : null, NetBytes: result.NetBytes);
    }

    public static void Append(MaintenanceResult result, string? status = null)
    {
        try
        {
            Directory.CreateDirectory(IdleCarePaths.LogDirectory);
            var entry = CreateEntry(result, status);
            HistoryFile.WithLock(MutexName, () =>
            {
                var existing = HistoryFile.ReadNewest(HistoryPath)
                    .Where(line => ParseEntry(line) is not null).Take(MaximumEntries - 1).ToList();
                if (existing.Count == 0)
                    existing.AddRange(ReadLegacyLogEntries().Select(old => JsonSerializer.Serialize(old)));
                HistoryFile.Replace(HistoryPath, existing.Prepend(JsonSerializer.Serialize(entry)), MaximumEntries);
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
            var rows = HistoryFile.ReadNewest(HistoryPath)
                .Select(ParseEntry).OfType<MaintenanceHistoryEntry>()
                .OrderByDescending(entry => entry.At)
                .Take(Math.Clamp(maximum, 1, MaximumEntries))
                .ToArray();
            return rows.Length == 0 ? ReadLegacyLogEntries().Take(Math.Clamp(maximum, 1, MaximumEntries)).ToArray() : rows;
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    private static MaintenanceHistoryEntry? ParseEntry(string line)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<MaintenanceHistoryEntry>(line);
            return entry is { Summary: not null, Status: not null, Details: not null }
                && !entry.Details.Any(detail => detail is null) ? entry : null;
        }
        catch (JsonException) { return null; }
    }

    private static IReadOnlyList<MaintenanceHistoryEntry> ReadLegacyLogEntries()
    {
        var logPath = Path.Combine(IdleCarePaths.LogDirectory, "idlecare.log");
        var entries = new List<MaintenanceHistoryEntry>();
        foreach (var path in new[] { logPath, logPath + ".1" })
        {
            if (entries.Count == 200) break;
            try
            {
                entries.AddRange(File.ReadLines(path, Encoding.UTF8)
                    .Where(line => line.Contains("dosya kaldırıldı", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Bakım geri yükleme noktası oluşturulamadığı için durduruldu", StringComparison.OrdinalIgnoreCase))
                    .TakeLast(200 - entries.Count)
                    .Reverse()
                    .Select(line => HistoryFile.LimitDetail(line.Trim()))
                    .Select(line => new MaintenanceHistoryEntry(DateTimeOffset.MinValue, "Önceki kayıt", -1, 0, -1,
                        line, [line], Legacy: true)));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return entries;
    }
}
