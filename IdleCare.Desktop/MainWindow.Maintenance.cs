using System.Diagnostics;
using System.Windows;

namespace IdleCare.Desktop;

/// <summary>Manual maintenance lifecycle, progress display and cancellation.</summary>
public partial class MainWindow
{
    private bool HasElevatedMaintenanceWorker
    {
        get
        {
            if (_elevatedMaintenanceStarting) return true;
            try { return _elevatedMaintenanceProcess is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    private async void RunMaintenance_Click(object sender, RoutedEventArgs e)
    {
        if (HasElevatedMaintenanceWorker || MonitorStatusReader.IsMaintenanceRunning())
        {
            MaintenanceStatusText.Text = T("Bakım zaten çalışıyor. İşlem tamamlandıktan sonra tekrar deneyin.");
            return;
        }
        await _settingsStore.LoadAsync();
        if (_settingsStore.LastLoadWarning is { } settingsWarning)
        {
            MaintenanceStatusText.Text = T(settingsWarning);
            FooterText.Text = MaintenanceStatusText.Text;
            return;
        }
        if (!TryReadSettingsFromUi(out var settings)) return;

        ApplyAppRowsToSettings(settings);
        var confirmations = new List<string>();
        if (settings.DusukPildeBakimiErtele && SystemStatus.GetPowerStatus() is { OnBattery: true, BatteryPercent: { } battery } && battery < settings.MinimumPilYuzdesi)
            confirmations.Add(T("Pil düzeyi") + $" %{battery}. " + T("Tam bakım sürerken şarjın bitmemesi için bilgisayarı prize takman önerilir. Yine de elle başlatılsın mı?"));
        if (settings.EskiBilesenleriTemizle && settings.ResetBase)
            confirmations.Add(T("ResetBase eski Windows güncellemelerini geri alınamaz hale getirir. Bu bakımda DISM /ResetBase çalıştırılsın mı?"));
        if (settings.UygulamalariOtomatikGuncelle && settings.AcikUygulamalariKapat)
            confirmations.Add(T(settings.ZorlaKapat
                ? "Açık uygulamalar güncelleme sırasında önce normal kapatılacak; yanıt vermezlerse zorla kapatılabilir. Açık çalışmalarını kaydet. Devam edilsin mi?"
                : "Açık uygulamalar güncelleme sırasında kapatılabilir. Açık çalışmalarını kaydet. Devam edilsin mi?"));
        if (confirmations.Count > 0)
        {
            var answer = MessageBox.Show(this, string.Join(Environment.NewLine + Environment.NewLine, confirmations), T("IdleCare · Bakım Uyarısı"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        _settings = settings;
        if (!IsAdministrator())
        {
            try
            {
                await _settingsStore.SaveAsync(_settings);
                var executable = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(executable)) throw new InvalidOperationException("IdleCare çalıştırılabilir dosyasının yolu bulunamadı.");
                ManualMaintenanceWorker.ClearCompletion();
                IdleCarePaths.ClearSignal("manual.cancel.request");
                var startInfo = new ProcessStartInfo(executable)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                startInfo.ArgumentList.Add("--manual-maintenance-worker");
                var process = new Process { StartInfo = startInfo };
                _elevatedMaintenanceStarting = true;
                HeaderStatusText.Text = T("Yönetici izni bekleniyor");
                MaintenanceStatusText.Text = T("Bu bakım için Yönetici izni isteniyor. Onaylarsan bu pencere açık kalacak.");
                FooterText.Text = MaintenanceStatusText.Text;
                RefreshMonitoringControls();
                UpdateStatusPolling();
                if (!await Task.Run(() => process.Start()))
                {
                    process.Dispose();
                    throw new InvalidOperationException("Yönetici bakım işlemi başlatılamadı.");
                }
                _elevatedMaintenanceProcess = process;
                _elevatedMaintenanceStarting = false;
                HeaderStatusText.Text = T("Bakım çalışıyor");
                MaintenanceStatusText.Text = T("Bakım sürüyor…");
                FooterText.Text = MaintenanceStatusText.Text;
                process.Exited += ElevatedMaintenanceWorker_Exited;
                process.EnableRaisingEvents = true;
                ResultList.Items.Clear();
                RefreshMonitoringControls();
                UpdateStatusPolling();
                if (process.HasExited) ElevatedMaintenanceWorker_Exited(process, EventArgs.Empty);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                _elevatedMaintenanceStarting = false;
                HeaderStatusText.Text = T("Bakım tamamlanamadı");
                MaintenanceStatusText.Text = T("Bakım için Yönetici izni verilmedi.");
                FooterText.Text = MaintenanceStatusText.Text;
                RefreshMonitoringControls();
                UpdateStatusPolling();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _elevatedMaintenanceStarting = false;
                HeaderStatusText.Text = T("Bakım tamamlanamadı");
                MaintenanceStatusText.Text = T("Bakım Yönetici izniyle başlatılamadı:") + " " + exception.Message;
                FooterText.Text = MaintenanceStatusText.Text;
                RefreshMonitoringControls();
                UpdateStatusPolling();
            }
            return;
        }
        await RunMaintenanceAsync(false);
    }

    private void ElevatedMaintenanceWorker_Exited(object? sender, EventArgs e)
    {
        if (sender is not Process process || Dispatcher.HasShutdownStarted) return;
        try { Dispatcher.BeginInvoke(new Action(() => _ = CompleteElevatedMaintenanceAsync(process))); }
        catch (InvalidOperationException) { }
    }

    private async Task CompleteElevatedMaintenanceAsync(Process process)
    {
        if (!ReferenceEquals(_elevatedMaintenanceProcess, process)) return;
        var exitCode = -1;
        try { exitCode = process.ExitCode; } catch (InvalidOperationException) { }
        _elevatedMaintenanceProcess = null;
        process.Dispose();

        var completion = ManualMaintenanceWorker.TakeCompletion();
        var savedSettings = await _settingsStore.LoadAsync();
        _settings.LastMaintenanceAt = savedSettings.LastMaintenanceAt;
        _settings.LastHeavyMaintenanceAt = savedSettings.LastHeavyMaintenanceAt;
        BackgroundMonitor.ClearManualStatus();

        ResultList.Items.Clear();
        if (completion is not null)
        {
            foreach (var detail in completion.Details) ResultList.Items.Add(detail);
            if (completion.SkippedFiles > 0)
                ResultList.Items.Add($"{completion.SkippedFiles:N0} files were skipped because they were unavailable or in use.");

            HeaderStatusText.Text = T(completion.SafetyStopped
                ? "Bakım güvenlik için durduruldu"
                : completion.Succeeded ? "Bakım tamamlandı" : "Bakım iptal edildi");
            MaintenanceStatusText.Text = T(completion.Message);
        }
        else
        {
            HeaderStatusText.Text = T("Bakım tamamlanamadı");
            MaintenanceStatusText.Text = exitCode == 0
                ? T("Bakım sonucu okunamadı; İzleme sekmesindeki durumu kontrol edin.")
                : T("Bakım yardımcı işlemi tamamlanamadı.");
        }

        FooterText.Text = MaintenanceStatusText.Text;
        RefreshMonitoring();
        RefreshMonitoringControls();
        UpdateStatusPolling();
    }

    private async Task RunMaintenanceAsync(bool automatic)
    {
        _maintenanceRunning = true;
        _applicationUpdateOnly = false;
        _maintenanceStepStartedAt = DateTime.Now;
        UpdateStatusPolling();
        _maintenanceCancellation = new CancellationTokenSource();
        RunNowButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        HeaderStatusText.Text = T(automatic ? "Otomatik bakım çalışıyor" : "Bakım çalışıyor");
        MaintenanceStatusText.Text = automatic ? "The computer is idle. Automatic maintenance is running." : "Maintenance is running. Files in use will be skipped.";
        FooterText.Text = T("Bakım sürüyor…");

        IProgress<MaintenanceProgress> uiProgress = new Progress<MaintenanceProgress>(progress =>
        {
            if (_maintenanceStepName != progress.StepName) _maintenanceStepStartedAt = DateTime.Now;
            _maintenanceStepName = progress.StepName;
            _maintenanceStepLabel = progress.StepLabel;
            BackgroundMonitor.RecordProgress(_settings, progress);
            MaintenanceStatusText.Text = T(progress.Info);
            if (MainTabs.SelectedItem == MonitoringTab) RefreshMonitoring();
        });

        try
        {
            var result = await _maintenanceService.RunAsync(_settings, _maintenanceCancellation.Token, progress => uiProgress.Report(progress), manual: true);
            if (!result.SafetyStopped)
            {
                _settings.LastMaintenanceAt = DateTimeOffset.UtcNow;
                _settings.LastHeavyMaintenanceAt = result.LastHeavyMaintenanceAt ?? _settings.LastHeavyMaintenanceAt;
                await _settingsStore.SaveAsync(_settings);
            }
            BackgroundMonitor.RecordCompletion(_settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result);
            var restartTask = result.SafetyStopped
                ? Task.CompletedTask
                : SafeRestartService.HandleIfRequiredAsync(_settings, result, _maintenanceCancellation.Token);
            _maintenanceRunning = false;
            UpdateStatusPolling();

            ResultList.Items.Clear();
            if (result.Details.Count == 0) ResultList.Items.Add("No eligible files were found.");
            else foreach (var detail in result.Details) ResultList.Items.Add(detail);
            if (result.SkippedFiles > 0) ResultList.Items.Add($"{result.SkippedFiles:N0} files were skipped because they were unavailable or in use.");

            HeaderStatusText.Text = T(result.SafetyStopped ? "Bakım güvenlik için durduruldu" : "Bakım tamamlandı");
            MaintenanceStatusText.Text = result.SafetyStopped
                ? T("Geri yükleme noktası oluşturulamadı; güvenlik için bakım durduruldu. IdleCare'i Yönetici olarak açıp Sistem Korumasını kontrol edin.")
                : result.SummaryForLanguage(_settings.Language);
            FooterText.Text = MaintenanceStatusText.Text;
            RefreshMonitoring();
            await restartTask;
        }
        catch (OperationCanceledException)
        {
            HeaderStatusText.Text = T("Bakım iptal edildi");
            MaintenanceStatusText.Text = T("Bakım iptal edildi.");
            FooterText.Text = T("Bakım iptal edildi.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            HeaderStatusText.Text = T("Bakım tamamlanamadı");
            MaintenanceStatusText.Text = T("Bazı dosyalar işlenemedi. Daha sonra tekrar deneyin.");
            FooterText.Text = T("Bakım tamamlanamadı.");
        }
        catch (InvalidOperationException exception)
        {
            HeaderStatusText.Text = T("Bakım tamamlanamadı");
            MaintenanceStatusText.Text = T(exception.Message);
            FooterText.Text = T("Bakım tamamlanamadı.");
        }
        finally
        {
            BackgroundMonitor.ClearManualStatus();
            _maintenanceCancellation?.Dispose();
            _maintenanceCancellation = null;
            _maintenanceRunning = false;
            _maintenanceStepStartedAt = null;
            _applicationUpdateOnly = false;
            _maintenanceStepName = "Temp";
            _maintenanceStepLabel = "Geçici dosyalar";
            RunNowButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            UpdateStatusPolling();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _maintenanceCancellation?.Cancel();
        try
        {
            if (MonitorStatusReader.IsRestartPending())
            {
                IdleCarePaths.WriteSignal("restart.cancel");
                try { Process.Start(new ProcessStartInfo("shutdown.exe", "/a") { UseShellExecute = false, CreateNoWindow = true }); } catch (InvalidOperationException) { }
                MaintenanceStatusText.Text = T("Yeniden başlatma iptal edildi.");
            }
            else if (HasElevatedMaintenanceWorker || MonitorStatusReader.IsManualMaintenanceRunning())
            {
                IdleCarePaths.WriteSignal("manual.cancel.request");
                MaintenanceStatusText.Text = T("İptal isteği gönderildi; geçerli adım güvenle tamamlandıktan sonra duracak.");
            }
            else
            {
                IdleCarePaths.WriteSignal("cancel.request");
                MaintenanceStatusText.Text = T("İptal isteği gönderildi; geçerli adım güvenle tamamlandıktan sonra duracak.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MaintenanceStatusText.Text = T("İptal isteği gönderilemedi:") + " " + exception.Message;
        }
        RefreshMonitoringControls();
    }
}
