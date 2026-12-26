namespace IdleCare.Desktop;

internal sealed partial class CacheCleanup
{
    // A completed cleanup may hand off locked shaders to the existing monitor.
    // No arbitrary absolute paths, startup tasks or delete-on-reboot entries.
    internal sealed class ShaderQueue(string directory, string local, string low)
    {
        internal const string FileName = "locked-shaders.json";
        private const int Limit = 256, MaxBytes = 256 * 1024;
        private readonly string _file = Path.Combine(directory, FileName);
        private sealed record Ticket(bool Low, string Relative, Stamp[] Files, DateTimeOffset? QueuedAt = null);
        private sealed record Batch(DateTimeOffset Created, Ticket[] Tickets);
        internal readonly record struct Sweep(int Removed, int OnClose, int Remaining, int Failed);
        private long? _due;
        private int _attempt;

        internal void Refresh(long tick)
        {
            if (File.Exists(_file)) _due ??= tick;
            else { _due = null; _attempt = 0; }
        }

        // The existing monitor owns the wait. Do not run a timer, rescan folders
        // or write anything when no locks are pending.
        internal TimeSpan Poll(long tick, TimeSpan normal, Func<Sweep> process)
        {
            if (_due is not long due) return normal;
            if (tick >= due)
            {
                try
                {
                    if (process().Remaining == 0)
                    {
                        _due = null;
                        _attempt = 0;
                        return normal;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException
                    or ArgumentException or WaitHandleCannotBeOpenedException) { /* busy or unavailable, retry later */ }
                var minutes = _attempt++ switch { 0 => 1, 1 => 5, 2 => 15, _ => 30 };
                _due = due = tick + minutes * 60_000L;
            }
            var untilRetry = TimeSpan.FromMilliseconds(due - tick);
            return untilRetry < normal ? untilRetry : normal;
        }

        internal static ShaderQueue ForUser() => new(IdleCarePaths.UserStateDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"));

        private Pending? Resolve(Ticket ticket, MaintenanceSettings? settings)
        {
            if (ticket is not { Relative.Length: > 0 and <= 512, Files.Length: 1 or 5 }) return null;

            var parts = ticket.Relative.Split('\\');
            if (parts.Length is < 3 or > 6 || parts.Any(part => string.IsNullOrWhiteSpace(part)
                || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                return null;
            var root = ticket.Low ? low : local;
            if (!Path.IsPathFullyQualified(root)) return null;
            var path = Path.Combine(root, ticket.Relative);
            var folder = Path.GetDirectoryName(path)!;
            if (!ticket.Low && ticket.Files.Length == 1 && parts.Length == 4 && ExplorerCache(path))
            {
                if (settings is { KucukResimOnbellegiTemizle: false }) return null;
            }
            else if (settings is { DirectXShaderOnbellegiTemizle: false }) return null;
            else if (ticket.Files.Length == 1)
            {
                if (parts.Length != 3 || !NvidiaShader(path) || ticket.Low && settings is { EkUygulamaOnbellegiTemizle: false })
                    return null;
            }
            else if (parts.Length < 4 || !WebViewShaderFolder(folder) || parts[^1] != BlockNames[0]
                || settings is { EkUygulamaOnbellegiTemizle: false }) return null;

            if (!CleanupScope.CanScan(folder)) return null;
            if (settings != null)
            {
                var cursor = root;
                foreach (var part in parts[..^1])
                {
                    cursor = Path.Combine(cursor, part);
                    if (CleanupScope.SkipAppFolder(cursor, settings)) return null;
                }
            }
            return ticket.Files.Length == 1 ? new("", path, ticket.Files[0]) : new("", path, null, ticket.Files);
        }

        internal List<Pending> Save(IEnumerable<Pending> candidates)
        {
            try
            {
                var tickets = new Dictionary<string, Ticket>(StringComparer.OrdinalIgnoreCase);
                var now = DateTimeOffset.UtcNow;
                var file = new FileInfo(_file);
                if (!CleanupScope.CanScan(directory) || file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return [];
                // A later run may visit different folders. Keep older requests with their
                // original deadlines, but never retain two identities for the same path.
                if (file.Exists && ReadBatch(file, now) is { } previous)
                {
                    foreach (var old in previous.Tickets)
                    {
                        if (Resolve(old, null) is not { } pending) continue;
                        var queued = old.QueuedAt ?? previous.Created;
                        if (Fresh(queued, now)) tickets.TryAdd(pending.Path, old with { QueuedAt = queued });
                    }
                }
                List<Pending> accepted = [];
                bool changed = false;
                foreach (var item in candidates.Take(Limit))
                {
                    if (item.BrowserEligible != null || item.Blocks == null && item.Original == null) continue;
                    bool useLow = item.Path.StartsWith(low + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                    var ticket = new Ticket(useLow, Path.GetRelativePath(useLow ? low : local, item.Path),
                        item.Blocks ?? [item.Original!.Value]);
                    if (!string.Equals(Resolve(ticket, null)?.Path, item.Path, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!tickets.TryGetValue(item.Path, out var prior) && tickets.Count >= Limit) continue;
                    accepted.Add(item);
                    if (prior != null && prior.Files.SequenceEqual(ticket.Files)) continue;
                    tickets[item.Path] = ticket;
                    changed = true;
                }
                if (changed) Write(new(now, tickets.Values.ToArray()));
                return accepted;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
        }

        private void Write(Batch batch)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(batch);
            if (bytes.Length > MaxBytes || !CleanupScope.CanScan(directory)) throw new IOException();
            var temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(bytes);
                File.Move(temporary, _file, true);
            }
            finally { File.Delete(temporary); }
        }

        private static bool Fresh(DateTimeOffset created, DateTimeOffset now) =>
            now >= created && now - created < TimeSpan.FromHours(24);

        private static Batch? ReadBatch(FileInfo file, DateTimeOffset now)
        {
            if (file.Length > MaxBytes) return null;
            try
            {
                var batch = JsonSerializer.Deserialize<Batch>(File.ReadAllBytes(file.FullName));
                return batch is { Tickets.Length: > 0 and <= Limit } && Fresh(batch.Created, now) ? batch : null;
            }
            catch (JsonException) { return null; }
        }

        // The caller holds IdleCare's maintenance lock. Always revalidate the
        // current preferences, folder scope and exact identity on the open handle.
        internal Sweep Process(MaintenanceSettings settings, DateTimeOffset now, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var file = new FileInfo(_file);
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || !CleanupScope.CanScan(directory))
                return default;
            var batch = ReadBatch(file, now);
            if (batch is null)
            {
                File.Delete(_file);
                return default;
            }

            var result = new MaintenanceResult();
            List<Ticket> waiting = [];
            int failed = 0;
            foreach (var ticket in batch.Tickets)
            {
                token.ThrowIfCancellationRequested();
                if (ticket is null || !Fresh(ticket.QueuedAt ?? batch.Created, now)
                    || Resolve(ticket, settings) is not { } pending) continue;
                if (result.Caches.TryClean(pending, result, out var error)) continue;
                if (error is 32 or 33 or 1224) waiting.Add(ticket);
                else if (error is not (2 or 3)) failed += pending.Count;
            }
            if (waiting.Count == 0) File.Delete(_file);
            else if (waiting.Count != batch.Tickets.Length) Write(batch with { Tickets = waiting.ToArray() });
            return new(result.DeletedFiles, result.Caches.OnCloseCount, waiting.Sum(t => t.Files.Length), failed);
        }
    }
}
