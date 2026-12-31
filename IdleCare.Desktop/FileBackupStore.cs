using System.Buffers;
using System.Security.Cryptography;

namespace IdleCare.Desktop;

internal static partial class FileBackupStore
{
    internal const string FolderName = "IdleCare-FileBackups";
    private const string InvalidVault = "Yedek hedefi doğrulanamadı.";
    private const string InvalidData = "Dosya doğrulanamadı.";
    private const string UnsafeLocation = "Bağlantılı veya bulut konumu kullanılamıyor.";
    private const string Overlap = "Yedek hedefi kaynak klasörle çakışıyor.";
    private const string NoSpace = "Yedek için yeterli boş alan yok.";
    private const string SourceDenied = "Kaynak dosya veya klasör için okuma izni yok.";

    // The test environment never creates real shadow copies or accesses the user's receipt store.
    internal sealed record BackupIO(string State, Func<string, long> FreeBytes,
        Func<string, BackupEntryKind> Classify, Func<string, CancellationToken, FileStream> Locked,
        Action<string>? DuringCopy = null);

    internal static BackupReport Run(BackupOptions options, CancellationToken token, Action<BackupProgress>? progress = null)
    {
        using var snapshots = new BackupSnapshots();
        var report = RunCore(options, token, progress, new(IdleCarePaths.UserStateDirectory, BackupWindows.FreeBytes,
            BackupWindows.Classify, snapshots.Open));
        snapshots.Release(report.Failed.Add);
        return report;
    }

    internal static List<BackupSnapshot> List(BackupOptions options) =>
        ListCore(options, IdleCarePaths.UserStateDirectory);

    internal static void Restore(BackupOptions options, BackupSnapshot snapshot, BackupEntry entry, string destination,
        bool overwrite, CancellationToken token) =>
        RestoreCore(options, snapshot, entry, destination, overwrite, token, IdleCarePaths.UserStateDirectory);

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidOperationException or InvalidDataException or ArgumentException or NotSupportedException or
        System.Security.SecurityException or JsonException or OverflowException or System.Runtime.InteropServices.COMException;

