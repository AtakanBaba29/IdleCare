# IdleCare

**Windows için ayarlanabilir bakım ve izleme.** Temizlik, güncelleme ve onarım araçlarını kendi zamanlamana göre kullan.

[🇬🇧 English](README.md) · [⬇ Son sürüm](https://github.com/AtakanBaba29/IdleCare/releases/latest) · [Tüm sürümler](https://github.com/AtakanBaba29/IdleCare/releases)

![Son sürüm](https://img.shields.io/badge/son%20s%C3%BCr%C3%BCm-v3.4%20Beta-blue) ![Windows](https://img.shields.io/badge/platform-Windows-0078D4) [![MIT Lisansı](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **Beta:** IdleCare geliştirilmeye devam ediyor. İlk bakımdan önce seçili temizlik ayarlarını gözden geçir. Tarayıcı geçmişi ve oturum temizliği isteğe bağlıdır.

## IdleCare neler yapar?

IdleCare, düzenli Windows bakımını tek bir ayarlanabilir masaüstü uygulamasında toplar.

| Alan | İçerik |
| --- | --- |
| **Otomatik bakım** | Ayarlanan boşta kalma süresinden sonra başlar; iki bakım aralığını, CPU yükünü ve ağ etkinliğini kontrol eder. |
| **İzleme** | Arka plan durumunu ve bakım ilerlemesini gösterir. Kalan süre tahmini iki saniyede bir yeniden hesaplanır; başlatma, durdurma ve iptal denetimleri sunulur. Tam ekran uygulama veya oyun etkinken bildirim ertelenir. |
| **Temizlik** | Eski geçici dosyaları ve seçilen tarayıcı, küçük resim, shader ve uygulama önbelleklerini temizler. Son kullanılanlar, pano geçmişi, tarayıcı geçmişi ve oturum kurtarma verileri ayrıca seçilebilir. |
| **İndirilenler ve Geri Dönüşüm Kutusu** | Eski dosyalar için yaş sınırı uygular. İndirilenler kalıcı silinmek yerine Geri Dönüşüm Kutusu'na taşınabilir. |
| **Güncellemeler** | Windows ve sürücü güncellemelerini denetler; WinGet ile seçilen uygulamaları günceller. |
| **Onarım ve raporlar** | Sistem onarım ve Defender araçları, geri yükleme noktası, olay ve sağlık kontrolleri ile rapor dışa aktarma seçenekleri sunar. |

Arayüz Türkçe, İngilizce ve Rusça kullanılabilir. Bakım eşikleri ve temizlik seçenekleri Ayarlar bölümünden düzenlenir.

## Kurulum

1. [Son sürüm sayfasını](https://github.com/AtakanBaba29/IdleCare/releases/latest) aç.
2. Dosyalar bölümünden `IdleCare.ps1` ve `Uninstall.ps1` dosyalarını indir.
3. PowerShell'i açıp şu komutları çalıştır:

```powershell
$kurulumDizini = Join-Path $env:TEMP 'IdleCare'
$surumAdresi = 'https://github.com/AtakanBaba29/IdleCare/releases/latest/download'
New-Item -ItemType Directory -Force -Path $kurulumDizini | Out-Null
Invoke-WebRequest "$surumAdresi/IdleCare.ps1" -OutFile (Join-Path $kurulumDizini 'IdleCare.ps1')
Invoke-WebRequest "$surumAdresi/Uninstall.ps1" -OutFile (Join-Path $kurulumDizini 'Uninstall.ps1')
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$kurulumDizini\IdleCare.ps1`" -Install"
```

Kurulum sırasında Windows yönetici onayı ister. Windows sürümüne ve ağ denetimine bağlı olarak IdleCare başlarken PowerShell penceresi kısa süreliğine görünebilir.

## Kaldırma

Kurulumda indirdiğin Uninstall.ps1 dosyasını çalıştır. Dosya elinde yoksa [son sürüm sayfasından](https://github.com/AtakanBaba29/IdleCare/releases/latest) yeniden indirebilirsin.

Kaldırıcı, IdleCare'in zamanlanmış görevini, program dosyalarını ve kısayollarını kaldırır. Kişisel ayarlar ile günlük dosyaları korunur.

## Gereksinimler

- Windows 10 sürüm 1607 veya üzeri ya da Windows 11
- Kurulum ve sistem düzeyindeki bakım için yönetici onayı
- Uygulama güncellemeleri için WinGet / App Installer (Windows 10 sürüm 1809 veya üzeri)

## Destek

Yardım veya sorun bildirimi için **GitHub: https://github.com/AtakanBaba29/IdleCare**.

[Lisans: MIT](LICENSE).
