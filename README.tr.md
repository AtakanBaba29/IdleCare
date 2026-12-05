# IdleCare

<p align="center">
  <strong>Windows bakımı, izleme ve onarım tek masaüstü uygulamasında.</strong><br>
  Bakımın ne zaman başlayacağını ve neler yapacağını sen belirle.
</p>

<p align="center">
  <a href="README.md">🇬🇧 English</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.2.8">IdleCare 4.2.8’i indir</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases">Tüm sürümler</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/sürüm-4.2.8-1769aa" alt="Sürüm 4.2.8">
  <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/lisans-MIT-blue.svg" alt="MIT Lisansı"></a>
</p>

## Hızlı Kurulum · Windows x64

**Önerilen yöntem: kurulum dosyasını kullan.** [IdleCare-4.2.8-Setup.exe dosyasını indir](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.2.8/IdleCare-4.2.8-Setup.exe), aç ve kurulum adımlarını tamamla. Windows yönetici izni istediğinde onay ver.

Kurulum dosyasını PowerShell ile indirip başlatmak için:

~~~powershell
$release = "https://github.com/AtakanBaba29/IdleCare/releases/download/v4.2.8"
$setup = Join-Path $env:TEMP "IdleCare-4.2.8-Setup.exe"
Invoke-WebRequest "$release/IdleCare-4.2.8-Setup.exe" -OutFile $setup
Start-Process -FilePath $setup -Verb RunAs -Wait
~~~

> Kurulum dosyası henüz dijital olarak imzalı değil. Windows SmartScreen bilinmeyen yayıncı uyarısı gösterebilir.

## IdleCare neler yapar?

| Alan | İçerik |
| --- | --- |
| **Otomatik bakım** | Belirlediğin boşta kalma süresini bekler; bakım aralığı, CPU yükü ve ağ trafiği koşullarını denetler. |
| **Canlı izleme** | Arka plan durumunu ve bakım ilerlemesini gösterir. Kalan süre tahmini iki saniyede bir yenilenir; başlatma, durdurma ve iptal kontrolleri uygulamada kalır. |
| **Temizlik** | Eski geçici dosyaları ve seçtiğin tarayıcı, küçük resim, shader ve uygulama önbelleklerini temizler. Son Kullanılanlar, pano, tarayıcı geçmişi ve oturum verilerini temizleme seçenekleri isteğe bağlıdır. |
| **İndirilenler ve Geri Dönüşüm Kutusu** | Eski dosyalar için belirlediğin yaş sınırlarını uygular. İndirilenler klasöründeki eski dosyaları kalıcı olarak silmek yerine Geri Dönüşüm Kutusu'na gönderebilir. |
| **Güncellemeler** | Windows ve sürücü güncellemelerini denetler; seçtiğin masaüstü uygulamalarını WinGet ile günceller. |
| **Tamir ve raporlar** | Sistem tamiri, Defender araçları, geri yükleme noktası, olay ve sağlık kontrolleri ile rapor dışa aktarma özelliklerini içerir. |
| **Dil ve oyunlar** | Türkçe, İngilizce (ABD ve Birleşik Krallık) ve Rusça arayüz seçenekleri vardır. Oyun veya tam ekran uygulama açıkken bakım bildirimi ertelenir. |

## Ayarlar ve veriler

Boşta kalma süresi, bakım aralığı, CPU ve ağ eşikleri, temizlik yaşları, güncelleme davranışı, korunacak uygulamalar ve diğer seçenekler ayarlanabilir. İlk bakımdan önce temizlik seçimlerini gözden geçir; tarayıcı geçmişi ve oturum temizliği isteğe bağlıdır.

Ayarlar ve izleme günlüğü, Windows'un Masaüstü konumundaki **temizle geçmişi** klasöründe (`ayarlar.json` ve `idlecare.log`) saklanır. İzleme durumu dosyaları **%LOCALAPPDATA%/IdleCare** ve **%PROGRAMDATA%/IdleCare** klasörlerinde tutulur.

## Gereksinimler

- Windows 11 veya .NET 10 tarafından desteklenen bir Windows 10 Enterprise/LTSC sürümü
- 64 bit Windows
- .NET çalışma zamanı kurulum paketine dahildir
- Masaüstü uygulaması güncellemeleri için WinGet / App Installer gerekir. WinGet, Windows 10 sürüm 1809 veya üzeri ya da Windows 11 gerektirir

## Kaldırma

**Ayarlar → Uygulamalar → Yüklü uygulamalar → IdleCare → Kaldır** yolunu veya Başlat menüsündeki **IdleCare'i Kaldır** kısayolunu kullan. Kişisel ayarlar ve günlükler korunur.

## Kaynak kodu

[Güncel 4.2.8 kaynak arşivi](IdleCare.Desktop/IdleCare-4.2.8-source-updated.zip) C# / .NET 10 / WPF proje kodunu ve kurulum betiğini içerir. Aynı paketi [4.2.8 sürüm sayfasından](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.2.8/IdleCare-4.2.8-source-updated.zip) indirebilirsin. Sürüm sayfasındaki GitHub tarafından otomatik oluşturulan **Source code (zip/tar.gz)** arşivleri eski `v4.2.8` etiketinin C# dönüşümünden önceki PowerShell kaynaklarını içerir.

## Destek

Yardım veya sorun bildirimi için **GitHub: https://github.com/AtakanBaba29/IdleCare**.

[Lisans: MIT](LICENSE).
