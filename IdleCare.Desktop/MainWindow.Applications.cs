using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace IdleCare.Desktop;

/// <summary>Application inventory and selected WinGet update actions.</summary>
public partial class MainWindow
{
    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || !ReferenceEquals(e.Source, MainTabs)) return;
        if (MainTabs.SelectedItem == MonitoringTab)
        {
            RefreshMonitoring();
            RefreshMonitoringControls();
        }
        if (MainTabs.SelectedItem == UpdateHistoryTab) RefreshUpdateHistory();
        UpdateStatusPolling();
        if (MainTabs.SelectedItem == ApplicationsTab && !_appListLoaded && !_appListLoading) _ = LoadAppInventoryAsync(false);
    }

    private bool FilterAppRow(object item)
    {
        if (item is not InstalledAppEntry row) return false;
        var filter = AppSearchInput?.Text?.Trim();
        return string.IsNullOrEmpty(filter) || row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || row.Id.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void AppSearch_TextChanged(object sender, TextChangedEventArgs e) => _appView?.Refresh();

    private void SelectAllApps_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _appRows.Where(FilterAppRow)) row.Update = true;
    }

    private void SelectNoApps_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _appRows.Where(FilterAppRow)) row.Update = false;
    }

    private async void ReloadApps_Click(object sender, RoutedEventArgs e) => await LoadAppInventoryAsync(true);

    private async Task LoadAppInventoryAsync(bool force)
    {
        if (_appListLoading || (_appListLoaded && !force)) return;
        _appListLoading = true;
        ReloadAppsButton.IsEnabled = false;
        AppListStatusText.Text = T("Uygulama listesi yenileniyor; bitince güncellemeyi başlatabilirsiniz.");
        try
        {
            var winget = FindWinget();
            if (winget is null) throw new FileNotFoundException("WinGet bulunamadı. Microsoft Store'dan App Installer yükleyin.");
            var start = new ProcessStartInfo(winget) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
            start.ArgumentList.Add("list");
            start.ArgumentList.Add("--accept-source-agreements");
            start.ArgumentList.Add("--disable-interactivity");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("WinGet başlatılamadı.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (NotSupportedException) { }
                using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(cleanupTimeout.Token); }
                catch (OperationCanceledException) { }
                try { await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException) { }
                throw;
            }
            var output = await stdout;
            var error = await stderr;
            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(output)) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "WinGet uygulama listesini okuyamadı." : error.Trim());
            var rows = WingetTableParser.Parse(output, _settings);
            _appRows.Clear();
            foreach (var row in rows) _appRows.Add(row);
            _appListLoaded = true;
            AppListStatusText.Text = T("{0} uygulama listelendi.").Replace("{0}", rows.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
            _appView?.Refresh();
        }
        catch (OperationCanceledException) { AppListStatusText.Text = T("Uygulama listesi zaman aşımına uğradı."); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            AppListStatusText.Text = T("Uygulama listesi yüklenemedi:") + " " + exception.Message;
        }
        finally
        {
            _appListLoading = false;
            ReloadAppsButton.IsEnabled = true;
        }
    }

    private static string? FindWinget()
    {
        var localPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (File.Exists(localPath)) return localPath;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), "winget.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private void ApplyAppRowsToSettings(MaintenanceSettings settings)
    {
        if (!_appListLoaded) return;
        var installedIds = _appRows.Select(row => row.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keepExcluded = settings.UygulamaHaricListesi.Where(id => !installedIds.Contains(id));
        var keepOpen = settings.KapatilmayacakUygulamalar.Where(id => !installedIds.Contains(id));
        settings.UygulamaHaricListesi = keepExcluded.Concat(_appRows.Where(row => !row.Update).Select(row => row.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        settings.KapatilmayacakUygulamalar = keepOpen.Concat(_appRows.Where(row => !row.Close).Select(row => row.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async void UpdateAllApps_Click(object sender, RoutedEventArgs e)
    {
        await _settingsStore.LoadAsync();
        if (_settingsStore.LastLoadWarning is { } settingsWarning)
        {
            AppListStatusText.Text = T(settingsWarning);
            return;
        }
        if (!_appListLoaded) await LoadAppInventoryAsync(false);
        if (!_appListLoaded || !TryReadSettingsFromUi(out var settings)) return;
        ApplyAppRowsToSettings(settings);
        if (_maintenanceRunning || MonitorStatusReader.IsMaintenanceRunning())
        {
            AppListStatusText.Text = T("IdleCare bakımı zaten çalışıyor.");
            return;
        }

        AppListStatusText.Text = T("Güncellemeler denetleniyor...");
        IReadOnlyList<WingetUpgradeEntry> availableUpdates;
        try
        {
            availableUpdates = await Task.Run(() => SystemMaintenanceSteps.GetAvailableAppUpdates(settings));
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            AppListStatusText.Text = T("Güncellemeler denetlenemedi:") + " " + exception.Message;
            return;
        }

        var candidates = availableUpdates
            .Where(update => !settings.UygulamaHaricListesi.Contains(update.Id, StringComparer.OrdinalIgnoreCase))
            .Where(update => settings.MicrosoftUygulamalari || (!update.Source.Equals("msstore", StringComparison.OrdinalIgnoreCase) && !update.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)))
            .Where(update => settings.BilinmeyenSurumluleriDeGuncelle || !update.Current.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            .Select(update => new InstalledAppEntry
            {
                Name = update.Name,
                Id = update.Id,
                Version = update.Current,
                Available = update.Available,
                Update = true,
                Close = !settings.KapatilmayacakUygulamalar.Contains(update.Id, StringComparer.OrdinalIgnoreCase)
            })
            .ToArray();
        if (candidates.Length == 0)
        {
            AppListStatusText.Text = T("Güncelleme bulunamadı veya hiçbir uygulama seçilmedi.");
            return;
        }

        var notices = new List<string>();
        if (settings.DusukPildeBakimiErtele && SystemStatus.GetPowerStatus() is { OnBattery: true, BatteryPercent: { } battery } && battery < settings.MinimumPilYuzdesi)
            notices.Add(T("Pil düşük; elle başlatılan güncelleme devam edebilir.") + $" (%{battery})");
        if (SystemStatus.GetSystemDriveSpace() is { } drive && drive.FreeBytes < 10L * 1024 * 1024 * 1024)
            notices.Add(T("Güncellemeler için sistem sürücüsünde boş alan az.") + $" ({drive.Root.TrimEnd('\\')} {MaintenanceResult.FormatBytes(drive.FreeBytes)})");

        var preview = new UpdatePreviewWindow(this, candidates, string.Join(Environment.NewLine, notices), settings.Language);
        if (preview.ShowDialog() != true) return;
        var selectedIds = preview.SelectedPackageIds
            .Where(id => !settings.UygulamaHaricListesi.Contains(id, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (selectedIds.Length == 0)
        {
            AppListStatusText.Text = T("Güncelleme seçilmedi.");
            return;
        }

        var warning = T("Seçilen uygulamalar güncellenecek. Açık uygulamalar ayarlara göre kapatılıp yeniden açılabilir; kapanmazlarsa zorla kapatılabilir. Önce çalışmalarınızı kaydedin. Devam edilsin mi?");
        if (MessageBox.Show(this, warning, T("Seçili Uygulamaları Güncelle"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        _settings = settings;
        var operationSettings = CloneSettings(settings);
        operationSettings.UygulamalariOtomatikGuncelle = true;
        try { await _settingsStore.SaveAsync(_settings); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppListStatusText.Text = T("Ayarlar kaydedilemedi. Klasör izinlerini kontrol edin.") + " " + exception.Message;
            return;
        }

        var allOutcomes = new List<AppUpdateOutcome>();
        MaintenanceResult? latestBatchResult = null;
        var pendingIds = selectedIds;
        while (pendingIds.Length > 0)
        {
            var result = await RunApplicationUpdateBatchAsync(operationSettings, pendingIds);
            if (result is null) break;
            latestBatchResult = result;
            allOutcomes.AddRange(result.AppUpdateResults);

            var resultWindow = new UpdateResultsWindow(this, allOutcomes, _settings.Language);
            if (resultWindow.ShowDialog() != true || !resultWindow.RetryFailedRequested) break;
            pendingIds = result.AppUpdateResults
                .Where(outcome => outcome.Status == "Failed")
                .Select(outcome => outcome.Id)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        if (allOutcomes.Count == 0 && latestBatchResult is not null)
        {
            var diagnosis = latestBatchResult.Details.LastOrDefault(detail => detail.Contains("Öneri:", StringComparison.Ordinal));
            if (diagnosis is not null)
            {
                var localizedDiagnosis = UiTranslations.Translate(diagnosis, _settings.Language);
                AppListStatusText.Text = localizedDiagnosis;
                MessageBox.Show(this, localizedDiagnosis, T("Uygulama Güncelleme"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        if (allOutcomes.Count > 0)
        {
            var updated = allOutcomes.GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.OrderBy(item => item.At).Last()).Count(item => item.Status is "Updated" or "RestartRequired");
            var failed = allOutcomes.GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.OrderBy(item => item.At).Last()).Count(item => item.Status == "Failed");
            var skipped = allOutcomes.GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase).Select(group => group.OrderBy(item => item.At).Last()).Count(item => item.Status is "Skipped" or "NotAvailable");
            WindowsNotificationService.ShowAppUpdateComplete(_settings, updated, failed, skipped);
        }
        if (MainTabs.SelectedItem == UpdateHistoryTab) RefreshUpdateHistory();
    }

    private async Task<MaintenanceResult?> RunApplicationUpdateBatchAsync(MaintenanceSettings operationSettings, IReadOnlyCollection<string> packageIds)
    {
        PowerShellProgressSession? powerShellProgress = null;
        var powerShellFinalMessage = "Uygulama güncelleme işlemi sona erdi.";
        try
        {
            powerShellProgress = PowerShellProgressSession.Start();
            powerShellProgress.Report($"Başlangıç: {DateTime.Now:dd.MM.yyyy HH:mm:ss}");
            powerShellProgress.Report("Seçili uygulamalar ve güncelleme ayarları denetleniyor...");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MaintenanceStatusText.Text = T("PowerShell ilerleme penceresi açılamadı; işlem IdleCare ekranında devam edecek.") + " " + exception.Message;
        }

        var cancellation = new CancellationTokenSource();
        _maintenanceCancellation = cancellation;
        _maintenanceRunning = true;
        _applicationUpdateOnly = true;
        _maintenanceStepStartedAt = DateTime.Now;
        UpdateStatusPolling();
        _maintenanceStepName = "Uygulamalar";
        _maintenanceStepLabel = "Uygulamalar (winget)";
        RunNowButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        UpdateAllAppsButton.IsEnabled = false;
        HeaderStatusText.Text = T("Uygulama güncellemeleri çalışıyor.");
        AppListStatusText.Text = T("Uygulama güncellemeleri çalışıyor.");
        IProgress<string> progress = new Progress<string>(message =>
        {
            MaintenanceStatusText.Text = message;
            BackgroundMonitor.RecordActivity(_settings, message);
            if (MainTabs.SelectedItem == MonitoringTab) RefreshMonitoring();
        });
        var applicationUpdateFinished = false;
        MaintenanceResult? batchResult = null;
        try
        {
            batchResult = await _maintenanceService.RunApplicationsAsync(operationSettings, cancellation.Token, message =>
            {
                powerShellProgress?.Report(message);
                progress.Report(message);
            }, packageIds);
            applicationUpdateFinished = true;
            var summary = batchResult.SummaryLines.Select(line => line.Split('|', 3)).FirstOrDefault(parts => parts.Length == 3)?.ElementAtOrDefault(2);
            powerShellFinalMessage = summary ?? "Uygulama güncelleme adımı tamamlandı.";
            AppListStatusText.Text = summary is null ? T("Uygulama güncelleme adımı tamamlandı.") : UiTranslations.Translate(summary, _settings.Language);
        }
        catch (OperationCanceledException)
        {
            powerShellFinalMessage = "İşlem kullanıcı tarafından iptal edildi.";
            AppListStatusText.Text = T("Bakım iptal edildi.");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            powerShellFinalMessage = "Güncelleme başlatılamadı: " + exception.Message;
            AppListStatusText.Text = T("Güncelleme başlatılamadı:") + " " + exception.Message;
        }
        finally
        {
            powerShellProgress?.Complete(powerShellFinalMessage);
            if (applicationUpdateFinished)
                BackgroundMonitor.RecordActivityCompletion(_settings, powerShellFinalMessage);
            else
                BackgroundMonitor.ClearManualStatus();
            cancellation.Dispose();
            _maintenanceCancellation = null;
            _maintenanceRunning = false;
            _maintenanceStepStartedAt = null;
            _applicationUpdateOnly = false;
            _maintenanceStepName = "Temp";
            _maintenanceStepLabel = "Geçici dosyalar";
            RunNowButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            UpdateAllAppsButton.IsEnabled = true;
            RefreshMonitoring();
            RefreshMonitoringControls();
            UpdateStatusPolling();
            await LoadAppInventoryAsync(true);
        }
        return batchResult;
    }
}

