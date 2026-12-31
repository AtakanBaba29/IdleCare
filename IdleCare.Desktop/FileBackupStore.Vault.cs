using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace IdleCare.Desktop;

internal static partial class FileBackupStore
{
    private static bool ValidId(string? id) =>
        id != null && Regex.IsMatch(id, @"\A[0-9]{8}-[0-9]{6}-[0-9]{7}-[a-f0-9]{32}\z");

    private static bool ValidBlob(string? blob) =>
        blob != null && Regex.IsMatch(blob, @"\A[a-f0-9]{32}\.blob\z");

    private readonly record struct VerifiedBlob(string Name, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc);

    internal static bool Available(BackupOptions options, BackupSnapshot snapshot, string state, CancellationToken token = default)
    {
        if (!snapshot.Complete) return false;
        try
        {
            var vault = new Vault(options, state);
            var version = vault.Read(snapshot.Id);
            if (!version.Complete || version.Files.Count == 0) return false;
            vault.CheckData(version, token);
            return true;
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    // The cleanup guard binds the requested entry to this run. Re-read the target
    // immediately before allowing removal of the original download.
    internal static bool MatchesCopy(BackupOptions options, BackupEntry entry, CancellationToken token, string state)
    {
        try
        {
            var vault = new Vault(options, state);
            vault.Check();
            return vault.Matches(entry, token);
        }
        catch (Exception ex) when (Expected(ex)) { return false; }
    }

    internal static List<BackupSnapshot> ListCore(BackupOptions options, string state)
    {
        var vault = new Vault(options, state);
        return vault.ReadAll();
    }

    internal static void RestoreCore(BackupOptions options, BackupSnapshot snapshot, BackupEntry entry,
        string destination, bool overwrite, CancellationToken token, string state, Action<string>? duringCopy = null)
    {
        token.ThrowIfCancellationRequested();
        new RestoreSession(options, snapshot.Id, state).Restore(entry, destination, overwrite, token, duringCopy);
    }

    // Verify the selected manifest once for the batch. Recheck the volume and
    // each file's bytes at the time of the copy, even when restoring thousands.
    internal sealed class RestoreSession
    {
        private readonly Vault _vault;
        private readonly HashSet<BackupEntry> _files;

        internal RestoreSession(BackupOptions options, string id, string? state = null)
        {
            _vault = new Vault(options, state ?? IdleCarePaths.UserStateDirectory);
            _files = _vault.Read(id).Files.ToHashSet();
        }

        internal void Restore(BackupEntry entry, string destination, bool overwrite,
            CancellationToken token, Action<string>? duringCopy = null)
        {
            token.ThrowIfCancellationRequested();
            if (!_files.Contains(entry)) throw new InvalidDataException(InvalidVault);
            _vault.Check();
            RestoreVerified(_vault, entry, destination, overwrite, token, duringCopy);
        }
    }

    private static void RestoreVerified(Vault vault, BackupEntry entry, string destination, bool overwrite,
        CancellationToken token, Action<string>? duringCopy)
    {
        destination = Full(destination);
        if (Within(destination, Path.GetDirectoryName(vault.Root)!) || Within(destination, Path.GetDirectoryName(vault.Receipts)!) ||
            destination[Path.GetPathRoot(destination)!.Length..].Contains(':'))
            throw new IOException(UnsafeLocation);
        var parent = Path.GetDirectoryName(destination) ?? throw new IOException(UnsafeLocation);
        RequireLocal(parent, create: true);
        try
        {
            RequireLocal(destination);
            if (!overwrite) throw new IOException("Dosya zaten var.");
        }
        catch (FileNotFoundException) { }
        using var source = BackupWindows.OpenLocal(vault.PathFor(entry));
        CopyVerified(source, destination, entry, overwrite, token, duringCopy);
    }

    private sealed class Vault
    {
        private readonly string _target;
        private readonly string _directory;
        private readonly string _legacyReceipts;
        internal string Root { get; }
        internal string Receipts { get; }
        internal bool HasUnreadableVersions { get; private set; }

        internal Vault(BackupOptions options, string state)
        {
            _target = options.Target;
            if (string.IsNullOrWhiteSpace(_target)) throw new IOException(InvalidVault);
            _directory = Full(BackupWindows.ResolveTarget(_target));
            if (_directory.Split('\\').Any(part => part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                part.Equals(FolderName, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(UnsafeLocation);
            Root = Path.Combine(_directory, FolderName, WindowsContext.CurrentUserSid());
            var index = Path.Combine(Full(state), "BackupReceipts");
            Receipts = Path.Combine(index, BackupCoordinator.TargetKey(_target));
            _legacyReceipts = Path.Combine(index, BackupCoordinator.TargetKey(_target, legacy: true));
        }

        internal void Check()
        {
            if (!Full(BackupWindows.ResolveTarget(_target)).Equals(_directory, StringComparison.OrdinalIgnoreCase))
                throw new IOException(InvalidVault);
            RequireLocal(Root);
            RequireLocal(Directory.Exists(Receipts) ? Receipts : _legacyReceipts);
        }

        internal FileStream OpenWriter()
        {
            RequireLocal(_directory);
            RequireLocal(Root, create: true);
            RequireLocal(Receipts, create: true);
            // This lock is deliberately local. No trust or write permissions are needed on the
            // network for the lock itself, and the server cannot inject records for pruning.
            // During migration use the same lock as the writers of the old index.
            var locks = Directory.Exists(_legacyReceipts) ? _legacyReceipts : Receipts;
            RequireLocal(locks);
            var lockPath = Path.Combine(locks, "writer.lock");
            if (File.Exists(lockPath)) RequireLocal(lockPath);
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        internal string PathFor(BackupEntry entry)
        {
            if (!ValidBlob(entry.Blob)) throw new InvalidDataException(InvalidVault);
            return Path.Combine(Root, entry.Blob);
        }

        private string Receipt(string id) => Path.Combine(Receipts, id + ".sha256");
        private string Manifest(string id) => Path.Combine(Root, id + ".json");

        internal BackupSnapshot Read(string id)
        {
            if (!ValidId(id))
                throw new InvalidDataException(InvalidVault);
            Check();
            // A USB or network share alone cannot instruct retention or restoration.
            var receipt = Receipt(id);
            if (!File.Exists(receipt))
            {
                RequireLocal(_legacyReceipts);
                receipt = Path.Combine(_legacyReceipts, id + ".sha256");
            }
            using var proof = BackupWindows.OpenLocal(receipt);
            using var file = BackupWindows.OpenLocal(Manifest(id));
            if (proof.Length != 32) throw new InvalidDataException(InvalidVault);
            Span<byte> expected = stackalloc byte[32];
            proof.ReadExactly(expected);
            if (!SHA256.HashData(file).AsSpan().SequenceEqual(expected)) throw new InvalidDataException(InvalidVault);
            file.Position = 0;
            var snapshot = JsonSerializer.Deserialize<BackupSnapshot>(file);
            if (snapshot is not { Files: not null } || snapshot.Id != id) throw new InvalidDataException(InvalidVault);
            return snapshot;
        }

        internal List<BackupSnapshot> ReadAll(bool forWriting = false)
        {
            var versions = new List<BackupSnapshot>();
            foreach (var directory in new[] { Receipts, _legacyReceipts })
            {
                if (!Directory.Exists(directory)) continue;
                Check();
                RequireLocal(directory);
                foreach (var path in Directory.EnumerateFiles(directory, "*.sha256"))
                {
                    var id = Path.GetFileNameWithoutExtension(path);
                    // The legacy index may also describe a sibling folder. Only
                    // import a proof backed by a matching, verified manifest here.
                    if (directory == _legacyReceipts &&
                        (!ValidId(id) || File.Exists(Receipt(id)) || !File.Exists(Manifest(id)))) continue;
                    try { versions.Add(Read(id)); }
                    catch (Exception ex) when (Expected(ex)) { HasUnreadableVersions = true; }
                }
            }
            // A missing or unreadable manifest cannot authorize a restore, reuse
            // or pruning. It must not prevent a fresh independent backup either.
            if (forWriting && !HasUnreadableVersions && Directory.Exists(_legacyReceipts))
            {
                // An old blob could be referenced by versions indexed under another
                // spelling of the same folder. Never reclaim it on incomplete evidence.
                var known = versions.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
                try
                {
                    Check();
                    HasUnreadableVersions = Directory.EnumerateFiles(Root, "*.json")
                        .Select(Path.GetFileNameWithoutExtension).Any(id => ValidId(id) && !known.Contains(id!));
                }
                catch (Exception ex) when (Expected(ex)) { HasUnreadableVersions = true; }
            }
            if (HasUnreadableVersions && versions.Count == 0 && !forWriting) throw new InvalidDataException(InvalidVault);
            return versions.OrderByDescending(v => v.Created).ToList();
        }

        internal bool Matches(BackupEntry entry, CancellationToken token)
        {
            try
            {
                using var input = BackupWindows.OpenLocal(PathFor(entry));
                return Transfer(input, null, entry.Size, token) == entry.Sha256;
            }
            catch (Exception ex) when (Expected(ex)) { return false; }
        }

        internal VerifiedBlob InspectBlob(BackupEntry entry)
        {
            var info = new FileInfo(PathFor(entry));
            if (info.Length != entry.Size ||
                ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 &&
                 BackupWindows.Classify(info.FullName) != BackupEntryKind.Local))
                throw new IOException(InvalidData);
            return new(entry.Blob, info.LastWriteTimeUtc, info.CreationTimeUtc);
        }

        internal void CheckData(BackupSnapshot version, CancellationToken token,
            Dictionary<string, VerifiedBlob>? verified = null)
        {
            foreach (var entry in version.Files.DistinctBy(file => file.Blob))
            {
                token.ThrowIfCancellationRequested();
                var current = InspectBlob(entry);
                // Recheck a changed copy both during publication and when a later
                // maintenance stage requests permission to remove originals.
                var changed = verified != null ? current != verified[entry.Sha256] :
                    current.LastWriteTimeUtc != entry.LastWriteTimeUtc || current.CreationTimeUtc > version.Created.UtcDateTime;
                if (changed && !Matches(entry, token))
                    throw new IOException(InvalidData);
            }
        }

        internal void Publish(BackupSnapshot version, Dictionary<string, VerifiedBlob> verified, CancellationToken token)
        {
            Check();
            var manifest = Manifest(version.Id);
            var staging = manifest + ".part";
            var path = Receipt(version.Id);
            var temp = path + ".part";
            bool ownedStaging = false, ownedProof = false;
            try
            {
                var data = JsonSerializer.SerializeToUtf8Bytes(version);
                var digest = SHA256.HashData(data);
                using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownedStaging = true;
                    stream.Write(data);
                    stream.Flush(true);
                }
                using (var read = BackupWindows.OpenLocal(staging))
                    if (read.Length != data.Length || !SHA256.HashData(read).SequenceEqual(digest))
                        throw new IOException(InvalidData);
                // A receipt is the commit point. Publish it only after the remote copy has been read back.
                using (var proof = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownedProof = true;
                    proof.Write(digest);
                    proof.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                Check();
                CheckData(version, token, verified);
                token.ThrowIfCancellationRequested();
                File.Move(staging, manifest);
                ownedStaging = false;
                File.Move(temp, path);
                ownedProof = false;
            }
            finally
            {
                if (ownedProof) try { RequireLocal(Receipts); File.Delete(temp); } catch (Exception ex) when (Expected(ex)) { }
                if (ownedStaging) try { Check(); File.Delete(staging); } catch (Exception ex) when (Expected(ex)) { }
            }
        }

        internal void Prune(List<BackupSnapshot> previous, BackupSnapshot current, int keep, CancellationToken token)
        {
            if (HasUnreadableVersions || previous.Count < keep) return;
            var retained = previous.Take(keep - 1).Prepend(current).ToList();
            if (!current.Complete && previous.FirstOrDefault(v => v.Complete) is { } last)
                retained.Add(last);
            var live = retained.SelectMany(v => v.Files).Select(f => f.Blob).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in previous.Except(retained))
            {
                token.ThrowIfCancellationRequested();
                Read(old.Id);
                File.Delete(Manifest(old.Id));
                File.Delete(Receipt(old.Id));
            }
            // Only verified data explicitly referenced by retired, locally authenticated manifests.
            // No directory sweeps: unrelated data and foreign backup sets must remain untouched.
            foreach (var entry in previous.SelectMany(v => v.Files).DistinctBy(f => f.Blob))
            {
                token.ThrowIfCancellationRequested();
                if (live.Contains(entry.Blob)) continue;
                Check();
                if (Matches(entry, token)) File.Delete(PathFor(entry));
            }
        }

        internal void Discard(BackupEntry entry)
        {
            try
            {
                Check();
                if (Matches(entry, CancellationToken.None)) File.Delete(PathFor(entry));
            }
            catch (Exception ex) when (Expected(ex)) { }
        }
    }
}
