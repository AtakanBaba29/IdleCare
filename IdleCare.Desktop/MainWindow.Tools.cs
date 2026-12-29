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

    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        var drive = WindowsContext.SystemVolume(Environment.SystemDirectory)[..2];
        var answer = MessageBox.Show(this, string.Format(T("Windows onarım paketi: DISM sağlık kontrolü ve onarımı, SFC sistem dosyası taraması, {0} disk denetimi, bileşen temizliği ve DNS önbelleği yenilemesi Yönetici izniyle çalışacak. Uzun sürebilir; otomatik yeniden başlatma yapılmaz. Devam edilsin mi?"), drive), T("Sistem onarımı"), MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        await RunDiagnosticAsync(false);
    }

    private bool BeginDiagnostic()
    {
        if (_repairActions?.IsEnabled != true) return false;
        _repairStatus!.Visibility = Visibility.Visible;
        if (_maintenanceRunning || HasElevatedMaintenanceWorker || _maintenanceDialogActive ||
            MonitorStatusReader.IsMaintenanceRunning() || MonitorStatusReader.IsRestartPending())
        {
            SetStatus(_repairStatus, "Bakım veya yeniden başlatma tamamlandığında tekrar deneyin.");
            return false;
        }
        _repairActions.IsEnabled = false;
        return true;
    }

    private async Task RunDiagnosticAsync(bool fullScan)
    {
        if (!BeginDiagnostic()) return;
        var status = _repairStatus!;
        status.BringIntoView();
        var rows = new Dictionary<string, RepairLine>();
        void Report(RepairLine line)
        {
            RepairTools.UpdateRows(rows, line);
            SetStatus(status, () => string.Join(Environment.NewLine, rows.Values.Select(item =>
                (item.Step == "" ? "" : T(item.Step) + " · ") + T(item.Status) +
                (item.Code.HasValue ? $" (0x{item.Code.Value:X8})" : ""))));
            status.ScrollToEnd();
        }
        SetStatus(status, "Yönetici onayı bekleniyor…");
        try
        {
            await WithMaintenanceControlsLockedAsync(() => RepairTools.RunAsync(fullScan, Report), status);
        }
        catch (MaintenanceBlockedException ex) { SetStatus(status, ex.Message); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SetStatus(status, "Yönetici onayı iptal edildi.");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException
            or UnauthorizedAccessException or OperationCanceledException or JsonException or InvalidDataException)
        {
            Report(new("", "Araç sonucu doğrulanamadı.", ex is System.ComponentModel.Win32Exception win ? win.NativeErrorCode : ex.HResult));
        }
        finally { _repairActions!.IsEnabled = true; }
    }

    private async void RamRepair_Click(object sender, RoutedEventArgs e)
    {
        if (!BeginDiagnostic()) return;
        var status = _repairStatus!;
        try { await WithMaintenanceControlsLockedAsync(ReviewMemoryAsync, status); }
        finally { _repairActions!.IsEnabled = true; }

        async Task ReviewMemoryAsync()
        {
            SetStatus(status, "Son bellek testi okunuyor…");
            var last = await Task.Run(RepairTools.LastMemoryTest);
            if (!await CanShowDialogAsync()) return;
            string History() => last is null ? T("Önceki bellek testi sonucu bulunamadı.") : T("Son bellek testi") + " · " + last;
            SetStatus(status, History);
            var answer = MessageBox.Show(this, History() + "\n\n" + T("Windows Bellek Tanılama açılacak. Testi başlatırsanız bilgisayar yeniden başlar; önce açık çalışmalarınızı kaydedin. Açayım mı?"),
                T("Windows Bellek Tanılama"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
            OpenRecoveryTool(status, info => MaintenanceService.Gate.Run(() => Process.Start(info)), "mdsched.exe",
                "Bellek Tanılama açıldı. Yeniden başlatma zamanını Windows’ta seçin. Testten sonra sonucu buradan okuyabilirsiniz.",
                "Bellek Tanılama başlatılamadı.");
        }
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

    private async void DefenderScan_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, T("Microsoft Defender tam taraması tüm dosyaları ve çalışan programları kontrol eder. Uzun sürebilir ve bilgisayarı yavaşlatabilir. Başlatılsın mı?"), T("IdleCare · Defender Tam Tarama"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        await RunDiagnosticAsync(true);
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

    private static bool IsAdministrator() => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}
