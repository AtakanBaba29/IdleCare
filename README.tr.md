<p align="center">
  <img src="docs/images/header.png" width="100%" alt="IdleCare">
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>Türkçe</strong>
</p>

<p align="center">
  <strong>Bilgisayarın boştayken gereksiz dosyaları temizle, uygulamaları güncelle ve Windows’u denetle.</strong><br>
  Hangi işlemlerin ne zaman çalışacağını seç. Elle bakım başlatırken tahmini dosya sayısını ve boyutunu önceden gör.
</p>

<p align="center">
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/download/v4.8.1/IdleCare-4.8.1-Setup.exe"><img src="docs/images/download-tr.png" width="290" alt="Windows x64 için IdleCare indir"></a>
</p>

<p align="center">
  <strong>v4.8.1</strong> · 42,2 MiB · <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.8.1">Sürüm notları</a> · <a href="https://github.com/AtakanBaba29/IdleCare/releases">Tüm sürümler</a>
</p>

<details>
<summary><strong>PowerShell ile indir</strong></summary>

Bu komut kurulum dosyasının bağlantısını varsayılan tarayıcında açar. GitHub hesabı veya GitHub CLI gerekmez.

~~~powershell
Start-Process 'https://github.com/AtakanBaba29/IdleCare/releases/download/v4.8.1/IdleCare-4.8.1-Setup.exe'
~~~

</details>

## 4.8.1 ile gelenler

- Geri yükleme noktası geç görünürse IdleCare doğrulamayı yeniden dener. Doğrulama başarısız olursa bakım durur ve Windows hata kodu varsa gösterilir.
- Güvenlik kontrolü devam etmeyi engellese de 24 saatlik süre ilk başlangıçtan itibaren işler. Bakım ayarlarını değiştirirsen plan geçersiz olur. Elle iptal ettiğin bakım kendiliğinden devam etmez.
- WinGet kısayolu başlatılamadığında kayıtlı Microsoft paketine başvurulur. İlerleme yüzdesinin yanlışlıkla sıfırlanması düzeltildi.
- Defender tarama hataları ve yönetici onayı iptalleri ayrı gösterilir. Sürücü tablosunun çevirileri ve eksik kapasite gösterimi düzeltildi.
- Ölçülü ağ denetimi Türkçe karakterli ağ adlarını tanır. Saat geri alındığında İzleme ekranı güncel kalır.

## Temizlik ve güncelleme tercihleri

- **Akıllı önbellek temizliği** hızla yeniden dolan önbelleklerin otomatik temizliğini yedi gün erteler. Bu klasörleri elle temizleyebilir veya özelliği **Temizlik** sekmesinden kapatabilirsin.
- **Bu sürümü atla** seçeneğiyle bir uygulamanın yalnızca belirli bir sürümünü atlayabilirsin. Kurulum başlatmadan kaydetmek için güncelleme önizlemesinde **Atlamaları Kaydet** düğmesine bas. Geri almak için işareti kaldırıp tekrar kaydet.
- **Temizlik Geçmişi** silinen dosyaların boyutunu ve diskteki net boş alan değişimini ayrı gösterir. Güncellemeler ve diğer uygulamalar bakım sırasında yer kullanabildiği için bu iki değer farklı olabilir.

## İlk temizlik

Kurulum için [`IdleCare-4.8.1-Setup.exe`](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.8.1/IdleCare-4.8.1-Setup.exe) dosyasını aç. Kurulum yönetici izni ister ve .NET 10 çalışma ortamını içerir. Türkçe, İngilizce veya Rusça seçebilirsin.

Kurulum dosyası dijital imzalı olmadığı için Windows bilinmeyen yayıncı uyarısı gösterebilir. Dosyanın SHA-256 değerini [sürüm notlarında belirtilen değerle](https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.8.1) karşılaştırabilirsin.

IdleCare zaten kuruluysa değişikliklerini kaydet. Devam eden bakım veya bekleyen yeniden başlatma varsa tamamlanmasını bekle. **Genel → IdleCare Güncellemelerini Denetle** seçeneğini kullan. IdleCare, kurulumu açmadan önce indirilen dosyanın SHA-256 değerini doğrular.

Bakımı yalnızca elle başlatmak istiyorsan kurulumda otomatik izleme seçimini kaldır. İzleme açıksa IdleCare oturum açtığında çalışır. Varsayılan ayarlarda bilgisayarın 16 dakika boşta kalması ve önceki bakımın üzerinden en az 24 saat geçmesi gerekir. İşlemci yükü, ağ trafiği ve pil düzeyi de bakımı erteleyebilir.

