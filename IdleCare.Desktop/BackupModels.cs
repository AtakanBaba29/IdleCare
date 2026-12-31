using System.Text.Json.Serialization;

namespace IdleCare.Desktop;

public sealed class BackupOptions
{
    // Legacy profiles can omit the entire Backup section. Once present,
    // missing fields must never silently grant cleanup or change retention.
    [JsonRequired] public bool Enabled { get; set; }
    [JsonRequired] public List<string> Sources { get; set; } = [.. KnownSources];
    [JsonRequired] public string Target { get; set; } = "";
    [JsonRequired] public int Keep { get; set; } = 5;
    internal static readonly string[] KnownSources = ["Desktop", "PublicDesktop", "Documents", "Downloads", "Pictures"];
}

internal enum BackupEntryKind { Local, Cloud, Link }
internal sealed record BackupEntry(string OriginalPath, long Size, string Sha256, string Blob, DateTime? LastWriteTimeUtc = null);
internal sealed record BackupSnapshot(string Id, DateTimeOffset Created, List<BackupEntry> Files, bool Complete = true);
internal sealed record BackupProgress(int Processed, int Total, long BytesCopied);
internal sealed record BackupReport(DateTimeOffset Attempt, DateTimeOffset? LastSuccess,
    List<string> Failed, List<string> Cloud, List<string> Links, int Copied, int Reused, BackupSnapshot? Snapshot = null,
    int? FailedFileCount = null, bool RetentionPaused = false)
{
    internal bool Success => Snapshot is { Complete: true } && Failed.Count == 0 && Cloud.Count == 0;
}
