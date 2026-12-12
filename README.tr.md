# IdleCare

<p align="center">
  <strong>Windows bakımı, izleme ve onarım tek masaüstü uygulamasında.</strong><br>
  Bakımın ne zaman başlayacağını ve neler yapacağını sen belirle.
</p>

<p align="center">
  <a href="README.md">🇬🇧 English</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.5.10">IdleCare 4.5.10’u indir</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases">Tüm sürümler</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/sürüm-4.5.10-1769aa" alt="Sürüm 4.5.10">
  <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/lisans-MIT-blue.svg" alt="MIT Lisansı"></a>
</p>

## Hızlı Kurulum · Windows x64

[IdleCare-4.5.10-Setup.exe dosyasını indir](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.5.10/IdleCare-4.5.10-Setup.exe) ve kurulum adımlarını izle. Kurulum yönetici izni ister. İndirme için depoya erişimi olan bir GitHub hesabıyla oturum aç.

> Kurulum dosyası henüz dijital imzalı değil. Windows bilinmeyen yayıncı uyarısı gösterebilir. SHA-256 doğrulama değeri sürüm notlarında yer alır.

### PowerShell ile indirme

Bu yöntem için GitHub CLI (`gh`) ile oturum açmış olman gerekir. Komutlar dosyanın SHA-256 değerini doğrulayıp konumunu gösterir. Kurulumu başlatmak için bu dosyayı aç.

~~~powershell
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -Path $dir -ItemType Directory | Out-Null
gh release download v4.5.10 --repo AtakanBaba29/IdleCare --pattern "IdleCare-4.5.10-Setup.exe" --dir $dir
if ($LASTEXITCODE -ne 0) { throw "GitHub indirmesi başarısız." }
$setup = Join-Path $dir "IdleCare-4.5.10-Setup.exe"
if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne "756EE15D9BA33891198D21B17CF6A2A90C3087ECFCF54F1F75E6E4CFD53FE11B") {
    throw "SHA-256 değeri eşleşmiyor."
}
Write-Output $setup
~~~

## IdleCare neler yapar?

| Alan | İçerik |
| --- | --- |
| **Otomatik bakım** | Belirlediğin boşta kalma süresini bekler; bakım aralığı, CPU yükü ve ağ trafiği koşullarını denetler. |
| **Canlı izleme** | Etkin adımı, tahmini kalan süreyi ve güncellendiği doğrulanan uygulamaların yüzdesini gösterir. |
| **Temizlik** | Eski geçici dosyaları ve seçtiğin tarayıcı, küçük resim, shader ve uygulama önbelleklerini temizler. Son Kullanılanlar, pano, tarayıcı geçmişi ve oturum verilerini temizleme seçenekleri isteğe bağlıdır. |
| **İndirilenler ve Geri Dönüşüm Kutusu** | Eski dosyalar için belirlediğin yaş sınırlarını uygular. İndirilenler klasöründeki eski dosyaları kalıcı olarak silmek yerine Geri Dönüşüm Kutusu'na gönderebilir. |
| **Güncellemeler** | Windows ve sürücü güncellemelerini denetler. WinGet, Microsoft Store ve desteklenen üretici araçlarıyla uygulamaları günceller. İstediğin paketleri kimlikleriyle hariç tutabilirsin. |
| **Tamir ve raporlar** | Sistem tamiri, Defender araçları, geri yükleme noktası, olay ve sağlık kontrolleri ile rapor dışa aktarma özelliklerini içerir. |
| **Dil ve oyunlar** | Türkçe, İngilizce ve Rusça arayüz seçenekleri vardır. Oyun veya tam ekran uygulama açıkken bakım bildirimi ertelenir. |

## Ayarlar ve veriler

İlk bakım öncesinde temizlik seçeneklerini gözden geçir. Yeni profillerde İndirilenler ve Geri Dönüşüm Kutusu içerikleri, tarayıcı geçmişi ve oturumları varsayılan olarak korunur.

Ayarlar `%LOCALAPPDATA%\IdleCare\settings.json` dosyasında saklanır. Bakım kayıtlarını uygulamadaki **Temizlik Geçmişi** sekmesinden inceleyebilirsin. Geçmiş ve günlükler `%LOCALAPPDATA%\IdleCare\temizle geçmişi` klasöründe tutulur.

## Gereksinimler

- Windows x64. .NET 10 çalışma ortamı kurulum paketine dahildir.
- Bu sürüm Windows 11 üzerinde denendi. Windows 10 üzerinde kurulum ve açılış henüz doğrulanmadı.
- Her uygulama güncelleme kaynağı kendi aracını kullanır. WinGet ve Microsoft Store ayrı ayrı denetlenir.

## Kaldırma

**Ayarlar → Uygulamalar → Yüklü uygulamalar → IdleCare → Kaldır** yolunu veya Başlat menüsündeki **IdleCare'i Kaldır** kısayolunu kullan. Kişisel ayarlar ve günlükler korunur.

## Kaynak kodu

[v4.5.10 kaynak ağacı](https://github.com/AtakanBaba29/IdleCare/tree/v4.5.10) içinde [WPF uygulaması](IdleCare.Desktop), [uyumluluk testleri](IdleCare.CompatibilityTests) ve [kurulum betiği](IdleCare.Installer) bulunur. GitHub, sürüm sayfasındaki iki kaynak arşivini de bu etiketten oluşturur. [Derleme adımlarını](IdleCare.Desktop/README.md) ve [sürüm geçmişini](History.txt) inceleyebilirsin.

IdleCare, yapay zekâ tarafından üretilen kodlarla geliştirildi.

[MIT Lisansı](LICENSE)
