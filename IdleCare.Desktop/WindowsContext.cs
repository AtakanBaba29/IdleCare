using System.Security.Principal;

namespace IdleCare.Desktop;

internal static class WindowsContext
{
    internal const int AccountMismatch = 27;
    internal const string AccountWarning = "Yönetici onayı farklı bir Windows hesabıyla verildi. Başka bir kullanıcının dosyalarını korumak için bakım başlatılmadı.";

    internal static string CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("Windows hesap kimliği okunamadı.");
    }

    // A credential prompt can change both HKCU and the profile directory of the worker.
    internal static bool SameAccount(string? sid) =>
        !string.IsNullOrEmpty(sid) && string.Equals(sid, CurrentUserSid(), StringComparison.Ordinal);

    internal static string? FindWinget()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return ResolveWinget(local, null, File.Exists) ?? WinGetLauncher.RegisteredPath()
            ?? ResolveWinget(local, Environment.GetEnvironmentVariable("PATH"), File.Exists);
    }

    internal static string? ResolveWinget(string local, string? searchPath, Func<string, bool> exists)
    {
        var aliases = Path.Combine(local, "Microsoft", "WindowsApps");
        foreach (var entry in new[] { aliases }.Concat((searchPath ?? "").Split(Path.PathSeparator)))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            var path = Path.Combine(directory, "winget.exe");
            if (exists(path)) return path;
        }
        return null;
    }

    internal static string SystemVolume(string systemDirectory)
    {
        if (!Path.IsPathFullyQualified(systemDirectory) || Path.GetPathRoot(systemDirectory) is not { Length: 3 } root
            || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != Path.DirectorySeparatorChar)
            throw new InvalidOperationException("Windows sistem sürücüsü belirlenemedi.");
        return root;
    }
}
