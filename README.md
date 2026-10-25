# IdleCare

[English](README.en.md)

Windows 10 ve Windows 11 için boşta kalındığında çalışan bakım, temizlik, uygulama güncelleme ve izleme aracı.

## Kurulum

1. [Releases](../../releases) sayfasından `IdleCare.ps1` ve `Uninstall.ps1` dosyalarını indirip aynı klasöre koy.
2. PowerShell'i yönetici olarak açıp aşağıdaki komutla kur:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Install
```

Kurulum, IdleCare'i Program Files altına kopyalar, gerekli arka plan görevini oluşturur ve masaüstü kısayolunu ekler. Kaldırmak için aynı klasörde yönetici PowerShell açıp çalıştır:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall.ps1
```

## Kaynaktan çalıştırma

Yönetici olarak açılmış PowerShell penceresinde:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Install
```

## Öne çıkanlar

- Boşta kalınca otomatik bakım
- Geçici dosya, küçük resim ve uygulama önbelleği temizliği
- Genel keşifle shader önbellekleri (`DXCache`, `GLCache`) ve uygulama günlükleri temizliği
- Windows Defender taraması ve sistem onarım araçları
- WinGet üzerinden uygulama güncellemeleri
- Canlı izleme, bakım raporu ve sağlık geçmişi

## Gereksinimler

- Windows 10 sürüm 1607 veya üstü / Windows 11
- Windows PowerShell 5.1
- Yönetici izni (kurulum ve bakım işlemleri için)

## Güvenlik notu

Varsayılan ayarlar ihtiyatlıdır. Tarayıcı geçmişi, oturum verileri ve parola depoları ancak kullanıcı ayarlardan özellikle etkinleştirirse temizlenir.

## Lisans

[MIT](LICENSE)

