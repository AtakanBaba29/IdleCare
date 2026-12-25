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

    private bool _maintenanceDialogActive;

    private async Task WithMaintenanceControlsLockedAsync(Func<Task> action)
    {
        if (_maintenanceDialogActive) return;
        _maintenanceDialogActive = true;
        RunNowButton.IsEnabled = UpdateAllAppsButton.IsEnabled = false;
        try { await action(); }
        finally
        {
            _maintenanceDialogActive = false;
            RefreshMonitoringControls();
        }
    }

    private async void RunMaintenance_Click(object sender, RoutedEventArgs e) =>
        await WithMaintenanceControlsLockedAsync(ReviewMaintenanceAsync);

    private bool PreviewSettingsChanged(long revision, System.Windows.Controls.TextBlock status)
    {
        if (revision == _settingsRevision) return false;
        SetStatus(status, "Önizleme hazırlanırken ayarlar değişti. Güncel ayarlarla yeniden denetleyin.");
        SetStatus(FooterText, _statusMessages[status]);
        return true;
    }

    private async Task ReviewMaintenanceAsync()
    {
        if (MonitorStatusReader.IsRestartPending())
        {
            SetStatus(MaintenanceStatusText, "Yeniden başlatma bekleniyor.");
            return;
        }
        if (HasElevatedMaintenanceWorker || MonitorStatusReader.IsMaintenanceRunning())
        {
            SetStatus(MaintenanceStatusText, "Bakım zaten çalışıyor. İşlem tamamlandıktan sonra tekrar deneyin.");
            return;
        }
        var saved = await _settingsStore.LoadAsync();
        if (_settingsStore.LastLoadWarning is { } settingsWarning)
        {
            SetStatus(MaintenanceStatusText, settingsWarning);
            SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
            return;
        }
        _settings.CopyMaintenanceTimes(saved);
        _settings.AtlananSurumler = saved.AtlananSurumler;
        if (!TryReadSettingsFromUi(out var settings)) return;

        var previewRevision = _settingsRevision;
        SetStatus(MaintenanceStatusText, "Bakım önizlemesi hesaplanıyor…");
        SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
        try
        {
            var previewEntries = await MaintenancePreviewService.BuildAsync(settings, CancellationToken.None);
            if (PreviewSettingsChanged(previewRevision, MaintenanceStatusText)) return;
            var previewWindow = new MaintenancePreviewWindow(this, previewEntries, _settings.Language);
            if (previewWindow.ShowDialog() != true)
            {
                SetStatus(MaintenanceStatusText, "Bakım başlatılmadı.");
                SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(MaintenanceStatusText, "Bakım önizlemesi oluşturulamadı:", " " + exception.Message);
            SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
            return;
        }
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
        if (MonitorStatusReader.IsRestartPending())
        {
            SetStatus(MaintenanceStatusText, "Yeniden başlatma bekleniyor.");
            return;
        }
        try
        {
            await SaveEditorSettingsAsync(settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetStatus(MaintenanceStatusText, "Ayarlar kaydedilemedi. Klasör izinlerini kontrol edin.", " " + exception.Message);
            SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
            return;
        }
        if (!IsAdministrator())
        {
            try
            {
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
                startInfo.ArgumentList.Add(WindowsContext.CurrentUserSid());
                var process = new Process { StartInfo = startInfo };
                _elevatedMaintenanceStarting = true;
                SetStatus(HeaderStatusText, "Yönetici izni bekleniyor");
                SetStatus(MaintenanceStatusText, "Bu bakım için Yönetici izni isteniyor. Onaylarsan bu pencere açık kalacak.");
                SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
                RefreshMonitoringControls();
                UpdateStatusPolling();
                if (!await Task.Run(() => process.Start()))
                {
                    process.Dispose();
                    throw new InvalidOperationException("Yönetici bakım işlemi başlatılamadı.");
                }
                _elevatedMaintenanceProcess = process;
                _elevatedMaintenanceStarting = false;
                SetStatus(HeaderStatusText, "Bakım çalışıyor");
                SetStatus(MaintenanceStatusText, "Bakım sürüyor…");
                SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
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
                SetStatus(HeaderStatusText, "Bakım tamamlanamadı");
                SetStatus(MaintenanceStatusText, "Bakım için Yönetici izni verilmedi.");
                SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
                RefreshMonitoringControls();
                UpdateStatusPolling();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _elevatedMaintenanceStarting = false;
                SetStatus(HeaderStatusText, "Bakım tamamlanamadı");
                SetStatus(MaintenanceStatusText, "Bakım Yönetici izniyle başlatılamadı:", " " + exception.Message);
                SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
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
        _settings.CopyMaintenanceTimes(savedSettings);
        BackgroundMonitor.ClearManualStatus();

        ResultList.Items.Clear();
        if (completion is not null)
        {
            foreach (var detail in completion.Details) ResultList.Items.Add(detail);
            if (completion.SkippedFiles > 0)
                ResultList.Items.Add($"{completion.SkippedFiles:N0} files were skipped because they were unavailable or in use.");

            SetStatus(HeaderStatusText, MaintenanceResult.Title(completion.Outcome ??
                (completion.SafetyStopped ? "SafetyStopped" : completion.Succeeded ? "Completed" : exitCode == 2 ? "Cancelled" : "Failed")));
            SetStatus(MaintenanceStatusText, completion.Message);
        }
        else
        {
            SetStatus(HeaderStatusText, "Bakım tamamlanamadı");
            SetStatus(MaintenanceStatusText, exitCode switch
            {
                WindowsContext.AccountMismatch => WindowsContext.AccountWarning,
                0 => "Bakım sonucu okunamadı; İzleme sekmesindeki durumu kontrol edin.",
                _ => "Bakım yardımcı işlemi tamamlanamadı."
            });
        }

        SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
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
        SetStatus(HeaderStatusText, automatic ? "Otomatik bakım çalışıyor" : "Bakım çalışıyor");
        SetStatus(MaintenanceStatusText, automatic ? "Otomatik bakım çalışıyor" : "Bakım sürüyor…");
        SetStatus(FooterText, "Bakım sürüyor…");

        var currentRun = _maintenanceCancellation;
        IProgress<MaintenanceProgress> uiProgress = new Progress<MaintenanceProgress>(progress =>
        {
            if (!_maintenanceRunning || _maintenanceCancellation != currentRun) return;
            if (_maintenanceStepName != progress.StepName) _maintenanceStepStartedAt = DateTime.Now;
            _maintenanceStepName = progress.StepName;
            _maintenanceStepLabel = progress.StepLabel;
            SetStatus(MaintenanceStatusText, progress.Info);
            if (MainTabs.SelectedItem == MonitoringTab) RefreshMonitoring();
        });

        try
        {
            var result = await _maintenanceService.RunAsync(_settings, _maintenanceCancellation.Token, progress =>
            {
                BackgroundMonitor.RecordProgress(_settings, progress);
                uiProgress.Report(progress);
            }, manual: true);
            if (!result.SafetyStopped)
            {
                var saved = await _settingsStore.SaveMaintenanceStateAsync(DateTimeOffset.UtcNow, result.LastHeavyMaintenanceAt);
                _settings.CopyMaintenanceTimes(saved);
            }
            BackgroundMonitor.RecordCompletion(_settings.LastMaintenanceAt ?? DateTimeOffset.MinValue, result);
            var restartTask = result.SafetyStopped
                ? Task.CompletedTask
                : SafeRestartService.HandleIfRequiredAsync(_settings, result, _maintenanceCancellation.Token);
            _maintenanceRunning = false;
            RefreshMonitoringControls();
            UpdateStatusPolling();

            ResultList.Items.Clear();
            if (result.Details.Count == 0) ResultList.Items.Add("No eligible files were found.");
            else foreach (var detail in result.Details) ResultList.Items.Add(detail);
            if (result.SkippedFiles > 0) ResultList.Items.Add($"{result.SkippedFiles:N0} files were skipped because they were unavailable or in use.");

            SetStatus(HeaderStatusText, MaintenanceResult.Title(result.Outcome));
            SetStatus(MaintenanceStatusText, () => result.SafetyStopped
                ? T("Geri yükleme noktası oluşturulamadı; güvenlik için bakım durduruldu. IdleCare'i Yönetici olarak açıp Sistem Korumasını kontrol edin.")
                : result.SummaryForLanguage(_settings.Language));
            SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
            RefreshMonitoring();
            await restartTask;
            if (result.RestartCancelled)
            {
                SetStatus(MaintenanceStatusText, () => result.SummaryForLanguage(_settings.Language));
                SetStatus(FooterText, _statusMessages[MaintenanceStatusText]);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus(HeaderStatusText, "Bakım iptal edildi");
            SetStatus(MaintenanceStatusText, "Bakım iptal edildi.");
            SetStatus(FooterText, "Bakım iptal edildi.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetStatus(HeaderStatusText, "Bakım tamamlanamadı");
            SetStatus(MaintenanceStatusText, "Bazı dosyalar işlenemedi. Daha sonra tekrar deneyin.");
            SetStatus(FooterText, "Bakım tamamlanamadı.");
        }
        catch (InvalidOperationException exception)
        {
            SetStatus(HeaderStatusText, "Bakım tamamlanamadı");
            SetStatus(MaintenanceStatusText, exception.Message);
            SetStatus(FooterText, "Bakım tamamlanamadı.");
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
            RefreshMonitoring();
            UpdateStatusPolling();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var restarting = MonitorStatusReader.IsRestartPending();
            if (restarting) IdleCarePaths.WriteSignal("restart.cancel");
            else if (_maintenanceCancellation is { } local) local.Cancel();
            else if (HasElevatedMaintenanceWorker || MonitorStatusReader.IsManualMaintenanceRunning()) IdleCarePaths.WriteSignal("manual.cancel.request");
            else if (MonitorStatusReader.IsMaintenanceRunning()) IdleCarePaths.WriteSignal("cancel.request");
            else if (AutomaticCycle.Pending(IdleCarePaths.UserStateDirectory, _settings) is not null)
            {
                AutomaticCycle.CancelPlan(IdleCarePaths.UserStateDirectory, _settings, DateTimeOffset.Now);
                SetStatus(MaintenanceStatusText, "Duraklatılan bakım iptal edildi.");
                RefreshMonitoring();
                RefreshMonitoringControls();
                return;
            }
            else
            {
                RefreshMonitoringControls();
                return;
            }
            SetStatus(MaintenanceStatusText, restarting ? "Yeniden başlatmayı iptal etme isteği gönderildi."
                : "İptal isteği gönderildi; geçerli adım güvenle tamamlandıktan sonra duracak.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            SetStatus(MaintenanceStatusText, "İptal isteği gönderilemedi:", " " + exception.Message);
        }
        RefreshMonitoringControls();
    }
}