1. **Temizlik** sekmesinde hangi önbelleklerin temizleneceğini ve dosyaların kaç gün saklanacağını seç. Bir ayarı değiştirdiysen **Kaydet** düğmesine bas.
2. **İzleme → Bakımı Başlat** yoluyla önizlemeyi aç.
3. İşlemleri inceleyip onayla. Etkin adımı ve tahmini kalan süreyi **İzleme** sekmesinden, sonuçları **Temizlik Geçmişi** sekmesinden takip et.

Windows sürücüsünde Sistem Koruması kapalıysa IdleCare önce açmayı dener. Geri yükleme noktası doğrulanamazsa tam bakım temizlikten önce durur. IdleCare yalnızca kendisinin oluşturduğunu doğrulayabildiği noktaların en yeni beşini saklar. Elle oluşturduğun noktalara dokunmaz.

Doğrulama başarısız olursa **İzleme → Bakım notları** bölümünde Windows hata koduna bak. **Tanılama ve Onarım → Sistem Koruması’nı Aç** düğmesiyle Windows sürücüsünün koruma durumunu ve ayrılan disk alanını kontrol et.

![IdleCare’de akıllı önbellek temizliği açık, İndirilenler ve Geri Dönüşüm Kutusu temizliği kapalı](docs/images/cleanup-tr.png)

Yeni profilde **0 gün**, İndirilenler ve Geri Dönüşüm Kutusu temizliğini kapalı tutar. Tarayıcı geçmişi ve kayıtlı sekmeler de varsayılan olarak korunur. RAM temizliği isteğe bağlıdır ve varsayılan olarak kapalıdır.

## Neleri ayarlayabilirsin?

| Yapmak istediğin işlem | İlgili bölüm |
| --- | --- |
| Bilgisayar boştayken bakım başlatmak | **Genel** sekmesinde boşta kalma süresini, bakım aralığını, işlemci ve ağ eşiklerini ayarla. |
| Güncellenecek uygulamaları seçmek | **Uygulamalar** sekmesinde güncellemeleri önizle ve istemediğin paketleri kimlikleriyle hariç tut. WinGet, Microsoft Store ve desteklenen üretici araçları ayrı ayrı denetlenir. |
| Windows güncellemelerini yönetmek | **Sistem ve Güncellemeler** sekmesinde Windows ve sürücü güncelleme tercihlerini belirle. |
| Bilgisayarın durumunu incelemek | **Tanılama ve Onarım** sekmesinde sürücü sağlığını ve varsa pil bilgilerini incele. Windows onarım araçlarını da buradan açabilirsin. |
| Bakım sonucunu görmek | **İzleme** sekmesinde “Güncellendi” olarak bildirilen uygulamaların oranını gör. **Temizlik Geçmişi** sekmesinde silinen dosyaları, net boş alan değişimini ve uyarıları incele. |

## Kurulum ve veriler

<details>
<summary>Hangi Windows sürümlerinde denendi?</summary>

Otomatik kontroller Windows 11 x64 üzerinde çalıştırıldı. 4.8.1 sürümüne yükseltme henüz kurulu bir sistemde denenmedi. Windows 10 x64 üzerinde kurulum ve açılış henüz doğrulanmadı. Kullanılabilen güncelleme kaynakları bilgisayarda kurulu araçlara bağlıdır.

</details>

<details>
<summary>Ayarlar ve günlükler nerede saklanır?</summary>

- Ayarlar — `%LOCALAPPDATA%\IdleCare\settings.json`
- Günlükler ve bakım geçmişi — `%LOCALAPPDATA%\IdleCare\temizle geçmişi`

</details>

<details>
<summary>IdleCare nasıl kaldırılır?</summary>

IdleCare üzerinden DiagTrack’i kapattıysan ve değişikliği geri almak istiyorsan kaldırmadan önce **Sistem ve Güncellemeler → Windows gizliliği → Önceki ayarı geri yükle** seçeneğini kullan.

Windows’ta **Ayarlar → Uygulamalar** bölümünü aç. Kurulu uygulamalar arasında **IdleCare**’i bulup **Kaldır**’ı seç. Kişisel ayarlar ve günlükler bilgisayarda kalır.

</details>

## Kaynak kodu ve geliştirme

[v4.8.1 kaynak kodu](https://github.com/AtakanBaba29/IdleCare/tree/v4.8.1) · [Derleme kılavuzu](IdleCare.Desktop/README.md) · [Testler](IdleCare.CompatibilityTests) · [Kurulum betiği](IdleCare.Installer) · [Sürüm geçmişi](History.txt) · [Hata bildir](https://github.com/AtakanBaba29/IdleCare/issues/new?template=bug_report.md)

IdleCare, yapay zekâ tarafından üretilen kodlarla geliştirilen bir C# ve WPF uygulamasıdır. [MIT Lisansı](LICENSE) ile yayımlanır.
