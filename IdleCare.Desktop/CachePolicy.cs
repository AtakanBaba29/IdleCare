using System.Security.Cryptography;
using System.Text;

namespace IdleCare.Desktop;

// One bounded snapshot per cleanup. Never open a path from the saved data.
internal sealed class CachePolicy
{
    private const int Limit = 256;
    private const long MinBytes = 10L * 1024 * 1024;
    private sealed record Observation(DateTimeOffset At, long Bytes, int Returns);
    private readonly Dictionary<string, Observation> _records = new();
    private readonly string _file;
    private readonly bool _manual;
    private readonly DateTimeOffset _now;
    private bool _changed;

    private CachePolicy(string directory, bool manual, DateTimeOffset now)
    {
        _file = Path.Combine(directory, "cache-activity.json");
        _manual = manual;
        _now = now;
    }

    private static string Key(string folder) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant())));

    internal static CachePolicy Load(string directory, bool manual, DateTimeOffset now)
    {
        var policy = new CachePolicy(directory, manual, now);
        try
        {
            var file = new FileInfo(policy._file);
            if (!file.Exists || file.Length > 128 * 1024) return policy;
            var rows = JsonSerializer.Deserialize<Dictionary<string, Observation>>(File.ReadAllBytes(file.FullName));
            if (rows is null) return policy;
            foreach (var (key, value) in rows.Take(Limit))
                if (key.Length == 64 && key.All(Uri.IsHexDigit) && value is { Bytes: >= MinBytes, Returns: >= 0 and <= 2 }
                    && value.At <= now && now - value.At < TimeSpan.FromDays(7))
                    policy._records[key] = value;
                else policy._changed = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return policy;
    }

    internal bool ShouldDefer(string path) => !_manual && _records.GetValueOrDefault(Key(path)) is { Returns: 2 };

    internal void Record(string path, long bytes)
    {
        var key = Key(path);
        var prior = _records.GetValueOrDefault(key);
        if (prior is { Returns: 2 }) return; // A manual pass leaves the existing automatic hold intact.
        if (bytes < MinBytes)
        {
            _changed |= _records.Remove(key);
            return;
        }
        var rapid = prior != null && _now > prior.At && _now - prior.At <= TimeSpan.FromHours(48)
            && bytes >= prior.Bytes * 0.75m;
        _records[key] = new(_now, bytes, rapid ? prior!.Returns + 1 : 0);
        _changed = true;
    }

    internal void Save()
    {
        if (!_changed) return;
        var temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var rows = _records.OrderByDescending(item => item.Value.Returns)
                .ThenByDescending(item => item.Value.At).ThenByDescending(item => item.Value.Bytes)
                .Take(Limit).ToDictionary();
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(rows));
            File.Move(temporary, _file, true);
            _changed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
