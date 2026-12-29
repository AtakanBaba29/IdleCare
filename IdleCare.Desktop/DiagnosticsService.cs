using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Xml.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace IdleCare.Desktop;

internal sealed record DiskHealthEntry(string Name, string Media, string Health, string Temperature, string Wear, string Errors, string Size);

internal sealed class StartupEntry
{
    public string Name { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string DisplayState { get; init; } = "";
    public bool StateKnown { get; init; } = true;
    public bool Enabled { get; init; }
    public bool CanChange { get; init; }
    public string RegistrySubKey { get; init; } = string.Empty;
    public string ValueName { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public bool IsRegistry { get; init; }
}

internal sealed record BatteryHealthResult(string Summary, string ReportPath, double? HealthPercent);

internal static class DiagnosticsService
{
    private const string UserRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UserRunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string DisabledStartupKey = @"Software\IdleCare\DisabledStartup";
    private const string DisabledSuffix = ".idlecare-disabled";
    private static readonly HttpClient HttpClient = new(new HttpClientHandler
    {
        UseProxy = true,
        Proxy = WebRequest.DefaultWebProxy,
        AllowAutoRedirect = true
    }) { Timeout = TimeSpan.FromSeconds(12) };

    public static async Task<IReadOnlyList<DiskHealthEntry>> ReadDiskHealthAsync(CancellationToken token)
    {
        const string script = "$ErrorActionPreference='Stop'; $rows=@(Get-PhysicalDisk | ForEach-Object { $d=$_; $r=$null; $denied=$false; try { $r=$d | Get-StorageReliabilityCounter -ErrorAction Stop } catch { $denied=$_.Exception.StatusCode -eq 'AccessDenied' -or $_.CategoryInfo.Category -eq 'PermissionDenied' -or $_.Exception.HResult -eq -2147217405 }; [pscustomobject]@{ Denied=$denied; Name=$d.FriendlyName; Media=[string]$d.MediaType; Health=[string]$d.HealthStatus; Size=[long]$d.Size; Temperature=if($null -ne $r){$r.Temperature}else{$null}; Wear=if($null -ne $r){$r.Wear}else{$null}; ReadErrors=if($null -ne $r){$r.ReadErrorsTotal}else{$null}; WriteErrors=if($null -ne $r){$r.WriteErrorsTotal}else{$null} } }); ConvertTo-Json -InputObject $rows -Depth 4 -Compress";
        var output = await ElevatedDiskRead(script, token);
        if (output.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(output.Error) ? "Windows sürücü sağlık bilgilerini okuyamadı." : output.Error.Trim());
        return ParseDiskHealth(output.Output);
    }

    internal static IReadOnlyList<DiskHealthEntry> ParseDiskHealth(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var document = JsonDocument.Parse(json);
        var rows = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        return rows.Where(item => item.ValueKind == JsonValueKind.Object).Select(item => new DiskHealthEntry(
            ReadString(item, "Name", "Bilinmeyen sürücü"),
            ReadString(item, "Media", "Bilinmiyor") switch
            {
                "0" => "Unspecified", "3" => "HDD", "4" => "SSD", "5" => "SCM", var media => media
            },
            ReadString(item, "Health", "Bilinmiyor") switch
            {
                "0" => "Healthy", "1" => "Warning", "2" => "Unhealthy", "3" => "Unknown", var health => health
            },
            ReadMetric(item, "Temperature", "°C"), ReadMetric(item, "Wear", "%"),
            JoinMetrics(ReadMetric(item, "ReadErrors", ""), ReadMetric(item, "WriteErrors", "")),
            item.TryGetProperty("Size", out var size) && size.ValueKind == JsonValueKind.Number &&
                size.TryGetInt64(out var bytes) && bytes > 0 ? MaintenanceResult.FormatBytes(bytes) : "—"))
            .ToArray();
    }

    private static Task<ProcessOutput> ElevatedDiskRead(string script, CancellationToken token) =>
        ReadDiskWorkerAsync(command =>
        {
            var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
            return Process.Start(new ProcessStartInfo(exe, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
        }, script, token);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientId);

    internal static async Task<ProcessOutput> ReadDiskWorkerAsync(Func<string, Process?> launch, string script,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = "IdleCare-Disk-" + Guid.NewGuid().ToString("N");
        // The elevated helper may run under different credentials. Only accept the
        // local process started for this scan and never use its connection for impersonation.
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.Write | PipeAccessRights.ReadPermissions | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 0, security);
        var command = "$ErrorActionPreference='Stop'; $p=[IO.Pipes.NamedPipeClientStream]::new('.', '" + name +
            "', 'Out', 'None', 'Identification'); $p.Connect(10000); $w=[IO.StreamWriter]::new($p); " +
            "try { $json=& { " + script + " }; $w.WriteLine($json) } finally { $w.Dispose(); $p.Dispose() }";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        var connected = pipe.WaitForConnectionAsync(deadline.Token);
        using var process = launch(command) ?? throw new InvalidOperationException("Windows sürücü sağlık bilgilerini okuyamadı.");
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var exited = process.WaitForExitAsync(deadline.Token);
            await Task.WhenAny(connected, exited);
            deadline.Token.ThrowIfCancellationRequested();
            if (!connected.IsCompleted && exited.IsCompleted)
            {
                // An early exit (including a blocked PowerShell launch) cannot supply JSON.
                await exited;
                await deadline.CancelAsync();
                try { await connected; } catch (OperationCanceledException) { }
                return new(1, "", "");
            }
            await connected;
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientId) || clientId != process.Id)
                return new(1, "", "");
            using var reader = new StreamReader(pipe);
            var json = await reader.ReadToEndAsync(deadline.Token);
            await exited;
            return new(process.ExitCode != 0 || string.IsNullOrWhiteSpace(json) ? 1 : 0, json, "");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
    }

