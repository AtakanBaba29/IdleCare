using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;

namespace IdleCare.Desktop;

/// <summary>Interactive repair, diagnostics, reporting and shortcut actions.</summary>
public partial class MainWindow
{
    private void AboutLink_Click(object sender, RoutedEventArgs e)
    {
        var uiVersion = typeof(App).Assembly.GetName().Version?.ToString(3);
        var taskVersion = T("Durum belirlenemedi");
        try
        {
            var taskType = Type.GetTypeFromProgID("Schedule.Service");
            if (taskType is not null)
            {
                dynamic scheduler = Activator.CreateInstance(taskType)!;
                scheduler.Connect();
                string path = scheduler.GetFolder("\\").GetTask("IdleCare").Definition.Actions.Item(1).Path;
                path = Environment.ExpandEnvironmentVariables(path.Trim('"'));
                if (File.Exists(path)) taskVersion = FileVersionInfo.GetVersionInfo(path).ProductVersion ?? taskVersion;
            }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        MessageBox.Show(this, $"IdleCare {uiVersion}\n{T("Otomatik bakım sürümü")}: {taskVersion}", T("IdleCare Hakkında"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Repair_Click(object sender, RoutedEventArgs e)
    {
        var drive = WindowsContext.SystemVolume(Environment.SystemDirectory)[..2];
        var answer = MessageBox.Show(this, string.Format(T("Windows onarım paketi: DISM sağlık kontrolü ve onarımı, SFC sistem dosyası taraması, {0} disk denetimi, bileşen temizliği ve DNS önbelleği yenilemesi Yönetici izniyle çalışacak. Uzun sürebilir; otomatik yeniden başlatma yapılmaz. Devam edilsin mi?"), drive), T("Sistem onarımı"), MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;
        var commands = new[]
        {
            "title IdleCare - Windows Repair", "echo === DISM component store check ===", "dism.exe /Online /Cleanup-Image /CheckHealth",
            "echo === DISM component store scan ===", "dism.exe /Online /Cleanup-Image /ScanHealth", "echo === DISM component store repair ===",
            "dism.exe /Online /Cleanup-Image /RestoreHealth", "echo === Windows system file repair ===", "sfc.exe /scannow",
            $"echo === Online disk scan: {drive} ===", $"chkdsk.exe {drive} /scan", "echo === Remove superseded Windows components ===",
            "dism.exe /Online /Cleanup-Image /StartComponentCleanup", "echo === Refresh DNS resolver cache ===", "ipconfig.exe /flushdns",
            "echo === IdleCare repair sequence finished. Review any errors above. ===", "pause"
        };
        try { StartElevated("cmd.exe", "/k " + string.Join(" & ", commands)); SetStatus(_repairStatus!, "Sistem onarım araçları Yönetici izniyle açıldı."); }
        catch (Exception exception) { SetStatus(_repairStatus!, "Onarım başlatılamadı:" + " " + exception.Message); }
    }

    private void RamRepair_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, T("Windows Bellek Tanılama açılacak. Testi başlatırsanız bilgisayar yeniden başlar; önce açık çalışmalarınızı kaydedin. Açayım mı?"), T("Windows Bellek Tanılama"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "mdsched.exe")) { UseShellExecute = true }); }
        catch (Exception exception) { SetStatus(_repairStatus!, "Bellek Tanılama başlatılamadı:" + " " + exception.Message); }
    }

    private void OpenRecoveryTool(FrameworkElement status, Func<ProcessStartInfo, Process?> start,
        string executable, string instructions, string failure)
    {
        try
        {
            using var process = start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, executable))
            {
                UseShellExecute = true,
                WorkingDirectory = Environment.SystemDirectory
            });
            SetStatus(status, process is null ? failure : instructions);
        }
        catch (MaintenanceBlockedException ex)
        {
            SetStatus(status, ex.Message);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SetStatus(status, "Yönetici onayı iptal edildi.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var code = ex is System.ComponentModel.Win32Exception win32 ? win32.NativeErrorCode : ex.HResult;
            SetStatus(status, failure, $" (0x{code:X8})");
        }
    }

    private void DefenderScan_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, T("Microsoft Defender tam taraması tüm dosyaları ve çalışan programları kontrol eder. Uzun sürebilir ve bilgisayarı yavaşlatabilir. Başlatılsın mı?"), T("IdleCare · Defender Tam Tarama"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            var tool = SystemMaintenanceSteps.FindDefenderTool();
            if (tool is null) throw new FileNotFoundException("Microsoft Defender tarama aracı bulunamadı.");
            StartElevated(tool, "-Scan -ScanType 2");
            SetStatus(_repairStatus!, "Defender tam taraması Yönetici izniyle başlatıldı.");
        }
        catch (Exception exception) { SetStatus(_repairStatus!, "Defender taraması başlatılamadı:" + " " + exception.Message); }
    }

    private void CreateShortcut_Click(object sender, RoutedEventArgs e)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows kısayol bileşeni kullanılamıyor.");
            shell = Activator.CreateInstance(shellType);
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [Path.Combine(desktop, "IdleCare.lnk")]);
            shortcut!.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, [Environment.ProcessPath]);
            shortcut.GetType().InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, ["IdleCare bakım ve izleme"]);
            shortcut.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            SetStatus(FooterText, "Masaüstünde IdleCare kısayolu oluşturuldu.");
        }
        catch (Exception exception) { SetStatus(FooterText, "Kısayol oluşturulamadı:", " " + exception.Message); }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.ReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = T("Raporu Dışa Aktar"), Filter = T("HTML raporu (*.html)|*.html|Metin raporu (*.txt)|*.txt"), FileName = $"IdleCare-Rapor-{DateTime.Now:yyyyMMdd-HHmm}.txt", DefaultExt = ".txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var sections = MonitorStatusReader.Build(_settings).GroupBy(line => line.Group);
            var content = string.Join(Environment.NewLine + Environment.NewLine, sections.Select(section =>
            {
                var heading = section.Key switch
                {
                    MonitorGroup.Notes => "Bakım notları",
                    MonitorGroup.Details => "Adım ayrıntıları",
                    MonitorGroup.Events => "Son olaylar",
                    _ => ""
                };
                return (heading.Length > 0 ? heading + Environment.NewLine : "") +
                    string.Join(Environment.NewLine, section.Select(line => string.Concat(line.Segments.Select(segment => segment.Text))));
            }));
            var report = "IdleCare ayrıntılı raporu\r\n" + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "\r\n\r\n" + content;
            if (dialog.FilterIndex == 1)
            {
                var html = "<!doctype html><html lang=\"tr\"><meta charset=\"utf-8\"><title>IdleCare Raporu</title><style>body{font:14px Segoe UI,Arial,sans-serif;background:#f5f7fb;color:#182536;margin:32px}h1{color:#1760a8}pre{white-space:pre-wrap;background:#101317;color:#dbe4ef;padding:20px;border-radius:4px;font:13px Consolas,monospace}</style><h1>IdleCare ayrıntılı raporu</h1><p>" + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "</p><pre>" + System.Net.WebUtility.HtmlEncode(content) + "</pre></html>";
                File.WriteAllText(dialog.FileName, html, System.Text.Encoding.UTF8);
            }
            else File.WriteAllText(dialog.FileName, report, System.Text.Encoding.UTF8);
            SetStatus(MaintenanceStatusText, "Rapor kaydedildi:", " " + dialog.FileName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { SetStatus(MaintenanceStatusText, "Rapor kaydedilemedi:", " " + exception.Message); }
    }

    private static void StartElevated(string fileName, string arguments) => Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = true, Verb = "runas" });

    private static bool IsAdministrator() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}
