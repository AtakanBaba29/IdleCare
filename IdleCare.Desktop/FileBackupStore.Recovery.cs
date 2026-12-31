using System.Text.RegularExpressions;

namespace IdleCare.Desktop;

internal static partial class FileBackupStore
{
    // Recovery after reinstalling Windows or losing the system disk. The selected
    // manifest has no trusted local receipt. Never import it into retention, use
    // its original destinations, overwrite anything, or request elevation.
    internal sealed class RecoverySet
    {
        private readonly string _vault;
        private readonly HashSet<BackupEntry> _files;
        internal BackupSnapshot Snapshot { get; }
        internal string Folder { get; }

        internal RecoverySet(string manifest, string destination)
        {
            manifest = Full(manifest);
            _vault = Path.GetDirectoryName(manifest) ?? throw new IOException(InvalidVault);
            var name = Path.GetFileNameWithoutExtension(manifest);
            if (!Path.GetExtension(manifest).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                !ValidId(name)) throw new InvalidDataException(InvalidVault);
            RequireLocal(manifest);
            using var stream = BackupWindows.OpenLocal(manifest);
            Snapshot = JsonSerializer.Deserialize<BackupSnapshot>(stream) ?? throw new InvalidDataException(InvalidVault);
            if (Snapshot.Id != name || Snapshot.Files is not { Count: > 0 }) throw new InvalidDataException(InvalidVault);
            destination = Full(destination);
            RequireLocal(destination);
            if (CleanupScope.InBackupStore(destination) || Within(destination, _vault)) throw new IOException(UnsafeLocation);
            Folder = Path.Combine(destination, "IdleCare-Restore-" + Guid.NewGuid().ToString("N"));
            _files = [];
            foreach (var file in Snapshot.Files)
            {
                if (file == null || file.Size < 0 || file.Sha256 is not { Length: 64 } ||
                    !file.Sha256.All(char.IsAsciiHexDigit) || !ValidBlob(file.Blob) ||
                    string.IsNullOrWhiteSpace(file.OriginalPath) || !_files.Add(file))
                    throw new InvalidDataException(InvalidVault);
                _ = Destination(file);
            }
        }

        internal string Destination(BackupEntry entry)
        {
            if (!_files.Contains(entry)) throw new InvalidDataException(InvalidVault);
            var path = BackupRestoreWindow.Destination(entry.OriginalPath, Folder);
            if (path[(Folder.Length + 1)..].Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') ||
                part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
                throw new IOException(UnsafeLocation);
            return path;
        }

        internal void Recover(BackupEntry entry, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var path = Destination(entry);
            RequireLocal(_vault);
            using var input = BackupWindows.OpenLocal(Path.Combine(_vault, entry.Blob));
            RequireLocal(Path.GetDirectoryName(path)!, create: true);
            CopyVerified(input, path, entry, false, token);
        }
    }
}
