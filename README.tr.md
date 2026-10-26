# IdleCare

[English](README.md)

**Beta** · Windows 10 ve Windows 11 için bilgisayar bakım aracı. Yeni kurulumda İngilizce açılır; dili Ayarlar bölümünden değiştirebilirsin.

## Hızlı kurulum

PowerShell açıp aşağıdaki bloğu yapıştır. En son sürüm geçici klasöre indirilir; kurulum için Windows yönetici izni ister.

```powershell
$kurulumDizini = Join-Path $env:TEMP 'IdleCare'
$surumAdresi = 'https://github.com/AtakanBaba29/IdleCare/releases/latest/download'
New-Item -ItemType Directory -Force -Path $kurulumDizini | Out-Null
Invoke-WebRequest "$surumAdresi/IdleCare.ps1" -OutFile (Join-Path $kurulumDizini 'IdleCare.ps1')
Invoke-WebRequest "$surumAdresi/Uninstall.ps1" -OutFile (Join-Path $kurulumDizini 'Uninstall.ps1')
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$kurulumDizini\IdleCare.ps1`" -Install"
```

## Kaldırma

PowerShell'de aşağıdaki bloğu çalıştır:

```powershell
$kaldirici = Join-Path $env:TEMP 'IdleCare\Uninstall.ps1'
if (-not (Test-Path -LiteralPath $kaldirici)) {
    $surumAdresi = 'https://github.com/AtakanBaba29/IdleCare/releases/latest/download'
    New-Item -ItemType Directory -Force -Path (Split-Path $kaldirici) | Out-Null
    Invoke-WebRequest "$surumAdresi/IdleCare.ps1" -OutFile (Join-Path (Split-Path $kaldirici) 'IdleCare.ps1')
    Invoke-WebRequest "$surumAdresi/Uninstall.ps1" -OutFile $kaldirici
}
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$kaldirici`""
```

Kaldırma işlemi zamanlanmış görevi, kurulu program dosyalarını ve masaüstü kısayollarını kaldırır; günlükler ve kişisel ayarlar korunur.

[Tüm sürümler](https://github.com/AtakanBaba29/IdleCare/releases) · [MIT Lisansı](LICENSE)