    private static string Full(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\.\") || path.StartsWith(@"\\?\"))
            throw new IOException(UnsafeLocation);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool Within(string path, string root)
    {
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // Inspect parents before a child, so even metadata access cannot descend through a junction.
    private static BackupEntryKind CheckChain(string path, Func<string, BackupEntryKind> classify, bool create = false)
    {
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            BackupEntryKind kind;
            try { kind = classify(current); }
            catch (Exception ex) when (create && ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Directory.CreateDirectory(current);
                kind = classify(current);
            }
            if (kind != BackupEntryKind.Local) return kind;
        }
        return BackupEntryKind.Local;
    }

    private static void RequireLocal(string path, bool create = false)
    {
        if (CheckChain(path, BackupWindows.Classify, create) != BackupEntryKind.Local)
            throw new IOException(UnsafeLocation);
    }

    private sealed record Candidate(string Path, long Size, DateTime Modified);
    internal static BackupReport RunCore(BackupOptions options, CancellationToken token, Action<BackupProgress>? progress, BackupIO io)
    {
        var started = DateTimeOffset.UtcNow;
        var failed = new List<string>();
        var cloud = new List<string>();
        var links = new List<string>();
        var candidates = new List<Candidate>();
        // NTFS directories and UNC shares can contain distinct case-only names.
        // De-duplicate identical paths, and let the content hash de-duplicate bytes.
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<BackupEntry>();
        int copied = 0, reused = 0;
        int? totalLocalFiles = null;
        int unreadableFiles = 0;
        bool retentionPaused = false;
        long bytes = 0;
        BackupSnapshot? published = null;
        DateTimeOffset? last = null;
        void Report(long inflight = 0) => progress?.Invoke(new(files.Count, candidates.Count, bytes + inflight));
        void Fail(string path, Exception ex, bool reading = false) => failed.Add(path + " · " +
            (ex is UnauthorizedAccessException ? (reading ? SourceDenied : BackupCoordinator.AccessNote) : ex.Message));

        void Scan(string root)
        {
            var queue = new Stack<string>();
            queue.Push(root);
            while (queue.TryPop(out var path))
            {
                token.ThrowIfCancellationRequested();
                if (!visited.Add(path)) continue;
                try
                {
                    var kind = path == root ? CheckChain(path, io.Classify) : io.Classify(path);
                    if (kind == BackupEntryKind.Link)
                    {
                        links.Add(path);
                        if (path == root) failed.Add(path + " · " + UnsafeLocation);
                        continue;
                    }
                    if (kind == BackupEntryKind.Cloud) { cloud.Add(path); continue; }
                    var attributes = File.GetAttributes(path);
                    if (attributes.HasFlag(FileAttributes.Directory))
                    {
                        foreach (var item in Directory.EnumerateFileSystemEntries(path))
                        {
                            token.ThrowIfCancellationRequested();
                            queue.Push(item);
                        }
                        continue;
                    }
                    if (path == root) throw new DirectoryNotFoundException(path);
                    if (attributes.HasFlag(FileAttributes.Encrypted))
                    {
                        unreadableFiles++;
                        throw new IOException("Şifreli dosya kopyalanmadı.");
                    }
                    var file = new FileInfo(path);
                    candidates.Add(new(path, file.Length, file.LastWriteTimeUtc));
                }
                catch (Exception ex) when (Expected(ex)) { Fail(path, ex, reading: true); }
            }
        }

        try
        {
            token.ThrowIfCancellationRequested();
            var vault = new Vault(options, io.State);
            if (options.Sources is not { Count: > 0 }) throw new IOException("Kaynak klasör seçilmedi.");
            foreach (var source in options.Sources)
            {
                string path;
                try { path = Full(BackupWindows.ResolveSource(source)); }
                catch (Exception ex) when (Expected(ex)) { Fail(source, ex, reading: true); continue; }
                if (Within(vault.Root, path) || Within(path, vault.Root) || Within(vault.Receipts, path))
                    throw new IOException(Overlap);
                Scan(path);
            }
            // A directory that could not be enumerated may hide any number of files.
            // Do not turn one inaccessible folder or a disk error into "1 file".
            if (failed.Count == unreadableFiles) totalLocalFiles = candidates.Count + unreadableFiles;
            if (candidates.Count == 0)
            {
                // An empty tree (including a disconnected sync root) must never
                // replace the last recoverable version or authorize cleanup.
                if (failed.Count == 0 && cloud.Count == 0)
                    failed.Add("Yedeklenecek yerel dosya bulunamadı. Önceki yedekler korundu.");
                return new(started, last, failed, cloud, links, copied, reused, FailedFileCount: totalLocalFiles);
            }

            using var guard = vault.OpenWriter();
            var previous = vault.ReadAll(forWriting: true);
            retentionPaused = vault.HasUnreadableVersions;
            last = previous.FirstOrDefault(s => s.Complete)?.Created;
            var known = previous.SelectMany(s => s.Files).DistinctBy(f => f.Sha256).ToDictionary(f => f.Sha256);
            var verified = new Dictionary<string, VerifiedBlob>();
            var pending = new List<(Candidate Source, string Hash)>();
            var unique = new HashSet<string>();
            long required = 65536;
            Report();
            foreach (var source in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var hash = "";
                    WithSource(source, io, token, input =>
                        hash = Transfer(input, null, source.Size, token, sourceRead: true));
                    required = checked(required + source.Path.Length * 6L + 512);
                    if (!verified.ContainsKey(hash) && known.TryGetValue(hash, out var old) && old.Size == source.Size)
                    {
                        if (vault.Matches(old, token)) verified.Add(hash, vault.InspectBlob(old));
                        else known.Remove(hash);
                    }
                    if (verified.TryGetValue(hash, out var blob))
                    {
                        files.Add(new(source.Path, source.Size, hash, blob.Name, source.Modified));
                        reused++;
                    }
                    else
                    {
                        if (unique.Add(hash)) required = checked(required + source.Size + 4096);
                        pending.Add((source, hash));
                    }
                }
                catch (Exception ex) when (Expected(ex)) { Fail(source.Path, ex); }
                Report();
            }
            if (io.FreeBytes(vault.Root) < required) throw new IOException(NoSpace);
            var created = new List<BackupEntry>();
            try
            {
                foreach (var (source, hash) in pending)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (!verified.TryGetValue(hash, out var blob))
                        {
                            var data = new BackupEntry(source.Path, source.Size, hash, Guid.NewGuid().ToString("N") + ".blob", source.Modified);
                            WithSource(source, io, token, input =>
                            {
                                vault.Check();
                                CopyVerified(input, vault.PathFor(data), data, false, token, io.DuringCopy, Report, sourceRead: true);
                            });
                            created.Add(data);
                            blob = vault.InspectBlob(data);
                            verified.Add(hash, blob);
                            copied++;
                            bytes += source.Size;
                        }
                        else reused++;
                        files.Add(new(source.Path, source.Size, hash, blob.Name, source.Modified));
                        Report();
                    }
                    catch (Exception ex) when (Expected(ex)) { Fail(source.Path, ex); }
                }

                token.ThrowIfCancellationRequested();
                if (files.Count != 0)
                {
                    var now = DateTimeOffset.UtcNow;
                    var id = now.ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture)
                        + "-" + Guid.NewGuid().ToString("N");
                    var snapshot = new BackupSnapshot(id, now, files, failed.Count == 0 && cloud.Count == 0);
                    vault.Publish(snapshot, verified, token);
                    published = snapshot;
                    if (published.Complete) last = published.Created;
                    try { vault.Prune(previous, published, Math.Max(1, options.Keep), token); }
                    catch (Exception ex) when (Expected(ex)) { Fail("Eski yedekler temizlenemedi.", ex); }
                }
            }
            finally
            {
                if (published is null)
                    foreach (var entry in created) vault.Discard(entry);
            }
        }
        catch (Exception ex) when (Expected(ex)) { Fail(options.Target, ex); }
        return new(started, last, failed, cloud, links, copied, reused, published,
            totalLocalFiles - (published?.Files.Count ?? 0), retentionPaused);
    }

    private sealed class SourceLocked(IOException error) : IOException(error.Message, error);

    // A byte-range lock can allow opening the file but reject a later read.
    // Only the source open and source read can trigger the single snapshot retry.
    private static void WithSource(Candidate source, BackupIO io, CancellationToken token, Action<FileStream> process)
    {
        FileStream Open(bool snapshot)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (CheckChain(source.Path, io.Classify) != BackupEntryKind.Local ||
                    (File.GetAttributes(source.Path) & FileAttributes.Encrypted) != 0)
                    throw new IOException(UnsafeLocation);
                return snapshot ? io.Locked(source.Path, token) : BackupWindows.OpenLocal(source.Path);
            }
            catch (UnauthorizedAccessException ex) { throw new IOException(SourceDenied, ex); }
            catch (IOException ex) when (!snapshot && (ex.HResult & 0xffff) is 32 or 33) { throw new SourceLocked(ex); }
        }
        try
        {
            using var input = Open(false);
            process(input);
        }
        catch (SourceLocked)
        {
            using var input = Open(true);
            process(input);
        }
    }

    private static string Transfer(Stream input, Stream? output, long expected, CancellationToken token,
        Action<long>? copying = null, bool sourceRead = false)
    {
        if (input.Length != expected) throw new IOException(InvalidData);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long total = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int count;
                try { count = input.Read(buffer, 0, buffer.Length); }
                catch (IOException ex) when (sourceRead && (ex.HResult & 0xffff) is 32 or 33) { throw new SourceLocked(ex); }
                catch (UnauthorizedAccessException ex) when (sourceRead) { throw new IOException(SourceDenied, ex); }
                if (count == 0) break;
                if ((total += count) > expected) throw new IOException(InvalidData);
                hash.AppendData(buffer, 0, count);
                output?.Write(buffer, 0, count);
                copying?.Invoke(total);
            }
            if (total != expected) throw new IOException(InvalidData);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static void CopyVerified(Stream input, string path, BackupEntry data, bool overwrite,
        CancellationToken token, Action<string>? duringCopy = null, Action<long>? progress = null, bool sourceRead = false)
    {
        var parent = Path.GetDirectoryName(path)!;
        var temp = Path.Combine(parent, ".idlecare-" + Guid.NewGuid().ToString("N") + ".part");
        var owned = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                if (Transfer(input, output, data.Size, token, n =>
                    { duringCopy?.Invoke(path); progress?.Invoke(n); }, sourceRead) != data.Sha256)
                    throw new IOException(InvalidData);
                output.Flush(true);
            }
            using (var verification = BackupWindows.OpenLocal(temp))
                if (Transfer(verification, null, data.Size, token) != data.Sha256) throw new IOException(InvalidData);
            token.ThrowIfCancellationRequested();
            RequireLocal(parent);
            if (data.LastWriteTimeUtc is { } modified)
                File.SetLastWriteTimeUtc(temp, modified);
            File.Move(temp, path, overwrite);
            owned = false;
        }
        finally
        {
            if (owned) try { RequireLocal(parent); File.Delete(temp); } catch (Exception ex) when (Expected(ex)) { }
        }
    }
}
