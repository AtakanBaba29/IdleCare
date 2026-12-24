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
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/download/v4.6.0/IdleCare-4.6.0-Setup.exe"><img src="docs/images/download-tr.png" width="290" alt="Windows x64 için IdleCare indir"></a>
</p>

<p align="center">
  <strong>v4.6.0</strong> · 42,1 MiB · <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.6.0">Sürüm notları</a> · <a href="https://github.com/AtakanBaba29/IdleCare/releases">Tüm sürümler</a>
</p>

<details>
<summary><strong>PowerShell ile indir</strong></summary>

Bu komut kurulum dosyasının bağlantısını varsayılan tarayıcında açar. GitHub hesabı veya GitHub CLI gerekmez.

~~~powershell
Start-Process 'https://github.com/AtakanBaba29/IdleCare/releases/download/v4.6.0/IdleCare-4.6.0-Setup.exe'
~~~

</details>

## 4.6.0 ile gelenler

- **Canlı kalan süre.** İzleme ekranı Windows güncellemelerinin indirme ve kurulum aşamalarını ayrı izler, sıradaki uygulamaları hesaba katar. İlerleme verisi kesilirse veya tahmin aşılırsa “İşlem sürüyor · Kalan süre hesaplanamıyor” yazar. Sayaç yalnızca işlem başarıyla bittiğinde sıfırı gösterir.
- **Otomatik bakıma kaldığın yerden devam et.** Bilgisayara döndüğünde duran bakım, bilgisayar tekrar boşta kaldığında planı denetleyip kalan adımları çalıştırır. Elle iptal edersen, ayarları değiştirirsen veya 24 saat geçerse eski plan silinir.
- **Genel** sekmesinden IdleCare güncellemelerini denetleyebilirsin. IdleCare kurulum dosyasının SHA-256 değerini GitHub’daki değerle karşılaştırır. **Temizlik Geçmişi** son 30 günde açılan alanı ve bakım süresini özetler.

## İlk temizlik

Kurulum için [`IdleCare-4.6.0-Setup.exe`](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.6.0/IdleCare-4.6.0-Setup.exe) dosyasını aç. Kurulum yönetici izni ister ve .NET 10 çalışma ortamını içerir. Türkçe, İngilizce veya Rusça seçebilirsin.

Kurulum dosyası dijital imzalı olmadığı için Windows bilinmeyen yayıncı uyarısı gösterebilir. Dosyanın SHA-256 değerini [sürüm notlarında belirtilen değerle](https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.6.0) karşılaştırabilirsin.

1. **Temizlik** sekmesinde hangi önbelleklerin temizleneceğini ve dosyaların kaç gün saklanacağını seç.
2. **Kaydet** düğmesine bas. **İzleme → Bakımı Başlat** yoluyla önizlemeyi aç.
3. İşlemleri inceleyip onayla. Etkin adımı ve tahmini kalan süreyi **İzleme** sekmesinden, sonuçları **Temizlik Geçmişi** sekmesinden takip et.

![IdleCare Temizlik sekmesinde İndirilenler ve Geri Dönüşüm Kutusu temizliği kapalı](docs/images/cleanup-tr.png)

Yeni profilde **0 gün**, İndirilenler ve Geri Dönüşüm Kutusu temizliğini kapalı tutar. Tarayıcı geçmişi ve kayıtlı sekmeler de varsayılan olarak korunur.

## Neleri ayarlayabilirsin?

| Yapmak istediğin işlem | İlgili bölüm |
| --- | --- |
| Bilgisayar boştayken bakım başlatmak | **Genel** sekmesinde boşta kalma süresini, bakım aralığını, işlemci ve ağ eşiklerini ayarla. |
| Güncellenecek uygulamaları seçmek | **Uygulamalar** sekmesinde güncellemeleri önizle ve istemediğin paketleri kimlikleriyle hariç tut. WinGet, Microsoft Store ve desteklenen üretici araçları ayrı ayrı denetlenir. |
| Windows güncellemelerini yönetmek | **Sistem ve Güncellemeler** sekmesinde Windows ve sürücü güncelleme tercihlerini belirle. |
| Bilgisayarın durumunu incelemek | **Tanılama ve Onarım** sekmesinde sürücü sağlığını ve varsa pil bilgilerini incele. Windows onarım araçlarını da buradan açabilirsin. |
| Bakım sonucunu görmek | **İzleme** sekmesinde güncellendiği doğrulanan uygulamaların oranını gör. **Temizlik Geçmişi** sekmesinde kaldırılan dosya sayısını, açılan alanı ve uyarıları incele. |

## Kurulum ve veriler

<details>
<summary>Hangi Windows sürümlerinde denendi?</summary>

Bu sürüm Windows 11 x64 üzerinde denendi. Windows 10 x64 üzerinde kurulum ve açılış henüz doğrulanmadı. Kullanılabilen güncelleme kaynakları bilgisayarda kurulu araçlara bağlıdır.

</details>

<details>
<summary>Ayarlar ve günlükler nerede saklanır?</summary>

- Ayarlar — `%LOCALAPPDATA%\IdleCare\settings.json`
- Günlükler ve bakım geçmişi — `%LOCALAPPDATA%\IdleCare\temizle geçmişi`

</details>

<details>
<summary>IdleCare nasıl kaldırılır?</summary>

Windows’ta **Ayarlar → Uygulamalar → Yüklü uygulamalar → IdleCare → Kaldır** yolunu izle. Kişisel ayarlar ve günlükler bilgisayarda kalır.

</details>

## Kaynak kodu ve geliştirme

[v4.6.0 kaynak kodu](https://github.com/AtakanBaba29/IdleCare/tree/v4.6.0) · [Derleme kılavuzu](IdleCare.Desktop/README.md) · [Testler](IdleCare.CompatibilityTests) · [Kurulum betiği](IdleCare.Installer) · [Sürüm geçmişi](History.txt) · [Hata bildir](https://github.com/AtakanBaba29/IdleCare/issues/new)

IdleCare, yapay zekâ tarafından üretilen kodlarla geliştirilen bir C# ve WPF uygulamasıdır. [MIT Lisansı](LICENSE) ile yayımlanır.
