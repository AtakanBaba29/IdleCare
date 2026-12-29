using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    internal static CancellationToken FinishUpdateTransfer(CancellationTokenSource deadline)
    {
        // Network time is bounded. Waiting for the editor must only be cancelled by Exit.
        deadline.CancelAfter(Timeout.InfiniteTimeSpan);
        deadline.Token.ThrowIfCancellationRequested();
        return deadline.Token;
    }

    private bool CanInstallUpdate()
    {
        if (HasUnsavedSettings() || _savingBeforeClose)
            SetStatus(IdleCareUpdateStatus, "Güncellemeden önce ayarları kaydedin.");
        else if (_maintenanceRunning || HasElevatedMaintenanceWorker || _maintenanceDialogActive
            || MonitorStatusReader.IsMaintenanceRunning() || MonitorStatusReader.IsRestartPending())
            SetStatus(IdleCareUpdateStatus, "Bakım veya yeniden başlatma tamamlandığında tekrar deneyin.");
        else return true;
        return false;
    }

    private async void CheckIdleCareUpdate_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (!button.IsEnabled || !CanInstallUpdate()) return;
        button.IsEnabled = false;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        void Stop(object? source, EventArgs args) => cancellation.Cancel();
        Closed += Stop;
        try
        {
            SetStatus(IdleCareUpdateStatus, "GitHub üzerinden yeni sürüm denetleniyor…");
            var release = await IdleCareUpdates.CheckAsync(cancellation.Token);
            // The time spent waiting for a visible editor and user consent is
            // not a network timeout. Start a fresh deadline for the download.
            var editorToken = FinishUpdateTransfer(cancellation);
            if (release is null)
            {
                SetStatus(IdleCareUpdateStatus, "IdleCare güncel.", "  ·  " + IdleCareUpdates.Installed);
                return;
            }
            SetStatus(IdleCareUpdateStatus, "Yeni sürüm mevcut.", "  ·  " + release.Version);
            if (!await CanShowDialogAsync(editorToken) || !CanInstallUpdate() || MessageBox.Show(this,
                $"IdleCare {IdleCareUpdates.Installed} → {release.Version}   ({MaintenanceResult.FormatBytes(release.Size)})\n\n"
                + T("Kurulum dosyası GitHub’dan indirilecek ve SHA-256 değeri kontrol edilecek. Bu kontrol yayıncı imzası yerine geçmez. IdleCare kapatılıp kurulum açılsın mı?"),
                T("IdleCare güncellemesi"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
            cancellation.CancelAfter(TimeSpan.FromMinutes(5));
            SetStatus(IdleCareUpdateStatus, "Kurulum dosyası indiriliyor ve doğrulanıyor…");
            await IdleCareUpdates.InstallAsync(release, async path =>
            {
                try
                {
                    if (!await CanShowDialogAsync(FinishUpdateTransfer(cancellation))) return false;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    if (_trayWindow != 0) SetStatus(IdleCareUpdateStatus, "Kurulum iptal edildi.");
                    return false;
                }
                if (!CanInstallUpdate()) return false;
                using var installer = Process.Start(new ProcessStartInfo(path, "/NORESTART")
                {
                    UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)!
                }) ?? throw new InvalidOperationException();
                CloseEditor(stopMonitor: false);
                return true;
            }, cancellation.Token);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SetStatus(IdleCareUpdateStatus, "Kurulum iptal edildi.");
        }
        catch (OperationCanceledException)
        {
            if (_trayWindow != 0) SetStatus(IdleCareUpdateStatus, "Bağlantı zaman aşımına uğradı. Tekrar deneyin.");
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or KeyNotFoundException or FormatException)
        {
            SetStatus(IdleCareUpdateStatus, "Sürüm veya dosya doğrulanamadı. Kurulum başlatılmadı.");
        }
        catch (UpdateLimitException ex)
        {
            SetStatus(IdleCareUpdateStatus, () => string.Format(
                T("GitHub istek sınırına ulaşıldı. {0:HH:mm:ss} sonrasında tekrar deneyin."), ex.RetryAt.ToLocalTime()));
        }
        catch (System.Net.Http.HttpRequestException ex)
        {
            SetStatus(IdleCareUpdateStatus, "GitHub üzerinden güncelleme alınamadı. Daha sonra tekrar deneyin.",
                ex.StatusCode is { } code ? $" (HTTP {(int)code})" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            SetStatus(IdleCareUpdateStatus, "Güncelleme işlemi tamamlanamadı.", " " + ex.Message);
        }
        finally
        {
            Closed -= Stop;
            button.IsEnabled = true;
        }
    }
}
