using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace IdleCare.Desktop;

internal sealed record MaintenancePreviewEntry(string Action, string Files, string Size, string Note)
{
    internal bool SystemTask { get; init; }
    internal bool NoFiles { get; init; }
}

internal static class MaintenancePreviewService
{
    public static Task<IReadOnlyList<MaintenancePreviewEntry>> BuildAsync(MaintenanceSettings settings, CancellationToken token) =>
        Task.Run<IReadOnlyList<MaintenancePreviewEntry>>(() => Build(settings, token), token);

    private static IReadOnlyList<MaintenancePreviewEntry> Build(MaintenanceSettings settings, CancellationToken token)
    {
        var rows = new List<MaintenancePreviewEntry>();
        if (settings.Backup.Enabled)
            rows.Add(new("Dosya yedeği", "—", "—",
                "Yedek eksikse İndirilenler ve Geri Dönüşüm Kutusu temizlenmez. Kutunun içeriği dosya yedeğine dahil değildir.")
                { SystemTask = true });
        var cutoff = DateTime.Now.AddDays(-settings.TempEskiGun);
        foreach (var target in CleanupEngine.BuildTargets(settings, cutoff))
        {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(target.Path) && !CleanupScope.CanScan(target.Path))
            {
                rows.Add(new(target.Label, "—", "—", "Bağlantılı veya korunan klasör atlanacak."));
                continue;
            }
            var (count, bytes, complete) = EstimateFiles(target.Path, target.Before, target.Patterns, token);
            rows.Add(new(target.Label, !complete && count == 0 ? "—" : count.ToString("N0"), MaintenanceResult.FormatBytes(bytes),
                !complete ? (count == 0 ? "Boyut önizlemede ölçülemedi. Klasör bakım sırasında denetlenir."
                    : "Kısmi tahmin. Gerçek miktar daha yüksek olabilir.") : target.Label == "NVIDIA DXCache" && count > 0
                        ? "Kilitli grafik önbellekleri izleyici çalışırken 24 saate kadar yeniden denenir." : "")
                { NoFiles = complete && count == 0 });
        }

        if (MemoryCleanup.Selected(settings).Any())
            rows.Add(new("RAM temizliği", "—", "—", "Seçili bellek işlemleri yürütülecek."));

        if (settings.TarayiciOnbellegiTemizle)
        {
            var running = new[] { "chrome", "msedge", "brave", "opera", "firefox" }.Where(IsRunning).ToArray();
            rows.Add(new("Tarayıcı önbelleği", "—", "Boyut tahmini yok", running.Length > 0
                ? "Açık tarayıcılar bakım sırasında atlanabilir: " + string.Join(", ", running)
                : "Giriş yapılan sitelerin verileri ayırt edilemiyorsa profil korunur."));
        }
        if (settings.EkUygulamaOnbellegiTemizle)
            rows.Add(new("Uygulama önbellekleri ve günlükleri", "—", "Kısmi tarama", "Açık uygulamalarda uygun önbellek dosyaları temizlenir. Etkin günlükler ve veritabanları korunur."));
        if (settings.IndirilenlerGun > 0 && settings.Backup.Enabled && !settings.Backup.Sources.Contains("Downloads"))
            rows.Add(new("İndirilenler", "—", "—", "İndirilenler yedekleme kapsamı dışında. Bu klasör temizlenmeyecek."));
        else if (settings.IndirilenlerGun > 0)
        {
            var downloadPath = IdleCarePaths.DownloadsDirectory;
            if (!Directory.Exists(downloadPath) || !CleanupScope.CanScan(downloadPath, downloadStage: true))
                rows.Add(new("İndirilenler", "—", "—", "İndirilenler klasörü açılamadı veya güvenli bir temizleme konumu değil. İşlem atlandı."));
            else
            {
                var downloadCutoff = DateTime.Now.AddDays(-settings.IndirilenlerGun);
                var (count, bytes, complete) = EstimateTopLevelFiles(downloadPath, downloadCutoff, token);
                rows.Add(new("Eski İndirilenler", !complete && count == 0 ? "—" : count.ToString("N0"), MaintenanceResult.FormatBytes(bytes),
                    (complete ? "" : "Kısmi tahmin. Gerçek miktar daha yüksek olabilir." + Environment.NewLine) +
                    downloadPath + Environment.NewLine + (settings.IndirilenlerGeriDonusumeGonder ? "Geri Dönüşüm Kutusu'na taşınacak." : "Kalıcı silinecek.")));
            }
        }
        else rows.Add(new("İndirilenler", "—", "—", "Temizleme ayarlardan kapalı."));

