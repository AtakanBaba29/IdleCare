# IdleCare

[English](README.en.md)

Windows 10 ve Windows 11 için boşta kalındığında çalışan bakım, temizlik, uygulama güncelleme ve izleme aracı.

## Kurulum

1. [Releases](../../releases) sayfasından güncel `IdleCare-Setup-*.exe` dosyasını indir.
2. Dosyayı çalıştır ve kurulum sihirbazını tamamla.
3. Masaüstündeki **IdleCare** kısayolundan ayarları aç.

Kurulum, IdleCare'i Program Files altına yükler, gerekli arka plan görevini oluşturur ve masaüstü kısayolunu ekler.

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

