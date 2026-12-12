using System.Security.Cryptography;

namespace IdleCare.Desktop;

internal static class WingetCompatibility
{
    internal const string EpicNotice = "Epic Games Launcher Preview kendi güncelleyicisini kullanıyor. WinGet eski başlatıcının paketini önerdi.";
    internal const string AudioNotice = "OpenAL 1.1 kurulu. Kurulum dosyası ve ses kitaplıkları doğrulandı.";

    internal static string? Check(WingetUpgradeEntry row)
    {
        if (!row.Source.Equals("winget", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            if (row.Id.Equals("CreativeTechnology.OpenAL", StringComparison.OrdinalIgnoreCase)
                && row.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && row.Available == "1.1"
                && HasOpenAl11()) return AudioNotice;

            // Even a stale WinGet row must not cross from Preview to the legacy installer.
            if (row.Id.Equals(EpicPreviewUpdates.Id, StringComparison.OrdinalIgnoreCase)
                && Version.TryParse(row.Current, out var installed) && installed.Major == 0
                && Version.TryParse(row.Available, out var target) && target is { Major: 1, Minor: 3 }) return EpicNotice;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or CryptographicException or System.ComponentModel.Win32Exception) { }
        return null;
    }

    // The official OpenAL 1.1 installer omits DisplayVersion. Match only this exact x64/Win32 payload.
    internal static bool HasOpenAl11()
    {
        if (System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64) return false;
        var installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "OpenAL", "oalinst.exe");
        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        var x64 = Environment.SystemDirectory;
        return Matches(installer, "B8F39714D41E009F75EFB183C37100F2CBABB71784BBD243BE881AC5B42D86FD")
            && Matches(Path.Combine(x64, "OpenAL32.dll"), "87802322C8E63555C26FE473CE234CE7099745CCB28C02766C2224C726454039")
            && Matches(Path.Combine(x64, "wrap_oal.dll"), "5379373CF3EFF41CDD8C912C65E27E1BD492BD84238D19A093AA846C9B1CE909")
            && Matches(Path.Combine(x86, "OpenAL32.dll"), "1797D150A2E23AF4F390F5C33EB598C6F58D0454011D74941F5316ADD900BBDD")
            && Matches(Path.Combine(x86, "wrap_oal.dll"), "A4E46E6D09C4B0966824A2F6628EBF738E813672692A52A0D63D982E1030EF4F");
    }

    private static bool Matches(string path, string hash)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return stream.Length <= 1024 * 1024 && Convert.ToHexString(SHA256.HashData(stream)) == hash;
    }
}
