using System.IO;
using IdleCare.Desktop;

internal static class BackupWindowsTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(BackupWindows.ClassifyAttributes(0x00400400, 0x9000001A) == BackupEntryKind.Cloud &&
            BackupWindows.ClassifyAttributes(0x00001400, 0x9000F01A) == BackupEntryKind.Cloud &&
            BackupWindows.ClassifyAttributes(0x00400000, 0) == BackupEntryKind.Cloud,
            "cloud-only and offline placeholders cannot be treated as local data");
        check(BackupWindows.ClassifyAttributes(0x400, 0x9000001A) == BackupEntryKind.Local &&
            BackupWindows.ClassifyAttributes(0x410, 0x9000B01A) == BackupEntryKind.Local,
            "locally available OneDrive files and directories remain eligible");
        check(BackupWindows.ClassifyAttributes(0x410, 0xA0000003) == BackupEntryKind.Link &&
            BackupWindows.ClassifyAttributes(0x400, 0xA000000C) == BackupEntryKind.Link &&
            BackupWindows.ClassifyAttributes(0x400, 0) == BackupEntryKind.Link,
            "junctions, symbolic links and unknown redirections are not followed");
        const string share = @"\\server\share\Yedekler";
        static string? Mapped(string root) => root == @"Z:\" ? @"\\server\share" : null;
        check(BackupWindows.SourceKey(@"Z:\Yedekler", _ => @"C:\Other", Mapped) == share &&
            BackupWindows.SourceKey(@"Z:\", _ => @"C:\Other", Mapped) == @"\\server\share" &&
            BackupWindows.SourceKey(share, _ => @"C:\Other", Mapped) == share,
            "a mapped source keeps its UNC identity after elevation, including a whole share");
        check(BackupWindows.SourceKey(@"Z:\Yedekler", key => key == "Downloads" ? share : @"C:\Other", Mapped) == "Downloads",
            "a mapped alias of a known UNC folder retains the shell identity");
        check(BackupWindows.SourceKey(@"Z:\yedekler", _ => share, Mapped) == @"\\server\share\yedekler",
            "a case-distinct source is not silently replaced by a known folder");
        check(BackupWindows.StoreTarget(share) == share && BackupWindows.ResolveTarget(share) == share &&
            BackupWindows.SameDisk(share, share) == null, "UNC target does not depend on an elevated drive mapping");
        string absent = @"\\?\Volume" + Guid.NewGuid().ToString("B") + @"\Test";
        bool Rejected(string path)
        {
            try { BackupWindows.ResolveTarget(path); return false; }
            catch (IOException) { return true; }
        }
        check(Rejected(absent), "an absent USB volume is never rebound to a reused drive letter");
        check(Rejected(absent + @"\..\..\outside") && Rejected(@"\\?\GLOBALROOT\Device") && Rejected(@"..\relative"),
            "target parsing rejects device paths, traversal and relative locations");

        var root = Directory.CreateTempSubdirectory("IdleCareNative-");
        var folders = new Stack<DirectoryInfo>();
        string? file = null;
        try
        {
            var path = root;
            while (path.FullName.Length < 310)
            {
                path = path.CreateSubdirectory("Çığ_İş_Şubat_документ");
                folders.Push(path);
            }
            file = Path.Combine(path.FullName, "Masaüstü kısayolu.lnk");
            File.WriteAllBytes(file, [7, 8, 9]);
            var target = BackupWindows.StoreTarget(root.FullName);
            check(target.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) &&
                BackupWindows.ResolveTarget(target).Equals(root.FullName, StringComparison.OrdinalIgnoreCase),
                "local target resolves by volume GUID and relative folder");
            check(BackupWindows.SameDisk(root.FullName, path.FullName) == true && BackupWindows.FreeBytes(root.FullName) > 0,
                "volume comparison and caller-available disk space");
            using (var readable = BackupWindows.OpenLocal(file))
                check(readable.Length == 3 && readable.ReadByte() == 7 && BackupWindows.Classify(path.FullName) == BackupEntryKind.Local,
                    "long Unicode paths and shortcut bytes use the ordinary non-recall data handle");
            using (var snapshot = BackupWindows.OpenSnapshot(@"\\?\" + root.FullName, Path.GetRelativePath(root.FullName, file)))
                check(snapshot.ReadByte() == 7, "a synthetic shadow root resolves nested file paths without a live VSS operation");
            try { using var denied = BackupWindows.OpenSnapshot(root.FullName, @"..\outside"); check(false, "shadow traversal denied"); }
            catch (IOException ex) { check((ex.HResult & 0xffff) == 123, "shadow traversal denied"); }
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                try { using var denied = BackupWindows.OpenLocal(file); check(false, "active writer must be excluded"); }
                catch (IOException ex) { check((ex.HResult & 0xffff) == 32, "a concurrent writer forces a consistent snapshot read"); }
            }
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                check(BackupWindows.Classify(file) == BackupEntryKind.Local, "metadata classification works under an exclusive lock");
                try { using var denied = BackupWindows.OpenLocal(file); check(false, "exclusive lock must be respected"); }
                catch (IOException ex) { check((ex.HResult & 0xffff) is 32 or 33, "locked data handle signals VSS eligibility"); }
                using var nonAdmin = new BackupSnapshots(() => false);
                try { using var denied = nonAdmin.Open(file, default); check(false, "VSS should require privileges"); }
                catch (IOException ex) { check((ex.HResult & 0xffff) == 740, "an unprivileged VSS request reports the missing permission"); }
                try { using var denied = nonAdmin.Open(file, new CancellationToken(true)); check(false, "cancellation must win"); }
                catch (OperationCanceledException) { check(true, "a cancelled backup does not start VSS"); }
            }
        }
        finally
        {
            if (file != null) File.Delete(file);
            foreach (var dir in folders) dir.Delete();
            root.Delete();
        }
    }
}
