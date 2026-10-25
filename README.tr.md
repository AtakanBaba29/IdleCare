# IdleCare

[English](README.md)

**Beta** · Windows 10 ve Windows 11 için bilgisayar bakım aracı. Yeni kurulumda uygulama İngilizce açılır; dili Ayarlar bölümünden değiştirebilirsin.

## Kurulum

[Releases](../../releases) sayfasından `IdleCare.ps1` ve `Uninstall.ps1` dosyalarını indirip aynı klasöre koy. PowerShell'i yönetici olarak açıp çalıştır (komut İndirilenler klasörünü örnek alır; dosyayı başka yere kaydettiysen yolu değiştir):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\Downloads\IdleCare.ps1" -Install
```

## Kaldırma

Yönetici PowerShell'de çalıştır (dosyayı başka yere kaydettiysen yolu değiştir):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\Downloads\Uninstall.ps1"
```

Kaldırma işlemi zamanlanmış görevi, program dosyalarını ve masaüstü kısayollarını kaldırır. Günlükler ve kişisel ayarlar korunur.

[MIT Lisansı](LICENSE)