        if (settings.GeriDonusumGun > 0)
            rows.Add(new("Eski Geri Dönüşüm Kutusu öğeleri", "—", "Boyut hesaplanamıyor", $"{settings.GeriDonusumGun} günden eski uygun öğeler kalıcı silinebilir."));
        if (settings.TarayiciGecmisiniTemizle) rows.Add(new("Tarayıcı geçmişleri", "—", "—", "Kapalı tarayıcıların geçmişi silinir. Bu işlem geri alınamaz."));
        if (settings.TarayiciOturumlariniTemizle) rows.Add(new("Tarayıcı oturumları", "—", "—", "Kapalı tarayıcıların son oturumundaki sekmeler geri yüklenemez."));
        if (settings.PanoGecmisiniTemizle) rows.Add(new("Panodaki içerik", "—", "—", "Panoya en son kopyalanan içerik silinir."));
        if (settings.SonKullanilanlariTemizle) rows.Add(new("Son Kullanılanlar listesi", "—", "—", "Kısayol geçmişi temizlenecek."));
        if (settings.DnsOnbellegiTemizle || settings.StoreOnbellegiTemizle || settings.TeslimOptimizasyonuTemizle)
            rows.Add(new("DNS / Store / Teslim İyileştirme", "—", "Boyut ölçülemiyor", "Seçilen önbellekler temizlenir. Boyutları önceden hesaplanamaz."));
        var systemStart = rows.Count;
        if (settings.GeriYuklemeNoktasi) rows.Add(new("Sistem geri yükleme noktası", "—", "Disk alanı değişebilir", "Bakım başlamadan önce Windows geri yükleme noktası oluşturulacak."));
        static string UpdateMode(string mode) => mode == "kur" ? "Otomatik İndir ve Kur" : "Sadece Listele";
        rows.Add(settings.WindowsGuncelle != "kapali"
            ? new("Windows güncellemeleri", "—", "İndirme miktarı bilinmiyor", UpdateMode(settings.WindowsGuncelle))
            : new("Windows güncellemeleri", "—", "—", "Windows güncellemeleri ayarlardan kapalı."));
        rows.Add(settings.SurucuGuncelle != "kapali"
            ? new("Sürücü güncellemeleri", "—", "İndirme miktarı bilinmiyor", UpdateMode(settings.SurucuGuncelle))
            : new("Sürücü güncellemeleri", "—", "—", "Sürücü güncellemeleri ayarlardan kapalı."));
        rows.Add(settings.UygulamalariOtomatikGuncelle
            ? new("Uygulama güncellemeleri", "—", "İndirme miktarı bilinmiyor", "Paket listesi bakım sırasında okunur; açık uygulamalar ayarlarına göre kapatılabilir.")
            : new("Uygulama güncellemeleri", "—", "—", "Otomatik uygulama güncellemeleri ayarlardan kapalı."));
        rows.Add(new("Microsoft Defender hızlı taraması", "—", "Alan açmaz", "Bakım sırasında Windows Defender tanımları güncellenir ve hızlı tarama başlatılır."));
        if (settings.OlayTaramasi) rows.Add(new("Olay günlüğü taraması", "—", "Alan açmaz", "Son 24 saatteki ciddi Windows sistem hataları denetlenecek."));
        if (settings.KullanilmayanUygulamalariTara && settings.KullanilmayanUygulamaGun > 0)
            rows.Add(new("Kullanılmayan uygulama önerileri", "—", "Alan açmaz", $"Son {settings.KullanilmayanUygulamaGun} günde kullanılmadığı doğrulanan uygulamalar listelenebilir; kaldırma isteğe bağlıdır."));
        if (settings.OyunModuAcikTut) rows.Add(new("Windows Oyun Modu", "—", "—", "Kapalıysa bakım sırasında açılacak."));
        if (MaintenancePlan.HeavyDue(settings, true, DateTimeOffset.Now, settings.LastHeavyMaintenanceAt))
            rows.Add(new("DISM bileşen temizliği", "—", "Önceden hesaplanamaz", "Bileşen deposu sağlıklıysa eski Windows bileşenleri temizlenecek."));
        if (settings.ResetBase && settings.EskiBilesenleriTemizle)
            rows.Add(new("DISM ResetBase", "—", "Önceden hesaplanamaz", "Seçiliyse eski Windows güncellemelerinin kaldırılmasını geri döndürülemez hâle getirir; başlamadan önce ayrıca onay istenir."));
        for (int i = systemStart; i < rows.Count; i++) rows[i] = rows[i] with { SystemTask = true };
        return rows;
    }

    private static (long Count, long Bytes, bool Complete) EstimateFiles(string root, DateTime before, string[]? patterns, CancellationToken token)
    {
        if (!Directory.Exists(root)) return (0, 0, true);
        long count = 0, bytes = 0;
        var complete = true;
        var watch = Stopwatch.StartNew();

        if (patterns is not null)
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(root))
                {
                    token.ThrowIfCancellationRequested();
                    if (watch.Elapsed > TimeSpan.FromSeconds(1) || count >= 50_000) return (count, bytes, false);
                    if (!patterns.Any(pattern => MatchesFileName(Path.GetFileName(path), pattern))) continue;
                    try
                    {
                        var info = new FileInfo(path);
                        if (!CleanupScope.IsCandidate(info, before)) continue;
                        bytes += info.Length;
                        count++;
                    }
                    catch (IOException) { complete = false; }
                    catch (UnauthorizedAccessException) { complete = false; }
                }
            }
            catch (IOException) { complete = false; }
            catch (UnauthorizedAccessException) { complete = false; }
            return (count, bytes, complete);
        }

        var downloads = IdleCarePaths.DownloadsDirectory;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            if (watch.Elapsed > TimeSpan.FromSeconds(1) || count >= 50_000) return (count, bytes, false);
            var current = pending.Pop();
            if (CleanupScope.InDownloads(current, downloads) || CleanupScope.InBackupStore(current)) continue;
            try
            {
                foreach (var path in Directory.EnumerateFileSystemEntries(current))
                {
                    token.ThrowIfCancellationRequested();
                    if (watch.Elapsed > TimeSpan.FromSeconds(1) || count >= 50_000) return (count, bytes, false);
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            if ((attributes & FileAttributes.ReparsePoint) == 0) pending.Push(path);
                            continue;
                        }
                        var info = new FileInfo(path);
                        if (!CleanupScope.IsCandidate(info, before)) continue;
                        bytes += info.Length;
                        count++;
                    }
                    catch (IOException) { complete = false; }
                    catch (UnauthorizedAccessException) { complete = false; }
                }
            }
            catch (IOException) { complete = false; }
            catch (UnauthorizedAccessException) { complete = false; }
        }
        return (count, bytes, complete);
    }

    private static (long Count, long Bytes, bool Complete) EstimateTopLevelFiles(string root, DateTime before, CancellationToken token)
    {
        if (!Directory.Exists(root)) return (0, 0, true);
        long count = 0, bytes = 0;
        var complete = true;
        try
        {
            var watch = Stopwatch.StartNew();
            foreach (var path in Directory.EnumerateFiles(root))
            {
                token.ThrowIfCancellationRequested();
                if (watch.Elapsed.TotalSeconds > 1) return (count, bytes, false);
                try
                {
                    var info = new FileInfo(path);
                    if (!CleanupScope.IsCandidate(info, before, downloads: true)) continue;
                    count++; bytes += info.Length;
                }
                catch (IOException) { complete = false; }
                catch (UnauthorizedAccessException) { complete = false; }
            }
            return (count, bytes, complete);
        }
        catch (IOException) { return (count, bytes, false); }
        catch (UnauthorizedAccessException) { return (count, bytes, false); }
    }

    private static bool MatchesFileName(string fileName, string pattern)
    {
        var expression = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(fileName, expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool IsRunning(string processName)
    {
        try
        {
            var matches = Process.GetProcessesByName(processName);
            foreach (var process in matches) process.Dispose();
            return matches.Length > 0;
        }
        catch { return false; }
    }
}

internal sealed class MaintenancePreviewWindow : Window
{
    public MaintenancePreviewWindow(Window owner, IReadOnlyList<MaintenancePreviewEntry> entries, string language)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = UiTranslations.Translate("IdleCare · Temizlik Önizlemesi", language);
        Width = 830;
        Height = 670;
        MinWidth = 420;
        MinHeight = 440;
        Background = (System.Windows.Media.Brush)FindResource("PageBrush");
        var layout = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock { Text = UiTranslations.Translate("Bakım önizlemesi", language), FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = UiTranslations.Translate("Boyutlar tahminidir. Kullanılan dosyalar atlanabilir. Güncellemeler ve geri yükleme noktası bu hesaba dahil değildir.", language), Margin = new Thickness(0, 5, 0, 0), Foreground = System.Windows.Media.Brushes.DarkSlateGray, TextWrapping = TextWrapping.Wrap });
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var footer = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = UiTranslations.Translate("İptal", language), Width = 110, Height = 36, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancel.Click += (_, _) => DialogResult = false;
        var proceed = new Button { Content = UiTranslations.Translate("Bakımı Başlat", language), Width = 170, Height = 36, IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        proceed.Click += (_, _) => DialogResult = true;
        footer.Children.Add(cancel); footer.Children.Add(proceed);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        var list = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
        var empty = entries.Where(e => e.NoFiles).ToList();
        void AddGroup(string title, IEnumerable<MaintenancePreviewEntry> items)
        {
            var rows = new StackPanel();
            foreach (var entry in items)
                rows.Children.Add(PreviewRow(entry, language));
            if (rows.Children.Count == 0) return;
            list.Children.Add(new TextBlock { Text = UiTranslations.Translate(title, language),
                FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("AccentBrush"),
                Margin = new Thickness(1, 10, 0, 7) });
            list.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = Brushes.White,
                BorderBrush = (Brush)FindResource("LineBrush"), BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 2, 14, 2), Child = rows });
        }
        AddGroup("Dosya temizliği ve gizlilik", entries.Where(e => !e.SystemTask && !e.NoFiles));
        if (empty.Count > 0)
            list.Children.Add(new Expander
            {
                Header = UiTranslations.Translate("Uygun dosya bulunmayan konumlar", language) + $" ({empty.Count})",
                Margin = new Thickness(2, 9, 0, 3),
                Content = new TextBlock { Text = string.Join("  ·  ", empty.Select(e => UiTranslations.Translate(e.Action, language))),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 6, 0, 4) }
            });
        AddGroup("Sistem bakımı ve güncellemeler", entries.Where(e => e.SystemTask));
        layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = new Border { Background = Background, Child = layout };
        MainWindow.FitWindow(this);
    }

    private Border PreviewRow(MaintenancePreviewEntry entry, string language)
    {
        var row = new DockPanel();
        if (entry.Files != "—")
        {
            var count = new TextBlock { FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right,
                Foreground = (Brush)FindResource("AccentBrush"), MaxWidth = 148, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 0, 0, 0),
                Text = entry.Files == "1"
                    ? string.Format(UiTranslations.Translate("1 dosya  ·  {0}", language), entry.Size)
                    : string.Format(UiTranslations.Translate("{0} dosya  ·  {1}", language), entry.Files, entry.Size) };
            DockPanel.SetDock(count, Dock.Right);
            row.Children.Add(count);
        }
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = UiTranslations.Translate(entry.Action, language),
            TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold });
        if (entry.Note.Length > 0)
            body.Children.Add(new TextBlock { Text = string.Join(Environment.NewLine, entry.Note.Split(Environment.NewLine)
                    .Select(part => Path.IsPathFullyQualified(part) ? part : UiTranslations.Translate(part, language))),
                Foreground = new SolidColorBrush(Color.FromRgb(79, 100, 114)), FontSize = 12,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        row.Children.Add(body);
        return new Border { Child = row, Padding = new Thickness(0, 8, 0, 8),
            BorderBrush = (Brush)FindResource("PageBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }
}
