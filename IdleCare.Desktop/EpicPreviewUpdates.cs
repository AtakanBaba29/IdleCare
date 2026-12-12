using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace IdleCare.Desktop;

// WinGet may associate the per-user Preview with the unrelated machine-wide launcher.
// Use the Windows link from launcher.epicgames.com only for an existing Preview installation.
internal static class EpicPreviewUpdates
{
    internal const string Id = "EpicGames.EpicGamesLauncher";
    internal const string Source = "Epic Preview";
    internal const string Name = "Epic Games Launcher Preview";
    internal const string Details = "Epic’in Windows paketi indirilir. Kurulumdan önce yayıncı imzası ve sürüm denetlenir.";
    internal const string CurrentNotice = "Epic Games Launcher Preview güncel.";
    internal const string ScanError = "Epic Games Launcher Preview sürümü denetlenemedi. Sonraki bakımda tekrar denenecek.";
    private const string Endpoint = "https://launcher-public-service-prod06.ol.epicgames.com/launcher/api/installer/download/EpicGamesLauncherSetup-x86_64.exe";
    private const string FileName = "EpicGamesLauncherSetup.exe";
    private const string LauncherName = "EpicGamesLauncher.exe";
    private static readonly string DefaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Epic Games", "Launcher");
    internal sealed record Installation(string Folder, Version Version)
    {
        internal string Launcher => Path.Combine(Folder, LauncherName);
    }

    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(15) };

    internal static Version? Installed() => ReadInstallation()?.Version;

    // Only local absolute paths can be passed to the signed per-user setup. Reject
    // device paths, network shares, drive roots and path traversal before file access.
    internal static string? NormalizeFolder(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var folder = value.Trim();
        if (folder.Length >= 2 && folder[0] == '"' && folder[^1] == '"') folder = folder[1..^1];
        folder = folder.Replace('/', '\\').TrimEnd('\\');
        if (folder.Length < 4 || !char.IsAsciiLetter(folder[0]) || folder[1] != ':' || folder[2] != '\\') return null;
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var part in folder[3..].Split('\\'))
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(invalid) >= 0) return null;
        return folder;
    }

    internal static Installation? Registration(string? publisher, string? versionText, string? installLocation)
    {
        if (publisher != "Epic Games, Inc." || !Version.TryParse(versionText, out var version) || version.Major != 0)
            return null;
        var folder = NormalizeFolder(installLocation) ?? throw new InvalidDataException(ScanError);
        return new Installation(folder, version);
    }

    private static Installation? ReadInstallation()
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{D0769F44-D459-450F-B084-CAE38062C75B}");
        if (key is null) return null;
        var installed = Registration(key.GetValue("Publisher") as string, key.GetValue("DisplayVersion") as string,
            key.GetValue("InstallLocation") as string);
        if (installed is null) return null;
        if (new DriveInfo(installed.Folder[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)
            || !File.Exists(installed.Launcher)) throw new InvalidDataException(ScanError);
        var info = FileVersionInfo.GetVersionInfo(installed.Launcher);
        if (info.ProductName != "Epic Games Launcher" || info.ProductVersion?.Split('+')[0] != installed.Version.ToString())
            throw new InvalidDataException(ScanError);
        return installed;
    }

    internal static Version ParseTarget(Uri? url)
    {
        if (url is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "", Fragment: "",
                Host: "content-download-egs.distro.on.epicgames.com" })
        {
            var match = Regex.Match(Uri.UnescapeDataString(url.AbsolutePath),
                @"\A/Builds/EGLv2/(0\.[0-9]{1,6}\.[0-9]{1,6})(?:\+g[0-9a-f]{6,40})?/Windows/EpicGamesLauncherSetup\.exe\z");
            if (match.Success && Version.TryParse(match.Groups[1].Value, out var version)) return version;
        }
        throw new InvalidDataException("Epic güncelleme adresi doğrulanamadı.");
    }

    private static (Version Version, Uri Url) Resolve(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, Endpoint);
        using var response = Client.Send(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is not (HttpStatusCode.Redirect or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect))
            throw new InvalidDataException(ScanError);
        var url = response.Headers.Location;
        return (ParseTarget(url), url!);
    }

    internal static bool IsSourceError(Exception ex) => SystemMaintenanceSteps.IsUpdateSourceError(ex)
        || ex is HttpRequestException or System.Security.SecurityException or COMException or OperationCanceledException;

    internal static WingetUpgradeEntry? Scan(Version installed, CancellationToken token)
    {
        var target = Resolve(token).Version;
        return target > installed ? new(Id, Name, installed.ToString(), target.ToString(), Source) : null;
    }

    private static async Task DownloadAsync(Uri url, string file, CancellationToken token)
    {
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is not (> 0 and <= 536870912))
            throw new InvalidDataException("Epic kurulum paketi alınamadı.");
        await using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await response.Content.CopyToAsync(stream, token).ConfigureAwait(false);
        if (stream.Length != response.Content.Headers.ContentLength)
            throw new InvalidDataException("Epic indirmesi eksik kaldı.");
    }

    internal static bool VerifyInstaller(string file, string target, CancellationToken token)
    {
        var info = FileVersionInfo.GetVersionInfo(file);
        if (info.ProductName != "eglv2-setup" || info.ProductVersion != target || info.CompanyName != "Epic Games, Inc.") return false;
        return SignedByEpic(file, token);
    }

    private static bool SignedByEpic(string file, CancellationToken token)
    {
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var pathData = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(file));
        var check = "Import-Module (\"$PSHOME\\Modules\\Microsoft.PowerShell.Security\\Microsoft.PowerShell.Security.psd1\") -ErrorAction Stop\n" +
            "$file = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('" + pathData + "'))\n" +
            "$s = Microsoft.PowerShell.Security\\Get-AuthenticodeSignature -LiteralPath $file -ErrorAction Stop\n" +
            "if ($s.Status -eq 'Valid' -and $s.SignatureType -eq 'Authenticode' -and " +
            "$s.SignerCertificate.GetNameInfo('SimpleName',$false) -eq 'Epic Games Inc.') { exit 0 }; exit 1";
        return SystemMaintenanceSteps.RunCapture(powershell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", check],
            TimeSpan.FromSeconds(30), token).ExitCode == 0;
    }

    private static bool IsRunning(Installation installed)
    {
        using var self = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName("EpicGamesLauncher");
        try { return processes.Any(p => !p.HasExited && p.SessionId == self.SessionId
            && installed.Launcher.Equals(p.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)); }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    internal static string InstallerArguments(bool open, string folder)
    {
        if (NormalizeFolder(folder) != folder) throw new InvalidDataException(ScanError);
        var flags = open ? "--silent --update" : "--silent --update --skip-autolaunch";
        return folder.Equals(DefaultFolder, StringComparison.OrdinalIgnoreCase)
            ? flags : flags + " --install-dir \"" + folder + "\"";
    }

    internal static (string Status, string Detail, string Version) Apply(WingetUpgradeEntry row, MaintenanceSettings settings,
        CancellationToken token)
    {
        string? folder = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromMinutes(settings.UygulamaZamanAsimiDakika);
        deadline.CancelAfter(timeout);
        var elapsed = Stopwatch.StartNew();
        try
        {
            var installed = ReadInstallation();
            if (installed is null || installed.Version.ToString() != row.Current)
                return ("Skipped", "Epic sürümü değişti. Kurulum atlandı.", row.Available);
            var protectedIfOpen = !settings.AcikUygulamalariKapat || row.Matches(settings.KapatilmayacakUygulamalar);
            if (protectedIfOpen && IsRunning(installed)) return ("Skipped", "Epic açık ve kapatma izni yok.", row.Available);
            var target = Resolve(deadline.Token);
            if (target.Version.ToString() != row.Available || target.Version <= installed.Version)
                return ("Skipped", "Epic sürümü değişti. Kurulum atlandı.", row.Available);

            if (!SignedByEpic(installed.Launcher, deadline.Token))
                return ("Failed", "Kurulu Epic Games Launcher imzası doğrulanamadı.", row.Available);

            folder = Directory.CreateTempSubdirectory("IdleCare-Epic-").FullName;
            var file = Path.Combine(folder, FileName);
            DownloadAsync(target.Url, file, deadline.Token).GetAwaiter().GetResult();
            // Keep the verified file locked against writes and replacement until setup exits.
            using var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!VerifyInstaller(file, row.Available, deadline.Token))
                return ("Failed", "Epic kurulum dosyasının imzası veya sürümü doğrulanamadı.", row.Available);
            var open = IsRunning(installed);
            if (protectedIfOpen && open) return ("Skipped", "Epic açık ve kapatma izni yok.", row.Available);
            if (ReadInstallation() != installed) return ("Skipped", "Epic sürümü değişti. Kurulum atlandı.", row.Available);

            deadline.Token.ThrowIfCancellationRequested();
            // Let the vendor replace its own files. Never run a per-user installer as the elevated maintenance worker.
            var remaining = timeout - elapsed.Elapsed;
            var code = UserPackageUpgrade.RunLimited(file, InstallerArguments(open, installed.Folder),
                remaining < TimeSpan.FromMinutes(3) ? remaining : TimeSpan.FromMinutes(3), CancellationToken.None);
            if (code != 0) return ("Failed", $"Epic kurulum çıkış kodu: 0x{code:X8}", row.Available);
            if (ReadInstallation() is not { } after || after.Version != target.Version
                || !after.Folder.Equals(installed.Folder, StringComparison.OrdinalIgnoreCase))
                return ("Unverified", "Epic kurulumu tamamlandı ancak yeni sürüm doğrulanamadı.", row.Available);
            if (open)
            {
                for (var i = 0; i < 8 && !IsRunning(installed); i++) Thread.Sleep(500);
                if (!IsRunning(installed)) return ("ApplicationOpenRequired", "Epic güncellendi. Uygulamayı yeniden açabilirsiniz.", row.Available);
            }
            return ("Updated", "Epic güncellendi ve kurulu sürüm doğrulandı.", row.Available);
        }
        catch (Exception ex) when (IsSourceError(ex))
        {
            token.ThrowIfCancellationRequested();
            return ("Failed", ex is OperationCanceledException or TimeoutException
                ? "Epic güncellemesi zaman aşımına uğradı." : "Epic Games Launcher Preview: " + ex.Message, row.Available);
        }
        finally
        {
            if (folder is not null)
            {
                try { File.Delete(Path.Combine(folder, FileName)); Directory.Delete(folder); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
