using System.Security.Cryptography;
using System.Text;

namespace IdleCare.Desktop;

internal static class BackupCoordinator
{
    internal const string RestoreNote = "Sistem geri yükleme noktaları kişisel dosyalarınızı yedeklemez. Haziran 2025 güvenlik güncellemesiyle Windows 11 24H2 ve sonraki sürümlerde bu noktalar en fazla 60 gün saklanır.";
    internal const string AccessNote = "Yazma izni yok. Windows Güvenliği’nde Koruma geçmişini kontrol edin. Denetimli klasör erişimi engellediyse farklı bir hedef seçin.";
    internal const string FailedNote = "Dosya yedeği eksik. İndirilenler ve Geri Dönüşüm Kutusu temizliği engellendi.";
    internal const string VerifiedNote = "Dosya yedeği doğrulandı.";
    internal const string RetentionNote = "Eski bir yedek kaydı doğrulanamadı. Otomatik silme duraklatıldı. Yedek sayısı belirlediğiniz sınırı aşabilir.";
    internal const string ReportError = "Yedek raporu kaydedilemedi.";

    // A remote share can contain two distinct folders differing only by case.
    internal static string TargetKey(string target, bool legacy = false)
    {
        var id = SHA256.HashData(Encoding.UTF8.GetBytes(legacy ? target.ToUpperInvariant() : target));
        return (legacy ? "" : "v2-") + Convert.ToHexString(id);
    }

    // Old summaries contain no target identity. Only a new report can safely replace them.
    private static string ReportPath(BackupOptions options, string state) =>
        Path.Combine(state, "backup-last-" + TargetKey(options.Target) + ".json");

    internal static BackupReport? ReadReport(BackupOptions options, string? state = null)
    {
        if (string.IsNullOrWhiteSpace(options.Target)) return null;
        try
        {
            using var file = new FileStream(ReportPath(options, state ?? IdleCarePaths.UserStateDirectory),
                FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var report = JsonSerializer.Deserialize<BackupReport>(file);
            return report is { Failed: not null, Cloud: not null, Links: not null } ? report : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static BackupReport Run(BackupOptions options, CancellationToken token, Action<BackupProgress>? progress)
    {
        var now = DateTimeOffset.UtcNow;
        BackupReport report;
        try
        {
            report = FileBackupStore.Run(options, token, progress);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            report = new(now, null, [ex is UnauthorizedAccessException ? AccessNote : ex.Message], [], [], 0, 0);
        }
        return Record(options, report, IdleCarePaths.UserStateDirectory);
    }

    internal static BackupReport Record(BackupOptions options, BackupReport report, string state)
    {
        if (report.LastSuccess is null && !report.Success)
            report = report with { LastSuccess = ReadReport(options, state)?.LastSuccess };
        var path = ReportPath(options, state);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(state);
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, report with { Snapshot = null });
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.Failed.Add(ReportError);
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return report;
    }
}

// Permission to delete belongs only to this run. It is never loaded from a previous
// status report or a resume checkpoint.
internal sealed class BackupGuard(BackupOptions options, string? state = null)
{
    private BackupSnapshot? _snapshot;
    private Dictionary<string, BackupEntry>? _files;

    internal void Accept(BackupReport report)
    {
        _snapshot = report.Success ? report.Snapshot : null;
        _files = null;
    }

    internal bool AllowsCleanup(bool downloads, CancellationToken token = default)
    {
        if (!options.Enabled) return true;
        if (_snapshot == null || downloads && !options.Sources.Contains("Downloads")) return false;
        token.ThrowIfCancellationRequested();
        return FileBackupStore.Available(options, _snapshot, state ?? IdleCarePaths.UserStateDirectory, token);
    }

    // A download may have arrived or been edited after the copy, including a
    // same-size edit with a preserved timestamp. Never delete it on an old receipt.
    internal bool MatchesDownload(string path, CancellationToken token)
    {
        if (!options.Enabled) return true;
        if (_snapshot == null || !options.Sources.Contains("Downloads")) return false;
        _files ??= _snapshot.Files.ToDictionary(f => f.OriginalPath, StringComparer.Ordinal);
        if (!_files.TryGetValue(path, out var entry) || BackupWindows.Classify(path) != BackupEntryKind.Local)
            return false;
        using var input = BackupWindows.OpenLocal(path);
        if (input.Length != entry.Size) return false;
        var hash = SHA256.HashDataAsync(input, token).AsTask().GetAwaiter().GetResult();
        return Convert.ToHexString(hash).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)
            && FileBackupStore.MatchesCopy(options, entry, token, state ?? IdleCarePaths.UserStateDirectory);
    }
}
