using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace IdleCare.Desktop;

// A scan chooses a working executable and switches. Keep that choice local to this batch.
internal sealed record WinGetClient(string Path, bool DisableInteractivity, bool IncludeUnknown, bool EnglishOutput = false)
{
    internal string[] UpgradeArgs(WingetUpgradeEntry package) =>
        ["upgrade", "--id", package.Id, "--source", package.Source, "--version", package.Available, "--exact",
            "--accept-source-agreements", "--accept-package-agreements",
            .. IncludeUnknown ? new[] { "--include-unknown" } : Array.Empty<string>()];

    internal string[] VerifyArgs(WingetUpgradeEntry package) =>
        ["list", "--id", package.Id, "--exact", "--source", package.Source,
            .. DisableInteractivity ? new[] { "--disable-interactivity" } : Array.Empty<string>(),
            .. EnglishOutput ? new[] { "--output-locale", "en-US" } : Array.Empty<string>()];
}

internal static class WinGetLauncher
{
    internal const string Denied = "WinGet başlatılamadı. Uygulama Yükleyicisi'ni ve WinGet yürütme diğer adını kontrol edin.";

    private const string Family = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";
    private const int InsufficientBuffer = 122;
    private static readonly string Alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "WindowsApps", "winget.exe");

    internal static Process? Start(ProcessStartInfo info) => Start(info, Process.Start, RegisteredPath);

    // Only retry a failure to create the alias process. A running installer, even one
    // returning a nonzero exit code, must never be started again by this fallback.
    internal static T Start<T>(ProcessStartInfo info, Func<ProcessStartInfo, T> launch, Func<string?> registered)
    {
        var original = info.FileName;
        try { return launch(info); }
        catch (Win32Exception ex) when (original.Equals(Alias, StringComparison.OrdinalIgnoreCase) &&
            ex.NativeErrorCode is 2 or 3 or 5 or 1920)
        {
            var executable = registered();
            if (executable == null) throw new InvalidOperationException($"{Denied} (0x{ex.NativeErrorCode:X8})", ex);
            try
            {
                info.FileName = executable;
                return launch(info);
            }
            catch (Win32Exception retry)
            {
                throw new InvalidOperationException($"{Denied} (0x{ex.NativeErrorCode:X8} → 0x{retry.NativeErrorCode:X8})", retry);
            }
            finally { info.FileName = original; }
        }
    }

    // Resolve the active user's registered App Installer package, never an arbitrary
    // WindowsApps directory or a second executable from the search path.
    internal static string? RegisteredPath()
    {
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(Family, ref count, null, ref length, IntPtr.Zero) != InsufficientBuffer ||
            count is 0 or > 128 || length is 0 or > 65536) return null;
        var names = new IntPtr[count];
        var buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
        try
        {
            if (GetPackagesByPackageFamily(Family, ref count, names, ref length, buffer) != 0) return null;
            string? best = null;
            Version? newest = null;
            foreach (var pointer in names)
            {
                if (pointer == IntPtr.Zero || Marshal.PtrToStringUni(pointer) is not { } name) continue;
                var parts = name.Split('_');
                if (parts.Length != 5 || parts[0] != "Microsoft.DesktopAppInstaller" || parts[3] != "" ||
                    parts[4] != "8wekyb3d8bbwe" || !Version.TryParse(parts[1], out var version) || version <= newest) continue;
                uint size = 0;
                if (GetPackagePathByFullName(name, ref size, null) != InsufficientBuffer || size is 0 or > 32768) continue;
                var path = new StringBuilder((int)size);
                if (GetPackagePathByFullName(name, ref size, path) != 0) continue;
                var folder = path.ToString();
                if (!Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal) ||
                    !Path.GetFileName(folder).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
                var candidate = Path.Combine(folder, "winget.exe");
                if (!File.Exists(candidate)) continue;
                best = candidate;
                newest = version;
            }
            return best;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[]? names, ref uint length, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string name, ref uint size, StringBuilder? path);

}
