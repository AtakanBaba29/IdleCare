using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static IdleCare.Desktop.DiagTrackPrivacy;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    internal Border PrivacyCard(Func<Status> inspect)
    {
        var panel = new StackPanel();
        panel.Children.Add(CreateSectionHeading("Windows gizliliği", 8));
        panel.Children.Add(new TextBlock
        {
            Text = "DiagTrack, Windows tanılama ve kullanım verilerini işler. Hizmeti kapatmak tüm veri gönderimini durdurmaz.",
            TextWrapping = TextWrapping.Wrap
        });
        var state = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 9, 2, 7), FontWeight = FontWeights.SemiBold };
        panel.Children.Add(state);
        var actions = new WrapPanel();
        var disable = CreateButton("DiagTrack’i kapat", null, 145);
        var restore = CreateButton("Önceki ayarı geri yükle", null, 165);
        var refresh = CreateButton("Durumu yenile", null, 120);
        disable.IsEnabled = restore.IsEnabled = false;
        actions.Children.Add(disable);
        actions.Children.Add(restore);
        actions.Children.Add(refresh);
        panel.Children.Add(actions);
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 3, 2, 4) };
        panel.Children.Add(message);
        var links = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        links.Children.Add(CreateButton("Tanılama ve geri bildirim ↗", (_, _) => Open("ms-settings:privacy-feedback"), 190));
        links.Children.Add(CreateButton("Reklam ve öneri ayarları ↗", (_, _) => Open("ms-settings:privacy-general"), 190));
        panel.Children.Add(links);
        bool working = false;
        disable.Click += async (_, _) => await Request(false);
        restore.Click += async (_, _) => await Request(true);
        refresh.Click += (_, _) => Refresh();
        var card = CreateCard(panel, Brushes.White, Color.FromRgb(228, 234, 242), 12, new Thickness(18, 16, 18, 10));
        card.IsVisibleChanged += (_, _) => { if (card.IsVisible && !working) Refresh(); };
        return card;

        void Open(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception e) when (Expected(e)) { SetStatus(message, "Windows gizlilik ayarları açılamadı."); }
        }

        Status? Refresh()
        {
            disable.IsEnabled = restore.IsEnabled = false;
            SetStatus(message, "");
            try
            {
                var status = inspect();
                SetStatus(state, () => "DiagTrack · " + T(status.Current.Running ? "Çalışıyor" : "Durduruldu")
                    + " · " + T(status.Current.Mode switch
                    {
                        Startup.Automatic => "Otomatik", Startup.Delayed => "Otomatik (gecikmeli)",
                        Startup.Manual => "Elle", _ => "Devre dışı"
                    }));
                disable.IsEnabled = status.CanDisable;
                restore.IsEnabled = status.CanRestore;
                if (status.Managed) SetStatus(message, "Tanılama ayarları ilkeyle yönetiliyor.");
                else if (status.Current is { Mode: Startup.Disabled, Running: true })
                    SetStatus(message, "Otomatik başlatma kapalı. DiagTrack çalışmaya devam ediyor.");
                else if (!status.CanDisable && !status.CanRestore)
                    SetStatus(message, "Hizmet zaten devre dışı. IdleCare tarafından kaydedilmiş bir ayar yok.");
                else SetStatus(message, "Hizmet değişikliği tüm kullanıcıları etkiler ve yönetici izni gerektirir.");
                return status;
            }
            catch (Exception error) when (Expected(error))
            {
                SetStatus(state, "DiagTrack durumu okunamadı.");
                return null;
            }
        }

        async Task Request(bool undo)
        {
            if (working || Refresh() is not { } before || !(undo ? before.CanRestore : before.CanDisable)) return;
            var prompt = undo ? "DiagTrack için önceki başlatma ayarı ve çalışma durumu geri yüklensin mi?"
                : "DiagTrack tüm kullanıcılar için devre dışı bırakılsın mı? Tanılama ve bazı bağlı özellikler etkilenebilir. Önceki ayarı buradan geri yükleyebilirsin.";
            if (MessageBox.Show(this, T(prompt), T("Windows gizliliği"), MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            working = true;
            actions.IsEnabled = false;
            SetStatus(message, "Hizmet ayarı uygulanıyor…");
            Result result;
            try { result = await RequestPrivacyChange(undo); }
            finally { working = false; actions.IsEnabled = true; }
            var after = Refresh();
            if (result == Result.Success && (after == null || (undo
                ? after.Value.Current != before.Backup || after.Value.Backup != null
                : !after.Value.CanRestore))) result = Result.Incomplete;
            SetStatus(message, result switch
            {
                Result.Success => undo ? "Önceki DiagTrack ayarı geri yüklendi." : "DiagTrack devre dışı bırakıldı.",
                Result.Unchanged => "Hizmet ayarı değişmedi.",
                Result.Cancelled => "Yönetici onayı iptal edildi.",
                Result.Managed => "Tanılama ayarları ilkeyle yönetiliyor.",
                Result.Account => "Aynı Windows hesabıyla yönetici onayı verin.",
                Result.Busy => "Bakım veya yeniden başlatma tamamlandığında tekrar deneyin.",
                Result.Incomplete => "Hizmet değişikliği doğrulanamadı. Durumu yenileyip kontrol edin.",
                _ => "DiagTrack ayarı uygulanamadı. Windows izinlerini kontrol edin."
            });
        }
    }

    private static async Task<Result> RequestPrivacyChange(bool restore)
    {
        try
        {
            if (Environment.ProcessPath is not { } executable) return Result.Failed;
            var info = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            info.ArgumentList.Add("--privacy-diagtrack");
            info.ArgumentList.Add(restore ? "restore" : "disable");
            info.ArgumentList.Add(WindowsContext.CurrentUserSid());
            using var worker = Process.Start(info);
            if (worker is null) return Result.Failed;
            await worker.WaitForExitAsync();
            return Enum.IsDefined((Result)worker.ExitCode) ? (Result)worker.ExitCode : Result.Failed;
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { return Result.Cancelled; }
        catch (Exception e) when (Expected(e)) { return Result.Failed; }
    }
}