    private static string ReadMetric(JsonElement item, string property, string unit)
    {
        if (item.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.Number or JsonValueKind.String)
        {
            // Preserve the exact digits of large Windows counters and distinguish zero from missing data.
            var text = value.ToString().Trim();
            if (unit.Length == 0 && ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return text;
            if (unit.Length != 0 && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var metric) && (property == "Temperature" || metric >= 0))
                return text + " " + unit;
        }
        return item.TryGetProperty("Denied", out var denied) && denied.ValueKind == JsonValueKind.True
            ? "Yönetici izni gerekli" : "Sürücü bildirmiyor";
    }

    internal static string JoinMetrics(string read, string write) =>
        read == write && read is "Sürücü bildirmiyor" or "Yönetici izni gerekli"
            ? read : $"Okuma: {read} · Yazma: {write}";

    public static Task<BatteryHealthResult> ReadBatteryHealthAsync(CancellationToken token) =>
        ReadBatteryHealthAsync(IdleCarePaths.GetWritableStateDirectory(), RunProcessAsync, token);

    internal static async Task<BatteryHealthResult> ReadBatteryHealthAsync(string stateDirectory,
        Func<string, string[], TimeSpan, CancellationToken, Task<ProcessOutput>> run, CancellationToken token)
    {
        var reportPath = Path.Combine(stateDirectory, "battery-report.html");
        var powercfg = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
        var fresh = Path.Combine(stateDirectory, $"battery-{Guid.NewGuid():N}.html");
        try
        {
            var report = await run(powercfg, ["/batteryreport", "/output", fresh], TimeSpan.FromSeconds(30), token);
            if (report.ExitCode != 0 || new FileInfo(fresh) is not { Exists: true, Length: > 0 })
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(report.Error) ? "Windows pil raporu oluşturamadı." : report.Error.Trim());
            File.Move(fresh, reportPath, true);
        }
        finally
        {
            try { File.Delete(fresh); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        var xml = Path.Combine(stateDirectory, $"battery-{Guid.NewGuid():N}.xml");
        try
        {
            var current = await run(powercfg, ["/batteryreport", "/xml", "/output", xml], TimeSpan.FromSeconds(30), token);
            if (current.ExitCode == 0 && BatteryCapacity(XDocument.Load(xml)) is { } capacity)
                return new($"Tasarım kapasitesi {capacity.Design:N0} mWh · Tam dolum kapasitesi {capacity.Full:N0} mWh", reportPath, capacity.Percent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or TimeoutException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            // Keep the readable HTML report when the device does not provide valid measurements.
        }
        finally
        {
            try { File.Delete(xml); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new("Windows pil kapasitesini okuyamadı. Ayrıntılar için pil raporunu açın.", reportPath, null);
    }

    internal static (long Design, long Full, double Percent)? BatteryCapacity(XDocument report)
    {
        if (report.Root is not { } root || root.Name.LocalName != "BatteryReport") return null;
        var ns = root.Name.Namespace;
        // A replacement battery can slightly exceed its rating. Keep a 10% tolerance,
        // but do not turn a large capacity mismatch into a 100% health claim.
        const decimal tolerance = 1.10m;
        long design = 0, full = 0;
        foreach (var cell in root.Element(ns + "Batteries")?.Elements(ns + "Battery") ?? [])
        {
            if (!uint.TryParse(cell.Element(ns + "DesignCapacity")?.Value, out var rated) ||
                !uint.TryParse(cell.Element(ns + "FullChargeCapacity")?.Value, out var charged) ||
                rated is 0 or uint.MaxValue || charged is 0 or uint.MaxValue || charged > rated * tolerance) return null;
            design += rated;
            full += charged;
        }
        return design == 0 ? null : (design, full, Math.Min(100, Math.Round(100d * full / design, 1, MidpointRounding.AwayFromZero)));
    }

    public static IReadOnlyList<StartupEntry> ReadStartupEntries()
    {
        var entries = new List<StartupEntry>();
        ReadRegistryEntries(Registry.CurrentUser, UserRunKey, "Geçerli kullanıcı · Run", true, entries);
        ReadRegistryEntries(Registry.CurrentUser, UserRunOnceKey, "Geçerli kullanıcı · RunOnce", true, entries);
        ReadDisabledRegistryEntries(entries);
        ReadRegistryEntries(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "Tüm kullanıcılar · Registry", false, entries);
        ReadRegistryEntries(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Tüm kullanıcılar · Registry 32 bit", false, entries);
        ReadStartupFolder(entries);
        return entries.OrderBy(item => item.Enabled ? 0 : 1).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool? StartupApproval(RegistryKey hive, string group, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + group);
            return key?.GetValue(name) switch
            {
                null => true,
                byte[] { Length: >= 4 } bytes => BitConverter.ToUInt32(bytes) switch { 2 or 6 => true, 3 or 7 => false, _ => null },
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static void ReadRegistryEntries(RegistryKey hive, string subKeyPath, string source, bool canChange, ICollection<StartupEntry> entries)
    {
        try
        {
            using var key = hive.OpenSubKey(subKeyPath, writable: false);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
            {
                var command = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
                if (string.IsNullOrWhiteSpace(command)) continue;
                bool? approved = subKeyPath == UserRunOnceKey ? null : StartupApproval(hive, subKeyPath.Contains("WOW6432Node") ? "Run32" : "Run", name);
                entries.Add(new StartupEntry { Name = name, Source = source, Command = command, Enabled = approved == true, StateKnown = approved.HasValue, CanChange = canChange && approved == true, RegistrySubKey = subKeyPath, ValueName = name, IsRegistry = true });
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
    }

    private static void ReadDisabledRegistryEntries(ICollection<StartupEntry> entries)
    {
        try
        {
            using var backup = Registry.CurrentUser.OpenSubKey(DisabledStartupKey, writable: false);
            if (backup is null) return;
            foreach (var category in backup.GetSubKeyNames())
            {
                using var key = backup.OpenSubKey(category, writable: false);
                if (key is null) continue;
                var originalKey = category == "RunOnce" ? UserRunOnceKey : UserRunKey;
                foreach (var name in key.GetValueNames())
                {
                    var command = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
                    if (string.IsNullOrWhiteSpace(command)) continue;
                    entries.Add(new StartupEntry { Name = name, Source = "Geçerli kullanıcı · Devre dışı", Command = command, Enabled = false, CanChange = true, RegistrySubKey = originalKey, ValueName = name, IsRegistry = true });
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void ReadStartupFolder(ICollection<StartupEntry> entries)
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (Directory.Exists(folder))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder))
                {
                    var disabled = path.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                    if (Path.GetFileName(path).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var approved = StartupApproval(Registry.CurrentUser, "StartupFolder", Path.GetFileName(path));
                    entries.Add(new StartupEntry { Name = Path.GetFileName(disabled ? path[..^DisabledSuffix.Length] : path), Source = "Kullanıcı Başlangıç klasörü", Command = disabled ? "IdleCare tarafından devre dışı bırakıldı" : path, Enabled = !disabled && approved == true, StateKnown = disabled || approved.HasValue, CanChange = disabled || approved == true, FilePath = path });
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }
    }

    public static void SetStartupEnabled(StartupEntry entry, bool enabled)
    {
        if (!entry.CanChange) throw new InvalidOperationException("Bu başlangıç girdisi Windows genelinde kayıtlıdır. Windows Başlangıç Ayarları'ndan yönetin.");
        if (entry.IsRegistry) SetRegistryStartupEnabled(entry, enabled);
        else SetFileStartupEnabled(entry, enabled);
    }

    private static void SetRegistryStartupEnabled(StartupEntry entry, bool enabled)
    {
        var category = entry.RegistrySubKey == UserRunOnceKey ? "RunOnce" : "Run";
        var backupPath = DisabledStartupKey + "\\" + category;
        using var original = Registry.CurrentUser.OpenSubKey(entry.RegistrySubKey, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(entry.RegistrySubKey, writable: true)
            ?? throw new UnauthorizedAccessException("Başlangıç ayar anahtarı açılamadı.");
        using var backup = Registry.CurrentUser.OpenSubKey(backupPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(backupPath, writable: true)
            ?? throw new UnauthorizedAccessException("IdleCare başlangıç yedek anahtarı açılamadı.");
        if (!enabled)
        {
            var value = original.GetValue(entry.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                ?? throw new InvalidOperationException("Başlangıç girdisi değişmiş; listeyi yenileyin.");
            if (backup.GetValue(entry.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not null)
                throw new InvalidOperationException("Aynı adlı devre dışı başlangıç girdisi zaten var; listeyi yenileyin.");
            var kind = original.GetValueKind(entry.ValueName);
            backup.SetValue(entry.ValueName, value, kind);
            try { original.DeleteValue(entry.ValueName, throwOnMissingValue: false); }
            catch
            {
                backup.DeleteValue(entry.ValueName, throwOnMissingValue: false);
                throw;
            }
        }
        else
        {
            if (original.GetValue(entry.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not null)
                throw new InvalidOperationException("Windows'ta aynı adlı başlangıç girdisi zaten var; mevcut girdinin üzerine yazılmadı.");
            var value = backup.GetValue(entry.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                ?? throw new InvalidOperationException("Yedeklenmiş başlangıç girdisi bulunamadı.");
            var kind = backup.GetValueKind(entry.ValueName);
            original.SetValue(entry.ValueName, value, kind);
            try { backup.DeleteValue(entry.ValueName, throwOnMissingValue: false); }
            catch
            {
                original.DeleteValue(entry.ValueName, throwOnMissingValue: false);
                throw;
            }
        }
    }

    private static void SetFileStartupEnabled(StartupEntry entry, bool enabled)
    {
        var sourcePath = entry.FilePath;
        if (enabled && !sourcePath.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Başlangıç dosyası durumu değişmiş; listeyi yenileyin.");
        if (!enabled && sourcePath.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Başlangıç dosyası durumu değişmiş; listeyi yenileyin.");
        var targetPath = enabled
            ? sourcePath[..^DisabledSuffix.Length]
            : sourcePath + DisabledSuffix;
        if (File.Exists(targetPath)) throw new IOException("Hedef başlangıç dosyası zaten var.");
        File.Move(sourcePath, targetPath);
    }

    internal static async Task<ProcessOutput> ReadWinGetSourcesAsync(string path, Func<string?> registered,
        Func<string, string[], TimeSpan, CancellationToken, Task<ProcessOutput>> read, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        Task<ProcessOutput> Export(bool interactive = false)
        {
            token.ThrowIfCancellationRequested();
            var remaining = TimeSpan.FromSeconds(30) - timer.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException();
            return read(path, interactive ? ["source", "export"] : ["source", "export", "--disable-interactivity"], remaining, token);
        }
        var result = await Export();
        if (string.IsNullOrWhiteSpace(result.Output) && string.IsNullOrWhiteSpace(result.Error) &&
            unchecked((uint)result.ExitCode) != 0x8A150002 && registered() is { } fallback &&
            !path.Equals(fallback, StringComparison.OrdinalIgnoreCase))
        {
            path = fallback;
            result = await Export();
        }
        return unchecked((uint)result.ExitCode) == 0x8A150002 ? await Export(interactive: true) : result;
    }

    public static async Task<string> CheckUpdateNetworkAsync(CancellationToken token, string language)
    {
        token.ThrowIfCancellationRequested();
        string T(string text) => UiTranslations.Translate(text, language);
        var winget = WindowsContext.FindWinget();
        if (winget is null) return T("WinGet bulunamadı.");
        var sources = await ReadWinGetSourcesAsync(winget, WinGetLauncher.RegisteredPath, RunProcessAsync, token);
        token.ThrowIfCancellationRequested();
        if (sources.ExitCode != 0)
            return T("Kaynak listesi okunamadı.") + $" (WinGet 0x{sources.ExitCode:X8})";
        if (string.IsNullOrWhiteSpace(sources.Output)) return T("Kaynak listesi okunamadı.");

        var lines = new List<string>();
        foreach (var line in sources.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            token.ThrowIfCancellationRequested();
            if (!line.StartsWith('{')) continue;
            JsonElement source;
            try { source = JsonSerializer.Deserialize<JsonElement>(line); }
            catch (JsonException) { lines.Add(T("Bir WinGet kaynağı okunamadı.")); continue; }
            var name = ReadString(source, "Name", "?");
            var type = ReadString(source, "Type", "");
            var address = ReadString(source, "Arg", "");
            var catalogPath = type switch
            {
                "Microsoft.Rest" => "information",
                "Microsoft.PreIndexed.Package" => "source.msix",
                _ => null
            };
            if (catalogPath is null || !Uri.TryCreate(address, UriKind.Absolute, out var root)
                || (root.Scheme != Uri.UriSchemeHttps && root.Scheme != Uri.UriSchemeHttp))
            {
                lines.Add(name + " — " + T("Bu kaynak türü için bağlantı sınaması desteklenmiyor."));
                continue;
            }

            var endpoint = new UriBuilder(root) { Path = root.AbsolutePath.TrimEnd('/') + "/" + catalogPath }.Uri;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                using var response = await HttpClient.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                var status = $" (HTTP {(int)response.StatusCode})";
                if (!response.IsSuccessStatusCode)
                {
                    lines.Add(name + " — " + T("Kaynak isteği başarısız.") + status);
                    continue;
                }

                bool valid;
                if (catalogPath == "source.msix")
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                    var signature = new byte[4];
                    var length = await stream.ReadAtLeastAsync(signature, signature.Length, false, deadline.Token);
                    valid = length == 4 && signature.AsSpan().SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 });
                }
                else
                {
                    await response.Content.LoadIntoBufferAsync(128 * 1024, deadline.Token);
                    using var info = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
                    valid = HasCatalogVersions(info.RootElement);
                }
                lines.Add(name + " — " + T(valid ? "Katalog erişilebilir." : "Beklenen katalog yanıtı alınamadı.") + status);
            }
            catch (JsonException) { lines.Add(name + " — " + T("Beklenen katalog yanıtı alınamadı.")); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { lines.Add(name + " — " + T("Bağlantı zaman aşımına uğradı.")); }
            catch (HttpRequestException ex)
            {
                var reason = ex.HttpRequestError switch
                {
                    HttpRequestError.NameResolutionError => "Kaynak adresi DNS ile çözülemedi.",
                    HttpRequestError.SecureConnectionError => "Güvenli bağlantı kurulamadı (TLS).",
                    _ => "Kaynak isteği başarısız."
                };
                lines.Add(name + " — " + T(reason) + " " + ex.GetBaseException().Message);
            }
            catch (IOException ex) { lines.Add(name + " — " + T("Kaynak isteği başarısız.") + " " + ex.Message); }
        }
        token.ThrowIfCancellationRequested();
        return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : T("WinGet kaynak bildirmedi.");
    }

    internal static bool HasCatalogVersions(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Data", out var data)
        && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("ServerSupportedVersions", out var versions)
        && versions.ValueKind == JsonValueKind.Array
        && versions.EnumerateArray().Any(version => version.ValueKind == JsonValueKind.String
            && Version.TryParse(version.GetString(), out _));

    public static async Task<string> GetWingetPackageDetailsAsync(WinGetClient? client, string packageId, string version, string source, CancellationToken token)
    {
        if (client is null) throw new FileNotFoundException("WinGet bulunamadı.");
        var args = new List<string> { "show", "--id", packageId, "--exact", "--version", version, "--accept-source-agreements" };
        if (client.DisableInteractivity) args.Add("--disable-interactivity");
        if (!string.IsNullOrWhiteSpace(source)) { args.Add("--source"); args.Add(source); }
        var output = await RunProcessAsync(client.Path, args, TimeSpan.FromSeconds(45), token);
        var text = string.Join(Environment.NewLine, new[] { output.Output, output.Error }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (output.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(text) ? "WinGet paket ayrıntılarını okuyamadı." : text.Trim());
        var parsed = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Regex.Match(line.Trim(), @"^(?<key>Id|Version|Publisher|Publisher Url|Installer Type|Installer Url|Installer SHA256|Source)\s*:\s*(?<value>.+)$", RegexOptions.IgnoreCase))
            .Where(match => match.Success)
            .Select(match => $"{match.Groups["key"].Value}: {match.Groups["value"].Value.Trim()}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return parsed.Length == 0
            ? "WinGet paket bilgisi döndürdü, ancak yayımlanan alanlar çözümlenemedi.\n\n" + text.Trim()
            : string.Join(Environment.NewLine, parsed);
    }

    internal sealed record ProcessOutput(int ExitCode, string Output, string Error);

    internal static async Task<ProcessOutput> RunProcessAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = WinGetLauncher.Start(start) ?? throw new InvalidOperationException($"{Path.GetFileName(executable)} başlatılamadı.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
            // A child can keep the output handles open after the original process has exited.
            await Task.WhenAll(stdout, stderr).WaitAsync(timeoutSource.Token);
            return new(process.ExitCode, await stdout, await stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            process.StandardOutput.Dispose();
            process.StandardError.Dispose();
            if (!token.IsCancellationRequested) throw new TimeoutException($"{Path.GetFileName(executable)} işlemi {timeout.TotalSeconds:N0} saniyede tamamlanmadı.");
            throw;
        }
    }

    private static string ReadString(JsonElement item, string property, string fallback)
    {
        var text = item.TryGetProperty(property, out var value) ? value.ToString() : null;
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }
}
