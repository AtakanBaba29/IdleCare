using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace IdleCare.Desktop;

public partial class MainWindow
{
    internal void BuildCleaningSettings()
    {
        var layout = new Grid();
        CleaningSettingsPanel.Children.Add(layout);

        var files = CleaningCard(layout, "\uE8B7", "Saklama süreleri");
        CleaningNote(files, "Süresi dolan dosyalar silinir. İndirilenler ve Geri Dönüşüm Kutusu için 0 temizliği kapatır.");
        CleaningChecks(files, "ClearTemporaryFiles");
        foreach (var key in new[] { "TempEskiGun", "IndirilenlerGun", "GeriDonusumGun" })
        {
            var row = CreateNumericSetting(key);
            row.Margin = new Thickness(0, 3, 0, 3);
            row.ColumnDefinitions[1].Width = new GridLength(64);
            AddEditorWithUndo(files, key, row);
        }
        CleaningChecks(files, "IndirilenlerGeriDonusumeGonder");
        CleaningNote(files, "Taşıma kapalıysa süresi dolan indirmeler kalıcı olarak silinir.");

        var caches = CleaningCard(layout, "\uE950", "Sistem ve uygulama önbellekleri");
        CleaningChecks(caches, "DnsOnbellegiTemizle", "StoreOnbellegiTemizle", "TeslimOptimizasyonuTemizle",
            "KucukResimOnbellegiTemizle", "DirectXShaderOnbellegiTemizle", "EkUygulamaOnbellegiTemizle");
        CleaningNote(caches, "Açık uygulamaların uygun önbellekleri temizlenir. Kilitli dosyalar bakım sırasında tekrar denenir. DirectX temizliği oyunların ilk açılışını uzatabilir.");

        CleaningChecks(caches, "AkilliOnbellek");
        CleaningNote(caches, "Hızla geri oluşan önbellekler otomatik bakımda 7 gün bekletilir. Elle bakımda temizlenir.");

        var browsers = CleaningCard(layout, "\uE774", "Tarayıcı verileri");
        CleaningChecks(browsers, "TarayiciOnbellegiTemizle", "TarayiciGecmisiniTemizle", "TarayiciOturumlariniTemizle");
        CleaningNote(browsers, "Chrome, Edge, Brave, Firefox ve Opera kapalıyken taranır. Giriş yapılan sitelerin verileri ayırt edilemiyorsa profil korunur.");
        CleaningNote(browsers, "Geçmiş ve sekme silme Chrome, Edge ve Brave için geçerlidir. Silinen sekmeler geri yüklenemez.");

        var privacy = CleaningCard(layout, "\uE72E", "Gizlilik ve günlükler");
        CleaningChecks(privacy, "SonKullanilanlariTemizle", "PanoGecmisiniTemizle", "WindowsGunlukleriniTemizle");
        CleaningNote(privacy, "Son Kullanılanlar temizlendiğinde dosyalarınız korunur. Windows sorunlarını inceliyorsanız bakım günlüklerini saklayın.");

        var memory = CleaningCard(layout, "\uE950", "RAM temizliği");
        CleaningChecks(memory, "RamTemizle");
        CleaningNote(memory, "İsteğe bağlıdır. Önbelleği boşaltmak uygulamaları geçici olarak yavaşlatabilir. Değiştirilen verilerin yazılması disk kullanımını artırabilir.");
        var choices = new StackPanel { Margin = new Thickness(18, 3, 0, 3) };
        memory.Children.Add(choices);
        CleaningChecks(choices, MemoryCleanup.Options);
        CleaningNote(memory, "Tüm öncelikler seçildiğinde düşük öncelikli liste de temizlenir.");

        // Reposition the existing editors so resizing preserves focus, unsaved input and undo.
        int columns = 0;
        layout.SizeChanged += (_, e) =>
        {
            int count = e.NewSize.Width >= 752 ? 2 : 1;
            if (columns == count) return;
            columns = count;
            layout.ColumnDefinitions.Clear();
            layout.RowDefinitions.Clear();
            for (int i = 0; i < count; i++) layout.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < layout.Children.Count; i++)
            {
                if (i % count == 0) layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var card = (Border)layout.Children[i];
                Grid.SetRow(card, i / count);
                Grid.SetColumn(card, i % count);
                card.Margin = new Thickness(i % count == 1 ? 6 : 0, 0, count == 2 && i % 2 == 0 ? 6 : 0, 12);
            }
        };
    }

    private StackPanel CleaningCard(Grid host, string icon, string title)
    {
        var panel = new StackPanel();
        Grid.SetIsSharedSizeScope(panel, true);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var accent = (Brush)FindResource("AccentBrush");
        header.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(229, 245, 242)),
            Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = accent }
        });
        header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16,
            VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("InkBrush"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(header);
        host.Children.Add(CreateCard(panel, Brushes.White, Color.FromRgb(214, 226, 227), 12, new Thickness(18, 15, 18, 12)));
        return panel;
    }

    private void CleaningChecks(Panel panel, params string[] names)
    {
        foreach (var name in names)
        {
            var check = NewSettingCheck(name);
            check.Margin = new Thickness(0, 5, 0, 3);
            AddEditorWithUndo(panel, name, check);
        }
    }

    private static void CleaningNote(Panel panel, string message) =>
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 17,
            Foreground = new SolidColorBrush(Color.FromRgb(79, 100, 114)), Margin = new Thickness(0, 3, 0, 4) });
}
