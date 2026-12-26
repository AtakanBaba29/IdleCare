using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace IdleCare.Desktop;

internal static class MemoryCleanup
{
    internal static readonly string[] Options =
    [
        nameof(MaintenanceSettings.RamCalisma), nameof(MaintenanceSettings.RamSistem),
        nameof(MaintenanceSettings.RamDosya), nameof(MaintenanceSettings.RamDusuk),
        nameof(MaintenanceSettings.RamBekleme), nameof(MaintenanceSettings.RamSayfa),
        nameof(MaintenanceSettings.RamKayit), nameof(MaintenanceSettings.RamBirlestir)
    ];

    internal static IEnumerable<string> Selected(MaintenanceSettings s)
    {
        if (!s.RamTemizle) yield break;
        if (s.RamCalisma) yield return nameof(s.RamCalisma);
        if (s.RamSistem) yield return nameof(s.RamSistem);
        if (s.RamDosya) yield return nameof(s.RamDosya);
        if (s.RamSayfa) yield return nameof(s.RamSayfa);
        if (s.RamBekleme) yield return nameof(s.RamBekleme);
        else if (s.RamDusuk) yield return nameof(s.RamDusuk);
        if (s.RamKayit) yield return nameof(s.RamKayit);
        if (s.RamBirlestir) yield return nameof(s.RamBirlestir);
    }

    internal static void Run(MaintenanceSettings settings, MaintenanceResult result, CancellationToken token,
        Func<string, int>? execute = null)
    {
        int count = 0, done = 0;
        foreach (var operation in Selected(settings))
        {
            token.ThrowIfCancellationRequested();
            count++;
            try
            {
                int status = execute == null ? Execute(operation, token) : execute(operation);
                if (status == 0) done++;
                else result.Details.Add($"RAM · {MainWindow.SettingLabel(operation)} · Windows 0x{status:X8}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or System.ComponentModel.Win32Exception or EntryPointNotFoundException or NotSupportedException)
            {
                result.Details.Add($"RAM · {MainWindow.SettingLabel(operation)} · {ex.Message}");
            }
        }
        if (count == 0) return;
        result.SummaryLines.Add(done == count ? $"Ram|S|RAM temizliği tamamlandı ({done}/{count})." :
            $"Ram|W|RAM temizliği ({done}/{count}). Bazı işlemler Windows tarafından uygulanamadı.");
    }

    private static int Execute(string operation, CancellationToken token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
        if (operation == "RamDosya") return FlushVolumes(token);

        // Enable only the required privilege on a temporary impersonation token.
        // RunImpersonated restores the original context even if a native operation fails.
        return WindowsIdentity.RunImpersonated(identity.AccessToken, () =>
        {
            const uint increaseQuota = 5, profileSingleProcess = 13;
            var status = RtlAdjustPrivilege(operation == "RamSistem" ? increaseQuota : profileSingleProcess,
                true, true, out _);
            if (status < 0) return status;
            const int memoryList = 80, combinePhysicalMemory = 130, registryReconciliation = 155;
            switch (operation)
            {
                case "RamSistem":
                    return SetSystemFileCacheSize(nuint.MaxValue, nuint.MaxValue, 0) ? 0 : Marshal.GetLastWin32Error();
                case "RamKayit":
                    status = NtSetSystemInformation(registryReconciliation, IntPtr.Zero, 0);
                    break;
                case "RamBirlestir":
                    var info = new CombineInformation();
                    status = NtSetSystemInformation(combinePhysicalMemory, ref info, Marshal.SizeOf<CombineInformation>());
                    break;
                default:
                    int command = operation switch
                    {
                        "RamCalisma" => 2, "RamSayfa" => 3, "RamBekleme" => 4, "RamDusuk" => 5,
                        _ => throw new NotSupportedException()
                    };
                    status = NtSetSystemInformation(memoryList, ref command, sizeof(int));
                    break;
            }
            return status < 0 ? status : 0;
        });
    }

    private static int FlushVolumes(CancellationToken token)
    {
        int error = 0;
        bool found = false;
        foreach (var drive in DriveInfo.GetDrives())
        {
            token.ThrowIfCancellationRequested();
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.Name.Length != 3) continue;
            found = true;
            // Flush the filesystem's pending writes only. Never lock, dismount or write to the volume.
            using var volume = CreateFileW(@"\\.\" + drive.Name[..2], 0x40000000,
                FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            if (volume.IsInvalid || !FlushFileBuffers(volume)) error = Marshal.GetLastWin32Error();
        }
        return found ? error : 15;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CombineInformation { public nint Handle; public nuint Pages; public uint Flags; }

    [DllImport("ntdll.dll")]
    private static extern int RtlAdjustPrivilege(uint privilege, [MarshalAs(UnmanagedType.U1)] bool enable,
        [MarshalAs(UnmanagedType.U1)] bool thread, [MarshalAs(UnmanagedType.U1)] out bool previous);
    [DllImport("ntdll.dll")] private static extern int NtSetSystemInformation(int kind, ref int command, int size);
    [DllImport("ntdll.dll")] private static extern int NtSetSystemInformation(int kind, ref CombineInformation info, int size);
    [DllImport("ntdll.dll")] private static extern int NtSetSystemInformation(int kind, IntPtr value, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetSystemFileCacheSize(nuint min, nuint max, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, int flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FlushFileBuffers(SafeFileHandle file);
}
