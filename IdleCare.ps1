<#
 IdleCare.ps1 (v3.3) - Bilgisayar boşta kalınca kapsamlı temizlik, Windows ve uygulama güncellemesi, sistem bakımı ve güvenlik taraması yapar.

 Kurulum  (Yönetici PowerShell):  powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Install
 Kaldırma (Yönetici PowerShell):  powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Uninstall
 Önizle ve bakım çalıştır:        powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -RunNow
 Ayarları aç:                     powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Ayarlar
 Durumu göster (anlık):           powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Durum
 Durumu canlı izle (Ctrl+C çıkış): powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Izle
 Temizlik önizlemesi:              powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -PreviewCleanup
 İsteğe bağlı sistem onarımı:      powershell -ExecutionPolicy Bypass -File .\IdleCare.ps1 -RepairSystem

 Ayarlar : Masaüstü\temizle geçmişi\ayarlar.json (ilk çalışmada otomatik oluşur)
 Loglar  : Masaüstü\temizle geçmişi\idlecare.log, ayrinti.log, son-ozet.txt ve saglik-gecmisi.json
#>
#requires -Version 5.1
param(
    [switch]$Install,
    [switch]$Uninstall,
    [switch]$RunNow,
    [switch]$Ayarlar,               # modern ayar penceresini açar
    [switch]$Kapat,                 # -RunNow bitince pencereyi birkaç saniye sonra kapatır
    [switch]$Durum,
    [switch]$Izle,
    [switch]$AppInventory,
    [switch]$PreviewCleanup,
    [switch]$RepairSystem,
    [switch]$DefenderFullScan,
    [switch]$UpdateAppsNow,
    [string]$InventoryOutPath,
    [string]$RetryWingetId,
    [string]$RetryOutputPath,
    [int]$Aralik = 1,               # -Izle için yenileme aralığı (saniye)
    [int]$IdleMinutes = 0,          # eski kurulumlarla uyum için; 0 = ayarlar.json kullanılır
    [int]$MinHoursBetweenRuns = 0   # eski kurulumlarla uyum için; 0 = ayarlar.json kullanılır
)

$TaskName   = "IdleCare"
$AppVersion = '3.3'
$AppDir     = Join-Path $env:ProgramFiles "IdleCare"      # script'in güvenli kopyası
$StateDir   = Join-Path $env:ProgramData "IdleCare"       # durum ve iç kayıtlar
$LogDir     = Join-Path ([Environment]::GetFolderPath('Desktop')) "temizle geçmişi"
$Log        = Join-Path $LogDir "idlecare.log"
$ConfigPath = Join-Path $LogDir "ayarlar.json"
$script:ConfigPath = $ConfigPath
$StateFile  = Join-Path $StateDir "state.json"
$CancelFile = Join-Path $StateDir "cancel.request"
$RestartFile = Join-Path $StateDir "restart.json"
$RestartCancelFile = Join-Path $StateDir "restart.cancel"
$script:EntryScript = $PSCommandPath
$script:Manual      = $false
$script:Interrupted = $false
$script:NeedRestart = $false
$script:SafetyStop = $false

function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return ([Security.Principal.WindowsPrincipal]$id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    Write-Host 'IdleCare yalnızca Windows 10 ve Windows 11 üzerinde çalışır.' -ForegroundColor Yellow
    return
}
if ($PSVersionTable.PSEdition -and $PSVersionTable.PSEdition -ne 'Desktop') {
    Write-Host 'IdleCare, Windows PowerShell 5.1 (powershell.exe) ile çalıştırılmalıdır.' -ForegroundColor Yellow
    return
}
$initialBuild = 0
try { $initialBuild = [int](Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction Stop).CurrentBuildNumber } catch {
    try { $initialBuild = [int][Environment]::OSVersion.Version.Build } catch {}
}
if ($initialBuild -lt 14393) {
    Write-Host 'IdleCare için Windows 10 sürüm 1607 (build 14393) veya Windows 11 gerekir.' -ForegroundColor Yellow
    return
}

function New-DesktopShortcut([string]$Name, [string]$Arguments, [bool]$RunAsAdmin, [string]$Description) {
    try {
        $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) ($Name + '.lnk')
        $launcherDir = Join-Path $env:LOCALAPPDATA 'IdleCare\Launchers'
        New-Item -ItemType Directory -Force -Path $launcherDir | Out-Null
        $launcher = Join-Path $launcherDir (($Name -replace '[^\w -]', '_') + '.vbs')
        $psExe = (Get-Command powershell.exe -ErrorAction Stop).Source
        $vbs = 'Set sh = CreateObject("WScript.Shell")' + "`r`n" +
            'sh.Run Chr(34) & "' + $psExe.Replace('"', '""') + '" & Chr(34) & " ' + $Arguments.Replace('"', '""') + '", 0, False'
        Set-Content -LiteralPath $launcher -Value $vbs -Encoding ASCII
        $ws  = New-Object -ComObject WScript.Shell
        $sc  = $ws.CreateShortcut($lnk)
        $sc.TargetPath  = (Join-Path $env:WINDIR 'System32\wscript.exe')
        $sc.Arguments   = '"' + $launcher + '"'
        $sc.Description = $Description
        $sc.WindowStyle  = 7
        $sc.Save()
        if ($RunAsAdmin) {     # "yönetici olarak çalıştır" işareti
            $b = [IO.File]::ReadAllBytes($lnk)
            $b[0x15] = $b[0x15] -bor 0x20
            [IO.File]::WriteAllBytes($lnk, $b)
        }
    } catch {}
}

function Test-CancelRequested { return (Test-Path -LiteralPath $CancelFile) }

# ================= Kurulum / Kaldırma =================
if ($Install -or $Uninstall) {
    if (-not (Test-Admin)) {
        Write-Host "Bu işlem için PowerShell'i Yönetici olarak açmalısın." -ForegroundColor Yellow
        return
    }
}

if ($Install) {
    $dest = Join-Path $AppDir "IdleCare.ps1"
    New-Item -ItemType Directory -Force -Path $AppDir | Out-Null
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    if ((Resolve-Path -LiteralPath $PSCommandPath).Path -ne $dest) {
        Copy-Item -LiteralPath $PSCommandPath -Destination $dest -Force
    }
    $arg       = "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$dest`""
    $action    = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $arg
    $trigger   = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
    $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -RunLevel Highest
    $settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
                    -ExecutionTimeLimit ([TimeSpan]::Zero) -StartWhenAvailable -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger `
        -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName $TaskName
    New-DesktopShortcut 'IdleCare' ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Ayarlar' -f $dest) $false 'IdleCare bakım ve izleme merkezi'
    foreach ($n in 'Bakım Durumu', 'IdleCare Ayarları', 'Bakımı Şimdi Çalıştır') {
        Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Desktop')) ($n + '.lnk')) -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Kuruldu ve başlatıldı. Script kopyası: $dest" -ForegroundColor Green
    Write-Host "Masaüstüne 'IdleCare' yönetim kısayolu eklendi." -ForegroundColor Cyan
    return
}

if ($Uninstall) {
    Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
    Remove-Item -LiteralPath $AppDir -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($n in 'IdleCare', 'Bakım Durumu', 'IdleCare Ayarları', 'Bakımı Şimdi Çalıştır', 'Bakımı Çalıştır') {
        Remove-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Desktop')) ($n + '.lnk')) -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Kaldırıldı. Masaüstündeki log klasörü ve ayarlar.json silinmedi." -ForegroundColor Yellow
    return
}

New-Item -ItemType Directory -Force -Path $LogDir, $StateDir | Out-Null

# ================= Loglama =================
$RawLog = Join-Path $LogDir "ayrinti.log"
$UpdateHistoryPath = Join-Path $LogDir "guncelleme-gecmisi.json"
$HealthHistoryPath = Join-Path $LogDir "saglik-gecmisi.json"
$script:UpdateHistoryPath = $UpdateHistoryPath
$script:HealthHistoryPath = $HealthHistoryPath

function Add-UpdateHistory([string]$Source, [string]$Name, [string]$Result, [string]$Details = '', [string]$Id = '') {
    try {
        $items = @()
        if (Test-Path -LiteralPath $script:UpdateHistoryPath) {
            $existing = Get-Content -LiteralPath $script:UpdateHistoryPath -Raw -Encoding UTF8
            if ($existing.Trim()) { $items = @($existing | ConvertFrom-Json) }
        }
        $items += [pscustomobject]@{
            Date = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
            Source = $Source
            Name = $Name
            Result = $Result
            Details = $Details
            Id = $Id
        }
        if ($items.Count -gt 500) { $items = @($items | Select-Object -Last 500) }
        ConvertTo-Json -InputObject @($items) -Depth 4 | Set-Content -LiteralPath $script:UpdateHistoryPath -Encoding UTF8
    } catch { Raw ("Güncelleme geçmişine yazılamadı: " + $_.Exception.Message) }
}

function Add-ToFile([string]$Path, [string]$Text, [long]$MaxBytes) {
    try {
        if ((Test-Path $Path) -and ((Get-Item $Path).Length -gt $MaxBytes)) {
            Move-Item -Path $Path -Destination "${Path}.eski" -Force
        }
        Add-Content -Path $Path -Value $Text -Encoding UTF8
    } catch {}
}

function Write-Log([string]$msg, [string]$kind = 'info') {
    $one  = ($msg -split "`r?`n")[0]
    $line = "{0}  {1}" -f (Get-Date -Format 'HH:mm:ss'), $one
    Add-ToFile $Log $line 2MB
    if ($script:Manual) {
        $color = switch ($kind) { 'step' { 'Green' } 'warn' { 'Yellow' } 'detail' { 'DarkGray' } default { 'Gray' } }
        Write-Host $line -ForegroundColor $color
    }
}

function Write-Rule([string]$title) {
    $line = '── ' + $title + ' ' + ('─' * [math]::Max(3, 58 - $title.Length))
    Add-ToFile $Log '' 2MB
    Add-ToFile $Log $line 2MB
    if ($script:Manual) { Write-Host ''; Write-Host $line -ForegroundColor Cyan }
}

function Raw([string]$msg) {
    Add-ToFile $RawLog ("{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $msg) 4MB
}

function Note([string]$m)   { Write-Log ("    " + $m) 'note' }
function Detail([string]$m) { Write-Log ("    " + $m) 'detail' }
function Warn([string]$m)   { Write-Log ("  ! " + $m) 'warn'; $script:State.Warnings = @($script:State.Warnings) + $m }

function Ensure-GameMode {
    if (-not $script:Cfg.OyunModuAcikTut) { return }
    $gameBarKey = 'HKCU:\Software\Microsoft\GameBar'
    try {
        $current = Get-ItemProperty -LiteralPath $gameBarKey -Name 'AutoGameModeEnabled' -ErrorAction SilentlyContinue
        if ($current -and [int]$current.AutoGameModeEnabled -eq 1) {
            $script:GameModeLastError = $null
            return
        }
        if (-not (Test-Path -LiteralPath $gameBarKey)) { New-Item -Path $gameBarKey -Force -ErrorAction Stop | Out-Null }
        New-ItemProperty -Path $gameBarKey -Name 'AutoGameModeEnabled' -PropertyType DWord -Value 1 -Force -ErrorAction Stop | Out-Null
        $verify = Get-ItemProperty -LiteralPath $gameBarKey -Name 'AutoGameModeEnabled' -ErrorAction Stop
        if ([int]$verify.AutoGameModeEnabled -ne 1) { throw 'Windows Oyun Modu açık olarak doğrulanamadı.' }
        Write-Log 'Windows Oyun Modu kapalıydı; etkinleştirildi.'
        $script:GameModeLastError = $null
    } catch {
        $message = $_.Exception.Message
        if ($script:GameModeLastError -ne $message) {
            Write-Log ("Windows Oyun Modu durumu değiştirilemedi: {0}" -f $message) 'warn'
            $script:GameModeLastError = $message
        }
    }
}

function Get-WindowsBuildInfo {
    $build = 0; $displayVersion = ''; $productName = ''
    try {
        $osKey = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' -ErrorAction Stop
        $build = [int]$osKey.CurrentBuildNumber
        $displayVersion = [string]$osKey.DisplayVersion
        $productName = [string]$osKey.ProductName
    } catch {
        try { $build = [int][Environment]::OSVersion.Version.Build } catch {}
    }
    $family = if ($build -ge 22000) { 'Windows 11' } elseif ($build -ge 10240) { 'Windows 10' } else { 'Windows (tanınmayan sürüm)' }
    return [pscustomobject]@{ Family = $family; Build = $build; DisplayVersion = $displayVersion; ProductName = $productName }
}

function Get-WingetPath {
    $command = Get-Command 'winget.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command -and $command.Source) { return [string]$command.Source }
    $aliasPath = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\winget.exe'
    if (Test-Path -LiteralPath $aliasPath) { return $aliasPath }
    try {
        $installer = Get-AppxPackage -Name 'Microsoft.DesktopAppInstaller' -ErrorAction Stop | Sort-Object Version -Descending | Select-Object -First 1
        if ($installer -and $installer.InstallLocation) {
            $packageExe = Join-Path $installer.InstallLocation 'winget.exe'
            if (Test-Path -LiteralPath $packageExe) { return $packageExe }
        }
    } catch {}
    return $null
}

function Get-WingetAvailability {
    $os = Get-WindowsBuildInfo
    if ($os.Build -lt 17763) {
        return [pscustomobject]@{ Available = $false; Path = ''; Reason = 'WinGet için Windows 10 sürüm 1809 (build 17763) veya daha yenisi gerekir.' }
    }
    $path = Get-WingetPath
    if (-not $path) {
        return [pscustomobject]@{ Available = $false; Path = ''; Reason = 'WinGet bulunamadı. Microsoft Store üzerinden App Installer uygulamasını yükleyip güncelleyin.' }
    }
    return [pscustomobject]@{ Available = $true; Path = $path; Reason = '' }
}

# ================= Ayarlar (ayarlar.json) =================
function Get-DefaultConfig {
    return [ordered]@{
        BostaDakika                     = 16      # Bilgisayar kaç dakika boşta kalınca bakım başlasın
        BakimAraligiSaat                = 24      # İki bakım arası en az kaç saat
        CpuEsigiYuzde                   = 35      # CPU bunun üstündeyse bakım başlamaz (oyun, render vb.)
        AgEsigiKBs                      = 500     # Ağ trafiği bunun üstündeyse bakım başlamaz (büyük indirme)
        TempEskiGun                     = 2       # Geçici dosyalar kaç günden eskiyse silinsin
        TarayiciOnbellegiTemizle        = $false  # Desteklenen tarayıcıların önbelleğini temizle (tarayıcı kapalıysa)
        KucukResimOnbellegiTemizle      = $true   # Windows küçük resim ve simge önbellekleri
        DirectXShaderOnbellegiTemizle   = $false  # DirectX shader önbelleği; oyunlarda ilk açılış uzayabilir
        EkUygulamaOnbellegiTemizle      = $false  # Kullanıcı profillerindeki tanınan uygulama önbellekleri ve günlüklerini otomatik keşfet
        WindowsGunlukleriniTemizle      = $false  # Eski CBS/DISM günlükleri; sorun incelemesi için varsayılan kapalı
        SonKullanilanlariTemizle        = $false  # Windows Son Kullanılanlar listesi
        PanoGecmisiniTemizle            = $false  # Windows pano geçmişi
        TarayiciGecmisiniTemizle        = $false  # Tarayıcı geçmişi; oturum ve parolalara dokunmaz
        TarayiciOturumlariniTemizle     = $false  # Tarayıcının son oturum/sekme geri yükleme verileri; sekme kurtarma kaybolabilir
        DnsOnbellegiTemizle             = $true   # DNS önbelleğini temizle (ipconfig /flushdns)
        StoreOnbellegiTemizle           = $true   # Microsoft Store önbelleğini (WSReset ve LocalCache) temizle
        TeslimOptimizasyonuTemizle      = $true   # Teslim İyileştirme dosyalarını temizle
        IndirilenlerGun                 = 40      # İndirilenler klasöründe 40 günden eski dosyaları temizle (0 = kapalı)
        IndirilenlerGeriDonusumeGonder  = $true   # true: Geri dönüşüm kutusuna gönder, false: kalıcı sil
        GeriDonusumGun                  = 30      # Geri dönüşüm kutusunda şu günden eski öğeleri kalıcı sil
        GeriYuklemeNoktasi              = $true   # Her bakım başlamadan önce geri yükleme noktası oluştur
        GeriYuklemeAraligiGun           = 1       # Eski ayarlar.json dosyalarıyla uyumluluk için tutulur
        WindowsGuncelle                 = 'kur'   # kapali | listele | kur (Windows Update güncellemelerini indir ve kur)
        SurucuGuncelle                  = 'kur'   # kapali | listele | kur (Windows Update sürücüleri)
        UygulamalariOtomatikGuncelle    = $true   # winget & Store uygulamalarını otomatik güncelle
        MicrosoftUygulamalari           = $true   # Microsoft uygulamalarını ve Store uygulamalarını da güncelle
        AcikUygulamalariKapat           = $true   # Güncellenecek uygulama açıksa otomatik kapat
        ZorlaKapat                      = $true   # Kapanmazsa zorla kapat (kaydedilmemiş veriler kaybolabilir)
        GuncellemedenSonraYenidenAc     = $true   # Güncellemeden sonra kapattığımız uygulamayı yeniden aç
        GuncellemeSonrasiAcilanUygulamalariKapat = $true # Güncelleme başlatınca açılan uygulamaları kapat
        BilinmeyenSurumluleriDeGuncelle = $true   # Kurulu sürüm Unknown ise güncellemeyi dene; bilinen düşük hedef sürümü engelle
        UygulamaHaricListesi            = @()     # Güncellenmesini İSTEMEDİĞİNİZ uygulamaların paket kimlikleri
        KapatilmayacakUygulamalar       = @()     # Güncelleme sırasında kapatılmasını istemediğiniz paket kimlikleri
        UygulamaZamanAsimiDakika        = 20      # Tek bir uygulamanın güncellemesi bu süreyi aşarsa iptal et
        EskiBilesenleriTemizle          = $true   # Eski Windows bileşenlerini temizle (DISM StartComponentCleanup)
        ResetBase                       = $false  # Varsayılan kapalı; açılırsa zamanlanmış ağır bakımda da çalışır. Mevcut güncellemeler kaldırılamaz.
        HaftalikAgirIsler               = $true   # Haftada bir Windows bileşen deposu taraması ve temizliği yap
        OlayTaramasi                    = $true   # Sistem olay günlüğünü tara (çökme, mavi ekran, disk hatası)
        Bildirim                        = $true   # Bakım tamamlanınca Windows bildirimi göster
        OyunModuAcikTut                 = $false  # Windows Oyun Modu kapalıysa isteğe bağlı olarak etkinleştir
        KullanilmayanUygulamalariTara   = $true   # Uzun süredir kullanılmayan uygulamaları bakımda bul ve sor
        KullanilmayanUygulamaGun        = 90      # Son kullanımı bu günden eski uygulamaları aday göster
        OlculuAgKontrolu                = $true   # Ölçülü/roaming ağlarda indirme adımlarını atla
        EkOlculuAglar                   = @()     # Windows profil adına göre ayrıca ölçülü sayılacak Wi-Fi ağları
        GuvenliYenidenBaslat            = $false  # Windows güncellemesi yeniden başlatma isterse sayaç başlat
        YenidenBaslatmaHemen            = $false  # Boşta kalmayı beklemeden başlat; 5 dakikalık iptal sayacı kalır
        Language                        = 'en-GB'  # tr-TR | en-GB | en-US | ru-RU
        AyarSurumu                      = 9
    }
}

function ConvertTo-Bool($v) {
    if ($v -is [bool]) { return $v }
    return ("$v".Trim() -match '^(true|1|evet|yes|acik)$')
}

function Get-Config {
    $cfg = Get-DefaultConfig
    if (-not (Test-Path $ConfigPath)) {
        try { $cfg | ConvertTo-Json -Depth 5 | Set-Content -Path $ConfigPath -Encoding UTF8 } catch {}
        return $cfg
    }
    try {
        $j = Get-Content -Path $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $missing = $false
        foreach ($k in @($cfg.Keys)) {
            $prop = $j.PSObject.Properties[$k]
            if ($prop) { $cfg[$k] = $prop.Value } else { $missing = $true }
        }
        $fileVer = 0
        if ($null -ne $j.AyarSurumu) { try { $fileVer = [int]$j.AyarSurumu } catch {} }
        if ($fileVer -lt 8) {
            # Önceki sürümde varsayılan olarak açık olan ResetBase'i güvenli biçimde kapat.
            $cfg.ResetBase = $false
            $cfg.AyarSurumu = 9
            $missing = $true
        }

        $cfg.BostaDakika      = [math]::Min(240, [math]::Max(1, [int]$cfg.BostaDakika))
        $cfg.BakimAraligiSaat = [math]::Min(720, [math]::Max(1, [int]$cfg.BakimAraligiSaat))
        $cfg.CpuEsigiYuzde    = [math]::Min(100, [math]::Max(5, [int]$cfg.CpuEsigiYuzde))
        $cfg.TempEskiGun      = [math]::Min(365, [math]::Max(1, [int]$cfg.TempEskiGun))
        $cfg.UygulamaZamanAsimiDakika = [math]::Min(120, [math]::Max(1, [int]$cfg.UygulamaZamanAsimiDakika))
        $cfg.AgEsigiKBs = [math]::Min(100000, [math]::Max(50, [int]$cfg.AgEsigiKBs))
        $cfg.GeriDonusumGun = [math]::Min(365, [math]::Max(0, [int]$cfg.GeriDonusumGun))
        $cfg.IndirilenlerGun = [math]::Min(3650, [math]::Max(0, [int]$cfg.IndirilenlerGun))
        $cfg.GeriYuklemeAraligiGun = [math]::Min(90, [math]::Max(1, [int]$cfg.GeriYuklemeAraligiGun))
        $cfg.KullanilmayanUygulamaGun = [math]::Min(365, [math]::Max(0, [int]$cfg.KullanilmayanUygulamaGun))

        $wg = "$($cfg.WindowsGuncelle)".ToLower()
        if (@('kapali', 'listele', 'kur') -notcontains $wg) { $wg = 'kur' }
        $cfg.WindowsGuncelle = $wg

        $sg = "$($cfg.SurucuGuncelle)".ToLower()
        if (@('kapali', 'listele', 'kur') -notcontains $sg) { $sg = 'kur' }
        $cfg.SurucuGuncelle = $sg

        $cfg.KapatilmayacakUygulamalar = @(@($cfg.KapatilmayacakUygulamalar) | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
        $cfg.UygulamaHaricListesi = @(@($cfg.UygulamaHaricListesi) | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
        $cfg.EkOlculuAglar = @(@($cfg.EkOlculuAglar) | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
        if (@('tr-TR', 'en-GB', 'en-US', 'ru-RU') -notcontains [string]$cfg.Language) { $cfg.Language = 'en-GB' }

        foreach ($b in 'UygulamalariOtomatikGuncelle', 'TarayiciOnbellegiTemizle', 'KucukResimOnbellegiTemizle', 'DirectXShaderOnbellegiTemizle', 'EkUygulamaOnbellegiTemizle', 'WindowsGunlukleriniTemizle', 'SonKullanilanlariTemizle', 'PanoGecmisiniTemizle', 'TarayiciGecmisiniTemizle', 'TarayiciOturumlariniTemizle', 'HaftalikAgirIsler', 'Bildirim',
                       'BilinmeyenSurumluleriDeGuncelle', 'OlayTaramasi', 'AcikUygulamalariKapat', 'ZorlaKapat',
                       'GuncellemedenSonraYenidenAc', 'GuncellemeSonrasiAcilanUygulamalariKapat', 'MicrosoftUygulamalari', 'DnsOnbellegiTemizle',
                       'StoreOnbellegiTemizle', 'TeslimOptimizasyonuTemizle', 'IndirilenlerGeriDonusumeGonder',
                       'EskiBilesenleriTemizle', 'ResetBase', 'GeriYuklemeNoktasi', 'OlculuAgKontrolu', 'GuvenliYenidenBaslat', 'YenidenBaslatmaHemen', 'OyunModuAcikTut', 'KullanilmayanUygulamalariTara') {
            $cfg[$b] = ConvertTo-Bool $cfg[$b]
        }
        if (-not $cfg.EskiBilesenleriTemizle) { $cfg.ResetBase = $false }
        $cfg.GeriYuklemeNoktasi = $true # Her bakım öncesi koruma noktası zorunlu.
        if ($missing) {
            try { $cfg | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $script:ConfigPath -Encoding UTF8 -ErrorAction Stop } catch {}
        }
    } catch {
        $err = $_.Exception.Message
        if ($script:LastCfgError -ne $err) {
            Write-Log "ayarlar.json okunamadı ($err); varsayılanlar kullanılıyor"
            $script:LastCfgError = $err
        }
        $cfg = Get-DefaultConfig
    }
    return $cfg
}

function Save-CurrentConfig {
    try {
        $script:Cfg | ConvertTo-Json -Depth 5 | Set-Content -Path $ConfigPath -Encoding UTF8 -ErrorAction Stop
        return $true
    } catch {
        Warn ("Ayarlar kaydedilemedi: " + $_.Exception.Message)
        return $false
    }
}

# ================= Durum kaydı (state.json) =================
function Get-State {
    $s = @{
        LastRun       = [datetime]::MinValue
        LastHeavy     = [datetime]::MinValue
        CycleStart    = [datetime]::MinValue
        Done          = @()
        Report        = @()
        Warnings      = @()
        Summary       = @()
        StepDurations = @{}
        UnusedPrompts = @{}
    }
    try {
        if (Test-Path $StateFile) {
            $j = $null
            for ($i = 0; ($i -lt 3) -and (-not $j); $i++) {
                try { $j = Get-Content -Path $StateFile -Raw -ErrorAction Stop | ConvertFrom-Json } catch { Start-Sleep -Milliseconds 100 }
            }
            if (-not $j) { throw 'state.json okunamadı' }
            foreach ($k in 'LastRun', 'LastHeavy', 'CycleStart') {
                if ($j.$k) { $s[$k] = [datetime]$j.$k }
            }
            foreach ($k in 'Done', 'Report', 'Warnings', 'Summary') {
                $s[$k] = @($j.$k | Where-Object { $null -ne $_ })
            }
            if ($j.StepDurations) {
                foreach ($prop in $j.StepDurations.PSObject.Properties) {
                    $s.StepDurations[$prop.Name] = [double]$prop.Value
                }
            }
            if ($j.UnusedPrompts) {
                foreach ($prop in $j.UnusedPrompts.PSObject.Properties) { $s.UnusedPrompts[$prop.Name] = [string]$prop.Value }
            }
        }
    } catch {}
    return $s
}

function Save-State {
    try {
        $st = $script:State
        [ordered]@{
            LastRun       = $st.LastRun.ToString('o')
            LastHeavy     = $st.LastHeavy.ToString('o')
            CycleStart    = $st.CycleStart.ToString('o')
            Done          = @($st.Done)
            Report        = @($st.Report)
            Warnings      = @($st.Warnings)
            Summary       = @($st.Summary)
            StepDurations = $st.StepDurations
            UnusedPrompts = $st.UnusedPrompts
        } | ConvertTo-Json -Depth 5 | Set-Content -Path $StateFile -Encoding UTF8
    } catch {}
}

# ================= Boşta Kalma ve Etkinlik Tespiti =================
if (-not ('IdleTime' -as [type])) {
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class IdleTime {
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    public static double Seconds() {
        LASTINPUTINFO i = new LASTINPUTINFO();
        i.cbSize = (uint)Marshal.SizeOf(i);
        GetLastInputInfo(ref i);
        return ((uint)Environment.TickCount - i.dwTime) / 1000.0;
    }
    public static int NotificationState() {
        int s = 0;
        SHQueryUserNotificationState(out s);
        return s;
    }
}
"@
}

function Test-UserBack {
    if ($script:Manual) { return $false }
    return ([IdleTime]::Seconds() -lt 30)
}

function Test-OnBattery {
    $b = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue
    return [bool]($b -and $b.BatteryStatus -eq 1)
}

function Get-CpuLoad {
    try { return [int](Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average } catch { return 0 }
}

function Test-MicInUse {
    $root = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone'
    try {
        foreach ($base in @($root, "$root\NonPackaged")) {
            foreach ($k in (Get-ChildItem -Path $base -ErrorAction SilentlyContinue)) {
                $v = Get-ItemProperty -Path $k.PSPath -ErrorAction SilentlyContinue
                if ($v -and $null -ne $v.LastUsedTimeStart -and $null -ne $v.LastUsedTimeStop) {
                    if ($v.LastUsedTimeStart -gt 0 -and $v.LastUsedTimeStop -eq 0) { return $true }
                }
            }
        }
    } catch {}
    return $false
}

function Get-NetBytes {
    try {
        $s = @(Get-NetAdapterStatistics -ErrorAction Stop)
        $rx = ($s | Measure-Object -Property ReceivedBytes -Sum).Sum
        $tx = ($s | Measure-Object -Property SentBytes -Sum).Sum
        return [double]($rx + $tx)
    } catch { return $null }
}

function Get-NetworkCostState {
    try {
        Add-Type -AssemblyName System.Runtime.WindowsRuntime -ErrorAction SilentlyContinue
        $profile = [Windows.Networking.Connectivity.NetworkInformation, Windows, ContentType=WindowsRuntime]::GetInternetConnectionProfile()
        if ($null -eq $profile) { return [pscustomobject]@{ Name = ''; Cost = 'Unknown'; Blocked = $true; Reason = 'ağ profili bulunamadı' } }
        $name = [string]$profile.ProfileName
        $cost = $profile.GetConnectionCost()
        $type = [string]$cost.NetworkCostType
        $blocked = ($type -ne 'Unrestricted' -or [bool]$cost.Roaming -or [bool]$cost.OverDataLimit -or [bool]$cost.BackgroundDataUsageRestricted)
        if (-not $blocked -and $script:Cfg.OlculuAgKontrolu) {
            $blocked = @($script:Cfg.EkOlculuAglar | Where-Object { $_ -and $_.Trim().Equals($name, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
        }
        $reason = if ($type -ne 'Unrestricted') { "Windows ağ maliyetini $type olarak bildiriyor" }
                  elseif ($cost.Roaming) { 'ağ dolaşımda' }
                  elseif ($cost.OverDataLimit) { 'ağ veri sınırını aşmış' }
                  elseif ($cost.BackgroundDataUsageRestricted) { 'Windows arka plan verisini kısıtlıyor' }
                  elseif ($script:Cfg.OlculuAgKontrolu -and (@($script:Cfg.EkOlculuAglar | Where-Object { $_ -and $_.Trim().Equals($name, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0)) { 'bu ağ IdleCare ayarlarında ölçülü işaretli' }
                  else { '' }
        return [pscustomobject]@{ Name = $name; Cost = $type; Blocked = $blocked; Reason = $reason }
    } catch {
        return [pscustomobject]@{ Name = ''; Cost = 'Unknown'; Blocked = $true; Reason = ('ağ maliyeti okunamadı: ' + $_.Exception.Message) }
    }
}

function Test-DownloadsAllowed([string]$Component) {
    if (-not $script:Cfg.OlculuAgKontrolu) { return $true }
    $network = Get-NetworkCostState
    if (-not $network.Blocked) { return $true }
    $message = "$Component indirmesi ölçülü bağlantı nedeniyle atlandı ($($network.Name): $($network.Reason)); Wi-Fi hotspot'ını IdleCare ayarlarında ölçülü olarak işaretleyebilirsiniz"
    Row 'Ölçülü ağ' $message
    Warn $message
    SumLine $Component ($Component + ': ölçülü bağlantıda indirme yapılmadı') $true
    return $false
}

function Test-NetworkBusy {
    $a = Get-NetBytes
    if ($null -eq $a) { return $false }
    Start-Sleep -Seconds 2
    $b = Get-NetBytes
    if ($null -eq $b) { return $false }
    $kbs = ($b - $a) / 2 / 1KB
    return ($kbs -gt [double]$script:Cfg.AgEsigiKBs)
}

function Test-Busy {
    try { if ([IdleTime]::NotificationState() -in 2, 3, 4) { return $true } } catch {}
    if (Test-MicInUse) { return $true }
    if ((Get-CpuLoad) -gt $script:Cfg.CpuEsigiYuzde) { return $true }
    return (Test-NetworkBusy)
}

# ================= Mutex =================
function New-NamedMutex([string]$name) {
    try { return (New-Object System.Threading.Mutex($false, $name)) } catch { return $null }
}
function Enter-Mutex($m, [int]$ms) {
    if ($null -eq $m) { return $true }
    try { return $m.WaitOne($ms) } catch [System.Threading.AbandonedMutexException] { return $true } catch { return $true }
}
function Exit-Mutex($m) {
    if ($null -ne $m) { try { $m.ReleaseMutex() } catch {} }
}
$script:MaintMutex = New-NamedMutex 'Local\IdleCare_Maint'

# ================= Bildirim =================
function Show-Toast([string]$Title, [string]$Text) {
    try {
        [void][Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
        [void][Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime]
        $t = [System.Security.SecurityElement]::Escape($Title)
        $b = [System.Security.SecurityElement]::Escape($Text)
        $xml = New-Object Windows.Data.Xml.Dom.XmlDocument
        $xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text>$t</text><text>$b</text></binding></visual></toast>")
        $appId = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
        [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($appId).Show([Windows.UI.Notifications.ToastNotification]::new($xml))
    } catch { Write-Log "Bildirim gösterilemedi: $($_.Exception.Message)" }
}

function Write-RestartState([string]$Phase, [datetime]$Until = [datetime]::MinValue) {
    try {
        $untilText = ''
        if ($Until -gt [datetime]::MinValue) { $untilText = $Until.ToString('o') }
        [pscustomobject]@{ Phase = $Phase; Until = $untilText; Pid = $PID; Updated = (Get-Date).ToString('o') } |
            ConvertTo-Json | Set-Content -LiteralPath $RestartFile -Encoding UTF8
    } catch {}
}

function Start-SafeRestartCountdown {
    if (-not $script:Cfg.GuvenliYenidenBaslat -or -not $script:NeedRestart) { return }
    Remove-Item -LiteralPath $RestartCancelFile -Force -ErrorAction SilentlyContinue
    $idleThreshold = [math]::Max(60, [int]$script:Cfg.BostaDakika * 60)
    $startWithoutIdle = [bool]$script:Cfg.YenidenBaslatmaHemen
    $hasAnnounced = $false
    if ($startWithoutIdle) { Write-Log 'Windows güncellemesi yeniden başlatma istedi; boşta kalma beklenmeden iptal edilebilir sayaç başlayacak' }
    else { Write-Log 'Güncelleme yeniden başlatma istedi; güvenli yeniden başlatma boşta kalma koşulunu bekliyor' }
    while ($true) {
        if (Test-Path -LiteralPath $RestartCancelFile) {
            & shutdown.exe /a 2>$null | Out-Null
            Remove-Item -LiteralPath $RestartFile, $RestartCancelFile -Force -ErrorAction SilentlyContinue
            Write-Log 'Güvenli yeniden başlatma isteği kullanıcı tarafından iptal edildi'
            return
        }
        $idle = 0
        try { $idle = [IdleTime]::Seconds() } catch {}
        $isIdle = $startWithoutIdle -or ($idle -ge $idleThreshold -and (Get-CpuLoad) -le $script:Cfg.CpuEsigiYuzde -and -not (Test-MicInUse))
        if (-not $isIdle) {
            Write-RestartState 'WaitingForIdle'
            Start-Sleep -Seconds 2
            continue
        }

        $until = (Get-Date).AddMinutes(5)
        Write-RestartState 'RestartCountdown' $until
        if (-not $hasAnnounced) {
            Show-Toast 'IdleCare yeniden başlatma' 'Bilgisayar boşta. 5 dakika içinde yeniden başlayacak; IdleCare İzleme sekmesinden iptal edebilirsiniz.'
            $hasAnnounced = $true
        }
        Write-Log 'Güncelleme sonrası 5 dakikalık yeniden başlatma sayacı başladı'
        try { & shutdown.exe /r /t 300 /c 'IdleCare güncelleme sonrası yeniden başlatıyor' | Out-Null } catch {}
        while ((Get-Date) -lt $until) {
            if (Test-Path -LiteralPath $RestartCancelFile) {
                & shutdown.exe /a 2>$null | Out-Null
                Remove-Item -LiteralPath $RestartFile, $RestartCancelFile -Force -ErrorAction SilentlyContinue
                Write-Log '5 dakikalık yeniden başlatma sayacı kullanıcı tarafından iptal edildi'
                return
            }
            $idle = 0
            try { $idle = [IdleTime]::Seconds() } catch {}
            if (-not $startWithoutIdle -and ($idle -lt 30 -or (Get-CpuLoad) -gt $script:Cfg.CpuEsigiYuzde -or (Test-MicInUse))) {
                & shutdown.exe /a 2>$null | Out-Null
                Write-RestartState 'WaitingForIdle'
                Write-Log 'Bilgisayar kullanımda; yeniden başlatma sayacı ertelendi'
                break
            }
            Start-Sleep -Seconds 1
        }
        if ((Get-Date) -ge $until) {
            Remove-Item -LiteralPath $RestartFile, $RestartCancelFile -Force -ErrorAction SilentlyContinue
            return
        }
    }
}

# ================= Yardımcılar: Biçimlendirme & Özet =================
function Format-Size([double]$Bytes) {
    if ($Bytes -ge 1GB) { return ("{0:N2} GB" -f ($Bytes / 1GB)) }
    if ($Bytes -ge 1MB) { return ("{0:N1} MB" -f ($Bytes / 1MB)) }
    if ($Bytes -ge 1KB) { return ("{0:N0} KB" -f ($Bytes / 1KB)) }
    return ("{0:N0} B" -f $Bytes)
}

function Format-Span([TimeSpan]$t) {
    if ($t.TotalSeconds -lt 0) { $t = [TimeSpan]::Zero }
    if ($t.TotalHours -ge 1)   { return ("{0} sa {1} dk" -f [int][math]::Floor($t.TotalHours), $t.Minutes) }
    if ($t.TotalMinutes -ge 1) { return ("{0} dk {1} sn" -f [int][math]::Floor($t.TotalMinutes), $t.Seconds) }
    return ("{0} sn" -f [int]$t.TotalSeconds)
}

function Row([string]$Label, [string]$Value) {
    Write-Log ("      {0,-28} {1}" -f $Label, $Value) 'note'
}

function SumLine([string]$Key, [string]$Text, [bool]$Warn = $false) {
    $flag = if ($Warn) { 'W' } else { 'O' }
    $rest = @($script:State.Summary | Where-Object { $_ -and -not ("$_").StartsWith("$Key|") })
    $script:State.Summary = @($rest) + ("$Key|$flag|$Text")
}

function Remove-OldFiles([string]$Path, [datetime]$Before) {
    $res = [pscustomobject]@{ Bytes = [double]0; Count = 0 }
    if (-not (Test-Path -LiteralPath $Path)) { return $res }
    $files = Get-ChildItem -LiteralPath $Path -Recurse -Force -File -ErrorAction SilentlyContinue |
             Where-Object { $_.LastWriteTime -lt $Before }
    foreach ($f in $files) {
        try {
            $len = $f.Length
            Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
            $res.Bytes += $len
            $res.Count++
        } catch {}
    }
    return $res
}

function Remove-FilesByName([string]$Path, [string[]]$Patterns, [datetime]$Before) {
    $res = [pscustomobject]@{ Bytes = [double]0; Count = 0 }
    if (-not (Test-Path -LiteralPath $Path)) { return $res }
    foreach ($f in @(Get-ChildItem -LiteralPath $Path -Force -File -ErrorAction SilentlyContinue | Where-Object {
        $candidate = $_
        $candidate.LastWriteTime -lt $Before -and @($Patterns | Where-Object { $_ -and $candidate.Name -like $_ }).Count -gt 0
    })) {
        try {
            $len = $f.Length
            Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
            $res.Bytes += $len; $res.Count++
        } catch {}
    }
    return $res
}

function Get-DiscoveredAppCacheTargets {
    # Uygulama adına bağlı kalmadan, Windows'ta yaygın olarak yalnızca yeniden oluşturulabilir
    # veriler barındıran klasör adlarını tanır. Örn. NVIDIA/DirectX DXCache ve GLCache.
    $cacheNames = @('cache', 'code cache', 'gpu cache', 'gpucache', 'shadercache', 'grshadercache', 'dawncache', 'media cache', 'media_cache', 'httpcache', 'webcache', 'cache2', 'cache_data', 'thumbnails', 'dxcache', 'glcache', 'nv_cache')
    $logNames = @('logs', 'log')
    $excludedBrowserRoots = @('\Google\Chrome\User Data\', '\Microsoft\Edge\User Data\', '\BraveSoftware\Brave-Browser\User Data\', '\Opera Software\', '\Mozilla\Firefox\Profiles\')
    $roots = @($env:LOCALAPPDATA, $env:APPDATA, (Join-Path $env:USERPROFILE 'AppData\LocalLow')) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }
    $targets = New-Object 'System.Collections.Generic.List[object]'
    $seen = @{}
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $maxScanSeconds = 4
    foreach ($root in $roots) {
        $queue = New-Object 'System.Collections.Generic.Queue[object]'
        foreach ($dir in @(Get-ChildItem -LiteralPath $root -Directory -Force -ErrorAction SilentlyContinue)) {
            if (-not ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) { $queue.Enqueue([pscustomobject]@{ Directory = $dir; Depth = 1 }) }
        }
        while ($queue.Count -gt 0 -and $watch.Elapsed.TotalSeconds -lt $maxScanSeconds) {
            $node = $queue.Dequeue()
            $path = [string]$node.Directory.FullName
            if (@($excludedBrowserRoots | Where-Object { $path.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 }).Count -gt 0) { continue }
            $folderName = $node.Directory.Name.ToLowerInvariant()
            $targetKind = if ($cacheNames -contains $folderName) { 'Uygulama önbelleği' } elseif ($logNames -contains $folderName) { 'Uygulama günlüğü' } else { $null }
            if ($targetKind) {
                $key = $path.ToLowerInvariant()
                if (-not $seen.ContainsKey($key)) {
                    $seen[$key] = $true
                    [void]$targets.Add([pscustomobject]@{ Label = "$targetKind ($($node.Directory.Parent.Name))"; Path = $path; AppPath = $node.Directory.Parent.FullName })
                }
                continue
            }
            if ($node.Depth -ge 5) { continue }
            foreach ($child in @(Get-ChildItem -LiteralPath $path -Directory -Force -ErrorAction SilentlyContinue)) {
                if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
                $queue.Enqueue([pscustomobject]@{ Directory = $child; Depth = ($node.Depth + 1) })
            }
        }
    }
    return @($targets.ToArray())
}

function Test-AppCacheInUse([string]$AppPath) {
    $appPrefix = $AppPath.TrimEnd('\') + '\'
    $appName = [IO.Path]::GetFileName($AppPath).Replace(' ', '').Replace('-', '').ToLowerInvariant()
    if ($null -eq $script:AppCacheProcessNames) {
        $script:AppCacheProcessNames = @()
        $script:AppCacheProcessPaths = @()
        foreach ($process in @(Get-Process -ErrorAction SilentlyContinue)) {
            try { $script:AppCacheProcessNames += ([string]$process.ProcessName).Replace(' ', '').Replace('-', '').ToLowerInvariant() } catch {}
            try { $script:AppCacheProcessPaths += [string]$process.MainModule.FileName } catch {}
        }
    }
    foreach ($exePath in @($script:AppCacheProcessPaths)) {
        if ($exePath -and $exePath.StartsWith($appPrefix, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    foreach ($processName in @($script:AppCacheProcessNames)) {
        if ($appName.Length -ge 4 -and ($processName -eq $appName -or $processName.StartsWith($appName))) { return $true }
    }
    return $false
}

function Clear-OldRecycleBin([int]$Days) {
    $res   = [pscustomobject]@{ Bytes = [double]0; Count = 0 }
    $limit = (Get-Date).AddDays(-$Days)
    $mySid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    foreach ($drive in @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue | Where-Object { $_.Root -match '^[A-Za-z]:\\$' })) {
        $sidDir = Join-Path (Join-Path $drive.Root '$Recycle.Bin') $mySid
        if (-not (Test-Path -LiteralPath $sidDir)) { continue }
        foreach ($meta in @(Get-ChildItem -LiteralPath $sidDir -Filter '$I*' -File -Force -ErrorAction SilentlyContinue)) {
            try {
                $bytes = [System.IO.File]::ReadAllBytes($meta.FullName)
                if ($bytes.Length -lt 24) { continue }
                $deleted = [datetime]::FromFileTime([BitConverter]::ToInt64($bytes, 16))
                if ($deleted -ge $limit) { continue }
                $rPath = Join-Path $sidDir ('$R' + $meta.Name.Substring(2))
                $size  = 0
                if (Test-Path -LiteralPath $rPath) {
                    $item = Get-Item -LiteralPath $rPath -Force
                    if ($item.PSIsContainer) {
                        $size = (Get-ChildItem -LiteralPath $rPath -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum
                    } else {
                        $size = $item.Length
                    }
                    Remove-Item -LiteralPath $rPath -Recurse -Force -ErrorAction Stop
                }
                Remove-Item -LiteralPath $meta.FullName -Force -ErrorAction Stop
                $res.Bytes += [double]$size
                $res.Count++
            } catch {}
        }
    }
    return $res
}

function Get-CleanupPreview {
    $rows = New-Object 'System.Collections.Generic.List[object]'
    $stats = @{}
    $actions = New-Object 'System.Collections.Generic.List[string]'
    $cfg = $script:Cfg
    $now = Get-Date

    $addItem = {
        param([string]$Category, [string]$Path, [long]$Bytes, [datetime]$Modified)
        if (-not $stats.ContainsKey($Category)) { $stats[$Category] = @{ Count = 0; Bytes = [long]0 } }
        $stats[$Category].Count++
        $stats[$Category].Bytes += [long][math]::Max(0, $Bytes)
        [void]$rows.Add([pscustomobject]@{
            Category = $Category
            Path = $Path
            Bytes = [long][math]::Max(0, $Bytes)
            Modified = $Modified
        })
    }.GetNewClosure()

    $tempLimit = $now.AddDays(-[int]$cfg.TempEskiGun)
    $tempTargets = @(
        @{ Label = 'Kullanıcı geçici dosyaları'; Path = $env:TEMP }
        @{ Label = 'Windows geçici dosyaları'; Path = "$env:WINDIR\Temp" }
        @{ Label = 'Çökme dökümleri'; Path = "$env:LOCALAPPDATA\CrashDumps" }
        @{ Label = 'Windows hata raporları'; Path = "$env:ProgramData\Microsoft\Windows\WER\ReportArchive" }
        @{ Label = 'Windows hata kuyruğu'; Path = "$env:ProgramData\Microsoft\Windows\WER\ReportQueue" }
    )
    foreach ($target in $tempTargets) {
        if (-not (Test-Path -LiteralPath $target.Path)) { continue }
        foreach ($f in @(Get-ChildItem -LiteralPath $target.Path -Recurse -Force -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt $tempLimit })) {
            & $addItem $target.Label $f.FullName $f.Length $f.LastWriteTime
        }
    }

    if ($cfg.KucukResimOnbellegiTemizle) {
        $explorerCache = Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Explorer'
        foreach ($f in @(Get-ChildItem -LiteralPath $explorerCache -Force -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'thumbcache*.db' -or $_.Name -like 'iconcache*.db' })) {
            & $addItem 'Küçük resim ve simge önbelleği' $f.FullName $f.Length $f.LastWriteTime
        }
    }
    if ($cfg.DirectXShaderOnbellegiTemizle) {
        $shaderCache = Join-Path $env:LOCALAPPDATA 'D3DSCache'
        foreach ($f in @(Get-ChildItem -LiteralPath $shaderCache -Recurse -Force -File -ErrorAction SilentlyContinue)) {
            & $addItem 'DirectX shader önbelleği' $f.FullName $f.Length $f.LastWriteTime
        }
    }
    if ($cfg.WindowsGunlukleriniTemizle) {
        foreach ($logPath in @((Join-Path $env:WINDIR 'Logs\CBS'), (Join-Path $env:WINDIR 'Logs\DISM'), (Join-Path $env:ProgramData 'Microsoft\Diagnosis\ETLLogs'))) {
            foreach ($f in @(Get-ChildItem -LiteralPath $logPath -Recurse -Force -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt $tempLimit })) {
                & $addItem 'Eski Windows bakım günlükleri' $f.FullName $f.Length $f.LastWriteTime
            }
        }
    }

    if ($cfg.TarayiciOnbellegiTemizle) {
        $browsers = @(
            @{ Proc = 'chrome'; Label = 'Chrome önbelleği'; Dir = "$env:LOCALAPPDATA\Google\Chrome\User Data"; Mode = 'Chromium' }
            @{ Proc = 'msedge'; Label = 'Edge önbelleği'; Dir = "$env:LOCALAPPDATA\Microsoft\Edge\User Data"; Mode = 'Chromium' }
            @{ Proc = 'brave'; Label = 'Brave önbelleği'; Dir = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\User Data"; Mode = 'Chromium' }
            @{ Proc = 'opera'; Label = 'Opera önbelleği'; Dir = "$env:APPDATA\Opera Software\Opera Stable"; Mode = 'Direct' }
            @{ Proc = 'opera'; Label = 'Opera GX önbelleği'; Dir = "$env:APPDATA\Opera Software\Opera GX Stable"; Mode = 'Direct' }
            @{ Proc = 'firefox'; Label = 'Firefox önbelleği'; Dir = "$env:LOCALAPPDATA\Mozilla\Firefox\Profiles"; Mode = 'Firefox' }
        )
        foreach ($browser in $browsers) {
            if (-not (Test-Path -LiteralPath $browser.Dir) -or (Get-Process -Name $browser.Proc -ErrorAction SilentlyContinue)) { continue }
            $profiles = if ($browser.Mode -eq 'Direct') { @(Get-Item -LiteralPath $browser.Dir -ErrorAction SilentlyContinue) } else { @(Get-ChildItem -LiteralPath $browser.Dir -Directory -ErrorAction SilentlyContinue) }
            foreach ($profile in $profiles) {
                $cacheDirs = if ($browser.Mode -eq 'Firefox') { @('cache2', 'startupCache', 'thumbnails') }
                    elseif ($browser.Mode -eq 'Direct') { @('Cache', 'Code Cache', 'GPUCache', 'Media Cache', 'ShaderCache', 'GrShaderCache', 'DawnCache') }
                    else { @('Cache\Cache_Data', 'Code Cache', 'GPUCache', 'Media Cache', 'ShaderCache', 'GrShaderCache', 'DawnCache') }
                foreach ($sub in $cacheDirs) {
                    $cachePath = Join-Path $profile.FullName $sub
                    foreach ($f in @(Get-ChildItem -LiteralPath $cachePath -Recurse -Force -File -ErrorAction SilentlyContinue)) {
                        & $addItem $browser.Label $f.FullName $f.Length $f.LastWriteTime
                    }
                }
            }
        }
    }

    if ($cfg.EkUygulamaOnbellegiTemizle) {
        foreach ($target in @(Get-DiscoveredAppCacheTargets)) {
            if (Test-AppCacheInUse $target.AppPath) { continue }
            foreach ($f in @(Get-ChildItem -LiteralPath $target.Path -Recurse -Force -File -ErrorAction SilentlyContinue)) {
                & $addItem $target.Label $f.FullName $f.Length $f.LastWriteTime
            }
        }
    }

    if ($cfg.SonKullanilanlariTemizle) {
        $recentPath = Join-Path $env:APPDATA 'Microsoft\Windows\Recent'
        foreach ($f in @(Get-ChildItem -LiteralPath $recentPath -Recurse -Force -File -ErrorAction SilentlyContinue)) {
            & $addItem 'Windows Son Kullanılanlar listesi' $f.FullName $f.Length $f.LastWriteTime
        }
    }
    if ($cfg.TarayiciGecmisiniTemizle) {
        foreach ($browser in @(
            @{ Proc = 'chrome'; Label = 'Chrome geçmişi'; Dir = "$env:LOCALAPPDATA\Google\Chrome\User Data" },
            @{ Proc = 'msedge'; Label = 'Edge geçmişi'; Dir = "$env:LOCALAPPDATA\Microsoft\Edge\User Data" },
            @{ Proc = 'brave'; Label = 'Brave geçmişi'; Dir = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\User Data" }
        )) {
            if ((Get-Process -Name $browser.Proc -ErrorAction SilentlyContinue)) { continue }
            foreach ($profile in @(Get-ChildItem -LiteralPath $browser.Dir -Directory -ErrorAction SilentlyContinue)) {
                foreach ($f in @(Get-ChildItem -LiteralPath $profile.FullName -Force -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -in @('History', 'History-journal', 'Visited Links') })) {
                    & $addItem $browser.Label $f.FullName $f.Length $f.LastWriteTime
                }
            }
        }
    }
    if ($cfg.TarayiciOturumlariniTemizle) {
        foreach ($browser in @(
            @{ Proc = 'chrome'; Label = 'Chrome oturum ve sekmeleri'; Dir = "$env:LOCALAPPDATA\Google\Chrome\User Data" },
            @{ Proc = 'msedge'; Label = 'Edge oturum ve sekmeleri'; Dir = "$env:LOCALAPPDATA\Microsoft\Edge\User Data" },
            @{ Proc = 'brave'; Label = 'Brave oturum ve sekmeleri'; Dir = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\User Data" }
        )) {
            if (Get-Process -Name $browser.Proc -ErrorAction SilentlyContinue) { continue }
            foreach ($profile in @(Get-ChildItem -LiteralPath $browser.Dir -Directory -ErrorAction SilentlyContinue)) {
                $sessionDir = Join-Path $profile.FullName 'Sessions'
                foreach ($f in @(Get-ChildItem -LiteralPath $sessionDir -Recurse -Force -File -ErrorAction SilentlyContinue)) {
                    & $addItem $browser.Label $f.FullName $f.Length $f.LastWriteTime
                }
                foreach ($f in @(Get-ChildItem -LiteralPath $profile.FullName -Force -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -in @('Current Session', 'Current Tabs', 'Last Session', 'Last Tabs') })) {
                    & $addItem $browser.Label $f.FullName $f.Length $f.LastWriteTime
                }
            }
        }
    }
    if ($cfg.PanoGecmisiniTemizle) { $actions.Add('Windows pano geçmişi temizliği') }

    $downloadDays = [int]$cfg.IndirilenlerGun
    if ($downloadDays -gt 0) {
        $downloadDir = Join-Path $env:USERPROFILE 'Downloads'
        try {
            $shellPath = (New-Object -ComObject Shell.Application).NameSpace('shell:Downloads').Self.Path
            if ($shellPath) { $downloadDir = $shellPath }
        } catch {}
        $downloadLimit = $now.AddDays(-$downloadDays)
        foreach ($f in @(Get-ChildItem -LiteralPath $downloadDir -File -Force -ErrorAction SilentlyContinue)) {
            if ($f.Name -eq 'desktop.ini') { continue }
            $newest = if ($f.CreationTime -gt $f.LastWriteTime) { $f.CreationTime } else { $f.LastWriteTime }
            if ($newest -lt $downloadLimit) { & $addItem 'İndirilenler' $f.FullName $f.Length $newest }
        }
    }

    $recycleDays = [int]$cfg.GeriDonusumGun
    if ($recycleDays -gt 0) {
        $limit = $now.AddDays(-$recycleDays)
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        foreach ($drive in @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue | Where-Object { $_.Root -match '^[A-Za-z]:\\$' })) {
            $sidDir = Join-Path (Join-Path $drive.Root '$Recycle.Bin') $sid
            if (-not (Test-Path -LiteralPath $sidDir)) { continue }
            foreach ($meta in @(Get-ChildItem -LiteralPath $sidDir -Filter '$I*' -File -Force -ErrorAction SilentlyContinue)) {
                try {
                    $data = [IO.File]::ReadAllBytes($meta.FullName)
                    if ($data.Length -lt 24) { continue }
                    $deleted = [datetime]::FromFileTime([BitConverter]::ToInt64($data, 16))
                    if ($deleted -ge $limit) { continue }
                    $rPath = Join-Path $sidDir ('$R' + $meta.Name.Substring(2))
                    $size = 0L
                    if (Test-Path -LiteralPath $rPath) {
                        $item = Get-Item -LiteralPath $rPath -Force -ErrorAction Stop
                        if ($item.PSIsContainer) { $size = [long]((Get-ChildItem -LiteralPath $rPath -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum) }
                        else { $size = [long]$item.Length }
                    }
                    $displayPath = $rPath
                    if ($data.Length -gt 24) {
                        $originalPath = [Text.Encoding]::Unicode.GetString($data, 24, $data.Length - 24).TrimEnd([char]0)
                        if ($originalPath) { $displayPath = $originalPath }
                    }
                    & $addItem 'Geri Dönüşüm Kutusu (kalıcı silme)' $displayPath $size $deleted
                } catch {}
            }
        }
    }

    if ($cfg.StoreOnbellegiTemizle) {
        $storeDir = Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsStore_8wekyb3d8bbwe\LocalCache'
        foreach ($f in @(Get-ChildItem -LiteralPath $storeDir -Recurse -Force -File -ErrorAction SilentlyContinue)) {
            & $addItem 'Microsoft Store önbelleği' $f.FullName $f.Length $f.LastWriteTime
        }
        $actions.Add('Microsoft Store önbellek sıfırlaması (WSReset)')
    }
    if ($cfg.TeslimOptimizasyonuTemizle) {
        $doCache = Join-Path $env:WINDIR 'SoftwareDistribution\DeliveryOptimization\Cache'
        foreach ($f in @(Get-ChildItem -LiteralPath $doCache -Recurse -Force -File -ErrorAction SilentlyContinue)) {
            & $addItem 'Teslim İyileştirme önbelleği' $f.FullName $f.Length $f.LastWriteTime
        }
        $actions.Add('Teslim İyileştirme önbelleği temizliği')
    }
    if ($cfg.DnsOnbellegiTemizle) { $actions.Add('DNS önbelleği temizliği') }

    $totalBytes = [long]0
    foreach ($entry in $stats.Values) { $totalBytes += [long]$entry.Bytes }
    return [pscustomobject]@{
        Rows = @($rows.ToArray())
        Stats = $stats
        Actions = @($actions.ToArray())
        TotalBytes = $totalBytes
        TotalItems = $rows.Count
    }
}

function Show-CleanupPreviewDialog([bool]$ConfirmStart = $true) {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    [System.Windows.Forms.Application]::EnableVisualStyles()
    $preview = Get-CleanupPreview
    $form = New-Object System.Windows.Forms.Form
    $form.Text = ConvertTo-IdleCareLocalizedUiText 'IdleCare · Temizlik Önizlemesi'
    $form.StartPosition = 'CenterScreen'
    $form.ClientSize = [System.Drawing.Size]::new(900, 590)
    $form.MinimumSize = [System.Drawing.Size]::new(740, 460)
    $form.Font = [System.Drawing.Font]::new('Segoe UI', 9)
    $form.TopMost = $true

    $layout = New-Object System.Windows.Forms.TableLayoutPanel
    $layout.Dock = 'Fill'
    $layout.ColumnCount = 1
    $layout.RowCount = 3
    [void]$layout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 108))
    [void]$layout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    [void]$layout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 72))

    $summary = New-Object System.Windows.Forms.Label
    $summary.Dock = 'Fill'
    $summary.Padding = [System.Windows.Forms.Padding]::new(14, 10, 14, 4)
    $summary.TextAlign = 'MiddleLeft'
    $categorySummary = @($preview.Stats.Keys | Sort-Object | ForEach-Object { "{0}: {1} öğe / {2}" -f $_, $preview.Stats[$_].Count, (Format-Size $preview.Stats[$_].Bytes) })
    $actionSummary = @($preview.Actions)
    $previewDetails = if ($categorySummary.Count -gt 0) { $categorySummary -join ' · ' } else { 'Dosya silme adayı bulunmadı.' }
    if ($actionSummary.Count -gt 0) { $previewDetails += "`r`nEk işlemler: " + ($actionSummary -join ' · ') }
    $summary.Text = ConvertTo-IdleCareLocalizedUiText (("Aday: {0} öğe · {1}`r`n" -f $preview.TotalItems, (Format-Size $preview.TotalBytes)) + $previewDetails)
    if ($preview.Rows.Count -gt 1000) { $summary.Text += ConvertTo-IdleCareLocalizedUiText ("`r`nTabloda ilk 1.000 öğe gösteriliyor; toplam {0} öğe önizlendi." -f $preview.Rows.Count) }
    [void]$layout.Controls.Add($summary, 0, 0)

    $grid = New-Object System.Windows.Forms.DataGridView
    $grid.Dock = 'Fill'
    $grid.ReadOnly = $true
    $grid.AllowUserToAddRows = $false
    $grid.AllowUserToDeleteRows = $false
    $grid.RowHeadersVisible = $false
    $grid.AutoSizeColumnsMode = 'Fill'
    $grid.SelectionMode = 'FullRowSelect'
    $grid.BackgroundColor = [System.Drawing.Color]::White
    [void]$grid.Columns.Add('category', (ConvertTo-IdleCareLocalizedUiText 'Temizlik adımı'))
    [void]$grid.Columns.Add('path', (ConvertTo-IdleCareLocalizedUiText 'Dosya / konum'))
    [void]$grid.Columns.Add('size', 'Boyut')
    [void]$grid.Columns.Add('date', 'Tarih')
    $grid.Columns['category'].FillWeight = 25
    $grid.Columns['path'].FillWeight = 55
    $grid.Columns['size'].FillWeight = 10
    $grid.Columns['date'].FillWeight = 18
    $displayRows = @($preview.Rows | Select-Object -First 1000)
    foreach ($item in $displayRows) {
        [void]$grid.Rows.Add([string]$item.Category, [string]$item.Path, (Format-Size $item.Bytes), ([datetime]$item.Modified).ToString('dd.MM.yyyy HH:mm'))
    }
    [void]$layout.Controls.Add($grid, 0, 1)

    $footer = New-Object System.Windows.Forms.TableLayoutPanel
    $footer.Dock = 'Fill'
    $footer.ColumnCount = 2
    $footer.RowCount = 1
    [void]$footer.ColumnStyles.Add([System.Windows.Forms.ColumnStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    [void]$footer.ColumnStyles.Add([System.Windows.Forms.ColumnStyle]::new([System.Windows.Forms.SizeType]::Absolute, 310))
    $note = New-Object System.Windows.Forms.Label
    $note.Dock = 'Fill'
    $note.Padding = [System.Windows.Forms.Padding]::new(14, 4, 8, 4)
    $note.TextAlign = 'MiddleLeft'
    $note.Text = ConvertTo-IdleCareLocalizedUiText 'Geri Dönüşüm Kutusu sınırını aşan eski öğeler kalıcı silinir. Önbellekler ve geçici dosyalar kalıcı temizlenir. Bakım Windows/uygulama güncellemeleri de yapabilir; açık uygulamalar ayarlarınıza göre kapatılabilir.'
    if ($script:Cfg.ResetBase -and $ConfirmStart) { $note.Text += ConvertTo-IdleCareLocalizedUiText "`r`nUYARI: ResetBase bu bakımda çalışacak ve ayar açık kalacak; zamanlanmış ağır bakımda da çalışır. Eski Windows güncellemeleri kaldırılamaz." }
    [void]$footer.Controls.Add($note, 0, 0)
    $buttonPanel = New-Object System.Windows.Forms.FlowLayoutPanel
    $buttonPanel.Dock = 'Fill'
    $buttonPanel.FlowDirection = 'RightToLeft'
    $buttonPanel.WrapContents = $false
    $buttonPanel.Padding = [System.Windows.Forms.Padding]::new(4, 18, 8, 4)
    $closeButton = New-Object System.Windows.Forms.Button
    $closeButton.Text = if ($ConfirmStart) { ConvertTo-IdleCareLocalizedUiText 'İptal' } else { ConvertTo-IdleCareLocalizedUiText 'Kapat' }
    $closeButton.Width = 90
    $closeButton.DialogResult = [System.Windows.Forms.DialogResult]::Cancel
    [void]$buttonPanel.Controls.Add($closeButton)
    if ($ConfirmStart) {
        $continueButton = New-Object System.Windows.Forms.Button
        $continueButton.Text = ConvertTo-IdleCareLocalizedUiText 'Önizle ve Bakımı Başlat'
        $continueButton.Width = 190
        $continueButton.DialogResult = [System.Windows.Forms.DialogResult]::OK
        [void]$buttonPanel.Controls.Add($continueButton)
        $form.AcceptButton = $continueButton
    }
    $form.CancelButton = $closeButton
    [void]$footer.Controls.Add($buttonPanel, 1, 0)
    [void]$layout.Controls.Add($footer, 0, 2)
    $form.Controls.Add($layout)
    $result = $form.ShowDialog()
    $form.Dispose()
    return (-not $ConfirmStart -or $result -eq [System.Windows.Forms.DialogResult]::OK)
}

function Get-MpCmdRun {
    $plat = Get-ChildItem "$env:ProgramData\Microsoft\Windows Defender\Platform" -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending | Select-Object -First 1
    if ($plat) {
        $p = Join-Path $plat.FullName "MpCmdRun.exe"
        if (Test-Path $p) { return $p }
    }
    $p = "$env:ProgramFiles\Windows Defender\MpCmdRun.exe"
    if (Test-Path $p) { return $p }
    return $null
}

function Test-RebootPending {
    foreach ($k in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired',
                     'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending')) {
        if (Test-Path $k) { return $true }
    }
    return $false
}

# ================= BAKIM ADIMLARI =================

# --- 1. Adım: Geçici Dosyalar (Temp) ---
function Step-Temp {
    $cfg   = $script:Cfg
    $limit = (Get-Date).AddDays(-[int]$cfg.TempEskiGun)
    $targets = @(
        @{ Label = 'Kullanıcı geçici dosyaları'; Path = $env:TEMP }
        @{ Label = 'Windows geçici dosyaları';   Path = "$env:WINDIR\Temp" }
        @{ Label = 'Çökme dökümleri (CrashDump)';Path = "$env:LOCALAPPDATA\CrashDumps" }
        @{ Label = 'Hata raporları (arşiv)';     Path = "$env:ProgramData\Microsoft\Windows\WER\ReportArchive" }
        @{ Label = 'Hata raporları (kuyruk)';    Path = "$env:ProgramData\Microsoft\Windows\WER\ReportQueue" }
    )
    $totalBytes = [double]0
    $totalFiles = 0
    Detail ("{0} günden eski geçici dosyalar temizleniyor" -f $cfg.TempEskiGun)
    foreach ($t in $targets) {
        $r = Remove-OldFiles $t.Path $limit
        $totalBytes += $r.Bytes
        $totalFiles += $r.Count
        Row $t.Label ("{0,10}  {1,6} dosya" -f (Format-Size $r.Bytes), $r.Count)
    }

    if ($cfg.KucukResimOnbellegiTemizle) {
        $r = Remove-FilesByName (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Explorer') @('thumbcache*.db', 'iconcache*.db') ([datetime]::MaxValue)
        $totalBytes += $r.Bytes; $totalFiles += $r.Count
        Row 'Küçük resim/simge önbelleği' ("{0,10}  {1,6} dosya" -f (Format-Size $r.Bytes), $r.Count)
    }
    if ($cfg.DirectXShaderOnbellegiTemizle) {
        $r = Remove-OldFiles (Join-Path $env:LOCALAPPDATA 'D3DSCache') ([datetime]::MaxValue)
        $totalBytes += $r.Bytes; $totalFiles += $r.Count
        Row 'DirectX shader önbelleği' ("{0,10}  {1,6} dosya" -f (Format-Size $r.Bytes), $r.Count)
    }
    if ($cfg.WindowsGunlukleriniTemizle) {
        $logBytes = [double]0; $logCount = 0
        foreach ($logPath in @((Join-Path $env:WINDIR 'Logs\CBS'), (Join-Path $env:WINDIR 'Logs\DISM'), (Join-Path $env:ProgramData 'Microsoft\Diagnosis\ETLLogs'))) {
            $r = Remove-OldFiles $logPath $limit
            $logBytes += $r.Bytes; $logCount += $r.Count
        }
        $totalBytes += $logBytes; $totalFiles += $logCount
        Row 'Eski Windows bakım günlükleri' ("{0,10}  {1,6} dosya" -f (Format-Size $logBytes), $logCount)
    }

    if ($cfg.TarayiciOnbellegiTemizle) {
        $browsers = @(
            @{ Proc = 'chrome'; Label = 'Chrome';     Dir = "$env:LOCALAPPDATA\Google\Chrome\User Data"; Mode = 'Chromium' },
            @{ Proc = 'msedge'; Label = 'Edge';       Dir = "$env:LOCALAPPDATA\Microsoft\Edge\User Data"; Mode = 'Chromium' },
            @{ Proc = 'brave';  Label = 'Brave';      Dir = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\User Data"; Mode = 'Chromium' },
            @{ Proc = 'opera';  Label = 'Opera';      Dir = "$env:APPDATA\Opera Software\Opera Stable"; Mode = 'Direct' },
            @{ Proc = 'opera';  Label = 'Opera GX';   Dir = "$env:APPDATA\Opera Software\Opera GX Stable"; Mode = 'Direct' },
            @{ Proc = 'firefox';Label = 'Firefox';    Dir = "$env:LOCALAPPDATA\Mozilla\Firefox\Profiles"; Mode = 'Firefox' }
        )
        foreach ($b in $browsers) {
            if (-not (Test-Path -LiteralPath $b.Dir)) { continue }
            if (Get-Process -Name $b.Proc -ErrorAction SilentlyContinue) {
                Row ($b.Label + ' önbelleği') 'tarayıcı açık, atlandı'
                continue
            }
            $bBytes = [double]0
            $bCount = 0
            if ($b.Mode -eq 'Direct') {
                $profiles = @(Get-Item -LiteralPath $b.Dir -ErrorAction SilentlyContinue)
            } else {
                $profiles = @(Get-ChildItem -LiteralPath $b.Dir -Directory -ErrorAction SilentlyContinue)
            }
            foreach ($pd in $profiles) {
                $cacheDirs = if ($b.Mode -eq 'Firefox') {
                    @('cache2', 'startupCache', 'thumbnails')
                } elseif ($b.Mode -eq 'Direct') {
                    @('Cache', 'Code Cache', 'GPUCache', 'Media Cache', 'ShaderCache', 'GrShaderCache', 'DawnCache')
                } else {
                    @('Cache\Cache_Data', 'Code Cache', 'GPUCache', 'Media Cache', 'ShaderCache', 'GrShaderCache', 'DawnCache')
                }
                foreach ($sub in $cacheDirs) {
                    $r = Remove-OldFiles (Join-Path $pd.FullName $sub) ([datetime]::MaxValue)
                    $bBytes += $r.Bytes
                    $bCount += $r.Count
                }
            }
            $totalBytes += $bBytes
            $totalFiles += $bCount
            Row ($b.Label + ' önbelleği') ("{0,10}  {1,6} dosya" -f (Format-Size $bBytes), $bCount)
        }
    }

    if ($cfg.EkUygulamaOnbellegiTemizle) {
        foreach ($target in @(Get-DiscoveredAppCacheTargets)) {
            if (Test-AppCacheInUse $target.AppPath) {
                Row $target.Label 'uygulama açık, atlandı'
                continue
            }
            $r = Remove-OldFiles $target.Path ([datetime]::MaxValue)
            $totalBytes += $r.Bytes; $totalFiles += $r.Count
            Row $target.Label ("{0,10}  {1,6} dosya" -f (Format-Size $r.Bytes), $r.Count)
        }
    }

    if ($cfg.SonKullanilanlariTemizle) {
        $r = Remove-OldFiles (Join-Path $env:APPDATA 'Microsoft\Windows\Recent') ([datetime]::MaxValue)
        $totalBytes += $r.Bytes; $totalFiles += $r.Count
        Row 'Windows Son Kullanılanlar' ("{0,10}  {1,6} öğe" -f (Format-Size $r.Bytes), $r.Count)
    }
    if ($cfg.TarayiciGecmisiniTemizle) {
        foreach ($browser in @(
            @{ Proc = 'chrome'; Label = 'Chrome geçmişi'; Dir = "$env:LOCALAPPDATA\Google\Chrome\User Data" },
            @{ Proc = 'msedge'; Label = 'Edge geçmişi'; Dir = "$env:LOCALAPPDATA\Microsoft\Edge\User Data" },
            @{ Proc = 'brave'; Label = 'Brave geçmişi'; Dir = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\User Data" }
        )) {
            if (Get-Process -Name $browser.Proc -ErrorAction SilentlyContinue) { Row $browser.Label 'tarayıcı açık, atlandı'; continue }
            $historyBytes = [double]0; $historyCount = 0
            foreach ($profile in @(Get-ChildItem -LiteralPath $browser.Dir -Directory -ErrorAction SilentlyContinue)) {
                $r = Remove-FilesByName $profile.FullName @('History', 'History-journal', 'Visited Links') ([datetime]::MaxValue)
                $historyBytes += $r.Bytes; $historyCount += $r.Count
            }
            $totalBytes += $historyBytes; $totalFiles += $historyCount
            Row $browser.Label ("{0,10}  {1,6} dosya" -f (Format-Size $historyBytes), $historyCount)
        }
    }
    if ($cfg.TarayiciOturumlariniTemizle) {
        foreach ($browser in @(
            @{ Proc = 'chrome'; Label = 'Chrome oturum ve sekmeleri'; Dir = "$env:LOCALAPPDATA\Google\Chrome\User Data" },
            @{ Proc = 'msedge'; Label = 'Edge oturum ve sekmeleri'; Dir = "$env:LOCALAPPDATA\Microsoft\Edge\User Data" },
            @{ Proc = 'brave'; Label = 'Brave oturum ve sekmeleri'; Dir = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\User Data" }
        )) {
            if (Get-Process -Name $browser.Proc -ErrorAction SilentlyContinue) { Row $browser.Label 'tarayıcı açık, atlandı'; continue }
            $sessionBytes = [double]0; $sessionCount = 0
            foreach ($profile in @(Get-ChildItem -LiteralPath $browser.Dir -Directory -ErrorAction SilentlyContinue)) {
                $targets = @((Join-Path $profile.FullName 'Sessions'))
                $r = Remove-OldFiles $targets[0] ([datetime]::MaxValue)
                $sessionBytes += $r.Bytes; $sessionCount += $r.Count
                $r = Remove-FilesByName $profile.FullName @('Current Session', 'Current Tabs', 'Last Session', 'Last Tabs') ([datetime]::MaxValue)
                $sessionBytes += $r.Bytes; $sessionCount += $r.Count
            }
            $totalBytes += $sessionBytes; $totalFiles += $sessionCount
            Row $browser.Label ("{0,10}  {1,6} dosya" -f (Format-Size $sessionBytes), $sessionCount)
        }
    }
    if ($cfg.PanoGecmisiniTemizle) {
        try { Set-Clipboard -Value '' -ErrorAction Stop; Row 'Windows pano geçmişi' 'temizlendi' } catch { Row 'Windows pano geçmişi' 'temizlenemedi' }
    }

    $days = [int]$cfg.GeriDonusumGun
    if ($days -gt 0) {
        $r = Clear-OldRecycleBin $days
        $totalBytes += $r.Bytes
        $totalFiles += $r.Count
        Row ("Geri dönüşüm ({0}+ gün)" -f $days) ("{0,10}  {1,6} öğe" -f (Format-Size $r.Bytes), $r.Count)
    }

    Row 'TOPLAM GEÇİCİ DOSYA' ("{0,10}  {1,6} dosya" -f (Format-Size $totalBytes), $totalFiles)
    SumLine 'Temp' ("Geçici dosyalar: {0} temizlendi" -f (Format-Size $totalBytes))
}

# --- 2. Adım: İndirilenler Klasörü Temizliği (40 günden eski dosyalar) ---
function Step-Indirilenler {
    $days = [int]$script:Cfg.IndirilenlerGun
    if ($days -le 0) {
        Row 'İndirilenler klasörü' 'ayarlardan kapalı'
        return
    }
    $dir = Join-Path $env:USERPROFILE 'Downloads'
    try {
        $p = (New-Object -ComObject Shell.Application).NameSpace('shell:Downloads').Self.Path
        if ($p) { $dir = $p }
    } catch {}
    if (-not (Test-Path -LiteralPath $dir)) {
        Row 'İndirilenler klasörü' 'bulunamadı'
        return
    }
    $limit     = (Get-Date).AddDays(-$days)
    $toRecycle = [bool]$script:Cfg.IndirilenlerGeriDonusumeGonder
    if ($toRecycle) { Add-Type -AssemblyName Microsoft.VisualBasic -ErrorAction SilentlyContinue }
    $bytes = [double]0
    $count = 0

    # Güvenlik: Sadece İndirilenler ana dizinindeki tekil dosyaları temizle; alt klasörlere (çıkarılmış oyun/program klasörleri) ASLA dokunma!
    foreach ($f in @(Get-ChildItem -LiteralPath $dir -File -Force -ErrorAction SilentlyContinue)) {
        if ($f.Name -eq 'desktop.ini') { continue }
        $newest = $f.LastWriteTime
        if ($f.CreationTime -gt $newest) { $newest = $f.CreationTime }
        if ($newest -ge $limit) { continue }
        try {
            if ($toRecycle) {
                [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($f.FullName, 'OnlyErrorDialogs', 'SendToRecycleBin')
            } else {
                Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
            }
            $bytes += $f.Length
            $count++
        } catch {}
    }
    $how = if ($toRecycle) { "Geri Dönüşüm Kutusu'na taşındı" } else { "kalıcı silindi" }
    Row 'İndirilenler' ("{0} günden eski: {1} dosya, {2} ({3})" -f $days, $count, (Format-Size $bytes), $how)
    if ($count -gt 0) {
        SumLine 'Indirilenler' ("İndirilenler: {0} eski dosya {1} ({2})" -f $count, $how, (Format-Size $bytes))
    } else {
        SumLine 'Indirilenler' ("İndirilenler: {0} günden eski dosya yok" -f $days)
    }
}

# --- 3. Adım: Önbellekler (DNS, WSReset Store Önbelleği, Teslim İyileştirme) ---
function Step-Onbellek {
    $cfg  = $script:Cfg
    $done = @()

    # 1. DNS Önbelleği Temizleme
    if ($cfg.DnsOnbellegiTemizle) {
        try {
            Clear-DnsClientCache -ErrorAction SilentlyContinue
            & ipconfig.exe /flushdns 2>&1 | Out-Null
            Row 'DNS önbelleği' 'başarıyla temizlendi'
            $done += 'DNS'
        } catch {
            Row 'DNS önbelleği' 'temizlenemedi'
        }
    }

    # 2. Microsoft Store Önbelleği (WSReset ve LocalCache)
    if ($cfg.StoreOnbellegiTemizle) {
        $storeCleared = $false
        # LocalCache klasörünü temizle
        $storeDir = Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsStore_8wekyb3d8bbwe\LocalCache'
        if (Test-Path -LiteralPath $storeDir) {
            $r = Remove-OldFiles $storeDir ([datetime]::MaxValue)
            if ($r.Count -gt 0) { Row 'Store LocalCache' ("{0} temizlendi ({1} dosya)" -f (Format-Size $r.Bytes), $r.Count) }
            $storeCleared = $true
        }
        # WSReset komutunu arka planda sessiz çalıştır
        try {
            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName        = 'wsreset.exe'
            $psi.Arguments       = '-i'
            $psi.WindowStyle     = [System.Diagnostics.ProcessWindowStyle]::Hidden
            $psi.CreateNoWindow  = $true
            $psi.UseShellExecute = $false
            $p = [System.Diagnostics.Process]::Start($psi)
            if ($p.WaitForExit(15000)) {
                Row 'Microsoft Store (WSReset)' 'önbellek sıfırlandı'
                $storeCleared = $true
            } else {
                try { & taskkill.exe /PID $p.Id /F /T | Out-Null } catch {}
                Row 'Microsoft Store (WSReset)' 'çalıştırıldı (arka planda tamamlanıyor)'
                $storeCleared = $true
            }
        } catch {
            Row 'Microsoft Store (WSReset)' 'çalıştırılamadı'
        }
        if ($storeCleared) { $done += 'Store (WSReset)' }
    }

    # 3. Teslim İyileştirme (Delivery Optimization) Önbelleği
    if ($cfg.TeslimOptimizasyonuTemizle) {
        try {
            Delete-DeliveryOptimizationCache -Force -ErrorAction SilentlyContinue
            $doCache = "C:\Windows\SoftwareDistribution\DeliveryOptimization\Cache"
            if (Test-Path $doCache) {
                Remove-Item -Path "$doCache\*" -Recurse -Force -ErrorAction SilentlyContinue
            }
            Row 'Teslim İyileştirme' 'önbellek temizlendi'
            $done += 'Teslim İyileştirme'
        } catch {
            Row 'Teslim İyileştirme' 'temizlenemedi/atlandı'
        }
    }

    if ($done.Count -gt 0) {
        SumLine 'Onbellek' ('Önbellek temizlendi: ' + ($done -join ' · '))
    } else {
        SumLine 'Onbellek' 'Önbellek temizliği kapalı'
    }
}

# --- 4. Adım: Disk ve Sistem Sağlığı ---
function Get-BatteryHealth {
    if ($script:BatteryHealthCachedAt -and ((Get-Date) - $script:BatteryHealthCachedAt).TotalSeconds -lt 60) {
        return $script:BatteryHealthCache
    }

    $result = $null
    if (Test-HasBattery) {
        try {
            $staticData = @(Get-CimInstance -Namespace 'root\wmi' -ClassName 'BatteryStaticData' -ErrorAction Stop | Where-Object { $_.DesignedCapacity -gt 0 })
            $fullData = @(Get-CimInstance -Namespace 'root\wmi' -ClassName 'BatteryFullChargedCapacity' -ErrorAction Stop | Where-Object { $_.FullChargedCapacity -gt 0 })
            $design = [double](($staticData | Measure-Object -Property DesignedCapacity -Sum).Sum)
            $full = [double](($fullData | Measure-Object -Property FullChargedCapacity -Sum).Sum)
            if ($design -gt 0 -and $full -gt 0) {
                $result = [pscustomobject]@{ Percent = [math]::Min(100, [math]::Round(100 * $full / $design)); DesignCapacity = $design; FullCapacity = $full }
            }
        } catch {}

        # Bazı Windows 10/11 sürücüleri root\wmi sınıflarını doldurmuyor; Win32_Battery kapasitesi yedek kaynaktır.
        if (-not $result) {
            try {
                $batteries = @(Get-CimInstance -ClassName Win32_Battery -ErrorAction Stop | Where-Object { $_.DesignCapacity -gt 0 -and $_.FullChargeCapacity -gt 0 })
                $design = [double](($batteries | Measure-Object -Property DesignCapacity -Sum).Sum)
                $full = [double](($batteries | Measure-Object -Property FullChargeCapacity -Sum).Sum)
                if ($design -gt 0 -and $full -gt 0) {
                    $result = [pscustomobject]@{ Percent = [math]::Min(100, [math]::Round(100 * $full / $design)); DesignCapacity = $design; FullCapacity = $full }
                }
            } catch {}
        }

        # Bazı OEM sürücüleri CIM kapasitesini boş bırakır; Windows'un pil raporu son yedek kaynaktır.
        if (-not $result) {
            $batteryReportPath = Join-Path $env:TEMP ("IdleCare-battery-{0}.xml" -f [guid]::NewGuid().ToString('N'))
            try {
                $powercfgPath = Join-Path $env:WINDIR 'System32\powercfg.exe'
                & $powercfgPath '/batteryreport' '/output' $batteryReportPath '/xml' 2>$null | Out-Null
                if ($LASTEXITCODE -eq 0 -and (Test-Path -LiteralPath $batteryReportPath)) {
                    [xml]$batteryReport = Get-Content -LiteralPath $batteryReportPath -Raw -ErrorAction Stop
                    $reportBatteries = @($batteryReport.BatteryReport.Batteries.Battery | Where-Object { [double]$_.DesignCapacity -gt 0 -and [double]$_.FullChargeCapacity -gt 0 })
                    $design = [double](($reportBatteries | Measure-Object -Property DesignCapacity -Sum).Sum)
                    $full = [double](($reportBatteries | Measure-Object -Property FullChargeCapacity -Sum).Sum)
                    if ($design -gt 0 -and $full -gt 0) {
                        $result = [pscustomobject]@{ Percent = [math]::Min(100, [math]::Round(100 * $full / $design)); DesignCapacity = $design; FullCapacity = $full }
                    }
                }
            } catch {} finally {
                Remove-Item -LiteralPath $batteryReportPath -Force -ErrorAction SilentlyContinue
            }
        }
    }

    $script:BatteryHealthCache = $result
    $script:BatteryHealthCachedAt = Get-Date
    return $result
}

function Test-HasBattery {
    if ($null -ne $script:HasBatteryCache) { return [bool]$script:HasBatteryCache }
    $found = $false
    try { $found = (@(Get-CimInstance -ClassName Win32_Battery -ErrorAction Stop).Count -gt 0) } catch {}
    if (-not $found) {
        try { $found = (@(Get-CimInstance -Namespace 'root\wmi' -ClassName 'BatteryStaticData' -ErrorAction Stop).Count -gt 0) } catch {}
    }
    if (-not $found) {
        try {
            if (Get-Command Get-PnpDevice -ErrorAction SilentlyContinue) {
                $found = (@(Get-PnpDevice -Class Battery -ErrorAction Stop).Count -gt 0)
            }
        } catch {}
    }
    $script:HasBatteryCache = [bool]$found
    return [bool]$script:HasBatteryCache
}

function Get-HealthHistory {
    try {
        if (-not (Test-Path -LiteralPath $HealthHistoryPath)) { return @() }
        $content = Get-Content -LiteralPath $HealthHistoryPath -Raw -Encoding UTF8 -ErrorAction Stop
        if (-not $content.Trim()) { return @() }
        return @($content | ConvertFrom-Json -ErrorAction Stop)
    } catch {
        Raw ("Sağlık geçmişi okunamadı: " + $_.Exception.Message)
        return @()
    }
}

function Save-HealthSnapshot {
    $cycleId = if ($script:State.CycleStart -and $script:State.CycleStart -ne [datetime]::MinValue) { $script:State.CycleStart.ToString('o') } else { (Get-Date).ToString('yyyy-MM-dd') }
    $history = @(Get-HealthHistory)
    if (@($history | Where-Object { $_.CycleId -eq $cycleId }).Count -gt 0) { return }

    $volumes = New-Object 'System.Collections.Generic.List[object]'
    try {
        foreach ($volume in @(Get-Volume -ErrorAction Stop | Where-Object { $_.DriveLetter -and $_.Size -gt 0 })) {
            $volumes.Add([pscustomobject]@{
                Drive = [string]$volume.DriveLetter
                FreeBytes = [long]$volume.SizeRemaining
                TotalBytes = [long]$volume.Size
                FreePercent = [math]::Round(100 * $volume.SizeRemaining / $volume.Size, 2)
            })
        }
    } catch { Raw ("Sağlık geçmişi: disk bilgisi okunamadı: " + $_.Exception.Message) }

    $battery = if (Test-HasBattery) { Get-BatteryHealth } else { $null }
    $uptimeDays = $null
    try {
        $boot = (Get-CimInstance Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime
        $uptimeDays = [math]::Round(((Get-Date) - $boot).TotalDays, 2)
    } catch {}

    $events = @()
    try { $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2; StartTime = (Get-Date).AddHours(-24) } -ErrorAction SilentlyContinue) } catch {}
    $serious = @($events | Where-Object {
        ($_.ProviderName -eq 'Microsoft-Windows-Kernel-Power' -and $_.Id -eq 41) -or
        ($_.ProviderName -eq 'Microsoft-Windows-WHEA-Logger') -or
        ($_.ProviderName -eq 'Microsoft-Windows-WER-SystemErrorReporting' -and $_.Id -eq 1001) -or
        (@('disk', 'Ntfs', 'volmgr', 'stornvme') -contains $_.ProviderName)
    })

    $snapshot = [pscustomobject]@{
        CycleId = $cycleId
        CapturedAt = (Get-Date).ToString('o')
        Volumes = @($volumes.ToArray())
        BatteryPercent = $(if ($battery) { [int]$battery.Percent } else { $null })
        BatteryFullCapacity = $(if ($battery) { [double]$battery.FullCapacity } else { $null })
        BatteryDesignCapacity = $(if ($battery) { [double]$battery.DesignCapacity } else { $null })
        RestartPending = [bool](Test-RebootPending)
        UptimeDays = $uptimeDays
        SystemErrors24h = @($events | Where-Object { $_.Level -eq 2 }).Count
        SystemCritical24h = @($events | Where-Object { $_.Level -eq 1 }).Count
        SeriousEvents24h = $serious.Count
    }

    $previous = $history | Sort-Object CapturedAt | Select-Object -Last 1
    $trendWarnings = @()
    if ($previous) {
        $prevC = @($previous.Volumes | Where-Object { $_.Drive -eq 'C' } | Select-Object -First 1)
        $curC = @($snapshot.Volumes | Where-Object { $_.Drive -eq 'C' } | Select-Object -First 1)
        if ($prevC.Count -gt 0 -and $curC.Count -gt 0) {
            $drop = [long]$prevC[0].FreeBytes - [long]$curC[0].FreeBytes
            $threshold = [long][math]::Max(5GB, [double]$prevC[0].TotalBytes * 0.05)
            if ($drop -ge $threshold) {
                $message = "C: boş alan son kayıttan beri {0} azaldı" -f (Format-Size $drop)
                Warn $message
                $trendWarnings += $message
            }
        }
        if ($null -ne $snapshot.BatteryPercent -and $null -ne $previous.BatteryPercent) {
            $batteryDrop = [int]$previous.BatteryPercent - [int]$snapshot.BatteryPercent
            if ($batteryDrop -ge 5) {
                $message = "Pil sağlığı son kayıttan beri %{0} puan düştü" -f $batteryDrop
                Warn $message
                $trendWarnings += $message
            }
        }
    }
    if ($trendWarnings.Count -gt 0) { SumLine 'SaglikEgilimi' ($trendWarnings -join ' · ') $true }

    $history += $snapshot
    if ($history.Count -gt 365) { $history = @($history | Sort-Object CapturedAt | Select-Object -Last 365) }
    try {
        $tmp = $HealthHistoryPath + '.tmp'
        ConvertTo-Json -InputObject @($history) -Depth 6 | Set-Content -LiteralPath $tmp -Encoding UTF8 -ErrorAction Stop
        Move-Item -LiteralPath $tmp -Destination $HealthHistoryPath -Force -ErrorAction Stop
    } catch {
        Remove-Item -LiteralPath ($HealthHistoryPath + '.tmp') -Force -ErrorAction SilentlyContinue
        $message = "Sağlık geçmişi kaydedilemedi: " + $_.Exception.Message
        Warn $message
        SumLine 'SaglikGecmisi' $message $true
    }
}

function Format-HealthSparkline([object[]]$Values) {
    $valid = @($Values | Where-Object { $null -ne $_ } | Select-Object -Last 30)
    if ($valid.Count -eq 0) { return 'henüz veri yok' }
    $glyphs = @('▁', '▂', '▃', '▄', '▅', '▆', '▇', '█')
    $nums = @($valid | ForEach-Object { [double]$_ })
    $min = ($nums | Measure-Object -Minimum).Minimum
    $max = ($nums | Measure-Object -Maximum).Maximum
    if ($max -le $min) { return ($glyphs[4] * $nums.Count) }
    $out = ''
    foreach ($value in $nums) {
        $idx = [int][math]::Round(7 * (($value - $min) / ($max - $min)))
        $out += $glyphs[[math]::Max(0, [math]::Min(7, $idx))]
    }
    return $out
}

function Step-Disk {
    $diskWarn = $false
    foreach ($d in @(Get-PhysicalDisk -ErrorAction SilentlyContinue)) {
        $health = "$($d.HealthStatus)"
        Row 'Disk' ("{0}  {1:N0} GB  {2}  {3}" -f $d.FriendlyName, ($d.Size / 1GB), $d.MediaType, $health)
        $rel = $null
        try { $rel = $d | Get-StorageReliabilityCounter -ErrorAction Stop } catch {}
        if ($rel) {
            $bits = @()
            if ($null -ne $rel.Temperature -and $rel.Temperature -gt 0) { $bits += ("{0} °C" -f $rel.Temperature) }
            if ($null -ne $rel.Wear)         { $bits += ("aşınma %{0}" -f $rel.Wear) }
            if ($null -ne $rel.PowerOnHours) { $bits += ("{0:N0} saat" -f $rel.PowerOnHours) }
            if ($bits.Count -gt 0) { Row '  sağlık ayrıntısı' ($bits -join '  ·  ') }
            if ($null -ne $rel.Temperature -and $rel.Temperature -gt 70) {
                Warn ("Disk sıcaklığı yüksek: {0} °C ({1})" -f $rel.Temperature, $d.FriendlyName)
                $diskWarn = $true
            }
            if ($null -ne $rel.Wear -and $rel.Wear -ge 80) {
                Warn ("Disk aşınması yüksek: %{0} ({1})" -f $rel.Wear, $d.FriendlyName)
                $diskWarn = $true
            }
        }
        if ($health -ne 'Healthy') {
            Warn ("Disk '{0}' sağlık durumu: {1}" -f $d.FriendlyName, $health)
            $diskWarn = $true
        }
    }

    $cText = ''
    foreach ($v in @(Get-Volume | Where-Object { $_.DriveLetter -and $_.Size -gt 0 })) {
        $pct = 100 * $v.SizeRemaining / $v.Size
        Row ("Sürücü {0}:" -f $v.DriveLetter) ("{0,8:N1} GB boş / {1:N0} GB   (%{2:N0})" -f ($v.SizeRemaining / 1GB), ($v.Size / 1GB), $pct)
        if ("$($v.DriveLetter)" -eq 'C') { $cText = ("C: {0:N0} GB boş" -f ($v.SizeRemaining / 1GB)) }
        if ($pct -lt 10) {
            Warn ("Sürücü {0}: boş alan %10'un altında" -f $v.DriveLetter)
            $diskWarn = $true
        }
    }

    $hasBattery = Test-HasBattery
    $batteryHealth = if ($hasBattery) { Get-BatteryHealth } else { $null }
    if ($batteryHealth) {
        Row 'Pil sağlığı' ("%{0}  (tam şarj {1:N0} / tasarım {2:N0} mWh)" -f $batteryHealth.Percent, $batteryHealth.FullCapacity, $batteryHealth.DesignCapacity)
        $batteryLow = ($batteryHealth.Percent -lt 60)
        if ($batteryLow) { Warn ("Pil tasarım kapasitesinin %{0} seviyesinde" -f $batteryHealth.Percent) }
        SumLine 'PilSagligi' ("Pil sağlığı: %{0}" -f $batteryHealth.Percent) $batteryLow
    } elseif ($hasBattery) {
        Row 'Pil sağlığı' 'pil bulundu; tasarım/tam şarj kapasitesi Windows tarafından bildirilmedi'
    }
    if ($diskWarn) {
        SumLine 'Disk' 'Disk sorunu tespit edildi (ayrıntı logda)' $true
    } else {
        $txt = 'Diskler sağlıklı'
        if ($cText) { $txt += ', ' + $cText }
        SumLine 'Disk' $txt
    }

    # Sistem: Çalışma süresi, yeniden başlatma, güvenlik duvarı
    $sysWarn = @()
    try {
        $boot = (Get-CimInstance Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime
        $up   = (Get-Date) - $boot
        Row 'Çalışma süresi' ("{0} gün {1} sa" -f $up.Days, $up.Hours)
        if ($up.TotalDays -ge 14) { $sysWarn += ("Sistem {0} gündür çalışıyor" -f $up.Days) }
    } catch {}
    if (Test-RebootPending) {
        Row 'Yeniden başlatma' 'bekleniyor'
        $sysWarn += 'Windows yeniden başlatma bekliyor'
    }
    try {
        $fw  = @(Get-NetFirewallProfile -ErrorAction Stop)
        $off = @($fw | Where-Object { -not $_.Enabled } | ForEach-Object { "$($_.Name)" })
        if ($off.Count -eq 0) {
            Row 'Güvenlik duvarı' 'tüm profillerde açık'
        } else {
            Row 'Güvenlik duvarı' ('kapalı: ' + ($off -join ', '))
            $sysWarn += ('Güvenlik duvarı kapalı: ' + ($off -join ', '))
        }
    } catch {}
    foreach ($w in $sysWarn) { Warn $w }
    if ($sysWarn.Count -gt 0) { SumLine 'Sistem' ($sysWarn -join ' · ') $true }
}

# --- 5. Adım: Sistem Olay Günlüğü Taraması ---
function Step-Events {
    if (-not $script:Cfg.OlayTaramasi) {
        Row 'Olay günlüğü' 'ayarlardan kapalı'
        return
    }
    $since = (Get-Date).AddHours(-24)
    $ev   = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1, 2; StartTime = $since } -ErrorAction SilentlyContinue)
    $crit = @($ev | Where-Object { $_.Level -eq 1 }).Count
    $err  = @($ev | Where-Object { $_.Level -eq 2 }).Count
    Row 'Son 24 saat' ("{0} kritik, {1} hata" -f $crit, $err)
    foreach ($g in @($ev | Group-Object ProviderName | Sort-Object Count -Descending | Select-Object -First 4)) {
        Row ('  ' + $g.Name) ("{0} kez" -f $g.Count)
    }
    $serious = @($ev | Where-Object {
        ($_.ProviderName -eq 'Microsoft-Windows-Kernel-Power' -and $_.Id -eq 41) -or
        ($_.ProviderName -eq 'Microsoft-Windows-WHEA-Logger') -or
        ($_.ProviderName -eq 'Microsoft-Windows-WER-SystemErrorReporting' -and $_.Id -eq 1001) -or
        (@('disk', 'Ntfs', 'volmgr', 'stornvme') -contains $_.ProviderName)
    })
    if ($serious.Count -gt 0) {
        $kinds = @()
        foreach ($e in $serious) {
            if ($e.ProviderName -like '*Kernel-Power')               { $kinds += 'beklenmedik kapanma' }
            elseif ($e.ProviderName -like '*WHEA*')                  { $kinds += 'donanım hatası' }
            elseif ($e.ProviderName -like '*WER-SystemErrorReporting') { $kinds += 'mavi ekran' }
            else                                                     { $kinds += 'disk hatası' }
        }
        $kinds = @($kinds | Select-Object -Unique)
        Warn ("Son 24 saatte ciddi olay: {0} ({1})" -f $serious.Count, ($kinds -join ', '))
        SumLine 'Olaylar' ("Olay günlüğü: {0} ({1} olay)" -f ($kinds -join ', '), $serious.Count) $true
    } else {
        SumLine 'Olaylar' ("Olay günlüğü: ciddi olay yok ({0} kritik, {1} hata)" -f $crit, $err)
    }
}

# --- Bakımın ilk adımı: Her çalıştırmada yeni Sistem Geri Yükleme Noktası ---
function ConvertFrom-RestoreDate([string]$s) {
    return [datetime]::ParseExact($s.Substring(0, 14), 'yyyyMMddHHmmss', [System.Globalization.CultureInfo]::InvariantCulture)
}

function Get-IdleCareRestorePoints {
    try {
        return @(Get-ComputerRestorePoint -ErrorAction Stop | Where-Object { $_.Description -like 'IdleCare*' } | Sort-Object SequenceNumber)
    } catch { return @() }
}

function Get-SystemRestorePoints {
    try { return @(Get-ComputerRestorePoint -ErrorAction Stop | Sort-Object SequenceNumber) } catch { return @() }
}

function Remove-SystemRestorePoint([int]$SequenceNumber) {
    if (-not ('IdleCareRestorePointApi' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
public static class IdleCareRestorePointApi {
    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string fileName);
    [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll", EntryPoint = "FreeLibrary", ExactSpelling = true, SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr module);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate UInt32 RemoveRestorePointDelegate(UInt32 sequenceNumber);

    public static UInt32 Remove(UInt32 sequenceNumber) {
        string dllPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "SrClient.dll");
        IntPtr module = LoadLibrary(dllPath);
        if (module == IntPtr.Zero) return (UInt32)Marshal.GetLastWin32Error();
        try {
            IntPtr proc = GetProcAddress(module, "SRRemoveRestorePoint");
            if (proc == IntPtr.Zero) return (UInt32)Marshal.GetLastWin32Error();
            RemoveRestorePointDelegate remove = (RemoveRestorePointDelegate)Marshal.GetDelegateForFunctionPointer(proc, typeof(RemoveRestorePointDelegate));
            return remove(sequenceNumber);
        } finally { FreeLibrary(module); }
    }
}
'@ -ErrorAction Stop
    }
    $result = [IdleCareRestorePointApi]::Remove([uint32]$SequenceNumber)
    if ($result -ne 0) { throw "Windows geri yükleme noktası silinemedi (Win32 kodu: $result)." }
    return $true
}

function Invoke-RestorePointRetention {
    $points = @(Get-SystemRestorePoints)
    $removed = New-Object 'System.Collections.Generic.List[int]'
    if ($points.Count -ge 10) {
        foreach ($index in @(5, 6, 7)) {
            if ($index -ge $points.Count) { continue }
            $point = $points[$index]
            try {
                if (Remove-SystemRestorePoint ([int]$point.SequenceNumber)) {
                    $removed.Add([int]$point.SequenceNumber)
                    Row 'Geri yükleme saklama' ("{0}. sıra silindi (SequenceNumber {1}, {2})" -f ($index + 1), $point.SequenceNumber, $point.Description)
                }
            } catch {
                Warn ("Geri yükleme noktasının {0}. sırası silinemedi: {1}" -f ($index + 1), $_.Exception.Message)
            }
        }
        $points = @(Get-SystemRestorePoints)
        if ($removed.Count -gt 0) {
            Row 'Geri yükleme saklama' '10 veya daha fazla noktada 6., 7. ve 8. sıra (eski tarihten yeniye) temizlendi'
        }
    } else {
        Row 'Geri yükleme saklama' '10 noktaya ulaşınca 6., 7. ve 8. sıra (eski tarihten yeniye) temizlenir'
    }
    return [pscustomobject]@{ Points = @($points); Removed = @($removed.ToArray()) }
}

function Test-RecentRestorePoint([int]$Days = 8) {
    $pts = @(Get-IdleCareRestorePoints)
    if ($pts.Count -eq 0) { return $false }
    try { return (((Get-Date) - (ConvertFrom-RestoreDate $pts[-1].CreationTime)).TotalDays -le $Days) } catch { return $false }
}

function Step-GeriYukleme {
    $cfg = $script:Cfg

    # Sistem Korumasının C: sürücüsünde açık olduğundan emin ol
    try { Enable-ComputerRestore -Drive "C:\" -ErrorAction SilentlyContinue } catch {}

    # Windows'un 24 saatlik sıklık kısıtlamasını kaldır
    try {
        $srKey = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
        if (Test-Path $srKey) {
            New-ItemProperty -Path $srKey -Name 'SystemRestorePointCreationFrequency' -Value 0 -PropertyType DWord -Force -ErrorAction SilentlyContinue | Out-Null
        }
    } catch {}

    $created = $false
    try {
        Checkpoint-Computer -Description ("IdleCare Bakım " + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
        $created = $true
        Row 'Geri yükleme noktası' 'bu bakım için oluşturuldu'
    } catch {
        $msg = $_.Exception.Message
        Row 'Geri yükleme noktası' ("oluşturulamadı: " + $msg)
        Warn 'Geri yükleme noktası oluşturulamadı; veri güvenliği için bakımın diğer adımları durduruldu'
        SumLine 'GeriYukleme' 'Geri yükleme noktası oluşturulamadı; bakım güvenlik için durduruldu' $true
        $script:SafetyStop = $true
        return
    }

    $retention = Invoke-RestorePointRetention
    $points = @($retention.Points)
    $removedPoints = @($retention.Removed)
    $txt = "Sistemde {0} geri yükleme noktası mevcut" -f $points.Count
    if ($created) { $txt += ', yenisi oluşturuldu' }
    if ($removedPoints.Count -gt 0) { $txt += ('; silinen sıra numaraları: ' + ($removedPoints -join ', ')) }
    SumLine 'GeriYukleme' $txt
}

# --- 7. Adım: Windows Update (Arama + Otomatik İndirme & Kurma) ---
function Step-WinUpdate {
    $cfg = $script:Cfg
    $mode = "$($cfg.WindowsGuncelle)".ToLower()
    if ($mode -eq 'kapali') {
        Row 'Windows Update' 'ayarlardan kapalı'
        SumLine 'WinUpdate' 'Windows güncellemeleri kapalı'
        return
    }
    if (-not (Test-DownloadsAllowed 'Windows güncellemesi')) { return }

    try {
        $session  = New-Object -ComObject Microsoft.Update.Session
        $searcher = $session.CreateUpdateSearcher()
        $result   = $searcher.Search("IsInstalled=0 and IsHidden=0 and Type='Software'")
        $n        = $result.Updates.Count

        if ($n -eq 0) {
            Row 'Windows Update' 'Windows güncel'
            SumLine 'WinUpdate' 'Windows güncel'
            return
        }

        # Defender tanımları Step-DefenderUpdate adımında güncellendiği için burada diğer güncellemeleri ayıkla
        $coll = New-Object -ComObject Microsoft.Update.UpdateColl
        $realCount = 0
        foreach ($u in $result.Updates) {
            $isDef = ($u.Title -match 'Security Intelligence|Güvenlik Zekası|Antivirus|Defender')
            if (-not $isDef) {
                $realCount++
                if (-not $u.EulaAccepted) { try { $u.AcceptEula() } catch {} }
                [void]$coll.Add($u)
                Row 'Bekleyen' ("{0}  ({1:N0} MB)" -f $u.Title, ($u.MaxDownloadSize / 1MB))
            } else {
                Row 'Defender tanımı' ("{0}  (ayrı Defender adımında güncelleniyor)" -f $u.Title)
            }
        }

        if ($realCount -eq 0) {
            SumLine 'WinUpdate' 'Windows güncel (yalnızca Defender tanımları bekliyor)'
            return
        }

        if ($mode -eq 'listele') {
            SumLine 'WinUpdate' ("{0} Windows güncellemesi bekliyor (otomatik kurulum kapalı)" -f $realCount) $true
            return
        }

        # mode is 'kur' -> İndir ve Kur
        if (-not (Test-DownloadsAllowed 'Windows güncellemesi')) { return }
        Detail ("{0} Windows güncellemesi indiriliyor ve kuruluyor..." -f $coll.Count)
        Set-Status 'Bakim' ("Windows güncellemeleri indiriliyor ({0} adet)..." -f $coll.Count) $script:StepInfo 'WinUpdate'

        $downloader = $session.CreateUpdateDownloader()
        $downloader.Updates = $coll
        $downloader.Priority = 3
        $downloadResult = $downloader.Download()
        Raw ("Windows Update indirme sonucu: ResultCode={0}, HResult=0x{1:X8}" -f $downloadResult.ResultCode, $downloadResult.HResult)
        $downloadFailures = @()
        for ($i = 0; $i -lt $coll.Count; $i++) {
            $dr = $downloadResult.GetUpdateResult($i)
            if ($dr.ResultCode -notin 2, 3) {
                $downloadFailures += ("{0} (ResultCode={1}, HResult=0x{2:X8})" -f $coll.Item($i).Title, $dr.ResultCode, $dr.HResult)
            }
        }
        if ($downloadFailures.Count -gt 0) {
            foreach ($failure in $downloadFailures) { Warn ("Windows güncellemesi indirilemedi: {0}" -f $failure) }
            SumLine 'WinUpdate' ("İndirme başarısız: " + ($downloadFailures -join '; ')) $true
            return
        }

        Set-Status 'Bakim' ("Windows güncellemeleri kuruluyor ({0} adet)..." -f $coll.Count) $script:StepInfo 'WinUpdate'

        $installer = $session.CreateUpdateInstaller()
        $installer.Updates = $coll
        $installer.ForceQuiet = $true
        $instRes = $installer.Install()
        Raw ("Windows Update kurulum sonucu: ResultCode={0}, HResult=0x{1:X8}, RebootRequired={2}" -f $instRes.ResultCode, $instRes.HResult, $instRes.RebootRequired)

        $okCount = 0
        $failCount = 0
        for ($i = 0; $i -lt $coll.Count; $i++) {
            $u = $coll.Item($i)
            $res = $instRes.GetUpdateResult($i)
            # ResultCode: 2 = Başarılı, 3 = Kısmen başarılı
            if ($res.ResultCode -in 2, 3) {
                $okCount++
                Row 'kuruldu' $u.Title
                Add-UpdateHistory 'Windows Update' $u.Title 'Kuruldu' ("Sonuç kodu: {0}" -f $res.ResultCode)
            } else {
                $failCount++
                Row 'başarısız' ("{0} (ResultCode={1}, Hata: 0x{2:X8})" -f $u.Title, $res.ResultCode, $res.HResult)
                Add-UpdateHistory 'Windows Update' $u.Title 'Başarısız' ("Sonuç kodu: {0}; Hata: 0x{1:X8}" -f $res.ResultCode, $res.HResult)
                Warn ("Windows güncellemesi kurulamadı: {0} (ResultCode={1}, HResult=0x{2:X8})" -f $u.Title, $res.ResultCode, $res.HResult)
            }
        }

        $reboot = [bool]$instRes.RebootRequired
        if ($reboot) { $script:NeedRestart = $true; Warn 'Windows güncellemeleri için yeniden başlatma gerekiyor' }

        $txt = "Windows Update: {0} kuruldu" -f $okCount
        if ($failCount -gt 0) { $txt += (", {0} başarısız" -f $failCount) }
        if ($reboot) { $txt += ', yeniden başlatma gerekiyor' }
        SumLine 'WinUpdate' $txt ($failCount -gt 0 -or $reboot)
    } catch {
        Warn ("Windows Update sırasında hata: " + $_.Exception.Message)
        SumLine 'WinUpdate' ("Windows Update kontrol edilemedi: " + $_.Exception.Message) $true
    }
}

# --- 8. Adım: Sürücü Güncellemeleri ---
function Step-Suruculer {
    $mode = "$($script:Cfg.SurucuGuncelle)".ToLower()
    if ($mode -eq 'kapali') {
        Row 'Sürücü güncellemeleri' 'ayarlardan kapalı'
        SumLine 'Suruculer' 'Sürücü güncellemeleri ayarlardan kapalı'
        return
    }
    if (-not (Test-DownloadsAllowed 'Sürücü güncellemesi')) { return }
    try {
        $session = New-Object -ComObject Microsoft.Update.Session
        $session.ClientApplicationID = 'IdleCare Driver Updates'
        $searcher = $session.CreateUpdateSearcher()
        $searcher.Online = $true
        # Keep the Windows Update Agent's configured source; do not silently bypass device policy.
        $criteria = "IsInstalled=0 and Type='Driver' and IsHidden=0"
        Detail 'Windows Update sürücü kataloğu çevrimiçi taranıyor...'
        $res = $searcher.Search($criteria)
        Raw ("Sürücü taraması: Source={0}, ResultCode={1}, HResult=0x{2:X8}, Updates={3}" -f $searcher.ServerSelection, $res.ResultCode, $res.HResult, $res.Updates.Count)
        if ($res.ResultCode -notin 2, 3) {
            $msg = ("Windows Update sürücü araması başarısız (ResultCode={0}, HResult=0x{1:X8})" -f $res.ResultCode, $res.HResult)
            Row 'Sürücü taraması' $msg
            Warn $msg
            SumLine 'Suruculer' $msg $true
            return
        }
        $n = $res.Updates.Count
        if ($n -eq 0) {
            Row 'Sürücü güncellemesi' 'Windows Update bekleyen sürücü sunmadı'
            try {
                $computerVendor = [string](Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).Manufacturer
                if ($computerVendor -match 'HP') {
                    Row 'Üretici sürücü kaynağı' 'HP Support Assistant, Windows Update kataloğundan ayrı sürücüler sunabilir'
                }
            } catch {}
            SumLine 'Suruculer' 'Windows Update sürücü güncellemesi sunmadı (bu, üretici kataloğundaki tüm sürücülerin güncel olduğunu doğrulamaz)'
            return
        }

        $eligible = New-Object System.Collections.ArrayList
        $allColl = New-Object -ComObject Microsoft.Update.UpdateColl
        for ($i = 0; $i -lt $n; $i++) {
            $u = $res.Updates.Item($i)
            $provider = ''; $model = ''; $driverDate = ''; $driverClass = ''
            try { $provider = [string]$u.DriverManufacturer } catch {}
            try { $model = [string]$u.DriverModel } catch {}
            try { if ($u.DriverVerDate) { $driverDate = ([datetime]$u.DriverVerDate).ToString('yyyy-MM-dd') } } catch {}
            try { $driverClass = [string]$u.DriverClass } catch {}
            $meta = @("sağlayıcı: $provider", "model: $model", "sınıf: $driverClass", "sürücü tarihi: $driverDate") -join '; '
            Row 'Bulunan sürücü' ("{0} ({1})" -f $u.Title, $meta)
            if ($u.InstallationBehavior.CanRequestUserInput) {
                Row 'Sürücü atlandı' ("{0} (kurulum kullanıcı etkileşimi istiyor)" -f $u.Title)
                continue
            }
            if (-not $u.EulaAccepted) { try { $u.AcceptEula() } catch {} }
            [void]$eligible.Add([pscustomobject]@{ Update = $u; Meta = $meta })
            [void]$allColl.Add($u)
        }
        if ($mode -eq 'listele') {
            SumLine 'Suruculer' ("{0} sürücü güncellemesi bulundu (otomatik kurulum kapalı)" -f $eligible.Count) $true
            return
        }
        if ($eligible.Count -eq 0) {
            SumLine 'Suruculer' ("{0} sürücü bulundu; hepsi etkileşimli kurulum istediği için atlandı" -f $n) $true
            return
        }

        # Require a recent restore point before applying any driver package.
        if (-not ($script:Cfg.GeriYuklemeNoktasi -and (Test-RecentRestorePoint 8))) {
            Row 'Sürücü kurulumu' 'yakın tarihli geri yükleme noktası yok; kurulum yapılmadı'
            SumLine 'Suruculer' ("{0} sürücü bulundu, geri yükleme noktası olmadığı için kurulmadı" -f $eligible.Count) $true
            return
        }
        if (-not (Test-DownloadsAllowed 'Sürücü güncellemesi')) { return }
        $downloader = $session.CreateUpdateDownloader()
        $downloader.Updates = $allColl
        $downloadResult = $downloader.Download()
        Raw ("Sürücü indirme sonucu: ResultCode={0}, HResult=0x{1:X8}" -f $downloadResult.ResultCode, $downloadResult.HResult)

        $installEntries = @()
        $installColl = New-Object -ComObject Microsoft.Update.UpdateColl
        for ($i = 0; $i -lt $allColl.Count; $i++) {
            $entry = $eligible[$i]
            $dr = $downloadResult.GetUpdateResult($i)
            Raw ("Sürücü indirme: {0}; ResultCode={1}; HResult=0x{2:X8}" -f $entry.Update.Title, $dr.ResultCode, $dr.HResult)
            if ($dr.ResultCode -in 2, 3) {
                [void]$installColl.Add($entry.Update)
                $installEntries += $entry
            } else {
                Row 'Sürücü indirilemedi' ("{0} (ResultCode={1}, HResult=0x{2:X8})" -f $entry.Update.Title, $dr.ResultCode, $dr.HResult)
                Warn ("Sürücü indirilemedi: {0} (ResultCode={1}, HResult=0x{2:X8})" -f $entry.Update.Title, $dr.ResultCode, $dr.HResult)
            }
        }
        if ($installColl.Count -eq 0) {
            SumLine 'Suruculer' ("Sürücü indirme başarısız; kurulum yapılmadı (ResultCode={0}, HResult=0x{1:X8})" -f $downloadResult.ResultCode, $downloadResult.HResult) $true
            return
        }

        $installer = $session.CreateUpdateInstaller()
        $installer.Updates = $installColl
        $installer.ForceQuiet = $true
        $installResult = $installer.Install()
        Raw ("Sürücü kurulum sonucu: ResultCode={0}, HResult=0x{1:X8}, RebootRequired={2}" -f $installResult.ResultCode, $installResult.HResult, $installResult.RebootRequired)
        $okN = 0; $failedN = 0
        for ($i = 0; $i -lt $installColl.Count; $i++) {
            $entry = $installEntries[$i]
            $ir = $installResult.GetUpdateResult($i)
            if ($ir.ResultCode -in 2, 3) {
                $okN++
                Row 'Sürücü kuruldu' ("{0} (ResultCode={1})" -f $entry.Update.Title, $ir.ResultCode)
                Add-UpdateHistory 'Sürücü' $entry.Update.Title 'Kuruldu' ("Sonuç kodu: {0}" -f $ir.ResultCode)
            } else {
                $failedN++
                $msg = ("{0} (ResultCode={1}, HResult=0x{2:X8})" -f $entry.Update.Title, $ir.ResultCode, $ir.HResult)
                Add-UpdateHistory 'Sürücü' $entry.Update.Title 'Başarısız' ("Sonuç kodu: {0}; Hata: 0x{1:X8}" -f $ir.ResultCode, $ir.HResult)
                Row 'Sürücü kurulamadı' $msg
                Warn ("Sürücü kurulamadı: " + $msg)
            }
        }
        if ($installResult.RebootRequired) { $script:NeedRestart = $true; Warn 'Sürücü güncellemesi için yeniden başlatma gerekiyor' }
        $txt = "Sürücüler: {0} kuruldu" -f $okN
        if ($failedN -gt 0) { $txt += (", {0} başarısız" -f $failedN) }
        if (($n - $eligible.Count) -gt 0) { $txt += (", {0} etkileşimli kurulum nedeniyle atlandı" -f ($n - $eligible.Count)) }
        if ($installResult.RebootRequired) { $txt += ', yeniden başlatma gerekiyor' }
        SumLine 'Suruculer' $txt (($failedN -gt 0) -or [bool]$installResult.RebootRequired)
    } catch {
        $hr = ''
        try { $hr = (' (HResult=0x{0:X8})' -f $_.Exception.HResult) } catch {}
        $msg = ("Windows Update sürücü adımı hata verdi: {0}{1}" -f $_.Exception.Message, $hr)
        Row 'Sürücü hatası' $msg
        Warn $msg
        SumLine 'Suruculer' $msg $true
    }
}

# --- 9. Adım: Uygulamalar (Winget & Microsoft Store) ---
function Invoke-Winget([string[]]$ArgList, [int]$TimeoutMin = 20) {
    $winget = Get-WingetAvailability
    if (-not $winget.Available) { throw $winget.Reason }
    $exe = $winget.Path
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName  = $exe
    $psi.Arguments = (@($ArgList | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })) -join ' '
    $psi.UseShellExecute        = $false
    $psi.CreateNoWindow         = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError  = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding  = [System.Text.Encoding]::UTF8
    $proc    = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $timedOut = $false
    $cancelled = $false
    $deadline = (Get-Date).AddMinutes($TimeoutMin)
    while (-not $proc.WaitForExit(500)) {
        if (Test-CancelRequested) { $cancelled = $true; break }
        if ((Get-Date) -ge $deadline) { $timedOut = $true; break }
    }
    if ($timedOut -or $cancelled) { try { & taskkill.exe /PID $proc.Id /T /F | Out-Null } catch {} }
    $proc.WaitForExit()
    $code = if ($timedOut -or $cancelled) { -1 } else { $proc.ExitCode }
    return [pscustomobject]@{ ExitCode = $code; TimedOut = $timedOut; Cancelled = $cancelled; Output = ($outTask.Result + "`n" + $errTask.Result) }
}

function ConvertFrom-WingetTables([string]$Text) {
    $result = @{ Upgrade = @(); Explicit = @() }
    if (-not $Text) { return $result }
    $lines = ($Text -replace "`r(?!`n)", "`n") -split "`r?`n"
    for ($i = 1; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -notmatch '^-{10,}\s*$') { continue }
        # Use known header names as anchors. Winget sometimes separates adjacent
        # headers such as "Version Available" by only one space.
        $cols = @([regex]::Matches($lines[$i - 1], '(?<!\S)(Name|Id|Version|Available|Source)(?=\s|$)') | ForEach-Object { $_.Index })
        if ($cols.Count -lt 4) { continue }
        $explicit = ($i -ge 2) -and $lines[$i - 2].Trim().EndsWith(':')
        $pkgs = @()
        for ($j = $i + 1; $j -lt $lines.Count; $j++) {
            $l = $lines[$j]
            if ($l.Trim().Length -eq 0) { break }
            if ($l.Length -le $cols[3]) { break }
            $name = $l.Substring(0, $cols[1]).Trim()
            $id   = $l.Substring($cols[1], $cols[2] - $cols[1]).Trim()
            $ver  = $l.Substring($cols[2], $cols[3] - $cols[2]).Trim()
            if ($cols.Count -ge 5) { $end = [math]::Min($cols[4], $l.Length) } else { $end = $l.Length }
            $av   = $l.Substring($cols[3], $end - $cols[3]).Trim()
            $src  = ''
            if ($cols.Count -ge 5) {
                if ($l.Length -gt $cols[4]) { $src = $l.Substring($cols[4]).Trim() }
            } else {
                $tail = @($av -split '\s+')
                $av   = $tail[0]
                if ($tail.Count -gt 1) { $src = $tail[-1] }
            }
            if ($id -and ($id -notmatch '\s')) {
                $pkgs += [pscustomobject]@{ Name = $name; Id = $id; Version = $ver; Available = $av; Source = $src }
            }
        }
        if ($explicit) { $result.Explicit = $pkgs } else { $result.Upgrade = $pkgs }
    }
    return $result
}

$script:PerUserIds = @('Spotify.Spotify', 'Discord.Discord')

function Invoke-WingetAsUser([string[]]$ArgList, [int]$TimeoutMin = 20) {
    $winget = Get-WingetAvailability
    if (-not $winget.Available) { throw $winget.Reason }
    $guid  = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $dir   = Join-Path $StateDir "user-$guid"
    $tn    = "IdleCare-User-$guid"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $outF  = Join-Path $dir 'out.txt'
    $codeF = Join-Path $dir 'code.txt'
    $ps1   = Join-Path $dir 'run.ps1'
    $argLit = (@($ArgList | ForEach-Object { "'" + ($_ -replace "'", "''") + "'" })) -join ','
    $exeLit = "'" + ($winget.Path -replace "'", "''") + "'"
    $body = @(
        'try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch {}',
        ('$a = @({0})' -f $argLit),
        ('$exe = {0}' -f $exeLit),
        '$o = & $exe @a 2>&1 | Out-String',
        ('$o | Set-Content -Path ''{0}'' -Encoding UTF8' -f $outF),
        ('$LASTEXITCODE | Set-Content -Path ''{0}''' -f $codeF)
    )
    $body | Set-Content -Path $ps1 -Encoding UTF8
    try {
        $action    = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ('-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}"' -f $ps1)
        $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
        $settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
        Register-ScheduledTask -TaskName $tn -Action $action -Principal $principal -Settings $settings -Force | Out-Null
        Start-ScheduledTask -TaskName $tn
        $started  = Get-Date
        $deadline = $started.AddMinutes($TimeoutMin)
        $timedOut = $false
        $cancelled = $false
        $noStart  = $false
        while (-not (Test-Path $codeF)) {
            if (Test-CancelRequested) { $cancelled = $true; Stop-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue; break }
            if ((Get-Date) -gt $deadline) { $timedOut = $true; break }
            $taskState = (Get-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue).State
            if ((((Get-Date) - $started).TotalSeconds -gt 20) -and ("$taskState" -eq 'Ready')) { $noStart = $true; break }
            Start-Sleep -Seconds 3
        }
        if ($timedOut) { Stop-ScheduledTask -TaskName $tn -ErrorAction SilentlyContinue }
        $out  = ''
        $code = -1
        if (Test-Path $outF)  { $out  = "$(Get-Content -Path $outF -Raw -Encoding UTF8)" }
        if (Test-Path $codeF) { try { $code = [int]("$(Get-Content -Path $codeF -Raw)".Trim()) } catch {} }
        if ($noStart) { $out += "`nwinget kullanıcı hesabıyla çalıştırılamadı" }
        return [pscustomobject]@{ ExitCode = $code; TimedOut = $timedOut; Cancelled = $cancelled; Output = $out }
    } finally {
        Unregister-ScheduledTask -TaskName $tn -Confirm:$false -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Get-RobloxPerUserInstall {
    $location = ''
    try { $location = [string](Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\roblox-player' -ErrorAction Stop).InstallLocation } catch {}
    if (-not $location -or -not (Test-Path -LiteralPath (Join-Path $location 'RobloxPlayerBeta.exe'))) {
        $versions = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'Roblox\Versions') -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
        $candidate = $versions | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'RobloxPlayerBeta.exe') } | Select-Object -First 1
        if ($candidate) { $location = $candidate.FullName }
    }
    if (-not $location) { return $null }
    $player = Join-Path $location 'RobloxPlayerBeta.exe'
    $installer = Join-Path $location 'RobloxPlayerInstaller.exe'
    if (-not (Test-Path -LiteralPath $player) -or -not (Test-Path -LiteralPath $installer)) { return $null }
    $versionText = ''
    $fileVersion = $null
    try {
        $versionText = (Get-Item -LiteralPath $player -ErrorAction Stop).VersionInfo.FileVersion
        $versionParts = "$versionText" -replace ',', '.' -replace '\s', ''
        $fileVersion = [version]$versionParts
    } catch {}
    return [pscustomobject]@{ Location = $location; Installer = $installer; VersionText = $versionText; Version = $fileVersion }
}

function ConvertTo-RobloxVersion([string]$Value) {
    try {
        if ($Value -match '^\s*(\d+(?:\.\d+){1,3})') { return [version]$Matches[1] }
    } catch {}
    return $null
}

function Get-LatestRobloxVersion {
    if ($script:RobloxLatestCache -and $script:RobloxLatestCacheAt -and ((Get-Date) - $script:RobloxLatestCacheAt).TotalMinutes -lt 30) {
        return $script:RobloxLatestCache
    }
    try {
        $info = Invoke-RestMethod -Uri 'https://clientsettings.roblox.com/v2/client-version/WindowsPlayer' -TimeoutSec 8 -UseBasicParsing -ErrorAction Stop
        $version = ConvertTo-RobloxVersion ([string]$info.version)
        if ($version) {
            $script:RobloxLatestCache = $version
            $script:RobloxLatestCacheAt = Get-Date
            return $version
        }
    } catch {}
    return $null
}

function Invoke-ProcessAsUser([string]$FilePath, [string[]]$Arguments, [int]$TimeoutMin = 20) {
    $guid = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $dir = Join-Path $StateDir "user-proc-$guid"
    $taskName = "IdleCare-UserProc-$guid"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $resultFile = Join-Path $dir 'result.json'
    $scriptFile = Join-Path $dir 'run.ps1'
    $argLiteral = (@($Arguments | ForEach-Object { "'" + ($_ -replace "'", "''") + "'" })) -join ','
    $exeLiteral = "'" + ($FilePath -replace "'", "''") + "'"
    $body = @(
        'try {',
        ('  $p = Start-Process -FilePath {0} -ArgumentList @({1}) -Wait -PassThru -WindowStyle Hidden' -f $exeLiteral, $argLiteral),
        ('  $v = [pscustomobject]@{{ ExitCode = $p.ExitCode; Error = ''''; Finished = (Get-Date).ToString(''o'') }}; $v | ConvertTo-Json | Set-Content -LiteralPath ''{0}'' -Encoding UTF8' -f $resultFile),
        '} catch {',
        ('  $v = [pscustomobject]@{{ ExitCode = -1; Error = $_.Exception.Message; Finished = (Get-Date).ToString(''o'') }}; $v | ConvertTo-Json | Set-Content -LiteralPath ''{0}'' -Encoding UTF8' -f $resultFile),
        '}'
    )
    $body | Set-Content -LiteralPath $scriptFile -Encoding UTF8
    try {
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument ('-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}"' -f $scriptFile)
        $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::FromMinutes($TimeoutMin + 1))
        Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null
        Start-ScheduledTask -TaskName $taskName
        $started = Get-Date
        $deadline = (Get-Date).AddMinutes($TimeoutMin)
        while (-not (Test-Path -LiteralPath $resultFile)) {
            if (Test-CancelRequested) { Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue; return [pscustomobject]@{ ExitCode = -1; TimedOut = $false; Cancelled = $true; Output = 'İptal edildi' } }
            if ((Get-Date) -ge $deadline) { Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue; return [pscustomobject]@{ ExitCode = -1; TimedOut = $true; Cancelled = $false; Output = 'Kullanıcı hesabındaki Roblox kurucusu zaman aşımına uğradı' } }
            $taskState = (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue).State
            if (((Get-Date) - $started).TotalSeconds -gt 20 -and "$taskState" -eq 'Ready') {
                return [pscustomobject]@{ ExitCode = -1; TimedOut = $false; Cancelled = $false; Output = 'Roblox kurucusu kullanıcı oturumunda başlatılamadı' }
            }
            Start-Sleep -Seconds 2
        }
        $result = Get-Content -LiteralPath $resultFile -Raw -ErrorAction Stop | ConvertFrom-Json
        $output = if ($result.Error) { [string]$result.Error } else { 'Roblox kurucusu kullanıcı hesabında tamamlandı' }
        return [pscustomobject]@{ ExitCode = [int]$result.ExitCode; TimedOut = $false; Cancelled = $false; Output = $output }
    } catch {
        return [pscustomobject]@{ ExitCode = -1; TimedOut = $false; Cancelled = $false; Output = $_.Exception.Message }
    } finally {
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Gelişmiş süreç tespiti: Güncellenen bütün programların süreçlerini tespit eder
function Get-PackageProcesses([string]$Id, [string]$Name) {
    $known = @{
        'OBSProject.OBSStudio'          = @('obs64', 'obs32', 'obs')
        'Roblox.RobloxPlayer'           = @('RobloxPlayerBeta', 'RobloxPlayerLauncher', 'RobloxStudioBeta')
        'OpenAL.OpenAL'                 = @('oalinst')
        'Microsoft.Teams'               = @('ms-teams', 'teams')
        'Tonec.InternetDownloadManager' = @('idman', 'iemonitor')
        'Spotify.Spotify'               = @('spotify')
        'Discord.Discord'               = @('discord', 'update')
        'EpicGames.EpicGamesLauncher'   = @('epicgameslauncher', 'epicwebhelper')
        'Valve.Steam'                   = @('steam', 'steamwebhelper')
        'Google.Chrome'                 = @('chrome')
        'Mozilla.Firefox'               = @('firefox')
        'BraveSoftware.BraveBrowser'    = @('brave')
        'Microsoft.Edge'                = @('msedge')
        'Telegram.TelegramDesktop'      = @('telegram')
        'WhatsApp.WhatsApp'             = @('whatsapp')
        'Microsoft.VisualStudioCode'    = @('code')
        'Notepad++.Notepad++'           = @('notepad++')
        'VideoLAN.VLC'                  = @('vlc')
        'AnyDeskSoftwareGmbH.AnyDesk'   = @('anydesk')
        'TeamViewer.TeamViewer'         = @('teamviewer')
        'qBittorrent.qBittorrent'       = @('qbittorrent')
        '7zip.7zip'                     = @('7zfm', '7zg')
        'RARLab.WinRAR'                 = @('winrar')
        'Oracle.JavaRuntimeEnvironment' = @('java', 'javaw', 'javaws')
        'Gyan.FFmpeg'                   = @('ffmpeg', 'ffplay', 'ffprobe')
    }

    $cands = New-Object System.Collections.Generic.List[string]
    if ($known.ContainsKey($Id)) {
        foreach ($k in $known[$Id]) { $cands.Add($k.ToLower()) }
    }

    $stopWords = @('microsoft', 'windows', 'oracle', 'google', 'update', 'runtime', 'desktop', 'corporation', 'project', 'client', 'player', 'studio', 'edition', 'community', 'software', 'app', 'launcher', 'browser')
    foreach ($tok in ($Id -split '\.')) {
        $clean = ("$tok" -replace '[^A-Za-z0-9]', '').ToLower()
        if ($clean.Length -ge 3 -and ($stopWords -notcontains $clean) -and (-not $cands.Contains($clean))) {
            $cands.Add($clean)
        }
    }
    $cleanFullName = ("$Name" -replace '[^A-Za-z0-9]', '').ToLower()
    if ($cleanFullName.Length -ge 3 -and (-not $cands.Contains($cleanFullName))) {
        $cands.Add($cleanFullName)
    }
    foreach ($tok in ($Name -split '\s+')) {
        $clean = ("$tok" -replace '[^A-Za-z0-9]', '').ToLower()
        if ($clean.Length -ge 3 -and ($stopWords -notcontains $clean) -and (-not $cands.Contains($clean))) {
            $cands.Add($clean)
        }
    }

    $found = @()
    $hostPids = @(Get-AncestorPids)
    $cleanShortName = ("$Name" -replace '\s+', '').ToLower()

    foreach ($p in (Get-Process -ErrorAction SilentlyContinue)) {
        if ($p.SessionId -eq 0) { continue }
        if ($hostPids -contains $p.Id) { continue }
        $pn = $p.ProcessName.ToLower()
        $matched = $false

        foreach ($c in $cands) {
            if ($pn -eq $c -or ($pn.Length -ge 4 -and $c.StartsWith($pn)) -or ($c.Length -ge 4 -and $pn.StartsWith($c))) {
                $matched = $true
                break
            }
        }

        if (-not $matched) {
            try {
                $path = $p.Path
                if ($path) {
                    $pathLower = $path.ToLower()
                    foreach ($c in $cands) {
                        if ($c.Length -ge 4 -and ($pathLower -like "*\$c\*" -or $pathLower -like "*\$c.exe")) {
                            $matched = $true
                            break
                        }
                    }
                    if (-not $matched -and $cleanShortName.Length -ge 5 -and $pathLower -like "*$cleanShortName*") {
                        $matched = $true
                    }
                }
            } catch {}
        }

        if (-not $matched) {
            try {
                $wTitle = $p.MainWindowTitle
                if ($wTitle -and $wTitle.ToLower().Contains($Name.ToLower())) {
                    $matched = $true
                }
            } catch {}
        }

        if ($matched) {
            $found += $p
        }
    }
    return @($found | Sort-Object Id -Unique)
}

function Find-StartMenuShortcut([string]$Name, [string]$Id) {
    $seg = ($Id -split '\.')[-1]
    foreach ($root in @("$env:APPDATA\Microsoft\Windows\Start Menu\Programs", "$env:ProgramData\Microsoft\Windows\Start Menu\Programs")) {
        $lnks = @(Get-ChildItem -Path $root -Recurse -Filter '*.lnk' -ErrorAction SilentlyContinue)
        $hit  = $lnks | Where-Object { $_.BaseName -eq $Name -or $_.BaseName -eq $seg } | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

function Get-WingetErrorText([int]$Code, [string]$Tail) {
    $hex = '0x{0:X8}' -f $Code
    switch ($hex) {
        '0x8A150101' { return "uygulama açık olduğu için güncellenemedi ($hex); kapatıp tekrar dene" }
        '0x8A150011' { return "kurulum dosyasının özeti paket tarifiyle uyuşmuyor ($hex)" }
        '0x8A150109' { return "güncelleme tamamlandı, yeniden başlatma gerekiyor ($hex)" }
        '0x8A15010A' { return "kurulum için yeniden başlatma gerekiyor ($hex)" }
        '0x8A15008E' { return "yeni sürüm farklı bir kurulum türü kullanıyor ($hex)" }
        '0x8A15002B' { return "sürüm belirlenemedi ($hex) (--include-unknown ile güncellenebilir)" }
        '0x8A150010' { return "bu sistem için uygun kurulum dosyası yok ($hex)" }
        '0x8A150014' { return "paket bulunamadı ($hex)" }
    }
    if ($Tail) {
        $t = $Tail
        if ($t.Length -gt 90) { $t = $t.Substring(0, 90) + '…' }
        return "winget hata kodu $hex ($t)"
    }
    return "winget hata kodu $hex"
}

function Get-AncestorPids {
    $chain = @([int]$PID)
    $cur   = [int]$PID
    for ($i = 0; $i -lt 12; $i++) {
        $parent = $null
        try { $parent = (Get-CimInstance Win32_Process -Filter "ProcessId=$cur" -ErrorAction Stop).ParentProcessId } catch {}
        if (-not $parent -or $parent -eq 0 -or ($chain -contains [int]$parent)) { break }
        $chain += [int]$parent
        $cur = [int]$parent
    }
    return $chain
}

function Close-Processes($procs, [bool]$Force = $true) {
    foreach ($p in $procs) { try { [void]$p.CloseMainWindow() } catch {} }
    $deadline = (Get-Date).AddSeconds(8)
    while ((Get-Date) -lt $deadline) {
        $alive = @($procs | Where-Object { try { -not $_.HasExited } catch { $false } })
        if ($alive.Count -eq 0) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($Force) {
        foreach ($p in $procs) {
            try { if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } } catch {}
        }
        Start-Sleep -Seconds 1
    }
    $left = 0
    foreach ($p in $procs) { try { if (-not $p.HasExited) { $left++ } } catch {} }
    return $left
}

function Initialize-DesktopIconApi {
    if ('IdleCareDesktopIcons' -as [type]) { return }
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

[StructLayout(LayoutKind.Sequential)] public struct IdleCareDesktopPoint { public int X; public int Y; }
public sealed class IdleCareDesktopIcon { public string Name; public int X; public int Y; }
public static class IdleCareDesktopIcons {
    const uint VM_OPERATION=0x0008, VM_READ=0x0010, VM_WRITE=0x0020, MEM_COMMIT=0x1000, MEM_RESERVE=0x2000, PAGE_READWRITE=0x04;
    const int LVM_FIRST=0x1000, LVM_GETITEMCOUNT=LVM_FIRST+4, LVM_GETITEMPOSITION=LVM_FIRST+16, LVM_GETITEMTEXTW=LVM_FIRST+115, LVM_SETITEMPOSITION32=LVM_FIRST+49;
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct LVITEM { public uint mask; public int iItem; public int iSubItem; public uint state; public uint stateMask; public IntPtr pszText; public int cchTextMax; public int iImage; public IntPtr lParam; public int iIndent; public int iGroupId; public uint cColumns; public IntPtr puColumns; public IntPtr piColFmt; public int iGroup; }
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", EntryPoint="SendMessageW")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint freeType);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, int size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError=true)] static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, int size, out IntPtr written);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    static IntPtr DesktopList() {
        IntPtr found=IntPtr.Zero;
        EnumWindows((w,l)=>{ IntPtr v=FindWindowEx(w,IntPtr.Zero,"SHELLDLL_DefView",null); if(v!=IntPtr.Zero){ found=FindWindowEx(v,IntPtr.Zero,"SysListView32","FolderView"); if(found!=IntPtr.Zero)return false;} return true; },IntPtr.Zero);
        return found;
    }
    static byte[] Bytes<T>(T value) where T:struct { int n=Marshal.SizeOf(typeof(T)); IntPtr p=Marshal.AllocHGlobal(n); try { Marshal.StructureToPtr(value,p,false); byte[] b=new byte[n]; Marshal.Copy(p,b,0,n); return b; } finally { Marshal.FreeHGlobal(p); } }
    static string ReadName(IntPtr list, IntPtr process, IntPtr remote, int index) {
        IntPtr text=IntPtr.Add(remote,1024); LVITEM item=new LVITEM(); item.mask=1; item.iItem=index; item.pszText=text; item.cchTextMax=256;
        byte[] ib=Bytes(item); IntPtr written; if(!WriteProcessMemory(process,remote,ib,ib.Length,out written))return null;
        SendMessage(list,LVM_GETITEMTEXTW,new IntPtr(index),remote);
        byte[] b=new byte[512]; IntPtr read; if(!ReadProcessMemory(process,text,b,b.Length,out read))return null;
        string value=Encoding.Unicode.GetString(b); int end=value.IndexOf('\0'); return end>=0?value.Substring(0,end):value;
    }
    public static IdleCareDesktopIcon[] Capture() {
        IntPtr list=DesktopList(); if(list==IntPtr.Zero)return new IdleCareDesktopIcon[0]; uint pid; GetWindowThreadProcessId(list,out pid);
        IntPtr proc=OpenProcess(VM_OPERATION|VM_READ|VM_WRITE,false,pid); if(proc==IntPtr.Zero)return new IdleCareDesktopIcon[0];
        IntPtr mem=IntPtr.Zero; try { mem=VirtualAllocEx(proc,IntPtr.Zero,new UIntPtr(4096),MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE); if(mem==IntPtr.Zero)return new IdleCareDesktopIcon[0];
            int count=SendMessage(list,LVM_GETITEMCOUNT,IntPtr.Zero,IntPtr.Zero).ToInt32(); List<IdleCareDesktopIcon> rows=new List<IdleCareDesktopIcon>();
            for(int i=0;i<count;i++){ string name=ReadName(list,proc,mem,i); if(String.IsNullOrWhiteSpace(name))continue; IntPtr point=IntPtr.Add(mem,2048); SendMessage(list,LVM_GETITEMPOSITION,new IntPtr(i),point); byte[] b=new byte[8]; IntPtr read; if(!ReadProcessMemory(proc,point,b,8,out read)||read.ToInt32()!=8)continue; IdleCareDesktopPoint p=default(IdleCareDesktopPoint); IntPtr local=Marshal.AllocHGlobal(8); try{Marshal.Copy(b,0,local,8);p=(IdleCareDesktopPoint)Marshal.PtrToStructure(local,typeof(IdleCareDesktopPoint));}finally{Marshal.FreeHGlobal(local);} rows.Add(new IdleCareDesktopIcon{Name=name,X=p.X,Y=p.Y}); }
            return rows.ToArray();
        } finally { if(mem!=IntPtr.Zero)VirtualFreeEx(proc,mem,UIntPtr.Zero,0x8000); CloseHandle(proc); }
    }
    public static int Restore(IdleCareDesktopIcon[] saved) {
        if(saved==null||saved.Length==0)return 0; IntPtr list=DesktopList(); if(list==IntPtr.Zero)return 0; uint pid; GetWindowThreadProcessId(list,out pid); IntPtr proc=OpenProcess(VM_OPERATION|VM_READ|VM_WRITE,false,pid); if(proc==IntPtr.Zero)return 0;
        IntPtr mem=IntPtr.Zero; try { mem=VirtualAllocEx(proc,IntPtr.Zero,new UIntPtr(4096),MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE); if(mem==IntPtr.Zero)return 0; int count=SendMessage(list,LVM_GETITEMCOUNT,IntPtr.Zero,IntPtr.Zero).ToInt32(); Dictionary<string,Queue<IdleCareDesktopIcon>> map=new Dictionary<string,Queue<IdleCareDesktopIcon>>(StringComparer.OrdinalIgnoreCase); foreach(var s in saved){if(!map.ContainsKey(s.Name))map[s.Name]=new Queue<IdleCareDesktopIcon>();map[s.Name].Enqueue(s);} int moved=0;
            for(int i=0;i<count;i++){string name=ReadName(list,proc,mem,i);if(String.IsNullOrEmpty(name)||!map.ContainsKey(name)||map[name].Count==0)continue;var s=map[name].Dequeue();IntPtr point=IntPtr.Add(mem,2048);byte[] b=Bytes(new IdleCareDesktopPoint{X=s.X,Y=s.Y});IntPtr written;if(!WriteProcessMemory(proc,point,b,b.Length,out written))continue;SendMessage(list,LVM_SETITEMPOSITION32,new IntPtr(i),point);moved++;}return moved;
        } finally { if(mem!=IntPtr.Zero)VirtualFreeEx(proc,mem,UIntPtr.Zero,0x8000); CloseHandle(proc); }
    }
}
"@
}

function Get-DesktopIconLayout {
    Initialize-DesktopIconApi
    return [IdleCareDesktopIcons]::Capture()
}

function Restore-DesktopIconLayout($Layout) {
    if ($Layout -and @($Layout).Count -gt 0) {
        Initialize-DesktopIconApi
        return [IdleCareDesktopIcons]::Restore([IdleCareDesktopIcon[]]@($Layout))
    }
    return 0
}

function ConvertTo-PackageVersion([string]$Value) {
    if ([string]::IsNullOrWhiteSpace($Value) -or $Value -match '(?i)unknown|belirsiz|n/?a') { return $null }
    if ($Value -notmatch '(?<!\d)(\d+(?:\.\d+){1,3})(?![\d.])') { return $null }
    $parts = @($Matches[1].Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    try { return [version]($parts -join '.') } catch { return $null }
}

function Step-Apps {
    $cfg = $script:Cfg
    if (-not (Test-DownloadsAllowed 'Uygulama güncellemesi')) { return }
    $winget = Get-WingetAvailability
    if (-not $winget.Available) {
        Row 'winget' $winget.Reason
        SumLine 'Uygulamalar' $winget.Reason $true
        return
    }

    # Güncellemeleri al (--include-unknown ile sürümü belirsiz olanlar da dahil edilir)
    $r = Invoke-Winget @('upgrade', '--include-unknown', '--accept-source-agreements') 5
    Raw ("winget upgrade çıktısı:`n" + $r.Output.Trim())
    if ($r.TimedOut -or $r.ExitCode -ne 0) {
        $problem = if ($r.TimedOut) { 'zaman aşımına uğradı' } else { "çıkış kodu $($r.ExitCode)" }
        $detail = (($r.Output -split "`r?`n" | Where-Object { $_.Trim() } | Select-Object -Last 4) -join ' ')
        Row 'winget' ("Güncelleme kontrolü başarısız ({0})" -f $problem)
        Warn ("winget güncelleme kontrolü başarısız ({0}): {1}" -f $problem, $detail)
        SumLine 'Uygulamalar' ("Güncelleme kontrolü başarısız ({0})" -f $problem) $true
        return
    }
    $tables = ConvertFrom-WingetTables $r.Output
    $list = @(@($tables.Upgrade) + @($tables.Explicit))
    $robloxLatest = Get-LatestRobloxVersion
    if ($robloxLatest) { Raw ("Roblox resmi WindowsPlayer sürümü: {0}" -f $robloxLatest) }
    $falsePositives = @()
    $filteredList = @()
    foreach ($pkg in $list) {
        if ($pkg.Id -eq 'CreativeTechnology.OpenAL' -and "$($pkg.Version)" -match '^(Unknown|<unknown>)$' -and "$($pkg.Available)" -eq '1.1') {
            $falsePositives += 'OpenAL 1.1 kurulu; winget kurulu sürümü okuyamadığından aynı paketi tekrar listeliyor'
            continue
        }
        if ($pkg.Id -eq 'Roblox.Roblox') {
            $userInstall = Get-RobloxPerUserInstall
            $targetVersion = if ($robloxLatest) { $robloxLatest } else { ConvertTo-RobloxVersion "$($pkg.Available)" }
            # Winget's Roblox manifest has a marketing version while the local file has a build version.
            # Compare against Roblox's official full version to avoid a false downgrade warning.
            if ($userInstall -and $userInstall.Version -and $targetVersion -and $targetVersion -lt $userInstall.Version) {
                $falsePositives += ("{0}: winget/Roblox daha düşük sürüm sunuyor ({1} < {2}); bu uygulama atlandı" -f $pkg.Name, $targetVersion, $userInstall.Version)
                continue
            }
            if ($userInstall -and $targetVersion -and $userInstall.Version -and $userInstall.Version -ge $targetVersion) {
                $falsePositives += ("Roblox kullanıcı kopyası {0}; winget yinelenen kayıtlar nedeniyle eski paket sürümünü gösteriyor" -f $userInstall.VersionText)
                continue
            }
            if ($robloxLatest) { $pkg | Add-Member -NotePropertyName IdleCareRobloxTarget -NotePropertyValue $robloxLatest.ToString() -Force }
        } else {
            $installedComparable = ConvertTo-PackageVersion ([string]$pkg.Version)
            $availableComparable = ConvertTo-PackageVersion ([string]$pkg.Available)
            if ($installedComparable -and $availableComparable -and $availableComparable -lt $installedComparable) {
                $falsePositives += ("{0}: winget daha düşük sürüm sunuyor ({1} < kurulu {2}); bu uygulama atlandı" -f $pkg.Name, $availableComparable, $installedComparable)
                continue
            }
        }
        $filteredList += $pkg
    }
    $list = @($filteredList)

    if ($list.Count -eq 0) {
        foreach ($fp in $falsePositives) { Row 'winget notu' $fp }
        $downgradeNotes = @($falsePositives | Where-Object { $_ -match 'daha düşük sürüm sunuyor' })
        if ($downgradeNotes.Count -gt 0) {
            Row 'Uygulamalar' ("{0} düşük sürüm teklifi güvenlik nedeniyle iptal edildi" -f $downgradeNotes.Count)
            SumLine 'Uygulamalar' ("{0} uygulama için daha düşük sürüm teklifi atlandı; diğer uygulamalarda güncelleme yok" -f $downgradeNotes.Count) $true
        } else {
            Row 'Uygulamalar' 'güncellenecek uygulama bulunmadı'
            $summary = if ($falsePositives.Count -gt 0) { 'Uygulama güncellemesi yok (winget sürüm kayıtları doğrulandı)' } else { 'Uygulama güncellemesi yok' }
            SumLine 'Uygulamalar' $summary
        }
        return
    }

    if (-not $cfg.UygulamalariOtomatikGuncelle) {
        foreach ($p in $list) { Row 'güncellenebilir' ("{0}  {1} → {2}" -f $p.Name, $p.Version, $p.Available) }
        SumLine 'Uygulamalar' ("{0} uygulama güncellenebilir (otomatik güncelleme kapalı)" -f $list.Count) $true
        return
    }

    # Masaüstü simgelerinin konumlarını güncelleme öncesi sakla.
    $desktopLayout = @()
    try { $desktopLayout = @(Get-DesktopIconLayout) } catch { Raw ("Masaüstü simge konumları okunamadı: " + $_.Exception.Message) }

    $exclude    = @($cfg.UygulamaHaricListesi)
    $neverClose = @($cfg.KapatilmayacakUygulamalar)
    $timeout    = [int]$cfg.UygulamaZamanAsimiDakika
    # Sürümü belirsiz diğer paketler winget ile denenir; Roblox ve OpenAL için yukarıda sürüme özel doğrulama uygulanır.
    $baseArgs   = @('--exact', '--silent', '--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity', '--include-unknown')
    $hostPids   = @(Get-AncestorPids)
    $ok = @(); $skipped = @($falsePositives); $failed = @()
    $durs = @{}
    $k = 0

    foreach ($p in $list) {
        $k++
        if (Test-CancelRequested) {
            Detail 'Kullanıcı iptal istedi; kalan uygulama güncellemeleri durduruluyor'
            $script:Interrupted = $true
            return
        }
        if (Test-UserBack) {
            Detail "Kullanıcı döndü, kalan uygulama güncellemeleri sonraki boşta kalışa bırakıldı"
            $script:Interrupted = $true
            return
        }
        if (-not (Test-DownloadsAllowed 'Uygulama güncellemesi')) { $skipped += "$($p.Name) (ölçülü bağlantı)"; break }

        # Hariç tutulan uygulamalar kontrolü
        if ($exclude -contains $p.Id) {
            $skipped += "$($p.Name) (kullanıcı tarafından güncellenmesi engellendi)"
            continue
        }

        # Microsoft uygulamaları kontrolü
        if (-not $cfg.MicrosoftUygulamalari -and (($p.Id -like 'Microsoft.*') -or ($p.Source -eq 'msstore'))) {
            $skipped += "$($p.Name) (Microsoft uygulamaları ayardan kapalı)"
            continue
        }

        # Sürümü belirlenemeyen paket kontrolü
        if (-not $cfg.BilinmeyenSurumluleriDeGuncelle -and ($p.Version -match 'unknown|<unknown>|belirsiz')) {
            $skipped += "$($p.Name) (sürümü belirsiz paketler ayardan kapalı)"
            continue
        }

        $isRobloxUser = ($p.Id -eq 'Roblox.Roblox')
        $isUser      = ($script:PerUserIds -contains $p.Id) -or $isRobloxUser
        $procs       = @(Get-PackageProcesses $p.Id $p.Name)
        $closed      = $false

        # KULLANICI İSTEĞİ: "uygulamalar güncellenirken güncellenen bütün programlar kapansın"
        if ($procs.Count -gt 0) {
            if (@($procs | Where-Object { $hostPids -contains $_.Id }).Count -gt 0) {
                $skipped += "$($p.Name) (bu pencereyi barındırdığı için kapatılamadı)"
                continue
            }
            if ($neverClose -contains $p.Id) {
                $skipped += "$($p.Name) (kapatılmaması istendi)"
                continue
            }
            if ($cfg.AcikUygulamalariKapat) {
                Detail "$($p.Name) açık, güncelleme için kapatılıyor ({0} işlem)..." -f $procs.Count
                $leftCount = Close-Processes $procs ([bool]$cfg.ZorlaKapat)
                if ($leftCount -gt 0) {
                    $skipped += "$($p.Name) (kapatılamadığı için atlandı)"
                    continue
                }
                $closed = $true
            } else {
                $skipped += "$($p.Name) (açık olduğu için atlandı)"
                continue
            }
        }

        Set-Status 'Bakim' ("Güncelleniyor: {0} ({1}/{2})" -f $p.Name, $k, $list.Count) $script:StepInfo 'Uygulamalar'
        $who = if ($isUser) { ' (kullanıcı hesabıyla)' } else { '' }
        Detail ("Güncelleniyor: {0}  {1} -> {2}{3}" -f $p.Name, $p.Version, $p.Available, $who)

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        if ($isRobloxUser) {
            $robloxInstall = Get-RobloxPerUserInstall
            $robloxTarget = ConvertTo-RobloxVersion ([string]$p.IdleCareRobloxTarget)
            if (-not $robloxTarget) { $robloxTarget = ConvertTo-RobloxVersion "$($p.Available)" }
            if (-not $robloxInstall -or -not $robloxTarget) {
                $res = [pscustomobject]@{ ExitCode = -1; TimedOut = $false; Cancelled = $false; Output = 'Roblox kullanıcı kurulumu veya winget hedef sürümü doğrulanamadı' }
            } elseif (-not (Test-DownloadsAllowed 'Roblox güncellemesi')) {
                $skipped += "$($p.Name) (ölçülü bağlantı)"
                continue
            } else {
                $signature = Get-AuthenticodeSignature -LiteralPath $robloxInstall.Installer -ErrorAction SilentlyContinue
                if (-not $signature -or "$($signature.Status)" -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Roblox Corporation') {
                    $res = [pscustomobject]@{ ExitCode = -1; TimedOut = $false; Cancelled = $false; Output = 'Roblox kurucusunun imzası doğrulanamadı' }
                } else {
                    Detail ("Roblox kullanıcı kopyası güncelleniyor ({0} → {1})..." -f $robloxInstall.VersionText, $p.Available)
                    $res = Invoke-ProcessAsUser $robloxInstall.Installer @('-install', '-silent') $timeout
                    if ($res.ExitCode -eq 0 -and -not $res.TimedOut) {
                        $verifyUntil = (Get-Date).AddSeconds(45)
                        do {
                            Start-Sleep -Seconds 2
                            $verifiedInstall = Get-RobloxPerUserInstall
                        } while ((-not $verifiedInstall -or -not $verifiedInstall.Version -or $verifiedInstall.Version -lt $robloxTarget) -and (Get-Date) -lt $verifyUntil)
                        if ($verifiedInstall -and $verifiedInstall.Version -and $verifiedInstall.Version -ge $robloxTarget) {
                            $res.Output += ("; kullanıcı kurulumu {0} olarak doğrulandı" -f $verifiedInstall.VersionText)
                        } else {
                            $res.ExitCode = 1
                            $observed = if ($verifiedInstall) { $verifiedInstall.VersionText } else { 'okunamadı' }
                            $res.Output += ("; kurulum sonrası sürüm doğrulanamadı (mevcut: {0}, hedef: {1})" -f $observed, $p.Available)
                        }
                    }
                }
            }
        } else {
            $wargs = @('upgrade', '--id', $p.Id) + $baseArgs
            if ($isUser) { $res = Invoke-WingetAsUser $wargs $timeout } else { $res = Invoke-Winget $wargs $timeout }
        }
        $durs[$p.Id] = $sw.Elapsed
        Raw ("{0} winget sonucu: ExitCode={1}, TimedOut={2}`n{3}" -f $p.Id, $res.ExitCode, $res.TimedOut, $res.Output.Trim())

        if ($res.Cancelled) {
            Detail ("{0}: kullanıcı isteğiyle durduruldu" -f $p.Name)
            $script:Interrupted = $true
            return
        } elseif ($res.TimedOut) {
            $failed += ("{0}: {1} dakikada bitmedi, iptal edildi" -f $p.Name, $timeout)
        } elseif ($res.ExitCode -in 1641, 3010) {
            $ok += $p
            $script:NeedRestart = $true
        } elseif ($res.ExitCode -eq 0) {
            $ok += $p
            if ($desktopLayout.Count -gt 0) {
                Start-Sleep -Milliseconds 700
                try {
                    $moved = Restore-DesktopIconLayout $desktopLayout
                    if ($moved -gt 0) { Detail ("Masaüstü simge konumları korundu ({0} simge)" -f $moved) }
                } catch { Raw ("Masaüstü simge konumları geri yüklenemedi: " + $_.Exception.Message) }
            }
        } else {
            $tail = (($res.Output -split "`r?`n" | Where-Object { $_.Trim().Length -gt 1 } | Select-Object -Last 2) -join ' ')
            $failed += ("{0}: {1}" -f $p.Name, (Get-WingetErrorText $res.ExitCode $tail))
            Raw ("{0} güncellemesi başarısız, winget çıktısı:`n{1}" -f $p.Name, $res.Output.Trim())
        }
        if ($res.ExitCode -in 0, 1641, 3010) {
            Add-UpdateHistory 'winget' $p.Name 'Kuruldu' ("{0} → {1}; çıkış kodu: {2}" -f $p.Version, $p.Available, $res.ExitCode) $p.Id
        } elseif (-not $res.Cancelled) {
            $historyError = if ($res.TimedOut) { 'Zaman aşımı' } else { Get-WingetErrorText $res.ExitCode (($res.Output -split "`r?`n" | Select-Object -Last 2) -join ' ') }
            Add-UpdateHistory 'winget' $p.Name 'Başarısız' $historyError $p.Id
        }

        # Bazı yükleyiciler uygulamayı güncelleme sonunda kendiliğinden başlatır.
        # Yeniden açmak yerine, bu pakete ait yeni süreçleri yakalayıp kapat.
        if ($res.ExitCode -eq 0 -and -not $res.TimedOut -and $cfg.GuncellemeSonrasiAcilanUygulamalariKapat) {
            $newPids = @{}
            for ($probe = 0; $probe -lt 6; $probe++) {
                foreach ($opened in @(Get-PackageProcesses $p.Id $p.Name)) {
                    if (-not $closed -or $procs.Id -notcontains $opened.Id) { $newPids[[int]$opened.Id] = $true }
                }
                if ($newPids.Count -gt 0) { break }
                Start-Sleep -Seconds 2
            }
            if ($newPids.Count -gt 0) {
                $toClose = @(foreach ($procId in $newPids.Keys) { Get-Process -Id ([int]$procId) -ErrorAction SilentlyContinue })
                if ($toClose.Count -gt 0) {
                    $leftCount = Close-Processes $toClose ([bool]$cfg.ZorlaKapat)
                    if ($leftCount -eq 0) { Detail ("{0}: güncelleme sonrası açılan uygulama kapatıldı" -f $p.Name) }
                    else { Warn ("{0}: güncelleme sonrası açılan uygulama kapatılamadı" -f $p.Name) }
                }
            }
        }
    }

    foreach ($p in $ok) {
        $dtxt = ''
        if ($durs.ContainsKey($p.Id)) { $dtxt = '  (' + (Format-Span $durs[$p.Id]) + ')' }
        Row 'güncellendi' ("{0}  {1} → {2}{3}" -f $p.Name, $p.Version, $p.Available, $dtxt)
    }
    foreach ($s in $skipped) { Row 'atlandı' $s }
    foreach ($f in $failed)  { Warn "Uygulama güncellenemedi: $f" }

    $parts = @()
    if ($ok.Count -gt 0) {
        $parts += ("{0} güncellendi ({1})" -f $ok.Count, ((@($ok | Select-Object -First 3 | ForEach-Object { $_.Name })) -join ', '))
    }
    if ($skipped.Count -gt 0) { $parts += ("{0} atlandı" -f $skipped.Count) }
    if ($failed.Count -gt 0) {
        $fNames = @($failed | ForEach-Object { ($_ -split ':')[0] })
        $parts += ("{0} başarısız ({1})" -f $failed.Count, ($fNames -join ', '))
    }
    if ($parts.Count -eq 0) { $parts += 'güncel' }
    SumLine 'Uygulamalar' ('Uygulamalar: ' + ($parts -join ' · ')) ($failed.Count -gt 0)
}

function Invoke-AppsUpdateNow {
    Add-Type -AssemblyName System.Windows.Forms
    if (-not (Test-Admin)) {
        [void][System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText 'Tüm uygulamaları güncellemek için IdleCare''i Yönetici olarak başlat.'), (ConvertTo-IdleCareLocalizedUiText 'Yönetici izni gerekli'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        return
    }
    if (-not (Enter-Mutex $script:MaintMutex 0)) {
        [void][System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText 'Bakım veya başka bir güncelleme çalışıyor. Uygulama güncellemelerini işlem bittikten sonra başlat.'), 'IdleCare', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        return
    }

    try {
        $script:Manual = $true
        $script:Cfg = Get-Config
        $script:State = Get-State
        $script:Cfg.UygulamalariOtomatikGuncelle = $true
        $script:Cfg.MicrosoftUygulamalari = $true
        $script:Cfg.UygulamaHaricListesi = @()
        $script:Interrupted = $false
        $script:Cancelled = $false
        $script:StepStarted = Get-Date
        $script:State.Report = @()
        $script:State.Warnings = @()
        $script:State.Summary = @()
        Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
        Write-Rule 'Tüm uygulamalar için elle güncelleme'
        Write-Log 'Winget tarafından sunulan tüm uygun uygulama güncellemeleri başlatılıyor' 'step'
        Set-Status 'Bakim' 'Uygulama güncellemeleri başlatılıyor' 'Winget güncellemeleri aranıyor' 'Uygulamalar'
        Step-Apps

        $summaryEntry = @($script:State.Summary | Where-Object { $_ -and ([string]$_).StartsWith('Uygulamalar|') } | Select-Object -Last 1)
        $summaryText = if ($summaryEntry.Count -gt 0) { $summaryEntry[0] -replace '^Uygulamalar\|[OW]\|', '' } else { 'Uygulama güncelleme adımı tamamlandı.' }
        $summaryText = ConvertTo-IdleCareLocalizedUiText $summaryText
        if ($script:Interrupted) {
            $message = 'Uygulama güncellemeleri iptal edildi. Başarıyla tamamlanan güncellemeler korunur.'
            Set-Status 'Bekliyor' '' $message
            Write-Log $message 'warn'
            [void][System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText $message), (ConvertTo-IdleCareLocalizedUiText 'IdleCare · Güncelleme'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        } else {
            Set-Status 'Bekliyor' '' $summaryText
            Write-Log $summaryText 'step'
            [void][System.Windows.Forms.MessageBox]::Show($summaryText, (ConvertTo-IdleCareLocalizedUiText 'IdleCare · Güncelleme Sonucu'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        }
    } catch {
        $message = $_.Exception.Message
        Write-Log ("Uygulama güncellemesi başarısız: {0}" -f $message) 'warn'
        Set-Status 'Bekliyor' '' 'Uygulama güncellemesi başlatılamadı veya tamamlanamadı'
        [void][System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText ("Uygulama güncellemesi tamamlanamadı:" + [Environment]::NewLine + $message)), (ConvertTo-IdleCareLocalizedUiText 'IdleCare · Güncelleme Hatası'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error)
    } finally {
        Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
        $script:StepStarted = $null
        Exit-Mutex $script:MaintMutex
    }
}

function Get-UnusedInstalledApps([int]$Days) {
    $currentSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $bamPath = "HKLM:\SYSTEM\CurrentControlSet\Services\bam\State\UserSettings\$currentSid"
    $bamKey = Get-Item -LiteralPath $bamPath -ErrorAction SilentlyContinue

    # BAM kayıtlarındaki \Device\HarddiskVolume... yollarını sürücü harfine çevir.
    if (-not ('IdleCareDevicePath' -as [type])) {
        Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class IdleCareDevicePath {
    [DllImport("kernel32.dll", CharSet=CharSet.Auto, SetLastError=true)]
    public static extern uint QueryDosDevice(string name, StringBuilder target, int max);
}
"@
    }
    $deviceMap = @{}
    foreach ($drive in @(Get-PSDrive -PSProvider FileSystem)) {
        $letter = $drive.Name + ':'
        $buffer = New-Object System.Text.StringBuilder 1024
        if ([IdleCareDevicePath]::QueryDosDevice($letter, $buffer, $buffer.Capacity)) {
            $deviceMap[$buffer.ToString()] = $letter
        }
    }

    $usage = @{}
    foreach ($valueName in @($(if ($bamKey) { $bamKey.GetValueNames() }))) {
        try {
            $raw = $bamKey.GetValue($valueName, $null, 'DoNotExpandEnvironmentNames')
            if (-not ($raw -is [byte[]]) -or $raw.Length -lt 8) { continue }
            $fileTime = [BitConverter]::ToInt64($raw, 0)
            if ($fileTime -le 0) { continue }
            $last = [datetime]::FromFileTimeUtc($fileTime).ToLocalTime()
            $exe = $valueName
            foreach ($device in @($deviceMap.Keys | Sort-Object Length -Descending)) {
                if ($exe.StartsWith($device + '\', [StringComparison]::OrdinalIgnoreCase)) {
                    $exe = $deviceMap[$device] + $exe.Substring($device.Length)
                    break
                }
            }
            if ($exe -match '\.exe$' -and (Test-Path -LiteralPath $exe)) { $usage[$exe.ToLowerInvariant()] = $last }
        } catch {}
    }

    # Prefetch entries preserve last-launch times longer than BAM's short retention window.
    $prefetch = @{}
    $prefetchDir = Join-Path $env:windir 'Prefetch'
    foreach ($file in @(Get-ChildItem -LiteralPath $prefetchDir -Filter '*.pf' -File -ErrorAction SilentlyContinue)) {
        $base = [IO.Path]::GetFileNameWithoutExtension($file.Name)
        if ($base -match '^(.+)-[0-9A-F]+$') {
            $exeName = $matches[1].ToLowerInvariant()
            if (-not $prefetch.ContainsKey($exeName) -or $file.LastWriteTime -gt $prefetch[$exeName]) { $prefetch[$exeName] = $file.LastWriteTime }
        }
    }

    $uninstallRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
    )
    $apps = @()
    foreach ($root in $uninstallRoots) {
        foreach ($key in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
            $app = Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction SilentlyContinue
            if (-not $app.DisplayName -or -not $app.UninstallString) { continue }
            $name = [string]$app.DisplayName
            if ($name -match '(?i)Driver|Redistributable|Visual C\+\+|DirectX|\.NET|WebView|Defender|Security|Framework|SDK|Update for') { continue }
            $install = [Environment]::ExpandEnvironmentVariables([string]$app.InstallLocation).Trim().Trim('"')
            if (-not $install -or -not (Test-Path -LiteralPath $install -PathType Container)) { continue }
            $exePaths = @($usage.Keys | Where-Object { $_.StartsWith(($install.TrimEnd('\') + '\').ToLowerInvariant(), [StringComparison]::OrdinalIgnoreCase) })
            $exeNames = @($exePaths | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
            $icon = [Environment]::ExpandEnvironmentVariables([string]$app.DisplayIcon)
            if ($icon -match '^\s*"?(.+?\.exe)"?(?:\s*,\s*-?\d+)?\s*$' -and (Test-Path -LiteralPath $matches[1] -PathType Leaf)) {
                $iconPath = $matches[1]
                if ($iconPath.StartsWith(($install.TrimEnd('\') + '\'), [StringComparison]::OrdinalIgnoreCase)) { $exeNames += [IO.Path]::GetFileNameWithoutExtension($iconPath) }
            }
            $exeNames = @($exeNames | Where-Object { $_ } | Select-Object -Unique)
            if ($exeNames.Count -eq 0) { continue }
            $lastUsedValues = @()
            foreach ($exeName in $exeNames) { if ($prefetch.ContainsKey($exeName.ToLowerInvariant())) { $lastUsedValues += $prefetch[$exeName.ToLowerInvariant()] } }
            foreach ($exePath in $exePaths) { if ($usage.ContainsKey($exePath)) { $lastUsedValues += $usage[$exePath] } }
            if ($lastUsedValues.Count -eq 0) { continue } # Kayıt yoksa kullanılmadı diye varsayma.
            $lastUsed = @($lastUsedValues | Sort-Object -Descending)[0]
            if (((Get-Date) - $lastUsed).TotalDays -lt $Days) { continue }
            $uninstall = [string]$app.UninstallString
            $exe = ''; $args = ''
            if ($uninstall -match '^\s*"([^"]+\.exe)"\s*(.*)$') { $exe = $matches[1]; $args = $matches[2] }
            elseif ($uninstall -match '^\s*(.+?\.exe)\s*(.*)$') { $exe = $matches[1].Trim('"'); $args = $matches[2] }
            if ($exe -match '(?i)msiexec(\.exe)?$' -and $uninstall -match '(\{[0-9A-Fa-f-]{36}\})') {
                $exe = Join-Path $env:SystemRoot 'System32\msiexec.exe'
                $args = "/x $($matches[1])"
            }
            $exe = [Environment]::ExpandEnvironmentVariables($exe)
            if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
            $apps += [pscustomobject]@{ Name = $name; LastUsed = $lastUsed; Install = $install; Uninstaller = $exe; Arguments = $args; ExeNames = $exeNames }
        }
    }
    return @($apps | Sort-Object Name -Unique | Sort-Object LastUsed)
}

function Step-UnusedApps {
    $cfg = $script:Cfg
    if (-not $cfg.KullanilmayanUygulamalariTara -or [int]$cfg.KullanilmayanUygulamaGun -eq 0) {
        Row 'Kullanılmayan uygulamalar' 'tarama ayarlardan kapalı'
        SumLine 'Kullanilmayanlar' 'Kullanılmayan uygulama taraması kapalı'
        return
    }
    $days = [int]$cfg.KullanilmayanUygulamaGun
    $apps = @(Get-UnusedInstalledApps $days)
    if ($apps.Count -eq 0) {
        Row 'Kullanılmayan uygulamalar' ("Son {0} günde kullanıldığı bilinen uygulama eşiği aşılmadı veya Windows kullanım verisi sunmadı" -f $days)
        SumLine 'Kullanilmayanlar' ("Son {0} gün eşiğini aşan, kullanımı doğrulanabilen uygulama yok" -f $days)
        return
    }

    $prompted = 0; $removed = 0
    foreach ($app in $apps) {
        $appKey = ($app.Name + '|' + $app.Install).ToLowerInvariant()
        $lastAsked = [datetime]::MinValue
        if ($script:State.UnusedPrompts.ContainsKey($appKey)) { try { $lastAsked = [datetime]$script:State.UnusedPrompts[$appKey] } catch {} }
        Row 'Kullanılmayan uygulama adayı' ("{0} · son kullanım {1:dd.MM.yyyy} ({2} gün önce)" -f $app.Name, $app.LastUsed, [int]((Get-Date) - $app.LastUsed).TotalDays)
        if (((Get-Date) - $lastAsked).TotalDays -lt 30) { continue }
        if ($prompted -ge 5) { continue } # Çok sayıda aday varsa her bakımda en fazla beş soru göster.
        $active = @($app.ExeNames | ForEach-Object { Get-Process -Name $_ -ErrorAction SilentlyContinue } | Where-Object { $_ }).Count -gt 0
        if ($active) { Row 'Kaldırma sorusu' ("{0} şu anda açık, bu bakımda sorulmadı" -f $app.Name); continue }
        $prompted++
        $script:State.UnusedPrompts[$appKey] = (Get-Date).ToString('o')
        Save-State
        try {
            Add-Type -AssemblyName System.Windows.Forms -ErrorAction SilentlyContinue
            $text = "'$($app.Name)' uygulaması yaklaşık $([int]((Get-Date) - $app.LastUsed).TotalDays) gündür kullanılmamış görünüyor.`n`nKaldırma programını şimdi açmak ister misiniz?"
            $answer = [System.Windows.Forms.MessageBox]::Show($text, 'IdleCare · Kullanılmayan uygulama', [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Question)
            if ($answer -eq [System.Windows.Forms.DialogResult]::Yes) {
                Start-Process -FilePath $app.Uninstaller -ArgumentList $app.Arguments -ErrorAction Stop | Out-Null
                $removed++
                Row 'Kaldırma programı' ("{0} için başlatıldı" -f $app.Name)
                Add-UpdateHistory 'Kullanılmayan uygulama' $app.Name 'Kullanıcı onayıyla kaldırıcı açıldı' ("Son kullanım: {0:yyyy-MM-dd}" -f $app.LastUsed)
            } else {
                Row 'Kaldırma' ("{0} kullanıcı tarafından tutuldu" -f $app.Name)
            }
        } catch { Warn ("{0} kaldırma programı açılamadı: {1}" -f $app.Name, $_.Exception.Message) }
    }
    $text = if ($prompted -eq 0) { "{0} aday bulundu; son 30 günde sorulmuş veya bu bakımda soru sınırına ulaşıldı" -f $apps.Count }
             else { "{0} aday bulundu; {1} kaldırma sorusu gösterildi, {2} kaldırma programı açıldı" -f $apps.Count, $prompted, $removed }
    SumLine 'Kullanilmayanlar' $text
}

# --- 10. Adım: Windows Defender Tanım Güncellemesi ---
$script:DefIssues = @()

function Step-DefenderUpdate {
    $script:DefIssues = @()
    if (-not (Test-DownloadsAllowed 'Defender tanım güncellemesi')) { return }
    Update-MpSignature -ErrorAction Stop
    try {
        $mp = Get-MpComputerStatus -ErrorAction Stop
        Row 'Tanım sürümü' ("{0}  ({1:dd.MM.yyyy HH:mm})" -f $mp.AntivirusSignatureVersion, $mp.AntivirusSignatureLastUpdated)
        if ($mp.RealTimeProtectionEnabled) {
            Row 'Gerçek zamanlı koruma' 'açık'
        } else {
            Row 'Gerçek zamanlı koruma' 'KAPALI'
            Warn 'Defender gerçek zamanlı koruma kapalı'
            $script:DefIssues += 'gerçek zamanlı koruma kapalı'
        }
        $age = ((Get-Date) - $mp.AntivirusSignatureLastUpdated).TotalDays
        if ($age -gt 3) {
            Warn ("Defender virüs tanımları {0:N0} gün önceki" -f $age)
            $script:DefIssues += 'virüs tanımları eski'
        }
    } catch {
        Row 'Defender durumu' 'okunamadı'
    }
}

# --- 11. Adım: Windows Defender Hızlı Tarama ---
function Step-DefenderScan {
    $start = Get-Date
    $tick  = Get-Date
    $job = Start-MpScan -ScanType QuickScan -AsJob
    while ($job.State -eq 'Running') {
        if (Test-UserBack) {
            $mp = Get-MpCmdRun
            if ($mp) { & $mp -Cancel | Out-Null }
            Stop-Job $job -ErrorAction SilentlyContinue
            Remove-Job $job -Force -ErrorAction SilentlyContinue
            Detail "Kullanıcı döndüğü için Defender taraması iptal edildi, sonraki boşta kalışta tekrar denenecek"
            $script:Interrupted = $true
            return
        }
        if ($script:Manual -and (((Get-Date) - $tick).TotalSeconds -ge 20)) {
            $tick = Get-Date
            Write-Host ("             ... tarama sürüyor ({0})" -f (Format-Span ((Get-Date) - $start))) -ForegroundColor DarkGray
        }
        Start-Sleep -Seconds 5
    }
    $failed = ($job.State -eq 'Failed')
    Receive-Job $job -ErrorAction SilentlyContinue | Out-Null
    Remove-Job $job -Force -ErrorAction SilentlyContinue
    $dur = Format-Span ((Get-Date) - $start)
    if ($failed) {
        Row 'Hızlı tarama' 'tamamlanamadı'
        SumLine 'Defender' 'Defender taraması tamamlanamadı' $true
        return
    }
    $threats = 0
    try {
        $new = @(Get-MpThreatDetection -ErrorAction Stop | Where-Object { $_.InitialDetectionTime -ge $start })
        $threats = $new.Count
    } catch {}
    Row 'Hızlı tarama' ("bitti ({0}), {1} tehdit" -f $dur, $threats)
    if ($threats -gt 0) {
        Warn "Defender $threats tehdit tespit etti; Windows Güvenliği > Koruma geçmişi bölümüne bakın"
        SumLine 'Defender' ("Defender {0} tehdit buldu!" -f $threats) $true
    } elseif (@($script:DefIssues).Count -gt 0) {
        SumLine 'Defender' ('Defender: ' + (@($script:DefIssues) -join ', ')) $true
    } else {
        SumLine 'Defender' ("Defender: tarama temiz ({0})" -f $dur)
    }
}

function Invoke-DefenderFullScan {
    Add-Type -AssemblyName System.Windows.Forms
    if (-not (Test-Admin)) {
        [void][System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText 'Defender tam taraması için IdleCare''i Yönetici olarak başlat.'), (ConvertTo-IdleCareLocalizedUiText 'Yönetici izni gerekli'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        return
    }
    if (-not (Enter-Mutex $script:MaintMutex 0)) {
        [void][System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText 'Bakım veya başka bir tarama çalışıyor. Tam taramayı işlem bittikten sonra başlat.'), 'IdleCare', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        return
    }

    $job = $null
    $script:Manual = $true
    $script:StepStarted = Get-Date
    $startedAt = $script:StepStarted
    try {
        $answer = [System.Windows.Forms.MessageBox]::Show(
            (ConvertTo-IdleCareLocalizedUiText 'Microsoft Defender tüm dosyaları ve çalışan programları tarayacak. Tarama uzun sürebilir ve bilgisayarı yavaşlatabilir. İzleme sekmesindeki “Bakımı İptal Et” düğmesiyle durdurabilirsin. Başlatılsın mı?'),
            (ConvertTo-IdleCareLocalizedUiText 'IdleCare · Defender Tam Tarama'),
            [System.Windows.Forms.MessageBoxButtons]::YesNo,
            [System.Windows.Forms.MessageBoxIcon]::Warning
        )
        if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { return }

        Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
        Write-Rule 'İsteğe bağlı Defender tam taraması'
        Write-Log 'Defender tam taraması başlatılıyor' 'step'
        Set-Status 'Bakim' 'Defender tam taraması başlatılıyor' 'Başlatılıyor' 'DefenderFullScan'
        $job = Start-MpScan -ScanType FullScan -AsJob -ErrorAction Stop
        $lastUpdate = Get-Date
        $cancelled = $false
        while ($job.State -eq 'Running') {
            if (Test-CancelRequested) {
                $mp = Get-MpCmdRun
                if ($mp) { try { & $mp -Cancel | Out-Null } catch {} }
                Stop-Job $job -ErrorAction SilentlyContinue
                $cancelled = $true
                break
            }
            $elapsed = Format-Span ((Get-Date) - $startedAt)
            Set-Status 'Bakim' 'Defender tam taraması sürüyor' ("Çalışma süresi: $elapsed · iptal için İzleme sekmesini kullan") 'DefenderFullScan'
            if (((Get-Date) - $lastUpdate).TotalSeconds -ge 30) {
                Write-Log ("Defender tam taraması sürüyor ({0})" -f $elapsed) 'detail'
                $lastUpdate = Get-Date
            }
            Start-Sleep -Seconds 5
        }

        $failed = ($job.State -eq 'Failed')
        Receive-Job $job -ErrorAction SilentlyContinue | Out-Null
        Remove-Job $job -Force -ErrorAction SilentlyContinue
        $job = $null
        if ($cancelled) {
            Write-Log 'Defender tam taraması kullanıcı tarafından iptal edildi' 'warn'
            Set-Status 'Bekliyor' '' 'Defender tam taraması iptal edildi'
            return
        }
        if ($failed) { throw 'Defender tam taraması tamamlanamadı. Windows Güvenliği durumunu kontrol et.' }

        $detections = @()
        try { $detections = @(Get-MpThreatDetection -ErrorAction Stop | Where-Object { $_.InitialDetectionTime -ge $startedAt }) } catch {}
        $duration = Format-Span ((Get-Date) - $startedAt)
        if ($detections.Count -gt 0) {
            $message = ConvertTo-IdleCareLocalizedUiText ("Tam tarama bitti ($duration). Tarama sırasında $($detections.Count) tehdit tespiti kaydedildi. Ayrıntılar için Windows Güvenliği > Koruma geçmişi bölümüne bak.")
            Write-Log ("Defender tam taraması bitti; {0} tespit ({1})" -f $detections.Count, $duration) 'warn'
            Set-Status 'Bekliyor' '' ("Defender tam taraması bitti · {0} tespit" -f $detections.Count)
            [void][System.Windows.Forms.MessageBox]::Show($message, (ConvertTo-IdleCareLocalizedUiText 'IdleCare · Tarama Sonucu'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Warning)
        } else {
            $message = ConvertTo-IdleCareLocalizedUiText ("Defender tam taraması tamamlandı ($duration). Yeni tehdit tespiti kaydedilmedi.")
            Write-Log ("Defender tam taraması tamamlandı ({0}); yeni tespit yok" -f $duration) 'step'
            Set-Status 'Bekliyor' '' 'Defender tam taraması tamamlandı · yeni tespit yok'
            [void][System.Windows.Forms.MessageBox]::Show($message, (ConvertTo-IdleCareLocalizedUiText 'IdleCare · Tarama Sonucu'), [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        }
    } catch {
        $message = $_.Exception.Message
        Write-Log ("Defender tam taraması başarısız: {0}" -f $message) 'warn'
        Set-Status 'Bekliyor' '' 'Defender tam taraması başlatılamadı veya tamamlanamadı'
        [void][System.Windows.Forms.MessageBox]::Show("Defender tam taraması tamamlanamadı:`r`n$message", 'IdleCare · Tarama Hatası', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error)
    } finally {
        if ($job) { Stop-Job $job -ErrorAction SilentlyContinue; Remove-Job $job -Force -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
        $script:StepStarted = $null
        Exit-Mutex $script:MaintMutex
    }
}

# --- 12. Adım: DISM Eski Windows Bileşenleri Temizliği (/StartComponentCleanup + /ResetBase) ---
function Step-Heavy {
    $cfg = $script:Cfg
    Detail "Windows bileşen deposu taranıyor..."
    $scanOk = $false
    $scanError = ''
    try {
        $r = Repair-WindowsImage -Online -ScanHealth -ErrorAction Stop
        $health = "$($r.ImageHealthState)"
        $scanOk = @('Healthy', 'Repairable', 'NonRepairable') -contains $health
        if (-not $scanOk) { $scanError = "Beklenmeyen DISM durumu: $health" }
    } catch {
        $health = 'Bilinmiyor'
        $scanError = $_.Exception.Message
    }
    Row 'Bileşen deposu durumu' $health
    if (-not $scanOk) {
        Warn ("Windows bileşen deposu taraması başarısız; DISM temizliği atlandı: {0}" -f $scanError)
        Row 'Eski bileşen temizliği' 'atlandı: sağlık taraması sonucu doğrulanamadı'
        SumLine 'Agir' 'Windows bileşen deposu taraması başarısız; ayrıntı logda' $true
        $script:State.LastHeavy = Get-Date
        return
    }

    $bad = ($health -ne 'Healthy')
    if ($bad) {
        Warn "Windows bileşen deposunda sorun tespit edildi ($health); otomatik temizlik atlandı"
        Row 'Eski bileşen temizliği' 'atlandı: bileşen deposu onarılabilir durumda değil'
        SumLine 'Agir' "Windows bileşen deposu: $health; DISM RestoreHealth ve SFC taraması önerilir" $true
        $script:State.LastHeavy = Get-Date
        return
    }

    $freedTxt = ''
    $cleanupOk = $true
    if ($cfg.EskiBilesenleriTemizle) {
        $before = $null
        try { $before = (Get-Volume -DriveLetter C -ErrorAction Stop).SizeRemaining } catch {}
        $reset = [bool]$cfg.ResetBase
        if ($reset) {
            Warn 'ResetBase açık: eski Windows güncellemeleri kaldırılamaz; bu ayar sonraki ağır bakımda da etkin kalacak'
            Row 'ResetBase' 'ayar açık; DISM eski güncelleme bileşenlerini kalıcı olarak kaldıracak'
        }

        Detail "DISM ile eski bileşenler temizleniyor (bu işlem birkaç dakika sürebilir)..."
        try {
            if ($reset) {
                $p = Start-Process -FilePath "dism.exe" -ArgumentList "/Online /Cleanup-Image /StartComponentCleanup /ResetBase /Quiet" -Wait -NoNewWindow -PassThru
                if ($p.ExitCode -ne 0) { throw "DISM çıkış kodu: $($p.ExitCode)" }
                Row 'Eski bileşen temizliği' 'yapıldı (DISM /StartComponentCleanup + /ResetBase)'
                Row 'ResetBase' 'ayar açık olduğu için çalıştı; sonraki ağır bakımda da açık kalacak'
            } else {
                $p = Start-Process -FilePath "dism.exe" -ArgumentList "/Online /Cleanup-Image /StartComponentCleanup /Quiet" -Wait -NoNewWindow -PassThru
                if ($p.ExitCode -ne 0) { throw "DISM çıkış kodu: $($p.ExitCode)" }
                Row 'Eski bileşen temizliği' 'yapıldı (DISM /StartComponentCleanup)'
            }
        } catch {
            $cleanupOk = $false
            Warn ("DISM bileşen temizliği başarısız: " + $_.Exception.Message)
            Row 'Eski bileşen temizliği' 'başarısız; ayrıntı logda'
        }

        if ($null -ne $before) {
            try {
                $after = (Get-Volume -DriveLetter C -ErrorAction Stop).SizeRemaining
                $diff = $after - $before
                if ($diff -gt 0) {
                    $freedTxt = (', {0} yer açıldı' -f (Format-Size $diff))
                    Row 'Açılan alan' (Format-Size $diff)
                }
            } catch {}
        }
    } else {
        Row 'Eski bileşen temizliği' 'ayarlardan kapalı'
    }

    $script:State.LastHeavy = Get-Date
    if (-not $cleanupOk) {
        SumLine 'Agir' 'Windows bileşen deposu tarandı, DISM temizliği başarısız oldu' $true
    } else {
        SumLine 'Agir' ('Windows bileşen deposu temizlendi' + $freedTxt)
    }
}

function Invoke-SystemRepair {
    Add-Type -AssemblyName System.Windows.Forms
    $answer = [System.Windows.Forms.MessageBox]::Show(
        'Tamir işlemi önce geri yükleme noktası oluşturmaya çalışır; ardından DISM /RestoreHealth, SFC /scannow ve C: sürücüsünde CHKDSK /scan çevrimiçi kontrolü çalıştırır. Disk kontrolü tarama yapar, diski çevrimdışı onarmaz. İşlem uzun sürebilir ve DISM Windows Update üzerinden dosya indirebilir. Yalnızca Windows''ta sorun varsa devam et; açık çalışmalarını kaydet ve dizüstü bilgisayarı prize tak.',
        'IdleCare · Tamir',
        [System.Windows.Forms.MessageBoxButtons]::YesNo,
        [System.Windows.Forms.MessageBoxIcon]::Warning
    )
    if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { return }
    if (-not (Test-Admin)) {
        [void][System.Windows.Forms.MessageBox]::Show('Sistem onarımı için IdleCare''i Yönetici olarak başlat.', 'Yönetici izni gerekli', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        return
    }
    if (-not (Enter-Mutex $script:MaintMutex 0)) {
        [void][System.Windows.Forms.MessageBox]::Show('Bakım zaten çalışıyor. Bakım bittikten sonra yeniden dene.', 'IdleCare', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        return
    }

    $script:Manual = $true
    try {
        Write-Rule 'İsteğe bağlı Windows tamiri'
        try {
            Enable-ComputerRestore -Drive 'C:\' -ErrorAction SilentlyContinue
            Checkpoint-Computer -Description ("IdleCare Tamir " + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')) -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
            Write-Log 'Tamir öncesi sistem geri yükleme noktası oluşturuldu' 'step'
            $restoreRetention = Invoke-RestorePointRetention
            if (@($restoreRetention.Removed).Count -gt 0) {
                Write-Log ("Geri yükleme saklama kuralıyla {0} nokta silindi" -f @($restoreRetention.Removed).Count) 'step'
            }
        } catch {
            Write-Log ("Tamir öncesi geri yükleme noktası oluşturulamadı; tamire devam ediliyor: " + $_.Exception.Message) 'warn'
        }
        Write-Log 'DISM /RestoreHealth başlatıldı' 'step'
        $dism = Repair-WindowsImage -Online -RestoreHealth -Verbose -ErrorAction Stop
        $dismHealth = [string]$dism.ImageHealthState
        Raw ("DISM RestoreHealth sonucu: " + ($dism | ConvertTo-Json -Compress -Depth 4))
        if ($dismHealth -ne 'Healthy') {
            throw "DISM onarımı tamamlandı ancak bileşen deposu durumu '$dismHealth'. SFC çalıştırılmadı."
        }

        Write-Log 'DISM onarımı başarılı; SFC /scannow başlatıldı' 'step'
        $sfcLines = New-Object 'System.Collections.Generic.List[string]'
        & sfc.exe /scannow 2>&1 | ForEach-Object {
            $line = [string]$_
            [void]$sfcLines.Add($line)
            Raw ("SFC: " + $line)
            Write-Host $line
        }
        $sfcExitCode = $LASTEXITCODE
        $sfcText = $sfcLines -join "`n"
        $sfcUnrepaired = $sfcText -match '(?i)(unable to fix|could not repair|could not perform|corrupt files but|onar[ıi]lamad[ıi]|onar[ıi]mad[ıi]|iste[ğk]i ger[cç]ekle[sş]tiremedi)'
        if ($sfcExitCode -eq 0 -and -not $sfcUnrepaired) {
            Write-Log 'DISM ve SFC onarımı tamamlandı' 'step'
        } else {
            Warn ("SFC /scannow onarımı tamamlayamadı veya hata verdi; çıkış kodu: $sfcExitCode")
        }

        $chkdskExitCode = -1
        try {
            Write-Log 'C: üzerinde CHKDSK /scan çevrimiçi taraması başlatıldı' 'step'
            $chkdskPath = Join-Path $env:WINDIR 'System32\chkdsk.exe'
            & $chkdskPath 'C:' '/scan' 2>&1 | ForEach-Object {
                $line = [string]$_
                Raw ("CHKDSK: " + $line)
                Write-Host $line
            }
            $chkdskExitCode = $LASTEXITCODE
            if ($chkdskExitCode -eq 0) { Write-Log 'CHKDSK /scan tamamlandı; çevrimiçi tarama hata kodu vermedi' 'step' }
            else { Warn ("CHKDSK /scan tarama sonucu için ayrinti.log dosyasını kontrol et; çıkış kodu: $chkdskExitCode") }
        } catch {
            Warn ("CHKDSK /scan çalıştırılamadı: " + $_.Exception.Message)
        }

        if ($sfcExitCode -eq 0 -and -not $sfcUnrepaired -and $chkdskExitCode -eq 0) {
            [void][System.Windows.Forms.MessageBox]::Show('DISM ve SFC tamamlandı; C: çevrimiçi disk taraması da hata kodu vermedi. Ayrıntılar ayrinti.log dosyasına yazıldı.', 'IdleCare · Tamir tamamlandı', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Information)
        } else {
            [void][System.Windows.Forms.MessageBox]::Show("DISM tamamlandı; ancak SFC veya disk taramasında incelenmesi gereken bir sonuç var (SFC: $sfcExitCode, disk: $chkdskExitCode). CBS.log ve ayrinti.log dosyalarını kontrol et.", 'IdleCare · Tamir sonucu', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Warning)
        }
    } catch {
        $message = $_.Exception.Message
        Raw ("Sistem onarımı başarısız: " + $message)
        Write-Log ("Sistem onarımı başarısız: " + $message) 'warn'
        [void][System.Windows.Forms.MessageBox]::Show("Sistem onarımı tamamlanamadı:`r`n$message`r`n`r`nAyrıntılar ayrinti.log dosyasına yazıldı.", 'IdleCare · Onarım başarısız', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error)
    } finally {
        Exit-Mutex $script:MaintMutex
    }
}

# ================= TAHMİNİ KALAN ZAMAN HESAPLAMA =================
function Get-ExpectedDuration([string]$stepName) {
    if ($script:State.StepDurations -and $script:State.StepDurations.ContainsKey($stepName)) {
        $hist = [double]$script:State.StepDurations[$stepName]
        if ($hist -ge 3 -and $hist -le 3600) { return $hist }
    }
    switch ($stepName) {
        'Temp'             { return 5 }
        'Indirilenler'     { return 3 }
        'Onbellek'         { return 10 }
        'Disk'             { return 5 }
        'Olaylar'          { return 3 }
        'GeriYukleme'      { return 25 }
        'WinUpdate'        { return 45 }
        'Suruculer'        { return 30 }
        'Uygulamalar'      { return 70 }
        'Kullanilmayanlar' { return 6 }
        'DefenderGuncelle' { return 12 }
        'DefenderTarama'   { return 85 }
        'AgirIsler'        { return 150 }
        default            { return 20 }
    }
}

function Get-EstimatedRemainingSeconds($currentStepName, [datetime]$currentStepStarted, $allSteps, $doneSteps) {
    $totalRemaining = 0
    foreach ($s in $allSteps) {
        $exp = Get-ExpectedDuration $s.Name
        if ($doneSteps -contains $s.Name) {
            continue
        }
        if ($s.Name -eq $currentStepName) {
            $elapsed = ((Get-Date) - $currentStepStarted).TotalSeconds
            $stepRem = [math]::Max(4, ($exp - $elapsed))
            $totalRemaining += $stepRem
        } else {
            $totalRemaining += $exp
        }
    }
    return [int][math]::Round($totalRemaining)
}

# ================= Anlık Durum (durum.json) =================
function Set-Status([string]$Phase, [string]$Step = '', [string]$Info = '', [string]$Name = '', [double]$IdleMin = -1, [int]$NeedMin = 0, [int]$EstSec = 0) {
    try {
        $file = if ($script:Manual) { 'durum-elle.json' } else { 'durum.json' }
        $started = $null
        if ($script:StepStarted) { $started = $script:StepStarted.ToString('o') }
        $estTxt = ''
        $estEnd = ''
        if ($EstSec -gt 0) {
            $estTxt = Format-Span ([TimeSpan]::FromSeconds($EstSec))
            $estEnd = (Get-Date).AddSeconds($EstSec).ToString('HH:mm')
        }
        [ordered]@{
            Phase          = $Phase
            Step           = $Step
            StepName       = $Name
            Info           = $Info
            IdleMin        = $IdleMin
            NeedMin        = $NeedMin
            StepStarted    = $started
            EstSec         = $EstSec
            EstText        = $estTxt
            EstEndTime     = $estEnd
            Updated        = (Get-Date).ToString('o')
            Pid            = $PID
            Manual         = [bool]$script:Manual
        } | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $StateDir $file) -Encoding UTF8
    } catch {}
}

function Get-Bar([double]$frac, [int]$width = 24) {
    $f = [math]::Max(0, [math]::Min(1, $frac))
    $n = [int][math]::Round($f * $width)
    return (('█' * $n) + ('░' * ($width - $n)))
}

function Read-StatusFile([string]$name) {
    $p = Join-Path $StateDir $name
    if (-not (Test-Path $p)) { return $null }
    for ($i = 0; $i -lt 2; $i++) {
        try { return (Get-Content -Path $p -Raw -ErrorAction Stop | ConvertFrom-Json) } catch { Start-Sleep -Milliseconds 60 }
    }
    return $null
}

function New-Frame { $script:Frame = New-Object System.Collections.Generic.List[object] }
function Seg([string]$t, [string]$c = 'Gray') { return @{ T = $t; C = $c } }
function Add-Line { [void]$script:Frame.Add([object[]]@($args)) }

function Write-Frame([bool]$Live) {
    if ($script:CaptureFrame) { return }
    $w = 100; $h = 42
    try { $w = $Host.UI.RawUI.WindowSize.Width; $h = $Host.UI.RawUI.WindowSize.Height } catch {}
    if ($Live) {
        try { $Host.UI.RawUI.CursorPosition = $script:Origin } catch { Clear-Host }
    }
    $n = 0
    foreach ($line in $script:Frame) {
        if ($Live -and $n -ge ($h - 2)) { break }
        $used = 0
        foreach ($seg in $line) {
            $txt = [string]$seg.T
            if ($Live) {
                $room = $w - 1 - $used
                if ($room -le 0) { break }
                if ($txt.Length -gt $room) { $txt = $txt.Substring(0, [math]::Max(0, $room - 1)) + '…' }
            }
            Write-Host $txt -NoNewline -ForegroundColor $seg.C
            $used += $txt.Length
        }
        if ($Live) { Write-Host (' ' * [math]::Max(0, $w - 1 - $used)) } else { Write-Host '' }
        $n++
    }
    if ($Live) {
        while ($n -lt ($h - 2)) { Write-Host (' ' * ($w - 1)); $n++ }
        try { $Host.UI.RawUI.CursorPosition = $script:Origin } catch {}
    }
}

function Show-Status([bool]$Live = $false) {
    if (($null -eq $script:UiCacheAt) -or (((Get-Date) - $script:UiCacheAt).TotalSeconds -ge 5)) {
        $script:UiCfg     = Get-Config
        $script:UiTask    = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
        $script:UiCacheAt = Get-Date
    }
    $cfg  = $script:UiCfg
    $st   = Get-State
    $now  = Get-Date
    $task = $script:UiTask
    $bg   = Read-StatusFile 'durum.json'
    $man  = Read-StatusFile 'durum-elle.json'
    $restart = Read-StatusFile 'restart.json'
    $done = @($st.Done)

    $active = $null
    foreach ($d in @($man, $bg)) {
        if ($d -and $d.Phase -eq 'Bakim' -and $d.Pid -and (Get-Process -Id $d.Pid -ErrorAction SilentlyContinue)) { $active = $d; break }
    }

    New-Frame
    Add-Line (Seg 'IdleCare  ' 'Cyan') (Seg '• Bilgisayar Bakım & Güncelleme Sistemi' 'White') (Seg ("   {0:HH:mm:ss}" -f $now) 'DarkGray')
    Add-Line (Seg ('─' * 64) 'DarkGray')

    # Arka plan görevi
    if (-not $task) {
        if (Test-Admin) {
            Add-Line (Seg 'Arka plan    : ' 'Gray') (Seg 'KURULU DEĞİL  (Yönetici PowerShell: IdleCare.ps1 -Install)' 'Red')
        } else {
            Add-Line (Seg 'Arka plan    : ' 'Gray') (Seg 'okunamadı (Yönetici izni gerekli)' 'Yellow')
        }
    } elseif ("$($task.State)" -eq 'Running') {
        Add-Line (Seg 'Arka plan    : ' 'Gray') (Seg '● Çalışıyor, bilgisayarı izliyor' 'Green')
    } else {
        Add-Line (Seg 'Arka plan    : ' 'Gray') (Seg ("ÇALIŞMIYOR ({0})  Başlat: Start-ScheduledTask IdleCare" -f $task.State) 'Red')
    }

    # Ağır işler kontrolü
    $heavyDue = $false
    if ($cfg.HaftalikAgirIsler) {
        if ((($now - $st.LastHeavy).TotalDays -ge 7) -or ($done -contains 'AgirIsler')) { $heavyDue = $true }
    }
    $defs = @(Get-StepDefs $heavyDue)

    # Durum & Tahmini Kalan Süre
    if ($active) {
        $kind = if ($active.Manual) { 'elle başlatıldı' } else { 'otomatik başlatıldı' }
        Add-Line (Seg 'Durum        : ' 'Gray') (Seg ("▶ BAKIM ÇALIŞIYOR ({0})" -f $kind) 'Green')

        # Dinamik Tahmini Kalan Süre ve Bitiş Saati
        $stepStart = $now
        if ($active.StepStarted) { try { $stepStart = [datetime]$active.StepStarted } catch {} }
        $remSec = Get-EstimatedRemainingSeconds $active.StepName $stepStart $defs $done
        $remSpan = Format-Span ([TimeSpan]::FromSeconds($remSec))
        $endEst  = (Get-Date).AddSeconds($remSec).ToString('HH:mm')
        $pct = [int][math]::Round((100.0 * $done.Count) / [math]::Max(1, $defs.Count))

        Add-Line (Seg 'İlerleme     : ' 'Gray') (Seg ('[' + (Get-Bar ($pct / 100.0) 24) + ']') 'Cyan') (Seg (" %{0}  ({1}/{2} adım)" -f $pct, $done.Count, $defs.Count) 'White')
        Add-Line (Seg 'Kalan Süre   : ' 'Gray') (Seg ("~{0}" -f $remSpan) 'Yellow') (Seg ("   (Tahmini bitiş: {0})" -f $endEst) 'Cyan')
        if ($active.Step) { Add-Line (Seg 'Aktif Adım   : ' 'Gray') (Seg $active.Step 'White') }
    } else {
        Add-Line (Seg 'Durum        : ' 'Gray') (Seg '○ Bekliyor' 'Yellow')
        $info = 'bilgi bekleniyor'
        if ($bg -and $bg.Info) { $info = $bg.Info }
        Add-Line (Seg '             : ' 'Gray') (Seg $info 'DarkGray')
        if ($bg -and $bg.NeedMin -gt 0 -and $bg.IdleMin -ge 0) {
            $idleNow = [double]$bg.IdleMin
            if ($bg.Updated) {
                $ageIdle = ($now - [datetime]$bg.Updated).TotalSeconds
                if ($ageIdle -ge 0 -and $ageIdle -lt 15) { $idleNow += ($ageIdle / 60) }
            }
            $idleNow = [math]::Min($idleNow, [double]$bg.NeedMin)
            Add-Line (Seg 'Hareketsiz   : ' 'Gray') (Seg ('[' + (Get-Bar ($idleNow / $bg.NeedMin) 24) + ']') 'Cyan') (Seg (" {0:N1} / {1} dk" -f $idleNow, $bg.NeedMin) 'Gray')
        }
    }

    if ($restart -and $restart.Pid -and (Get-Process -Id $restart.Pid -ErrorAction SilentlyContinue)) {
        if ($restart.Phase -eq 'RestartCountdown' -and $restart.Until) {
            $left = [math]::Max(0, (([datetime]$restart.Until) - $now).TotalSeconds)
            Add-Line (Seg 'Yeniden başlatma: ' 'Yellow') (Seg ("boşta · {0} dk {1} sn kaldı (İzleme'den iptal edilebilir)" -f [int][math]::Floor($left / 60), [int]($left % 60)) 'Yellow')
        } else {
            Add-Line (Seg 'Yeniden başlatma: ' 'Yellow') (Seg 'güncelleme istedi; bilgisayarın boşta kalması bekleniyor (iptal edilebilir)' 'Yellow')
        }
    }

    # Son / Sonraki Bakım
    if ($st.LastRun -gt [datetime]::MinValue) {
        $next = $st.LastRun.AddHours([int]$cfg.BakimAraligiSaat)
        Add-Line (Seg 'Son bakım    : ' 'Gray') (Seg ("{0:dd.MM.yyyy HH:mm}   ({1} önce)" -f $st.LastRun, (Format-Span ($now - $st.LastRun))) 'White')
        if ($next -gt $now) {
            Add-Line (Seg 'Sonraki      : ' 'Gray') (Seg ("en erken {0:dd.MM.yyyy HH:mm}   ({1} sonra)" -f $next, (Format-Span ($next - $now))) 'White')
        } else {
            Add-Line (Seg 'Sonraki      : ' 'Gray') (Seg 'zamanı geldi, bilgisayar boşta kalınca başlar' 'Yellow')
        }
    } else {
        Add-Line (Seg 'Son bakım    : ' 'Gray') (Seg 'henüz tamamlanmadı' 'Yellow')
    }

    # Adım Listesi
    $inCycle = ($null -ne $active) -or ($done.Count -gt 0)
    if ($inCycle) {
        Add-Line
        Add-Line (Seg 'Adımlar' 'Cyan')
        foreach ($d in $defs) {
            if ($done -contains $d.Name) {
                Add-Line (Seg '  [x] ' 'Green') (Seg $d.Short 'Gray')
            } elseif ($active -and $active.StepName -eq $d.Name) {
                $el = ''
                if ($active.StepStarted) { $el = '  (' + (Format-Span ($now - [datetime]$active.StepStarted)) + ')' }
                Add-Line (Seg '  [>] ' 'Cyan') (Seg $d.Short 'White') (Seg $el 'Yellow')
            } else {
                Add-Line (Seg '  [ ] ' 'DarkGray') (Seg $d.Short 'DarkGray')
            }
        }
    }

    # Sonuçlar
    $items = @(Get-SummaryItems $st)
    if ($items.Count -gt 0) {
        Add-Line
        if ($inCycle) { Add-Line (Seg 'Bu bakımın sonuçları' 'Cyan') } else { Add-Line (Seg 'Son bakımın sonuçları' 'Cyan') }
        foreach ($it in $items) {
            if ($it.Warn) { Add-Line (Seg '  ! ' 'Yellow') (Seg $it.Text 'Yellow') }
            else          { Add-Line (Seg '  ✓ ' 'Green') (Seg $it.Text 'Gray') }
        }
    }

    # Son Olay Günlüğü Satırları
    Add-Line
    Add-Line (Seg 'Son olaylar' 'Cyan')
    if (Test-Path $Log) {
        $ev = @(Get-Content -Path $Log -Tail 60 -Encoding UTF8 | Where-Object { $_ -match '^\d{2}:\d{2}:\d{2}  ' } | Select-Object -Last 5)
        foreach ($e in $ev) { Add-Line (Seg ('  ' + $e) 'DarkGray') }
    }

    if ($Live) {
        Add-Line
        Add-Line (Seg ("q: çıkış   r: yenile   +/-: hız ({0} sn)" -f $script:RefreshSec) 'DarkGray')
    }

    Write-Frame $Live
}

function Get-StatusText {
    $now = Get-Date; $cfg = Get-Config; $st = Get-State
    $bg = Read-StatusFile 'durum.json'; $man = Read-StatusFile 'durum-elle.json'; $active = $null
    foreach ($d in @($man, $bg)) { if ($d -and $d.Phase -eq 'Bakim' -and $d.Pid -and (Get-Process -Id $d.Pid -ErrorAction SilentlyContinue)) { $active = $d; break } }
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add(('IdleCare İzleme    {0:dd.MM.yyyy HH:mm:ss}' -f $now)); $lines.Add(('─' * 64))
    if ($active) {
        $done = @($st.Done); $heavy = $cfg.HaftalikAgirIsler -and ((($now - $st.LastHeavy).TotalDays -ge 7) -or ($done -contains 'AgirIsler'))
        $defs = @(Get-StepDefs $heavy); $start = $now
        if ($active.StepStarted) { try { $start = [datetime]$active.StepStarted } catch {} }
        $rem = Get-EstimatedRemainingSeconds $active.StepName $start $defs $done
        $lines.Add(('Durum: Bakım çalışıyor ({0})' -f $(if ($active.Manual) { 'elle başlatıldı' } else { 'otomatik başlatıldı' })))
        $lines.Add(('İlerleme: {0}/{1} adım' -f $done.Count, $defs.Count))
        $lines.Add(('Tahmini kalan süre: ~{0} | Tahmini bitiş: {1:HH:mm}' -f (Format-Span ([TimeSpan]::FromSeconds($rem))), $now.AddSeconds($rem)))
        if ($active.Step) { $lines.Add(('Aktif adım: {0}' -f $active.Step)) }
    } else {
        $info = if ($bg -and $bg.Info) { $bg.Info } else { 'Bilgi bekleniyor' }
        $lines.Add('Durum: Bekliyor'); $lines.Add(('Açıklama: {0}' -f $info))
        if ($bg -and $bg.NeedMin -gt 0 -and $bg.IdleMin -ge 0) {
            $idle = [double]$bg.IdleMin
            if ($bg.Updated) { $age = ($now - [datetime]$bg.Updated).TotalSeconds; if ($age -ge 0 -and $age -lt 15) { $idle += $age / 60 } }
            $left = [math]::Max(0, [double]$bg.NeedMin - $idle)
            $lines.Add(('Boşta kalma: {0:N1}/{1} dk | Koşul için kalan: {2}' -f [math]::Min($idle, [double]$bg.NeedMin), $bg.NeedMin, (Format-Span ([TimeSpan]::FromMinutes($left)))))
        }
        if ($st.LastRun -gt [datetime]::MinValue) {
            $next = $st.LastRun.AddHours([int]$cfg.BakimAraligiSaat); $lines.Add(('Son bakım: {0:dd.MM.yyyy HH:mm}' -f $st.LastRun))
            if ($next -gt $now) { $lines.Add(('Sonraki bakım: {0:dd.MM.yyyy HH:mm} ({1} kaldı)' -f $next, (Format-Span ($next - $now)))) } else { $lines.Add('Bakım zamanı geldi; bilgisayar boşta kalınca başlayacak.') }
        } else { $lines.Add('Son bakım: henüz tamamlanmadı') }
    }
    $lines.Add(''); $lines.Add('Her 2 saniyede yenilenir; tahmin ilerlemeye göre tekrar hesaplanır.')
    return ($lines -join [Environment]::NewLine)
}

# ================= Özet Dosyası (son-ozet.txt) =================
function Get-SummaryItems($st) {
    $order = @('GeriYukleme', 'Temp', 'Indirilenler', 'Onbellek', 'Disk', 'PilSagligi', 'Sistem', 'Olaylar', 'WinUpdate', 'Suruculer', 'Uygulamalar', 'Kullanilmayanlar', 'Defender', 'Agir', 'SaglikEgilimi', 'SaglikGecmisi')
    $items = @()
    foreach ($line in @($st.Summary)) {
        if (-not $line) { continue }
        $p = "$line" -split '\|', 3
        if ($p.Count -lt 3) { continue }
        $idx = [array]::IndexOf($order, $p[0])
        if ($idx -lt 0) { $idx = 99 }
        $items += [pscustomobject]@{ Key = $p[0]; Warn = ($p[1] -eq 'W'); Text = $p[2]; Order = $idx }
    }
    return @($items | Sort-Object Order)
}

function Write-Summary {
    $st  = $script:State
    $dur = ''
    if ($script:MaintStart) { $dur = ' · ' + (Format-Span ((Get-Date) - $script:MaintStart)) }
    $lines = @("IdleCare · " + (Get-Date).ToString('dd.MM.yyyy HH:mm') + $dur)
    foreach ($it in (Get-SummaryItems $st)) {
        if ($it.Warn) { $lines += ("! " + $it.Text) } else { $lines += ("✓ " + $it.Text) }
    }
    try { $lines | Set-Content -Path (Join-Path $LogDir "son-ozet.txt") -Encoding UTF8 } catch {}
}

function Export-MaintenanceReport([string]$Path) {
    $nl = [Environment]::NewLine
    $cfg = Get-Config
    $state = Get-State
    $exportedAt = Get-Date
    $osName = 'Windows bilgisi okunamadı'
    $osBuild = '—'
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $osName = [string]$os.Caption
        $osBuild = '{0} ({1})' -f $os.Version, $os.BuildNumber
    } catch {}

    $languageName = switch ([string]$cfg.Language) {
        'tr-TR' { 'Türkçe dili' }
        'en-US' { 'İngilizce (ABD)' }
        'ru-RU' { 'Rusça' }
        default { 'İngilizce (Birleşik Krallık)' }
    }
    $autoApps = if ($cfg.UygulamalariOtomatikGuncelle) { 'Açık' } else { 'Kapalı' }
    $meteredGuard = if ($cfg.OlculuAgKontrolu) { 'Açık' } else { 'Kapalı' }
    $windowsMode = switch ([string]$cfg.WindowsGuncelle) { 'kur' { 'Otomatik İndir ve Kur' } 'listele' { 'Sadece Listele' } default { 'Kapalı' } }
    $driverMode = switch ([string]$cfg.SurucuGuncelle) { 'kur' { 'Otomatik İndir ve Kur' } 'listele' { 'Sadece Listele' } default { 'Kapalı' } }
    $systemLines = @(
        ('{0}: {1}' -f 'Dışa aktarma zamanı', $exportedAt.ToString('yyyy-MM-dd HH:mm:ss zzz'))
        ('{0}: {1}' -f 'IdleCare sürümü', $AppVersion)
        ('{0}: {1}' -f 'Bilgisayar', $env:COMPUTERNAME)
        ('{0}: {1}' -f 'Windows sürümü', $osName)
        ('{0}: {1}' -f 'Derleme', $osBuild)
        ('{0}: {1}' -f 'Mimari', $env:PROCESSOR_ARCHITECTURE)
        ('{0}: {1}' -f 'Arayüz dili', (ConvertTo-IdleCareLocalizedUiText $languageName))
        ('{0}: {1} dakika' -f 'Boşta kalma eşiği', [int]$cfg.BostaDakika)
        ('{0}: {1} saat' -f 'Bakım aralığı', [int]$cfg.BakimAraligiSaat)
        ('{0}: {1}' -f 'Windows güncellemeleri', $windowsMode)
        ('{0}: {1}' -f 'Sürücü güncellemeleri', $driverMode)
        ('{0}: {1}' -f 'Otomatik uygulama güncellemesi', $autoApps)
        ('{0}: {1}' -f 'Ölçülü ağ koruması', $meteredGuard)
    )
    $systemLines = @($systemLines | ForEach-Object { ConvertTo-IdleCareLocalizedUiText ([string]$_) })

    $summaryPath = Join-Path $LogDir 'son-ozet.txt'
    $summaryLines = if (Test-Path -LiteralPath $summaryPath) {
        @(Get-Content -LiteralPath $summaryPath -Tail 200 -Encoding UTF8 -ErrorAction SilentlyContinue)
    } else { @('Henüz tamamlanmış bakım özeti bulunmuyor.') }
    $maintenanceLines = New-Object System.Collections.Generic.List[string]
    if ($state.LastRun -and ([datetime]$state.LastRun) -gt [datetime]::MinValue) {
        $maintenanceLines.Add(('Son bakım: {0:yyyy-MM-dd HH:mm:ss}' -f [datetime]$state.LastRun))
    } else { $maintenanceLines.Add('Son bakım: henüz tamamlanmadı') }
    if (@($state.Done).Count -gt 0) {
        $maintenanceLines.Add(('Tamamlanan adımlar: {0}' -f (@($state.Done) -join ', ')))
    }
    if (@($state.Warnings).Count -gt 0) {
        $maintenanceLines.Add('')
        $maintenanceLines.Add('Uyarılar:')
        foreach ($warning in @($state.Warnings | Select-Object -Last 100)) { $maintenanceLines.Add(('• ' + [string]$warning)) }
    }
    $maintenanceLines.Add('')
    $maintenanceLines.AddRange([string[]]$summaryLines)

    $updateHistoryPath = Join-Path $LogDir 'guncelleme-gecmisi.json'
    $updateLines = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $updateHistoryPath) {
        try {
            $history = @(Get-Content -LiteralPath $updateHistoryPath -Raw -Encoding UTF8 | ConvertFrom-Json)
            foreach ($entry in @($history | Sort-Object Date -Descending | Select-Object -First 100)) {
                $updateLines.Add(('[{0}] {1} | {2} | {3} | Kimlik: {4} | {5}' -f $entry.Date, $entry.Result, $entry.Source, $entry.Name, $entry.Id, $entry.Details))
            }
        } catch { $updateLines.Add(('Güncelleme geçmişi çözümlenemedi: ' + $_.Exception.Message)) }
    }
    if ($updateLines.Count -eq 0) { $updateLines.Add('Uygulama veya sürücü güncelleme kaydı bulunmuyor.') }
    $updateContent = @($updateLines | ForEach-Object { ConvertTo-IdleCareLocalizedUiText ([string]$_) }) -join $nl

    $healthLines = New-Object System.Collections.Generic.List[string]
    try {
        $healthRecords = @(Get-HealthHistory | Sort-Object CapturedAt -Descending | Select-Object -First 100)
        foreach ($record in $healthRecords) {
            $driveC = @($record.Volumes | Where-Object { $_.Drive -eq 'C' } | Select-Object -First 1)
            $freeGb = if ($driveC.Count -gt 0) { '{0:N1} GB' -f ([double]$driveC[0].FreeBytes / 1GB) } else { 'veri yok' }
            $battery = if ($null -ne $record.BatteryPercent) { '{0}%' -f [int]$record.BatteryPercent } else { 'veri yok' }
            $healthLines.Add(('[{0}] C: boş {1} | Pil {2} | Yeniden başlatma gerekli: {3} | Çalışma günü: {4} | Hata: {5} | Kritik: {6} | Ciddi olay: {7}' -f $record.CapturedAt, $freeGb, $battery, $record.RestartPending, $record.UptimeDays, $record.SystemErrors24h, $record.SystemCritical24h, $record.SeriousEvents24h))
        }
    } catch { $healthLines.Add(('Sağlık geçmişi okunamadı: ' + $_.Exception.Message)) }
    if ($healthLines.Count -eq 0) { $healthLines.Add('Henüz sağlık kaydı bulunmuyor.') }
    $maintenanceContent = @($maintenanceLines | ForEach-Object { ConvertTo-IdleCareLocalizedUiText ([string]$_) }) -join $nl
    $healthContent = @($healthLines | ForEach-Object { ConvertTo-IdleCareLocalizedUiText ([string]$_) }) -join $nl

    $sections = New-Object System.Collections.ArrayList
    [void]$sections.Add([pscustomobject]@{ Title = 'Sistem ve Ayarlar'; Content = ($systemLines -join $nl); Log = $false })
    [void]$sections.Add([pscustomobject]@{ Title = 'Son Bakım Özeti'; Content = $maintenanceContent; Log = $false })
    [void]$sections.Add([pscustomobject]@{ Title = 'Uygulama ve Sürücü Güncellemeleri'; Content = $updateContent; Log = $false })
    [void]$sections.Add([pscustomobject]@{ Title = 'Sağlık Kayıtları'; Content = $healthContent; Log = $false })

    $logFiles = @(
        [pscustomobject]@{ Title = 'Etkinlik Günlüğü · idlecare.log'; Path = $Log }
        [pscustomobject]@{ Title = 'Ayrıntı Günlüğü · ayrinti.log'; Path = $RawLog }
        [pscustomobject]@{ Title = 'Önceki Etkinlik Günlüğü'; Path = ($Log + '.eski') }
        [pscustomobject]@{ Title = 'Önceki Ayrıntı Günlüğü'; Path = ($RawLog + '.eski') }
    )
    foreach ($logFile in $logFiles) {
        if (-not (Test-Path -LiteralPath $logFile.Path)) { continue }
        try {
            $logContent = Get-Content -LiteralPath $logFile.Path -Raw -Encoding UTF8 -ErrorAction Stop
            if ([string]::IsNullOrWhiteSpace($logContent)) { $logContent = 'Hiç günlük kaydı yok.' }
        } catch { $logContent = 'Bu günlük dosyası okunamadı: ' + $_.Exception.Message }
        [void]$sections.Add([pscustomobject]@{ Title = $logFile.Title; Content = $logContent; Log = $true })
    }

    $localizedTitle = ConvertTo-IdleCareLocalizedUiText 'Ayrıntılı Bakım Raporu'
    $htmlSections = New-Object System.Collections.Generic.List[string]
    $textLines = New-Object System.Collections.Generic.List[string]
    $textLines.Add(('IdleCare {0} · {1}' -f $AppVersion, $localizedTitle))
    $textLines.Add(('═' * 72))
    foreach ($section in $sections) {
        $sectionTitle = ConvertTo-IdleCareLocalizedUiText ([string]$section.Title)
        $textLines.Add('')
        $textLines.Add(('─' * 72))
        $textLines.Add($sectionTitle)
        $textLines.Add(('─' * 72))
        $textLines.Add([string]$section.Content)

        $titleEncoded = [System.Net.WebUtility]::HtmlEncode($sectionTitle)
        $contentEncoded = [System.Net.WebUtility]::HtmlEncode([string]$section.Content)
        if ($section.Log) {
            $htmlSections.Add(('<details class="card log"><summary>{0}</summary><pre>{1}</pre></details>' -f $titleEncoded, $contentEncoded))
        } else {
            $htmlSections.Add(('<section class="card"><h2>{0}</h2><pre>{1}</pre></section>' -f $titleEncoded, $contentEncoded))
        }
    }

    if ([IO.Path]::GetExtension($Path).Equals('.html', [StringComparison]::OrdinalIgnoreCase)) {
        $htmlLang = if ($cfg.Language -in @('tr-TR', 'en-GB', 'en-US', 'ru-RU')) { [string]$cfg.Language } else { 'en-GB' }
        $documentTitle = [System.Net.WebUtility]::HtmlEncode($localizedTitle)
        $html = @"
<!doctype html>
<html lang="$htmlLang"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>IdleCare · $documentTitle</title><style>
:root{color-scheme:light;--ink:#243449;--muted:#63758a;--line:#dce5ef;--blue:#1d5b92;--paper:#f3f6fa}
*{box-sizing:border-box}body{font-family:Segoe UI,Arial,sans-serif;background:var(--paper);color:var(--ink);margin:0;padding:28px}
main{max-width:1180px;margin:auto}.hero{background:#fff;border:1px solid var(--line);border-radius:14px;padding:24px 28px;margin-bottom:18px}
h1{font-size:24px;color:var(--blue);margin:0 0 6px}.subtitle{color:var(--muted);margin:0}
.card{background:#fff;border:1px solid var(--line);border-radius:12px;padding:18px 20px;margin:12px 0}
h2{font-size:16px;color:var(--blue);margin:0 0 12px}pre{white-space:pre-wrap;overflow-wrap:anywhere;font:13px/1.55 Consolas,'Cascadia Mono',monospace;margin:0}
details summary{cursor:pointer;color:var(--blue);font-weight:700;font-size:15px}details[open] summary{margin-bottom:14px}
footer{color:var(--muted);font-size:12px;margin:18px 4px}
@media print{body{background:#fff;padding:0}.card,.hero{break-inside:avoid;box-shadow:none}details.log:not([open]) pre{display:block}}
</style></head><body><main>
<header class="hero"><h1>IdleCare · $documentTitle</h1><p class="subtitle">$( [System.Net.WebUtility]::HtmlEncode(($exportedAt.ToString('yyyy-MM-dd HH:mm:ss zzz'))) )</p></header>
$($htmlSections -join [Environment]::NewLine)
<footer>IdleCare $AppVersion · $( [System.Net.WebUtility]::HtmlEncode($env:COMPUTERNAME) )</footer>
</main></body></html>
"@
        Set-Content -LiteralPath $Path -Value $html -Encoding UTF8 -ErrorAction Stop
    } else {
        Set-Content -LiteralPath $Path -Value ($textLines.ToArray()) -Encoding UTF8 -ErrorAction Stop
    }
}

function Wait-Close([int]$Seconds = 8) {
    Write-Host ''
    for ($i = $Seconds; $i -gt 0; $i--) {
        Write-Host ("`r  Pencere {0} sn içinde kapanacak (açık kalması için bir tuşa bas)...   " -f $i) -NoNewline -ForegroundColor DarkGray
        $end = (Get-Date).AddSeconds(1)
        while ((Get-Date) -lt $end) {
            try {
                if ([Console]::KeyAvailable) {
                    [void][Console]::ReadKey($true)
                    Write-Host ''
                    Write-Host '  Pencere açık kalacak. Kapatmak için Enter tuşuna bas.' -ForegroundColor DarkGray
                    [void](Read-Host)
                    return
                }
            } catch {}
            Start-Sleep -Milliseconds 100
        }
    }
    Write-Host ''
}

# ================= Adım Listesi Tanımları =================
function Get-StepDefs([bool]$HeavyDue) {
    $defs = @(
        @{ Name = 'GeriYukleme';      Short = 'Geri yükleme noktası';   Label = 'Bu bakım için geri yükleme noktası oluşturuluyor';         Run = { Step-GeriYukleme } }
        @{ Name = 'Temp';             Short = 'Geçici dosyalar';        Label = 'Geçici dosyalar temizleniyor';                            Run = { Step-Temp } }
        @{ Name = 'Indirilenler';     Short = 'İndirilenler temizliği'; Label = 'İndirilenler klasöründeki eski dosyalar temizleniyor';   Run = { Step-Indirilenler } }
        @{ Name = 'Onbellek';         Short = 'Önbellekler (DNS/Store)';Label = 'DNS, Microsoft Store (WSReset) ve Teslim İyileştirme temizleniyor'; Run = { Step-Onbellek } }
        @{ Name = 'Disk';             Short = 'Disk ve sistem sağlığı'; Label = 'Disk ve sistem sağlığı kontrol ediliyor';                 Run = { Step-Disk } }
        @{ Name = 'Olaylar';          Short = 'Olay günlüğü taraması';  Label = 'Sistem olay günlüğü taranıyor (son 24 saat)';             Run = { Step-Events } }
        @{ Name = 'WinUpdate';        Short = 'Windows güncellemeleri'; Label = 'Windows güncellemeleri kontrol edilip kuruluyor';         Run = { Step-WinUpdate } }
        @{ Name = 'Suruculer';        Short = 'Sürücü güncellemeleri';  Label = 'Sürücü güncellemeleri kontrol edilip kuruluyor';          Run = { Step-Suruculer } }
        @{ Name = 'Uygulamalar';      Short = 'Uygulamalar (winget)';   Label = 'Uygulamalar güncelleniyor (açık olanlar kapatılıp güncellenir)'; Run = { Step-Apps } }
        @{ Name = 'Kullanilmayanlar'; Short = 'Kullanılmayan uygulamalar'; Label = 'Uzun süredir kullanılmayan uygulamalar kontrol ediliyor'; Run = { Step-UnusedApps } }
        @{ Name = 'DefenderGuncelle'; Short = 'Defender tanımları';     Label = 'Defender virüs tanımları güncelleniyor';                 Run = { Step-DefenderUpdate } }
        @{ Name = 'DefenderTarama';   Short = 'Defender hızlı tarama';  Label = 'Defender hızlı taraması yapılıyor';                       Run = { Step-DefenderScan } }
    )
    if ($HeavyDue) {
        $defs += @{ Name = 'AgirIsler'; Short = 'Bileşen temizliği (DISM)'; Label = 'DISM bileşen deposu taranıyor ve güvenli temizlik yapılıyor'; Run = { Step-Heavy } }
    }
    return $defs
}

# ================= Bakımı Yürüt =================
function Invoke-MaintenanceCore {
    $cfg = $script:Cfg
    $st  = $script:State
    $now = Get-Date
    $script:Interrupted = $false
    $script:Cancelled = $false
    $script:SafetyStop = $false
    $script:NeedRestart = $false

    if (@($st.Done).Count -gt 0 -and (($now - $st.CycleStart).TotalHours -gt 12)) {
        $st.Done = @()
    }
    if (@($st.Done).Count -eq 0) {
        $st.CycleStart = $now
        $st.Report     = @()
        $st.Warnings   = @()
        $st.Summary    = @()
        Write-Rule ("Bakım başladı  " + $now.ToString('dd.MM.yyyy HH:mm'))
    } else {
        Write-Rule ("Bakım devam ediyor  " + $now.ToString('dd.MM.yyyy HH:mm'))
    }
    $script:MaintStart = $now

    $heavyDue = ($cfg.HaftalikAgirIsler -and ((($now - $st.LastHeavy).TotalDays) -ge 7)) -or ($script:Manual -and $cfg.EskiBilesenleriTemizle -and $cfg.ResetBase)
    $steps = @(Get-StepDefs ([bool]$heavyDue))

    $idx = 0
    foreach ($s in $steps) {
        $idx++
        if (Test-CancelRequested) {
            $script:Interrupted = $true
            $script:Cancelled = $true
            Write-Log 'Bakım kullanıcı tarafından iptal edildi'
            break
        }
        if (@($st.Done) -contains $s.Name) { continue }
        if (Test-UserBack) {
            Write-Log "Kullanıcı döndü, bakım sonraki boşta kalışa ertelendi"
            $script:Interrupted = $true
            break
        }
        $script:StepStarted = Get-Date
        $script:StepInfo = ("{0}/{1}" -f $idx, $steps.Count)

        # Tahmini kalan süre hesaplama
        $remSec = Get-EstimatedRemainingSeconds $s.Name $script:StepStarted $steps @($st.Done)
        $remTxt = Format-Span ([TimeSpan]::FromSeconds($remSec))

        Write-Log ("[{0}/{1}] {2} (Tahmini kalan süre: ~{3})" -f $idx, $steps.Count, $s.Label, $remTxt) 'step'
        Set-Status 'Bakim' $s.Label $script:StepInfo $s.Name -1 0 $remSec

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        try { & $s.Run | Out-Null } catch {
            Warn ("{0} adımı hata verdi: {1}" -f $s.Short, $_.Exception.Message)
            SumLine $s.Name ("{0}: hata verdi" -f $s.Short) $true
        }
        $sw.Stop()

        if ($script:SafetyStop) {
            $script:Interrupted = $true
            Write-Log 'Geri yükleme noktası oluşturulamadığından bakım güvenlik için burada durduruldu' 'warn'
        }

        if ((Test-CancelRequested) -and -not $script:Interrupted) {
            $script:Interrupted = $true
            $script:Cancelled = $true
            Write-Log 'Bakım adımı tamamlandı; iptal isteği nedeniyle kalan adımlar durduruldu'
        }

        # Adımın gerçek süresini kaydet (sonraki tahminleri daha da hassaslaştırır)
        $st.StepDurations[$s.Name] = [math]::Round($sw.Elapsed.TotalSeconds)

        if ($script:Interrupted) { break }
        Detail ("tamamlandı · {0}" -f (Format-Span $sw.Elapsed))
        $st.Done = @($st.Done) + $s.Name
        Save-State
    }

    if (-not $script:Interrupted) {
        Save-HealthSnapshot
        $st.LastRun = Get-Date
        $st.Done    = @()
        $warnN = @($st.Warnings).Count
        $sum = if ($warnN -gt 0) { "$warnN uyarı" } else { 'sorunsuz tamamlandı' }
        Write-Log ("Bakım bitti ({0}) · {1}" -f (Format-Span ((Get-Date) - $script:MaintStart)), $sum) 'step'
        Write-Summary
        Save-State
        $script:StepStarted = $null
        Set-Status 'Bekliyor' '' 'Bakım tamamlandı'
        if ($cfg.Bildirim) {
            $sumItems  = @(Get-SummaryItems $st)
            $warnItems = @($sumItems | Where-Object { $_.Warn })
            if ($warnItems.Count -gt 0) { $msg = (@($warnItems | Select-Object -First 2 | ForEach-Object { $_.Text })) -join ' · ' }
            else { $msg = 'Sistem temiz ve güncel · ' + ((@($sumItems | Select-Object -First 2 | ForEach-Object { $_.Text })) -join ' · ') }
            Show-Toast "IdleCare Bakımı Tamamlandı" $msg
        }
        if ($script:NeedRestart -and $cfg.GuvenliYenidenBaslat) { Start-SafeRestartCountdown }
    } else {
        Save-State
        $script:StepStarted = $null
        if ($script:Cancelled) {
            Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
            Set-Status 'Bekliyor' '' 'Bakım iptal edildi; sonraki çalıştırmada kaldığı yerden devam eder'
        } elseif ($script:SafetyStop) {
            Set-Status 'Bekliyor' '' 'Geri yükleme noktası oluşturulamadığı için bakım durduruldu; Sistem Korumasını kontrol edin'
        } else {
            Set-Status 'Bekliyor' '' 'Kullanıcı döndüğü için bakım ertelendi, sonraki boşta kalışta devam edecek'
        }
    }
}

function Invoke-Maintenance {
    if (-not (Enter-Mutex $script:MaintMutex 0)) {
        Write-Log "Başka bir bakım zaten çalışıyor, atlandı"
        return
    }
    try {
        Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
        Invoke-MaintenanceCore
    } finally { Exit-Mutex $script:MaintMutex }
}

# ================= MODERN VE BASİT AYAR PENCERESİ (-Ayarlar) =================
function Get-IdleCareUiTranslations {
    $map = @{}
    $rows = @(
        ,@('Kaydet', 'Save', 'Save', 'Сохранить')
        ,@('Varsayılana Dön', 'Restore Defaults', 'Restore Defaults', 'Сбросить настройки')
        ,@('Uygulama dili', 'Application language', 'Application language', 'Язык приложения')
        ,@('Language saved.', 'Language saved.', 'Language saved.', 'Язык сохранён.')
        ,@('Yönetici izni gerekli', 'Administrator permission required', 'Administrator permission required', 'Требуются права администратора')
        ,@('IdleCare · Güncelleme', 'IdleCare · Update', 'IdleCare · Update', 'IdleCare · Обновление')
        ,@('IdleCare · Güncelleme Sonucu', 'IdleCare · Update Result', 'IdleCare · Update Result', 'IdleCare · Результат обновления')
        ,@('IdleCare · Güncelleme Hatası', 'IdleCare · Update Error', 'IdleCare · Update Error', 'IdleCare · Ошибка обновления')
        ,@('Uygulama güncelleme adımı tamamlandı.', 'The app update step has finished.', 'The app update step has finished.', 'Этап обновления приложений завершён.')
        ,@('Uygulama güncellemesi tamamlanamadı:', 'App update did not complete:', 'App update did not complete:', 'Не удалось завершить обновление приложений:')
        ,@('Uygulama güncellemeleri iptal edildi. Başarıyla tamamlanan güncellemeler korunur.', 'App updates were cancelled. Updates that completed successfully are kept.', 'App updates were canceled. Updates that completed successfully are kept.', 'Обновление приложений отменено. Успешно завершённые обновления сохранены.')
        ,@('Türkçe dili', 'Turkish', 'Turkish', 'Турецкий')
        ,@('İngilizce (Birleşik Krallık)', 'English (United Kingdom)', 'English (United Kingdom)', 'Английский (Великобритания)')
        ,@('İngilizce (ABD)', 'English (United States)', 'English (United States)', 'Английский (США)')
        ,@('Rusça', 'Russian', 'Russian', 'Русский')
        ,@('Türkçe', 'Turkish', 'Turkish', 'Турецкий')
        ,@('English (United Kingdom)', 'English (United Kingdom)', 'English (United Kingdom)', 'Английский (Великобритания)')
        ,@('English (United States)', 'English (United States)', 'English (United States)', 'Английский (США)')
        ,@('Русский', 'Russian', 'Russian', 'Русский')
        ,@('Kaydettiğiniz ayarlar arka plandaki göreve anında uygulanır.', 'Saved settings apply to the background task immediately.', 'Saved settings apply to the background task immediately.', 'Сохранённые настройки сразу применяются к фоновой задаче.')
        ,@('🚀 Genel', '🚀 General', '🚀 General', '🚀 Общие')
        ,@('📊 İzleme', '📊 Monitor', '📊 Monitor', '📊 Мониторинг')
        ,@('🧹 Temizlik', '🧹 Cleanup', '🧹 Cleanup', '🧹 Очистка')
        ,@('⚙️ Sistem & Güncellemeler', '⚙️ System & Updates', '⚙️ System & Updates', '⚙️ Система и обновления')
        ,@('📦 Uygulamalar', '📦 Apps', '📦 Apps', '📦 Приложения')
        ,@('🕘 Güncelleme Geçmişi', '🕘 Update History', '🕘 Update History', '🕘 История обновлений')
        ,@('📈 Sağlık Geçmişi', '📈 Health History', '📈 Health History', '📈 История состояния')
        ,@('🕘 Güncelleme Geçmişi (Beta)', '🕘 Update History (Beta)', '🕘 Update History (Beta)', '🕘 История обновлений (бета)')
        ,@('📈 Sağlık Geçmişi (Beta)', '📈 Health History (Beta)', '📈 Health History (Beta)', '📈 История состояния (бета)')
        ,@('Güncelleme Geçmişi (Beta)', 'Update History (Beta)', 'Update History (Beta)', 'История обновлений (бета)')
        ,@('Bu bölüm Beta aşamasında ve şimdilik kapalı.', 'This section is in beta and is currently unavailable.', 'This section is in beta and is currently unavailable.', 'Этот раздел находится в бета-версии и пока недоступен.')
        ,@('Ayrıntılı Bakım Raporu', 'Detailed Maintenance Report', 'Detailed Maintenance Report', 'Подробный отчёт об обслуживании')
        ,@('IdleCare · Temizlik Önizlemesi', 'IdleCare · Cleanup Preview', 'IdleCare · Cleanup Preview', 'IdleCare · Предпросмотр очистки')
        ,@('Geri Dönüşüm Kutusu sınırını aşan eski öğeler kalıcı silinir. Önbellekler ve geçici dosyalar kalıcı temizlenir. Bakım Windows/uygulama güncellemeleri de yapabilir; açık uygulamalar ayarlarınıza göre kapatılabilir.', 'Old items exceeding the Recycle Bin limit are permanently deleted. Caches and temporary files are permanently cleared. Maintenance may also install Windows and app updates; open apps may be closed according to your settings.', 'Old items exceeding the Recycle Bin limit are permanently deleted. Caches and temporary files are permanently cleared. Maintenance may also install Windows and app updates; open apps may be closed according to your settings.', 'Старые элементы сверх лимита корзины удаляются безвозвратно. Кэш и временные файлы очищаются безвозвратно. Обслуживание также может установить обновления Windows и приложений; открытые приложения могут быть закрыты согласно настройкам.')
        ,@('UYARI: ResetBase bu bakımda çalışacak ve ayar açık kalacak; zamanlanmış ağır bakımda da çalışır. Eski Windows güncellemeleri kaldırılamaz.', 'WARNING: ResetBase will run during this maintenance and remain enabled; it will also run during scheduled deep maintenance. Older Windows updates can no longer be uninstalled.', 'WARNING: ResetBase will run during this maintenance and remain enabled; it will also run during scheduled deep maintenance. Older Windows updates can no longer be uninstalled.', 'ВНИМАНИЕ: ResetBase запустится при этом обслуживании и останется включённым; он также будет работать при плановом глубоком обслуживании. Старые обновления Windows нельзя будет удалить.')
        ,@('Önizle ve Bakımı Başlat', 'Preview & Start Maintenance', 'Preview & Start Maintenance', 'Предпросмотр и запуск обслуживания')
        ,@('İptal', 'Cancel', 'Cancel', 'Отмена')
        ,@('Kapat', 'Close', 'Close', 'Закрыть')
        ,@('Temizlik adımı', 'Cleanup step', 'Cleanup step', 'Этап очистки')
        ,@('Dosya / konum', 'File / location', 'File / location', 'Файл / расположение')
        ,@('Aday:', 'Candidates:', 'Candidates:', 'Кандидаты:')
        ,@('Dosya silme adayı bulunmadı.', 'No files were found for deletion.', 'No files were found for deletion.', 'Файлы для удаления не найдены.')
        ,@('Ek işlemler:', 'Additional actions:', 'Additional actions:', 'Дополнительные действия:')
        ,@('Tabloda ilk 1.000 öğe gösteriliyor; toplam {0} öğe önizlendi.', 'Showing the first 1,000 items in the table; {0} items were included in the preview.', 'Showing the first 1,000 items in the table; {0} items were included in the preview.', 'В таблице показаны первые 1 000 элементов; всего просмотрено: {0}.')
        ,@('Ayrıntılı Raporu Dışa Aktar', 'Export Detailed Report', 'Export Detailed Report', 'Экспорт подробного отчёта')
        ,@('Ayrıntılı bakım raporunu kaydet', 'Save detailed maintenance report', 'Save detailed maintenance report', 'Сохранить подробный отчёт об обслуживании')
        ,@('HTML raporu (*.html)|*.html|Metin raporu (*.txt)|*.txt', 'HTML report (*.html)|*.html|Text report (*.txt)|*.txt', 'HTML report (*.html)|*.html|Text report (*.txt)|*.txt', 'Отчёт HTML (*.html)|*.html|Текстовый отчёт (*.txt)|*.txt')
        ,@('Bakım raporu kaydedildi:', 'Detailed report saved:', 'Detailed report saved:', 'Подробный отчёт сохранён:')
        ,@('Rapor kaydedilemedi:', 'Could not save the report:', 'Could not save the report:', 'Не удалось сохранить отчёт:')
        ,@('Önceki Etkinlik Günlüğü', 'Previous Activity Log', 'Previous Activity Log', 'Предыдущий журнал событий')
        ,@('Önceki Ayrıntı Günlüğü', 'Previous Diagnostic Log', 'Previous Diagnostic Log', 'Предыдущий подробный журнал')
        ,@('Bakım başlatıldı. İlerlemeyi bu İzleme ekranından takip edebilirsin.', 'Maintenance has started. You can follow its progress on this Monitor screen.', 'Maintenance has started. You can follow its progress on this Monitor screen.', 'Обслуживание запущено. Следите за ходом на вкладке мониторинга.')
        ,@('Bakım başlatılamadı:', 'Could not start maintenance:', 'Could not start maintenance:', 'Не удалось запустить обслуживание:')
        ,@('Tamir aracı Yönetici izniyle açıldı; başlamadan önce işlemler onaylanacak.', 'The repair tool opened with administrator permission; it will ask before making changes.', 'The repair tool opened with administrator permission; it will ask before making changes.', 'Средство восстановления запущено с правами администратора и запросит подтверждение перед изменениями.')
        ,@('Tamir aracı başlatılamadı:', 'Could not start the repair tool:', 'Could not start the repair tool:', 'Не удалось запустить средство восстановления:')
        ,@('Tüm uygulamaları güncellemek için IdleCare''i Yönetici olarak başlat.', 'Start IdleCare as an administrator to update all apps.', 'Start IdleCare as an administrator to update all apps.', 'Запустите IdleCare от имени администратора, чтобы обновить все приложения.')
        ,@('Bakım veya başka bir güncelleme çalışıyor. Uygulama güncellemelerini işlem bittikten sonra başlat.', 'Maintenance or another update is running. Start app updates when it has finished.', 'Maintenance or another update is running. Start app updates when it has finished.', 'Выполняется обслуживание или другое обновление. Запустите обновление приложений после его завершения.')
        ,@('Defender tam taraması için IdleCare''i Yönetici olarak başlat.', 'Start IdleCare as an administrator to run a Defender full scan.', 'Start IdleCare as an administrator to run a Defender full scan.', 'Запустите IdleCare от имени администратора для полной проверки Defender.')
        ,@('Bakım veya başka bir tarama çalışıyor. Tam taramayı işlem bittikten sonra başlat.', 'Maintenance or another scan is running. Start the full scan when it has finished.', 'Maintenance or another scan is running. Start the full scan when it has finished.', 'Выполняется обслуживание или другая проверка. Запустите полную проверку после её завершения.')
        ,@('Microsoft Defender tüm dosyaları ve çalışan programları tarayacak. Tarama uzun sürebilir ve bilgisayarı yavaşlatabilir. İzleme sekmesindeki “Bakımı İptal Et” düğmesiyle durdurabilirsin. Başlatılsın mı?', 'Microsoft Defender will scan all files and running programmes. The scan may take a long time and slow down your computer. You can stop it with “Cancel Maintenance” on the Monitor tab. Start the scan?', 'Microsoft Defender will scan all files and running programs. The scan may take a long time and slow down your computer. You can stop it with “Cancel Maintenance” on the Monitor tab. Start the scan?', 'Microsoft Defender проверит все файлы и запущенные программы. Проверка может занять много времени и замедлить компьютер. Её можно остановить кнопкой «Отменить обслуживание» на вкладке «Мониторинг». Начать проверку?')
        ,@('IdleCare · Defender Tam Tarama', 'IdleCare · Defender Full Scan', 'IdleCare · Defender Full Scan', 'IdleCare · Полная проверка Defender')
        ,@('IdleCare · Tarama Sonucu', 'IdleCare · Scan Result', 'IdleCare · Scan Result', 'IdleCare · Результат проверки')
        ,@('IdleCare · Tarama Hatası', 'IdleCare · Scan Error', 'IdleCare · Scan Error', 'IdleCare · Ошибка проверки')
        ,@('Tam tarama bitti', 'Full scan finished', 'Full scan finished', 'Полная проверка завершена')
        ,@('Defender tam taraması tamamlandı', 'Defender full scan completed', 'Defender full scan completed', 'Полная проверка Defender завершена')
        ,@('Yeni tehdit tespiti kaydedilmedi.', 'No new threats were detected.', 'No new threats were detected.', 'Новых угроз не обнаружено.')
        ,@('Tarama sırasında', 'During the scan', 'During the scan', 'Во время проверки')
        ,@('tehdit tespiti kaydedildi.', 'threat detection(s) were recorded.', 'threat detection(s) were recorded.', 'обнаружены угрозы.')
        ,@('Ayrıntılar için Windows Güvenliği > Koruma geçmişi bölümüne bak.', 'See Windows Security > Protection history for details.', 'See Windows Security > Protection history for details.', 'Подробности см. в разделе «Безопасность Windows» > «Журнал защиты».')
        ,@('Defender tam taraması tamamlanamadı:', 'Defender full scan failed:', 'Defender full scan failed:', 'Не удалось завершить полную проверку Defender:')
        ,@('Bellek Tanılama açıldı. Test ve yeniden başlatma zamanını Windows penceresinden seç.', 'Memory Diagnostic is open. Choose when to run the test and restart in the Windows dialog.', 'Memory Diagnostic is open. Choose when to run the test and restart in the Windows dialog.', 'Средство диагностики памяти открыто. Выберите время проверки и перезагрузки в окне Windows.')
        ,@('Bellek Tanılama başlatılamadı:', 'Could not start Memory Diagnostic:', 'Could not start Memory Diagnostic:', 'Не удалось запустить диагностику памяти:')
        ,@('Defender tam taraması Yönetici izniyle açıldı; tarama başlamadan önce süre uyarısı gösterilecek.', 'Defender Full Scan opened with administrator permission; a duration notice appears before it starts.', 'Defender Full Scan opened with administrator permission; a duration notice appears before it starts.', 'Полная проверка Defender запущена с правами администратора; перед началом появится предупреждение о длительности.')
        ,@('Defender tam taraması başlatılamadı:', 'Could not start Defender Full Scan:', 'Could not start Defender Full Scan:', 'Не удалось запустить полную проверку Defender:')
        ,@('Bakım sürerken izleme kapatılamaz; gerekirse “Bakımı İptal Et” düğmesini kullanın.', 'Monitoring cannot be stopped during maintenance; use “Cancel Maintenance” if needed.', 'Monitoring cannot be stopped during maintenance; use “Cancel Maintenance” if needed.', 'Мониторинг нельзя остановить во время обслуживания; при необходимости нажмите «Отменить обслуживание».')
        ,@('Otomatik izleme durduruldu.', 'Automatic monitoring stopped.', 'Automatic monitoring stopped.', 'Автоматический мониторинг остановлен.')
        ,@('Otomatik izleme başlatıldı.', 'Automatic monitoring started.', 'Automatic monitoring started.', 'Автоматический мониторинг запущен.')
        ,@('İzleme değiştirilemedi:', 'Could not change monitoring:', 'Could not change monitoring:', 'Не удалось изменить мониторинг:')
        ,@('Yeniden başlatma iptal edildi.', 'Restart cancelled.', 'Restart canceled.', 'Перезагрузка отменена.')
        ,@('İptal istendi; çalışan adım güvenli biçimde tamamlanınca duracak.', 'Cancellation requested; the current step will finish safely before stopping.', 'Cancellation requested; the current step will finish safely before stopping.', 'Запрошена отмена; текущий этап безопасно завершится перед остановкой.')
        ,@('İptal isteği gönderilemedi:', 'Could not send the cancellation request:', 'Could not send the cancellation request:', 'Не удалось отправить запрос на отмену:')
        ,@('Masaüstü kısayolu oluşturuldu:', 'Desktop shortcut created:', 'Desktop shortcut created:', 'Ярлык на рабочем столе создан:')
        ,@('Kısayol oluşturulamadı:', 'Could not create the shortcut:', 'Could not create the shortcut:', 'Не удалось создать ярлык:')
        ,@('Etkinlik Günlüğü', 'Activity Log', 'Activity Log', 'Журнал событий')
        ,@('Ayrıntı Günlüğü', 'Diagnostic Log', 'Diagnostic Log', 'Подробный журнал')
        ,@('Yok', 'None', 'None', 'Нет')
        ,@('Etkinlik Günlüğü · idlecare.log', 'Activity Log · idlecare.log', 'Activity Log · idlecare.log', 'Журнал событий · idlecare.log')
        ,@('Ayrıntı Günlüğü · ayrinti.log', 'Diagnostic Log · ayrinti.log', 'Diagnostic Log · ayrinti.log', 'Подробный журнал · ayrinti.log')
        ,@('Sürücü güncellemeleri', 'Driver updates', 'Driver updates', 'Обновления драйверов')
        ,@('Tamamlanan adımlar:', 'Completed steps:', 'Completed steps:', 'Завершённые этапы:')
        ,@('Uyarılar:', 'Warnings:', 'Warnings:', 'Предупреждения:')
        ,@('Uygulama veya sürücü güncelleme kaydı bulunmuyor.', 'No app or driver update records are available.', 'No app or driver update records are available.', 'Записи об обновлениях приложений и драйверов отсутствуют.')
        ,@('Henüz sağlık kaydı bulunmuyor.', 'No health records are available yet.', 'No health records are available yet.', 'Записи о состоянии системы пока отсутствуют.')
        ,@('Henüz tamamlanmış bakım özeti bulunmuyor.', 'No completed maintenance summary is available yet.', 'No completed maintenance summary is available yet.', 'Сводка завершённого обслуживания пока отсутствует.')
        ,@('Hiç günlük kaydı yok.', 'No entries in this log file.', 'No entries in this log file.', 'В этом журнале нет записей.')
        ,@('Bu günlük dosyası okunamadı:', 'Could not read this log file:', 'Could not read this log file:', 'Не удалось прочитать этот файл журнала:')
        ,@('C: boş', 'C: free', 'C: free', 'C: свободно')
        ,@('Pil', 'Battery', 'Battery', 'Батарея')
        ,@('Yeniden başlatma gerekli', 'Restart pending', 'Restart pending', 'Требуется перезагрузка')
        ,@('Çalışma günü', 'Uptime days', 'Uptime days', 'Дней работы')
        ,@('Hata', 'Error', 'Error', 'Ошибка')
        ,@('Kritik', 'Critical', 'Critical', 'Критическая')
        ,@('Ciddi olay', 'Serious events', 'Serious events', 'Серьёзные события')
        ,@('Kimlik', 'ID', 'ID', 'Идентификатор')
        ,@('İzleme bilgisi okunamadı:', 'Could not read monitor status:', 'Could not read monitor status:', 'Не удалось прочитать состояние мониторинга:')
        ,@('Windows Bellek Tanılama aracı açılacak. Testi başlatmayı seçersen bilgisayar yeniden başlar; önce açık çalışmalarını kaydet. Aracı açayım mı?', 'Windows Memory Diagnostic will open. If you start the test, your computer will restart; save your work first. Open the tool?', 'Windows Memory Diagnostic will open. If you start the test, your computer will restart; save your work first. Open the tool?', 'Откроется средство диагностики памяти Windows. При запуске проверки компьютер перезагрузится; сначала сохраните работу. Открыть средство?')
        ,@('IdleCare · RAM Tanılama', 'IdleCare · Memory Diagnostic', 'IdleCare · Memory Diagnostic', 'IdleCare · Диагностика памяти')
        ,@('Sistem ve Ayarlar', 'System and Settings', 'System and Settings', 'Система и настройки')
        ,@('Son Bakım Özeti', 'Latest Maintenance Summary', 'Latest Maintenance Summary', 'Последний отчёт об обслуживании')
        ,@('Uygulama ve Sürücü Güncellemeleri', 'App and Driver Updates', 'App and Driver Updates', 'Обновления приложений и драйверов')
        ,@('Sağlık Kayıtları', 'Health Records', 'Health Records', 'Записи о состоянии системы')
        ,@('Etkinlik Günlüğü', 'Activity Log', 'Activity Log', 'Журнал событий')
        ,@('Ayrıntı Günlüğü', 'Diagnostic Log', 'Diagnostic Log', 'Подробный журнал')
        ,@('Dışa aktarma zamanı', 'Exported at', 'Exported at', 'Время экспорта')
        ,@('IdleCare sürümü', 'IdleCare version', 'IdleCare version', 'Версия IdleCare')
        ,@('Bilgisayar', 'Computer', 'Computer', 'Компьютер')
        ,@('Windows sürümü', 'Windows version', 'Windows version', 'Версия Windows')
        ,@('Derleme', 'Build', 'Build', 'Сборка')
        ,@('Mimari', 'Architecture', 'Architecture', 'Архитектура')
        ,@('Arayüz dili', 'Interface language', 'Interface language', 'Язык интерфейса')
        ,@('Boşta kalma eşiği', 'Idle threshold', 'Idle threshold', 'Порог простоя')
        ,@('Bakım aralığı', 'Maintenance interval', 'Maintenance interval', 'Интервал обслуживания')
        ,@('Windows güncellemeleri', 'Windows updates', 'Windows updates', 'Обновления Windows')
        ,@('Sürücü güncellemeleri', 'Driver updates', 'Driver updates', 'Обновления драйверов')
        ,@('Otomatik uygulama güncellemesi', 'Automatic app updates', 'Automatic app updates', 'Автоматическое обновление приложений')
        ,@('Ölçülü ağ koruması', 'Metered network protection', 'Metered network protection', 'Защита лимитного подключения')
        ,@('Yok', 'None', 'None', 'Нет')
        ,@('Açık', 'Enabled', 'Enabled', 'Включено')
        ,@('Kapalı', 'Off', 'Off', 'Выключено')
        ,@('Otomatik İndir ve Kur', 'Download and install automatically', 'Download and install automatically', 'Загружать и устанавливать автоматически')
        ,@('Sadece Listele', 'List only', 'List only', 'Только показать список')
        ,@('Windows bilgisi okunamadı', 'Windows information unavailable', 'Windows information unavailable', 'Не удалось получить сведения о Windows')
        ,@('Son bakım: not completed yet', 'Last maintenance: not completed yet', 'Last maintenance: not completed yet', 'Последнее обслуживание: ещё не завершено')
        ,@('No completed maintenance summary is available yet.', 'No completed maintenance summary is available yet.', 'No completed maintenance summary is available yet.', 'Сводка завершённого обслуживания пока отсутствует.')
        ,@('No app or driver update records are available.', 'No app or driver update records are available.', 'No app or driver update records are available.', 'Записи об обновлениях приложений и драйверов отсутствуют.')
        ,@('No health records are available yet.', 'No health records are available yet.', 'No health records are available yet.', 'Записи о состоянии системы пока отсутствуют.')
        ,@('not recorded', 'not recorded', 'not recorded', 'нет данных')
        ,@('Windows information unavailable', 'Windows information unavailable', 'Windows information unavailable', 'Не удалось получить сведения о Windows')
        ,@('Last maintenance', 'Last maintenance', 'Last maintenance', 'Последнее обслуживание')
        ,@('Last maintenance: not completed yet', 'Last maintenance: not completed yet', 'Last maintenance: not completed yet', 'Последнее обслуживание: ещё не завершено')
        ,@('Completed steps in the current state:', 'Completed steps in the current state:', 'Completed steps in the current state:', 'Завершённые этапы текущего состояния:')
        ,@('Warnings:', 'Warnings:', 'Warnings:', 'Предупреждения:')
        ,@('Zamanlama ve Başlama Koşulları', 'Schedule & Start Conditions', 'Schedule & Start Conditions', 'Расписание и условия запуска')
        ,@('Bilgisayar bu kadar dakika hareketsiz kalınca bakım başlasın', 'Start maintenance after this many minutes of inactivity', 'Start maintenance after this many minutes of inactivity', 'Начинать обслуживание после этого количества минут бездействия')
        ,@('İki bakım arasında en az', 'Wait at least', 'Wait at least', 'Минимальный интервал между обслуживаниями')
        ,@('saat beklesin', 'hours between maintenance runs', 'hours between maintenance runs', 'часов')
        ,@('İşlemci (CPU) kullanımı bunun üstündeyse başlama (oyun, render vb.)', 'Do not start if CPU usage is above this level (gaming, rendering, etc.)', 'Do not start if CPU usage is above this level (gaming, rendering, etc.)', 'Не запускать при загрузке процессора выше этого уровня (игры, рендеринг и т. п.)')
        ,@('Ağ trafiği bunun üstündeyse başlama (büyük indirme devam ediyorsa)', 'Do not start if network traffic is above this level (for example, during a large download)', 'Do not start if network traffic is above this level (for example, during a large download)', 'Не запускать при сетевом трафике выше этого уровня (например, во время большой загрузки)')
        ,@('Bildirim ve Tarama', 'Notifications & Scans', 'Notifications & Scans', 'Уведомления и проверки')
        ,@('Windows Oyun Modu kapalıysa otomatik aç', 'Automatically enable Windows Game Mode if it is off', 'Automatically enable Windows Game Mode if it is off', 'Автоматически включать игровой режим Windows, если он выключен')
        ,@('Uzun süredir kullanılmayan uygulama ve oyunları bulup kaldırmayı sor', 'Find apps and games that have not been used for a long time and ask before uninstalling', 'Find apps and games that have not been used for a long time and ask before uninstalling', 'Находить давно неиспользуемые приложения и игры и предлагать удалить их')
        ,@('Uygulama bu kadar gündür açılmadıysa aday göster (0 = tarama kapalı)', 'Flag apps that have not been opened for this many days (0 = scanning off)', 'Flag apps that have not been opened for this many days (0 = scanning off)', 'Предлагать приложения, которые не запускались столько дней (0 = проверка выключена)')
        ,@('Bakım tamamlanınca masaüstünde Windows bildirimi göster', 'Show a Windows desktop notification when maintenance finishes', 'Show a Windows desktop notification when maintenance finishes', 'Показывать уведомление Windows после завершения обслуживания')
        ,@('Windows güncellemesi yeniden başlatma isterse otomatik yeniden başlatma başlat', 'Automatically restart if a Windows update requires it', 'Automatically restart if a Windows update requires it', 'Автоматически перезагрузить компьютер, если этого требует обновление Windows')
        ,@('Boşta kalmayı beklemeden başlat (5 dakikalık iptal sayacı uygulanır)', 'Restart without waiting for idle time (a 5-minute cancellation timer applies)', 'Restart without waiting for idle time (a 5-minute cancellation timer applies)', 'Перезагрузить без ожидания простоя (доступна отмена в течение 5 минут)')
        ,@('Yalnızca Windows güncellemesi yeniden başlatma gerektirdiğinde kullanılır.', 'Used only when a Windows update requires a restart.', 'Used only when a Windows update requires a restart.', 'Используется только когда обновлению Windows требуется перезагрузка.')
        ,@('Sayaç İzleme sekmesinden iptal edilebilir.', 'You can cancel the timer from the Monitor tab.', 'You can cancel the timer from the Monitor tab.', 'Таймер можно отменить на вкладке «Мониторинг».')
        ,@('Windows ölçülü/roaming ağlarında Windows, sürücü, uygulama ve Defender indirmelerini durdur', 'Pause Windows, driver, app and Defender downloads on metered or roaming networks', 'Pause Windows, driver, app and Defender downloads on metered or roaming networks', 'Приостанавливать загрузки Windows, драйверов, приложений и Defender в лимитных сетях и роуминге')
        ,@('Sistem olay günlüğünü tara (beklenmedik kapanma, mavi ekran, disk arızası)', 'Scan system event logs (unexpected shutdowns, blue screens and disk errors)', 'Scan system event logs (unexpected shutdowns, blue screens and disk errors)', 'Проверять системные журналы событий (внезапные выключения, синие экраны, ошибки диска)')
        ,@('Haftada bir DISM bileşen deposu taraması ve derin temizliği yap', 'Run a weekly DISM component-store scan and deep cleanup', 'Run a weekly DISM component-store scan and deep cleanup', 'Еженедельно проверять и глубоко очищать хранилище компонентов DISM')
        ,@('Geçici Dosyalar ve Önbellekler', 'Temporary Files & Caches', 'Temporary Files & Caches', 'Временные файлы и кэш')
        ,@('Geçici dosyalar (Temp) kaç günden eskiyse silinsin', 'Delete temporary files older than this many days', 'Delete temporary files older than this many days', 'Удалять временные файлы старше указанного количества дней')
        ,@('DNS önbelleğini temizle (ipconfig /flushdns)', 'Clear the DNS cache (ipconfig /flushdns)', 'Clear the DNS cache (ipconfig /flushdns)', 'Очистить кэш DNS (ipconfig /flushdns)')
        ,@('Microsoft Store önbelleğini sıfırla (WSReset & LocalCache)', 'Reset the Microsoft Store cache (WSReset & LocalCache)', 'Reset the Microsoft Store cache (WSReset & LocalCache)', 'Сбросить кэш Microsoft Store (WSReset и LocalCache)')
        ,@('Teslim İyileştirme (Delivery Optimization) önbellek dosyalarını temizle', 'Clear Delivery Optimisation cache files', 'Clear Delivery Optimization cache files', 'Очистить кэш оптимизации доставки (Delivery Optimization)')
        ,@('Kurulu Chrome, Edge, Brave, Opera ve Firefox tarayıcılarının önbelleğini temizle (tarayıcı kapalıysa)', 'Clear caches for installed Chrome, Edge, Brave, Opera and Firefox browsers (only when closed)', 'Clear caches for installed Chrome, Edge, Brave, Opera and Firefox browsers (only when closed)', 'Очистить кэш установленных Chrome, Edge, Brave, Opera и Firefox (если браузер закрыт)')
        ,@('Windows küçük resim ve simge önbelleklerini temizle (ilk açılışta yeniden oluşturulur)', 'Clear Windows thumbnail and icon caches (they rebuild on first use)', 'Clear Windows thumbnail and icon caches (they rebuild on first use)', 'Очистить кэш миниатюр и значков Windows (он будет создан заново)')
        ,@('DirectX shader önbelleğini temizle (oyunların ilk açılışı uzayabilir)', 'Clear the DirectX shader cache (games may take longer to launch once)', 'Clear the DirectX shader cache (games may take longer to launch once)', 'Очистить кэш шейдеров DirectX (первый запуск игр может занять больше времени)')
        ,@('Kullanıcı profillerinde tanınan uygulama önbelleklerini tara ve temizle (çalıştığı algılanan uygulamalar atlanır)', 'Find and clear recognised application caches in user profiles (apps detected as running are skipped)', 'Find and clear recognized application caches in user profiles (apps detected as running are skipped)', 'Найти и очистить распознанный кэш приложений в профилях пользователей (работающие приложения пропускаются)')
        ,@('Eski Windows CBS/DISM bakım günlüklerini temizle (sorun incelemesi için varsayılan kapalı)', 'Clear old Windows CBS/DISM maintenance logs (off by default for troubleshooting)', 'Clear old Windows CBS/DISM maintenance logs (off by default for troubleshooting)', 'Очистить старые журналы обслуживания Windows CBS/DISM (по умолчанию выключено для диагностики)')
        ,@('Gizlilik ve Kullanım İzleri', 'Privacy & Usage Traces', 'Privacy & Usage Traces', 'Конфиденциальность и следы использования')
        ,@('Windows Son Kullanılanlar listesini temizle', 'Clear the Windows Recent Items list', 'Clear the Windows Recent Items list', 'Очистить список недавних элементов Windows')
        ,@('Windows pano içeriğini temizle', 'Clear Windows clipboard contents', 'Clear Windows clipboard contents', 'Очистить содержимое буфера обмена Windows')
        ,@('Chrome, Edge ve Brave geçmişini temizle (tarayıcı kapalıysa; oturum/parolalar silinmez)', 'Clear Chrome, Edge and Brave history (only when closed; sessions and passwords are kept)', 'Clear Chrome, Edge and Brave history (only when closed; sessions and passwords are kept)', 'Очистить историю Chrome, Edge и Brave (если браузеры закрыты; сеансы и пароли сохраняются)')
        ,@('Chrome, Edge ve Brave oturum/sekme geri yükleme verilerini temizle (son oturumdaki sekmeler geri alınamaz)', 'Clear Chrome, Edge and Brave session/restore data (tabs from the last session cannot be restored)', 'Clear Chrome, Edge and Brave session/restore data (tabs from the last session cannot be restored)', 'Очистить данные восстановления сеансов и вкладок Chrome, Edge и Brave (вкладки последнего сеанса не восстановить)')
        ,@('İndirilenler ve Geri Dönüşüm Kutusu', 'Downloads & Recycle Bin', 'Downloads & Recycle Bin', 'Загрузки и корзина')
        ,@('İndirilenler klasöründeki dosyalar kaç günden eskiyse silinsin (0 = kapalı)', 'Delete files in Downloads older than this many days (0 = off)', 'Delete files in Downloads older than this many days (0 = off)', 'Удалять файлы в папке «Загрузки» старше указанного срока (0 = выключено)')
        ,@('İndirilenler klasöründeki eski dosyaları kalıcı silmek yerine Geri Dönüşüm Kutusu''na gönder', 'Move old Downloads files to the Recycle Bin instead of permanently deleting them', 'Move old Downloads files to the Recycle Bin instead of permanently deleting them', 'Перемещать старые файлы из «Загрузок» в корзину, а не удалять безвозвратно')
        ,@('Geri Dönüşüm Kutusu''nda kaç günden eski öğeler kalıcı silinsin (0 = dokunma)', 'Permanently delete Recycle Bin items older than this many days (0 = leave untouched)', 'Permanently delete Recycle Bin items older than this many days (0 = leave untouched)', 'Безвозвратно удалять из корзины элементы старше указанного срока (0 = не трогать)')
        ,@('Windows Update & Sürücüler', 'Windows Update & Drivers', 'Windows Update & Drivers', 'Центр обновления Windows и драйверы')
        ,@('Windows Güncellemeleri', 'Windows updates', 'Windows updates', 'Обновления Windows')
        ,@('Sürücü Güncellemeleri (Windows Update)', 'Driver updates (Windows Update)', 'Driver updates (Windows Update)', 'Обновления драйверов (Центр обновления Windows)')
        ,@('Otomatik İndir ve Kur', 'Download and install automatically', 'Download and install automatically', 'Загружать и устанавливать автоматически')
        ,@('Sadece Listele', 'List only', 'List only', 'Только показать список')
        ,@('Kapalı', 'Off', 'Off', 'Выкл.')
        ,@('Sistem Geri Yükleme Noktası', 'System Restore Point', 'System Restore Point', 'Точка восстановления системы')
        ,@('Her bakım öncesi yeni nokta oluşturulur. Toplam sayı 10 olunca, en eskiden yeniye 6., 7. ve 8. sıra silinir.', 'A new restore point is created before each maintenance run. When there are 10, the 6th, 7th and 8th oldest points are removed.', 'A new restore point is created before each maintenance run. When there are 10, the 6th, 7th and 8th oldest points are removed.', 'Перед каждым обслуживанием создаётся точка восстановления. Когда их становится 10, удаляются 6-я, 7-я и 8-я по давности точки.')
        ,@('Windows ve diğer uygulamaların noktaları da bu sıralamaya dahil olabilir.', 'Restore points created by Windows and other apps may also be included.', 'Restore points created by Windows and other apps may also be included.', 'В этот список могут входить точки, созданные Windows и другими приложениями.')
        ,@('Windows Bileşen Deposu (DISM)', 'Windows Component Store (DISM)', 'Windows Component Store (DISM)', 'Хранилище компонентов Windows (DISM)')
        ,@('Eski Windows bileşenlerini temizle (DISM /StartComponentCleanup - Yer açar)', 'Clean up old Windows components (DISM /StartComponentCleanup - frees disk space)', 'Clean up old Windows components (DISM /StartComponentCleanup - frees disk space)', 'Очистить старые компоненты Windows (DISM /StartComponentCleanup — освобождает место)')
        ,@('ResetBase: ağır bakımda çalıştır (eski Windows güncellemeleri kaldırılamaz)', 'ResetBase: run during deep maintenance (old Windows updates can no longer be uninstalled)', 'ResetBase: run during deep maintenance (old Windows updates can no longer be uninstalled)', 'ResetBase: выполнять при глубоком обслуживании (старые обновления Windows нельзя будет удалить)')
        ,@('Varsayılan kapalıdır. Açılırsa haftalık ağır bakımda da çalışır ve ayar açık kalır.', 'Off by default. When enabled, it also runs during weekly deep maintenance and stays enabled.', 'Off by default. When enabled, it also runs during weekly deep maintenance and stays enabled.', 'По умолчанию выключено. При включении выполняется и во время еженедельного глубокого обслуживания.')
        ,@('Eski Windows güncellemeleri kaldırılamaz.', 'Older Windows updates can no longer be uninstalled.', 'Older Windows updates can no longer be uninstalled.', 'Старые обновления Windows нельзя будет удалить.')
        ,@('Uygulamaları otomatik güncelle', 'Automatically update apps', 'Automatically update apps', 'Автоматически обновлять приложения')
        ,@('Microsoft ve Store uygulamalarını da güncelle', 'Also update Microsoft and Store apps', 'Also update Microsoft and Store apps', 'Также обновлять приложения Microsoft и Store')
        ,@('Güncellenecek uygulama açıksa kapat', 'Close apps that need updating if they are open', 'Close apps that need updating if they are open', 'Закрывать открытые приложения перед обновлением')
        ,@('Kapanmazsa zorla kapat', 'Force close if an app will not close', 'Force close if an app will not close', 'Принудительно закрывать, если приложение не закрывается')
        ,@('Güncelleme sonrası açılan uygulamaları kapat', 'Close apps opened by an update', 'Close apps opened by an update', 'Закрывать приложения, запущенные установщиком обновления')
        ,@('Kurulu sürüm Unknown olsa da güncellemeyi dene', 'Try to update even if the installed version is unknown', 'Try to update even if the installed version is unknown', 'Пытаться обновлять, даже если установленная версия неизвестна')
        ,@('Güncelleme Geçmişini Aç', 'Open Update History', 'Open Update History', 'Открыть историю обновлений')
        ,@('Tüm Uygulamaları Güncelle', 'Update All Apps', 'Update All Apps', 'Обновить все приложения')
        ,@('🔍 Uygulama Ara:', '🔍 Search apps:', '🔍 Search apps:', '🔍 Поиск приложений:')
        ,@('Tümünü Seç', 'Select All', 'Select All', 'Выбрать все')
        ,@('Hiçbirini Güncelleme', 'Select None', 'Select None', 'Снять все отметки')
        ,@('Listeyi Yenile', 'Refresh List', 'Refresh List', 'Обновить список')
        ,@(' İpucu: Güncellenmesini istemediğiniz uygulamanın "Güncelle" kutucuğundaki işaretini kaldırmanız yeterlidir.', ' Tip: Clear an app''s Update checkbox to exclude it from updates.', ' Tip: Clear an app''s Update checkbox to exclude it from updates.', ' Подсказка: снимите флажок «Обновить» у приложения, которое не нужно обновлять.')
        ,@('Güncelleme', 'Update', 'Update', 'Обновить')
        ,@('Açık uygulamaları kapat', 'Close open apps', 'Close open apps', 'Закрыть открытые приложения')
        ,@('İpucu: Güncellenmesini istemediğiniz uygulamanın "Güncelle" kutucuğundaki işaretini kaldırmanız yeterlidir.', 'Tip: Clear an app''s Update checkbox to exclude it from updates.', 'Tip: Clear an app''s Update checkbox to exclude it from updates.', 'Подсказка: снимите флажок «Обновить» у приложения, которое не нужно обновлять.')
        ,@('Tarih', 'Date', 'Date', 'Дата')
        ,@('Kaynak', 'Source', 'Source', 'Источник')
        ,@('Sonuç', 'Result', 'Result', 'Результат')
        ,@('Ayrıntı', 'Details', 'Details', 'Подробности')
        ,@('Uygulama ve sürücü güncellemeleri', 'App and driver updates', 'App and driver updates', 'Обновления приложений и драйверов')
        ,@('Uygulama Adı', 'App Name', 'App Name', 'Название приложения')
        ,@('Paket Kimliği', 'Package ID', 'Package ID', 'Идентификатор пакета')
        ,@('Mevcut Sürüm', 'Current Version', 'Current Version', 'Текущая версия')
        ,@('Yeni Sürüm', 'New Version', 'New Version', 'Новая версия')
        ,@('Güncelle', 'Update', 'Update', 'Обновить')
        ,@('Açıksa Kapat', 'Close if open', 'Close if open', 'Закрыть, если открыто')
        ,@('Seçileni Tekrar Dene', 'Retry Selected', 'Retry Selected', 'Повторить выбранное')
        ,@('Yenile', 'Refresh', 'Refresh', 'Обновить')
        ,@('Henüz güncelleme kaydı yok', 'No update history yet', 'No update history yet', 'История обновлений пока пуста')
        ,@('Güncelleme', 'Update', 'Update', 'Обновление')
        ,@('Son 365 tam bakım döngüsü · veriler her bakım tamamlandığında kaydedilir', 'Last 365 completed maintenance cycles · data is saved after each completed run', 'Last 365 completed maintenance cycles · data is saved after each completed run', 'Последние 365 циклов обслуживания · данные сохраняются после каждого завершённого цикла')
        ,@('Sağlık geçmişi hazırlanıyor…', 'Loading health history…', 'Loading health history…', 'Загрузка истории состояния…')
        ,@('Son 365 tam bakım döngüsü · veriler her bakım tamamlandığında kaydedilir', 'Last 365 completed maintenance cycles · data is saved after each completed run', 'Last 365 completed maintenance cycles · data is saved after each completed run', 'Последние 365 циклов обслуживания · данные сохраняются после каждого завершённого цикла')
        ,@('C: boş alan', 'C: free space', 'C: free space', 'C: свободно')
        ,@('C: boş %', 'C: free %', 'C: free %', 'C: свободно %')
        ,@('Pil sağlığı', 'Battery health', 'Battery health', 'Состояние батареи')
        ,@('Yeniden başlatma', 'Restart', 'Restart', 'Перезагрузка')
        ,@('Çalışma süresi', 'Uptime', 'Uptime', 'Время работы')
        ,@('Hata 24 sa', 'Errors (24h)', 'Errors (24h)', 'Ошибки (24 ч)')
        ,@('Kritik 24 sa', 'Critical (24h)', 'Critical (24h)', 'Критические (24 ч)')
        ,@('Ciddi olay', 'Serious events', 'Serious events', 'Серьёзные события')
        ,@('Temizlik adımı', 'Cleanup step', 'Cleanup step', 'Этап очистки')
        ,@('Dosya / konum', 'File / location', 'File / location', 'Файл / расположение')
        ,@('Boyut', 'Size', 'Size', 'Размер')
        ,@('📊 İzleme', '📊 Monitor', '📊 Monitor', '📊 Мониторинг')
        ,@('İzleme hazırlanıyor…', 'Preparing monitor…', 'Preparing monitor…', 'Подготовка мониторинга…')
        ,@('Durum bilgisi yüklendiğinde burada görünecek.', 'Status information will appear here when loaded.', 'Status information will appear here when loaded.', 'Здесь появится информация о состоянии после загрузки.')
        ,@('Bakımı Başlat', 'Start Maintenance', 'Start Maintenance', 'Начать обслуживание')
        ,@('Otomatik İzlemeyi Durdur', 'Stop Automatic Monitoring', 'Stop Automatic Monitoring', 'Остановить автоматический мониторинг')
        ,@('Otomatik İzlemeyi Başlat', 'Start Automatic Monitoring', 'Start Automatic Monitoring', 'Запустить автоматический мониторинг')
        ,@('Bakımı İptal Et', 'Cancel Maintenance', 'Cancel Maintenance', 'Отменить обслуживание')
        ,@('Yeniden Başlatmayı İptal Et', 'Cancel Restart', 'Cancel Restart', 'Отменить перезагрузку')
        ,@('Tamir', 'Repair', 'Repair', 'Восстановление')
        ,@('RAM Tamir', 'Memory Diagnostic', 'Memory Diagnostic', 'Диагностика памяти')
        ,@('Defender Tam Tarama', 'Defender Full Scan', 'Defender Full Scan', 'Полная проверка Defender')
        ,@('Bakım Kısayolu Oluştur', 'Create Maintenance Shortcut', 'Create Maintenance Shortcut', 'Создать ярлык обслуживания')
        ,@('Raporu Dışa Aktar', 'Export Report', 'Export Report', 'Экспортировать отчёт')
        ,@('RAM Tamir, Windows Bellek Tanılama aracını açar; yeniden başlatma seçimini sen yaparsın. Defender tam taraması uzun sürebilir.', 'Memory Diagnostic opens Windows Memory Diagnostic; you choose whether to restart. A Defender full scan can take a long time.', 'Memory Diagnostic opens Windows Memory Diagnostic; you choose whether to restart. A Defender full scan can take a long time.', 'Диагностика памяти запускает средство проверки памяти Windows; решение о перезагрузке принимаете вы. Полная проверка Defender может занять много времени.')
        ,@('IdleCare 3.2 · Hakkında', 'IdleCare 3.2 · About', 'IdleCare 3.2 · About', 'IdleCare 3.2 · О программе')
        ,@('IdleCare 3.2 · Hakkında', 'IdleCare 3.2 · About', 'IdleCare 3.2 · About', 'IdleCare 3.2 · О программе')
        ,@('Saat', 'Hours', 'Hours', 'ч')
        ,@('saat', 'hours', 'hours', 'ч')
        ,@('gün', 'days', 'days', 'дней')
        ,@('dakika', 'minutes', 'minutes', 'минут')
        ,@('KB/sn', 'KB/s', 'KB/s', 'КБ/с')
        ,@('IdleCare · Temizlik Önizlemesi', 'IdleCare · Cleanup Preview', 'IdleCare · Cleanup Preview', 'IdleCare · Предпросмотр очистки')
        ,@('IdleCare Hakkında', 'About IdleCare', 'About IdleCare', 'О программе IdleCare')
        ,@('Language could not be saved.', 'Language could not be saved.', 'Language could not be saved.', 'Не удалось сохранить язык.')
        ,@('• Bilgisayar Bakım & Güncelleme Sistemi', '• Computer Maintenance & Update System', '• Computer Maintenance & Update System', '• Обслуживание и обновление компьютера')
        ,@('Arka plan    : ', 'Background  : ', 'Background  : ', 'Фоновая задача: ')
        ,@('KURULU DEĞİL', 'NOT INSTALLED', 'NOT INSTALLED', 'НЕ УСТАНОВЛЕНА')
        ,@('(Yönetici PowerShell: IdleCare.ps1 -Install)', '(Administrator PowerShell: IdleCare.ps1 -Install)', '(Administrator PowerShell: IdleCare.ps1 -Install)', '(PowerShell от имени администратора: IdleCare.ps1 -Install)')
        ,@('okunamadı (Yönetici izni gerekli)', 'unavailable (administrator permission required)', 'unavailable (administrator permission required)', 'недоступно (требуются права администратора)')
        ,@('● Çalışıyor, bilgisayarı izliyor', '● Running and monitoring the computer', '● Running and monitoring the computer', '● Работает и отслеживает состояние компьютера')
        ,@('ÇALIŞMIYOR', 'NOT RUNNING', 'NOT RUNNING', 'НЕ РАБОТАЕТ')
        ,@('Başlat: Start-ScheduledTask IdleCare', 'Start: Start-ScheduledTask IdleCare', 'Start: Start-ScheduledTask IdleCare', 'Запуск: Start-ScheduledTask IdleCare')
        ,@('elle başlatıldı', 'started manually', 'started manually', 'запущено вручную')
        ,@('otomatik başlatıldı', 'started automatically', 'started automatically', 'запущено автоматически')
        ,@('▶ BAKIM ÇALIŞIYOR', '▶ MAINTENANCE IN PROGRESS', '▶ MAINTENANCE IN PROGRESS', '▶ ИДЁТ ОБСЛУЖИВАНИЕ')
        ,@('Durum        : ', 'Status       : ', 'Status       : ', 'Состояние    : ')
        ,@('İlerleme     : ', 'Progress     : ', 'Progress     : ', 'Выполнение   : ')
        ,@('adım)', 'steps)', 'steps)', 'этапов)')
        ,@('Kalan Süre   : ', 'Time Left    : ', 'Time Left    : ', 'Осталось     : ')
        ,@('(Tahmini bitiş: ', '(Estimated finish: ', '(Estimated finish: ', '(Окончание: ')
        ,@('Aktif Adım   : ', 'Current Step : ', 'Current Step : ', 'Текущий этап : ')
        ,@('○ Bekliyor', '○ Waiting', '○ Waiting', '○ Ожидание')
        ,@('bilgi bekleniyor', 'waiting for status', 'waiting for status', 'ожидание данных')
        ,@('Hareketsiz   : ', 'Idle         : ', 'Idle         : ', 'Без действий : ')
        ,@('Yeniden başlatma: ', 'Restart: ', 'Restart: ', 'Перезагрузка: ')
        ,@('boşta · ', 'idle · ', 'idle · ', 'простой · ')
        ,@('kaldı (İzleme''den iptal edilebilir)', 'left (cancel from Monitor)', 'left (cancel from Monitor)', 'осталось (можно отменить в разделе «Мониторинг»)')
        ,@('güncelleme istedi; bilgisayarın boşta kalması bekleniyor (iptal edilebilir)', 'requested by an update; waiting for the computer to be idle (cancellable)', 'requested by an update; waiting for the computer to be idle (cancellable)', 'запрошена обновлением; ожидание простоя компьютера (можно отменить)')
        ,@('Son bakım    : ', 'Last Run     : ', 'Last Run     : ', 'Последнее    : ')
        ,@('önce)', 'ago)', 'ago)', 'назад)')
        ,@('Sonraki      : ', 'Next Run     : ', 'Next Run     : ', 'Следующее    : ')
        ,@('en erken ', 'not before ', 'not before ', 'не ранее ')
        ,@('sonra)', 'from now)', 'from now)', 'через)')
        ,@('zamanı geldi, bilgisayar boşta kalınca başlar', 'due; starts when the computer is idle', 'due; starts when the computer is idle', 'пора запускать; начнётся во время простоя компьютера')
        ,@('henüz tamamlanmadı', 'not completed yet', 'not completed yet', 'ещё не завершено')
        ,@('Adımlar', 'Steps', 'Steps', 'Этапы')
        ,@('Bu bakımın sonuçları', 'Results of this run', 'Results of this run', 'Результаты этого обслуживания')
        ,@('Son bakımın sonuçları', 'Results of the last run', 'Results of the last run', 'Результаты последнего обслуживания')
        ,@('Son olaylar', 'Recent Events', 'Recent Events', 'Последние события')
        ,@('q: çıkış   r: yenile   +/-: hız', 'q: quit   r: refresh   +/-: speed', 'q: quit   r: refresh   +/-: speed', 'q: выход   r: обновить   +/-: скорость')
        ,@('Geri yükleme noktası', 'Restore point', 'Restore point', 'Точка восстановления')
        ,@('Geçici dosyalar', 'Temporary files', 'Temporary files', 'Временные файлы')
        ,@('İndirilenler temizliği', 'Downloads cleanup', 'Downloads cleanup', 'Очистка загрузок')
        ,@('Önbellekler (DNS/Store)', 'Caches (DNS/Store)', 'Caches (DNS/Store)', 'Кэш (DNS/Store)')
        ,@('Disk ve sistem sağlığı', 'Disk and system health', 'Disk and system health', 'Состояние диска и системы')
        ,@('Olay günlüğü taraması', 'Event log scan', 'Event log scan', 'Проверка журнала событий')
        ,@('Windows güncellemeleri', 'Windows updates', 'Windows updates', 'Обновления Windows')
        ,@('Sürücü güncellemeleri', 'Driver updates', 'Driver updates', 'Обновления драйверов')
        ,@('Uygulamalar (winget)', 'Apps (winget)', 'Apps (winget)', 'Приложения (winget)')
        ,@('Kullanılmayan uygulamalar', 'Unused apps', 'Unused apps', 'Неиспользуемые приложения')
        ,@('Defender tanımları', 'Defender definitions', 'Defender definitions', 'Базы Defender')
        ,@('Defender hızlı tarama', 'Defender quick scan', 'Defender quick scan', 'Быстрая проверка Defender')
        ,@('Bileşen temizliği (DISM)', 'Component cleanup (DISM)', 'Component cleanup (DISM)', 'Очистка компонентов (DISM)')
        ,@('Bilgisayar Bakım & Güncelleme Sistemi', 'Computer Maintenance & Update System', 'Computer Maintenance & Update System', 'Обслуживание и обновление компьютера')
        ,@('Uygulama listesi arka planda alınıyor...', 'Loading the app list in the background...', 'Loading the app list in the background...', 'Загрузка списка приложений в фоновом режиме...')
        ,@('Uygulama listesi arka planda yükleniyor; sekmeyi kullanmaya devam edebilirsiniz.', 'Loading the app list in the background; you can continue using this tab.', 'Loading the app list in the background; you can continue using this tab.', 'Список приложений загружается в фоновом режиме; можно продолжать работу с этой вкладкой.')
        ,@('Uygulama listesi alınamadı:', 'Could not load the app list:', 'Could not load the app list:', 'Не удалось загрузить список приложений:')
        ,@('Yeniden deneme sonucu okunamadı:', 'Could not read the retry result:', 'Could not read the retry result:', 'Не удалось прочитать результат повтора:')
        ,@('Güncelleme geçmişi çözümlenemedi:', 'Could not parse update history:', 'Could not parse update history:', 'Не удалось обработать историю обновлений:')
        ,@('uygulama listelendi,', 'apps listed,', 'apps listed,', 'приложений в списке,')
        ,@('tanesi için yeni güncelleme mevcut.', 'have an update available.', 'have an update available.', 'имеют доступное обновление.')
        ,@('Ayarlar başarıyla kaydedildi', 'Settings saved successfully', 'Settings saved successfully', 'Настройки успешно сохранены')
        ,@('Kaydedilemedi:', 'Could not save:', 'Could not save:', 'Не удалось сохранить:')
        ,@('Uygulama listesi yükleniyor; tamamlanınca yeniden deneyin.', 'The app list is loading; try again when it finishes.', 'The app list is loading; try again when it finishes.', 'Список приложений загружается; повторите попытку после завершения.')
        ,@('Uygulama listesi yenileniyor; tamamlanınca güncellemeyi başlatın.', 'Refreshing the app list; start the update when it finishes.', 'Refreshing the app list; start the update when it finishes.', 'Список приложений обновляется; запустите обновление после завершения.')
        ,@('Yönetici izni istendi; uygulama güncellemeleri yeni pencerede başlayacak.', 'Administrator permission requested; app updates will start in a new window.', 'Administrator permission requested; app updates will start in a new window.', 'Запрошены права администратора; обновление приложений начнётся в новом окне.')
        ,@('Güncelleme başlatılamadı:', 'Could not start the update:', 'Could not start the update:', 'Не удалось запустить обновление:')
        ,@('Varsayılan ayarlar uygulandı ve kaydedildi.', 'Default settings applied and saved.', 'Default settings applied and saved.', 'Настройки по умолчанию применены и сохранены.')
        ,@('Güncelleme geçmişi okunamadı:', 'Could not read update history:', 'Could not read update history:', 'Не удалось прочитать историю обновлений:')
        ,@('Bakım devam ederken güncelleme yeniden denenemez. Bakım bitince tekrar dene.', 'You cannot retry an update while maintenance is running. Try again after it finishes.', 'You cannot retry an update while maintenance is running. Try again after it finishes.', 'Нельзя повторить обновление во время обслуживания. Повторите попытку после его завершения.')
        ,@('güncellemesi yeniden deneniyor...', 'update is being retried...', 'update is being retried...', 'обновление запускается повторно...')
        ,@('Güncelleme yeniden başlatılamadı:', 'Could not restart the update:', 'Could not restart the update:', 'Не удалось повторно запустить обновление:')
        ,@('Tüm ayarları varsayılan fabrika ayarlarına döndürmek istiyor musunuz?', 'Restore all settings to their factory defaults?', 'Restore all settings to their factory defaults?', 'Восстановить заводские настройки?')
        ,@('Varsayılana Sıfırla', 'Restore Defaults', 'Restore Defaults', 'Сбросить настройки')
        ,@('Tüm uygulamaları güncelle', 'Update all apps', 'Update all apps', 'Обновить все приложения')
        ,@('Winget''in bulduğu tüm uygun uygulama güncellemeleri yüklenecek. Otomatik güncelleme dışında bıraktığınız uygulamalar da bu tek seferlik işlemde güncellenir. Açık uygulamalar ayarlarınıza göre kapatılabilir; kaydedilmemiş çalışmalarınızı kaydedin.' + [Environment]::NewLine + [Environment]::NewLine + 'Devam edilsin mi?', 'All eligible app updates found by winget will be installed. Apps excluded from automatic updates will also be updated this time. Open apps may be closed according to your settings; save any unsaved work.' + [Environment]::NewLine + [Environment]::NewLine + 'Continue?', 'All eligible app updates found by winget will be installed. Apps excluded from automatic updates will also be updated this time. Open apps may be closed according to your settings; save any unsaved work.' + [Environment]::NewLine + [Environment]::NewLine + 'Continue?', 'Будут установлены все доступные обновления приложений, найденные winget. Приложения, исключённые из автоматического обновления, также будут обновлены в этот раз. Открытые приложения могут быть закрыты согласно настройкам; сохраните несохранённые данные.' + [Environment]::NewLine + [Environment]::NewLine + 'Продолжить?')
    )
    foreach ($row in $rows) { $map[$row[0]] = $row }
    return $map
}

function ConvertTo-IdleCareLocalizedUiText([string]$Text) {
    if ([string]::IsNullOrEmpty($Text) -or $script:UiLanguage -eq 'tr-TR' -or -not $script:UiTranslationMap) { return $Text }
    $languageColumn = switch ($script:UiLanguage) { 'en-GB' { 1 } 'en-US' { 2 } 'ru-RU' { 3 } default { return $Text } }
    foreach ($source in @($script:UiTranslationMap.Keys | Sort-Object { $_.Length } -Descending)) {
        if ($Text.Contains([string]$source)) {
            $Text = $Text.Replace([string]$source, [string]$script:UiTranslationMap[$source][$languageColumn])
        }
    }
    return $Text
}

function Show-SettingsWindow {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    if (-not ('IdleCareUiNative' -as [type])) {
        Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class IdleCareUiNative {
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
"@
    }
    [System.Windows.Forms.Application]::EnableVisualStyles()
    $cfg       = Get-Config
    if (-not $cfg.Contains('Language')) { $cfg.Language = 'en-GB' }
    $script:UiLanguage = [string]$cfg.Language
    $ctl       = @{}
    $comboVals = @{}

    $form = New-Object System.Windows.Forms.Form
    $form.Text          = 'IdleCare'
    $form.StartPosition = 'CenterScreen'
    $form.ClientSize    = [System.Drawing.Size]::new(880, 700)
    $form.MinimumSize   = [System.Drawing.Size]::new(760, 560)
    $form.Font          = [System.Drawing.Font]::new('Segoe UI', 9)
    $form.BackColor     = [System.Drawing.Color]::FromArgb(244, 247, 251)
    $form.ForeColor     = [System.Drawing.Color]::FromArgb(38, 48, 62)
    $form.AutoScaleMode = 'Dpi'

    $tabs = New-Object System.Windows.Forms.TabControl
    $tabs.Dock = 'Fill'
    $tabs.Padding = [System.Drawing.Point]::new(14, 6)
    $tabs.Font = [System.Drawing.Font]::new('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
    $tabs.BackColor = $form.BackColor

    $bottom = New-Object System.Windows.Forms.TableLayoutPanel
    $bottom.Dock    = 'Bottom'
    $bottom.Height  = 54
    $bottom.Padding = [System.Windows.Forms.Padding]::new(8, 8, 8, 8)
    $bottom.BackColor = [System.Drawing.Color]::White
    $bottom.ColumnCount = 3
    $bottom.RowCount = 1
    [void]$bottom.ColumnStyles.Add([System.Windows.Forms.ColumnStyle]::new([System.Windows.Forms.SizeType]::Absolute, 140))
    [void]$bottom.ColumnStyles.Add([System.Windows.Forms.ColumnStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    [void]$bottom.ColumnStyles.Add([System.Windows.Forms.ColumnStyle]::new([System.Windows.Forms.SizeType]::Absolute, 116))
    [void]$bottom.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))

    $btnSave = New-Object System.Windows.Forms.Button
    $btnSave.Text      = 'Kaydet'
    $btnSave.Width     = 108
    $btnSave.Height    = 32
    $btnSave.Dock      = 'Fill'
    $btnSave.Margin    = [System.Windows.Forms.Padding]::new(0)
    $btnSave.Font      = [System.Drawing.Font]::new('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
    $btnSave.BackColor = [System.Drawing.Color]::FromArgb(25, 108, 190)
    $btnSave.ForeColor = [System.Drawing.Color]::White
    $btnSave.FlatStyle = 'Flat'
    $btnSave.FlatAppearance.BorderSize = 0

    $btnReset = New-Object System.Windows.Forms.Button
    $btnReset.Text   = 'Varsayılana Dön'
    $btnReset.Width  = 128
    $btnReset.Height = 32
    $btnReset.Dock   = 'Fill'
    $btnReset.Margin = [System.Windows.Forms.Padding]::new(0)
    $btnReset.FlatStyle = 'Flat'
    $btnReset.FlatAppearance.BorderColor = [System.Drawing.Color]::FromArgb(210, 218, 228)

    $status = New-Object System.Windows.Forms.Label
    $status.AutoSize = $false
    $status.Dock     = 'Fill'
    $status.Margin   = [System.Windows.Forms.Padding]::new(12, 0, 12, 0)
    $status.TextAlign = [System.Drawing.ContentAlignment]::MiddleLeft
    $status.AutoEllipsis = $true
    $status.ForeColor= [System.Drawing.Color]::DarkGreen
    $status.Text     = 'Kaydettiğiniz ayarlar arka plandaki göreve anında uygulanır.'

    [void]$bottom.Controls.Add($btnReset, 0, 0)
    [void]$bottom.Controls.Add($status, 1, 0)
    [void]$bottom.Controls.Add($btnSave, 2, 0)

    function New-TabPage([string]$title) {
        $tp = New-Object System.Windows.Forms.TabPage
        $tp.Text       = $title
        $tp.AutoScroll = $true
        $tp.BackColor = [System.Drawing.Color]::FromArgb(248, 250, 253)
        $tp.Tag        = 10
        [void]$tabs.TabPages.Add($tp)
        return $tp
    }

    function Add-Header($tp, [string]$text) {
        $l = New-Object System.Windows.Forms.Label
        $l.Text     = $text
        $l.Font     = [System.Drawing.Font]::new('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
        $l.ForeColor= [System.Drawing.Color]::FromArgb(31, 91, 146)
        $l.AutoSize = $true
        $l.Location = [System.Drawing.Point]::new(14, [int]$tp.Tag + 8)
        $tp.Controls.Add($l)
        $tp.Tag = [int]$tp.Tag + 36
    }

    function Add-Check($tp, [string]$key, [string]$text) {
        $c = New-Object System.Windows.Forms.CheckBox
        $c.Text     = $text
        $c.AutoSize = $true
        $c.Location = [System.Drawing.Point]::new(28, [int]$tp.Tag)
        $c.Checked  = [bool]$cfg[$key]
        $tp.Controls.Add($c)
        $ctl[$key] = $c
        $tp.Tag = [int]$tp.Tag + 28
    }

    function Add-Num($tp, [string]$key, [string]$text, [int]$min, [int]$max, [string]$unit) {
        $l = New-Object System.Windows.Forms.Label
        $l.Text     = $text
        $l.AutoSize = $true
        $l.Location = [System.Drawing.Point]::new(28, [int]$tp.Tag + 3)
        $n = New-Object System.Windows.Forms.NumericUpDown
        $n.Minimum  = $min
        $n.Maximum  = $max
        $n.Value    = [math]::Min($max, [math]::Max($min, [int]$cfg[$key]))
        $n.Width    = 80
        $n.Location = [System.Drawing.Point]::new(580, [int]$tp.Tag)
        $u = New-Object System.Windows.Forms.Label
        $u.Text     = $unit
        $u.AutoSize = $true
        $u.Location = [System.Drawing.Point]::new(670, [int]$tp.Tag + 3)
        $tp.Controls.Add($l)
        $tp.Controls.Add($n)
        $tp.Controls.Add($u)
        $ctl[$key] = $n
        $tp.Tag = [int]$tp.Tag + 32
    }

    function Add-Combo($tp, [string]$key, [string]$text, [string[]]$labels, [string[]]$values) {
        $l = New-Object System.Windows.Forms.Label
        $l.Text     = $text
        $l.AutoSize = $true
        $l.Location = [System.Drawing.Point]::new(28, [int]$tp.Tag + 3)
        $cb = New-Object System.Windows.Forms.ComboBox
        $cb.DropDownStyle = 'DropDownList'
        $cb.Width    = 180
        $cb.Location = [System.Drawing.Point]::new(580, [int]$tp.Tag)
        foreach ($x in $labels) { [void]$cb.Items.Add($x) }
        $idx = [array]::IndexOf($values, "$($cfg[$key])".ToLower())
        if ($idx -lt 0) { $idx = 0 }
        $cb.SelectedIndex = $idx
        $tp.Controls.Add($l)
        $tp.Controls.Add($cb)
        $ctl[$key]       = $cb
        $comboVals[$key] = $values
        $tp.Tag = [int]$tp.Tag + 32
    }

    # ---- Sekme 1: Genel ----
    $t1 = New-TabPage '🚀 Genel'
    Add-Header $t1 'Zamanlama ve Başlama Koşulları'
    Add-Num $t1 'BostaDakika' 'Bilgisayar bu kadar dakika hareketsiz kalınca bakım başlasın' 1 240 'dakika'
    Add-Num $t1 'BakimAraligiSaat' 'İki bakım arasında en az' 1 720 'saat beklesin'
    Add-Num $t1 'CpuEsigiYuzde' 'İşlemci (CPU) kullanımı bunun üstündeyse başlama (oyun, render vb.)' 5 100 '%'
    Add-Num $t1 'AgEsigiKBs' 'Ağ trafiği bunun üstündeyse başlama (büyük indirme devam ediyorsa)' 50 100000 'KB/sn'
    Add-Header $t1 'Bildirim ve Tarama'
    Add-Check $t1 'OyunModuAcikTut' 'Windows Oyun Modu kapalıysa otomatik aç'
    Add-Check $t1 'KullanilmayanUygulamalariTara' 'Uzun süredir kullanılmayan uygulama ve oyunları bulup kaldırmayı sor'
    Add-Num $t1 'KullanilmayanUygulamaGun' 'Uygulama bu kadar gündür açılmadıysa aday göster (0 = tarama kapalı)' 0 365 'gün'
    Add-Check $t1 'Bildirim' 'Bakım tamamlanınca masaüstünde Windows bildirimi göster'
    Add-Check $t1 'GuvenliYenidenBaslat' 'Windows güncellemesi yeniden başlatma isterse otomatik yeniden başlatma başlat'
    Add-Check $t1 'YenidenBaslatmaHemen' 'Boşta kalmayı beklemeden başlat (5 dakikalık iptal sayacı uygulanır)'
    $ctl['YenidenBaslatmaHemen'].Enabled = [bool]$ctl['GuvenliYenidenBaslat'].Checked
    if (-not $ctl['YenidenBaslatmaHemen'].Enabled) { $ctl['YenidenBaslatmaHemen'].Checked = $false }
    $restartOptionChanged = {
        $enabled = [bool]$ctl['GuvenliYenidenBaslat'].Checked
        $ctl['YenidenBaslatmaHemen'].Enabled = $enabled
        if (-not $enabled) { $ctl['YenidenBaslatmaHemen'].Checked = $false }
    }.GetNewClosure()
    $ctl['GuvenliYenidenBaslat'].Add_CheckedChanged($restartOptionChanged)
    $restartHint = New-Object System.Windows.Forms.Label
    $restartHint.Text = 'Yalnızca Windows güncellemesi yeniden başlatma gerektirdiğinde kullanılır.' + "`r`n" + 'Sayaç İzleme sekmesinden iptal edilebilir.'
    $restartHint.AutoSize = $true
    $restartHint.Location = [System.Drawing.Point]::new(28, [int]$t1.Tag)
    $t1.Controls.Add($restartHint)
    $t1.Tag = [int]$t1.Tag + 42
    Add-Check $t1 'OlculuAgKontrolu' 'Windows ölçülü/roaming ağlarında Windows, sürücü, uygulama ve Defender indirmelerini durdur'
    $netLabel = New-Object System.Windows.Forms.Label
    $netInfo = Get-NetworkCostState
    $netLabel.Text = "Hotspot/ölçülü Wi-Fi profil adları (noktalı virgülle ayırın). Şu an bağlı: $($netInfo.Name)"
    $netLabel.AutoSize = $true
    $netLabel.Location = [System.Drawing.Point]::new(28, [int]$t1.Tag + 2)
    $netBox = New-Object System.Windows.Forms.TextBox
    $netBox.Width = 620
    $netBox.Location = [System.Drawing.Point]::new(28, [int]$t1.Tag + 22)
    $netBox.Text = (@($cfg.EkOlculuAglar) -join '; ')
    $t1.Controls.Add($netLabel)
    $t1.Controls.Add($netBox)
    $ctl['EkOlculuAglarInput'] = $netBox
    $t1.Tag = [int]$t1.Tag + 54
    Add-Check $t1 'OlayTaramasi' 'Sistem olay günlüğünü tara (beklenmedik kapanma, mavi ekran, disk arızası)'
    Add-Check $t1 'HaftalikAgirIsler' 'Haftada bir DISM bileşen deposu taraması ve derin temizliği yap'
    $versionLabel = New-Object System.Windows.Forms.LinkLabel
    $versionLabel.Dock = 'Bottom'
    $versionLabel.Height = 28
    $versionLabel.TextAlign = 'MiddleRight'
    $versionLabel.Padding = [System.Windows.Forms.Padding]::new(0, 0, 16, 0)
    $versionLabel.LinkColor = [System.Drawing.Color]::FromArgb(42, 105, 164)
    $versionLabel.ActiveLinkColor = [System.Drawing.Color]::FromArgb(25, 78, 130)
    $versionLabel.VisitedLinkColor = [System.Drawing.Color]::FromArgb(42, 105, 164)
    $versionLabel.LinkBehavior = 'HoverUnderline'
    $versionLabel.Cursor = [System.Windows.Forms.Cursors]::Hand
    $versionLabel.Font = [System.Drawing.Font]::new('Segoe UI', 8, [System.Drawing.FontStyle]::Italic)
    $versionLabel.Text = "IdleCare $AppVersion · Hakkında"
    $versionLabel.Add_LinkClicked({
        $watchWasRunning = $watchTimer.Enabled
        $appLoadWasRunning = $appLoadTimer.Enabled
        $watchTimer.Stop(); $appLoadTimer.Stop()
        try {
            [void][System.Windows.Forms.MessageBox]::Show(
                $form,
                "IdleCare $AppVersion`r`nBilgisayar bakım ve güncelleme uygulaması.`r`n`r`nBir sorun olursa GitHub: https://github.com/AtakanBaba29/IdleCare",
                'IdleCare Hakkında',
                [System.Windows.Forms.MessageBoxButtons]::OK,
                [System.Windows.Forms.MessageBoxIcon]::Information
            )
        } finally {
            if ($form.Visible -and $watchWasRunning) { $watchTimer.Start() }
            if ($form.Visible -and $appLoadWasRunning) { $appLoadTimer.Start() }
        }
    })
    $t1.Controls.Add($versionLabel)

    # Canlı izleme, ayarlar ile aynı pencerede ayrı bir sekmede gösterilir.
    $tStatus = New-TabPage '📊 İzleme'
    $statusLayout = New-Object System.Windows.Forms.TableLayoutPanel
    $statusLayout.Dock = 'Fill'
    $statusLayout.ColumnCount = 1
    $statusLayout.RowCount = 2
    [void]$statusLayout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    [void]$statusLayout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 166))

    $watch = New-Object System.Windows.Forms.RichTextBox
    $watch.Dock = 'Fill'
    $watch.Multiline = $true
    $watch.ReadOnly = $true
    $watch.WordWrap = $false
    $watch.ScrollBars = 'Vertical'
    $watch.BorderStyle = 'None'
    $watch.Font = [System.Drawing.Font]::new('Consolas', 10)
    $watchBoldFont = [System.Drawing.Font]::new('Consolas', 10, [System.Drawing.FontStyle]::Bold)
    $watch.BackColor = [System.Drawing.Color]::Black
    $watch.ForeColor = [System.Drawing.Color]::FromArgb(225, 232, 240)
    $watch.SelectionBackColor = [System.Drawing.Color]::FromArgb(48, 59, 73)
    $script:WatchPalette = @{ Cyan = [System.Drawing.Color]::FromArgb(79,220,237); Green = [System.Drawing.Color]::FromArgb(76,220,132); Yellow = [System.Drawing.Color]::FromArgb(255,215,96); Red = [System.Drawing.Color]::FromArgb(255,112,112); DarkGray = [System.Drawing.Color]::FromArgb(145,158,176); Gray = [System.Drawing.Color]::FromArgb(195,205,218); White = [System.Drawing.Color]::FromArgb(239,244,250) }
    $watch.ForeColor = [System.Drawing.Color]::FromArgb(218, 228, 240)
    $watch.Padding = [System.Windows.Forms.Padding]::new(16)
    $watch.DetectUrls = $false
    $watch.SelectionIndent = 16
    $watch.SelectionRightIndent = 12
    $watch.Text = "İzleme hazırlanıyor…`r`n`r`nDurum bilgisi yüklendiğinde burada görünecek."
    $watchPanel = New-Object System.Windows.Forms.Panel
    $watchPanel.Dock = 'Fill'
    $watchPanel.Padding = [System.Windows.Forms.Padding]::new(8)
    $watchPanel.BackColor = [System.Drawing.Color]::Black
    $watchPanel.Controls.Add($watch)

    $watchFooter = New-Object System.Windows.Forms.TableLayoutPanel
    $watchFooter.Dock = 'Fill'
    $watchFooter.ColumnCount = 1
    $watchFooter.RowCount = 4
    $watchFooter.BackColor = [System.Drawing.Color]::White
    $watchFooter.Padding = [System.Windows.Forms.Padding]::new(6, 4, 6, 4)
    [void]$watchFooter.ColumnStyles.Add([System.Windows.Forms.ColumnStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    [void]$watchFooter.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 36))
    [void]$watchFooter.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 36))
    [void]$watchFooter.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 36))
    [void]$watchFooter.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    $watchButtons = New-Object System.Windows.Forms.FlowLayoutPanel
    $watchButtons.Dock = 'Fill'
    $watchButtons.Padding = [System.Windows.Forms.Padding]::new(4, 1, 4, 1)
    $watchButtons.WrapContents = $false
    $watchButtons.AutoScroll = $false
    $watchButtons.BackColor = [System.Drawing.Color]::FromArgb(241, 248, 243)
    $watchRepairButtons = New-Object System.Windows.Forms.FlowLayoutPanel
    $watchRepairButtons.Dock = 'Fill'
    $watchRepairButtons.Padding = [System.Windows.Forms.Padding]::new(4, 1, 4, 1)
    $watchRepairButtons.WrapContents = $false
    $watchRepairButtons.AutoScroll = $false
    $watchRepairButtons.BackColor = [System.Drawing.Color]::FromArgb(246, 248, 251)
    $watchToolsButtons = New-Object System.Windows.Forms.FlowLayoutPanel
    $watchToolsButtons.Dock = 'Fill'
    $watchToolsButtons.Padding = [System.Windows.Forms.Padding]::new(4, 1, 4, 1)
    $watchToolsButtons.WrapContents = $false
    $watchToolsButtons.AutoScroll = $false
    $watchToolsButtons.BackColor = [System.Drawing.Color]::FromArgb(244, 247, 252)
    $btnStartMaint = New-Object System.Windows.Forms.Button
    $btnStartMaint.Text = 'Bakımı Başlat'
    $btnStartMaint.Width = 154; $btnStartMaint.Height = 30
    $btnStartMaint.BackColor = [System.Drawing.Color]::FromArgb(220, 239, 225)
    $btnStartMaint.ForeColor = [System.Drawing.Color]::FromArgb(29, 104, 58)
    $btnStartMaint.UseVisualStyleBackColor = $false
    $btnToggleMonitor = New-Object System.Windows.Forms.Button
    $btnToggleMonitor.Text = 'Otomatik İzlemeyi Durdur'
    $btnToggleMonitor.Width = 190; $btnToggleMonitor.Height = 30
    $btnCancelMaint = New-Object System.Windows.Forms.Button
    $btnCancelMaint.Text = 'Bakımı İptal Et'
    $btnCancelMaint.Width = 132; $btnCancelMaint.Height = 30
    $btnCancelMaint.Enabled = $false
    $btnRepair = New-Object System.Windows.Forms.Button
    $btnRepair.Text = 'Tamir'
    $btnRepair.Width = 102; $btnRepair.Height = 30
    $btnRamRepair = New-Object System.Windows.Forms.Button
    $btnRamRepair.Text = 'RAM Tamir'
    $btnRamRepair.Width = 124; $btnRamRepair.Height = 30
    $btnRamRepair.BackColor = [System.Drawing.Color]::FromArgb(231, 241, 252)
    $btnRamRepair.ForeColor = [System.Drawing.Color]::FromArgb(35, 91, 145)
    $btnRamRepair.UseVisualStyleBackColor = $false
    $btnDefenderFullScan = New-Object System.Windows.Forms.Button
    $btnDefenderFullScan.Text = 'Defender Tam Tarama'
    $btnDefenderFullScan.Width = 164; $btnDefenderFullScan.Height = 30
    $btnDefenderFullScan.BackColor = [System.Drawing.Color]::FromArgb(231, 244, 237)
    $btnDefenderFullScan.ForeColor = [System.Drawing.Color]::FromArgb(35, 111, 74)
    $btnDefenderFullScan.UseVisualStyleBackColor = $false
    $btnDesktopMaint = New-Object System.Windows.Forms.Button
    $btnDesktopMaint.Text = 'Bakım Kısayolu Oluştur'
    $btnDesktopMaint.Width = 194; $btnDesktopMaint.Height = 30
    $btnExportReport = New-Object System.Windows.Forms.Button
    $btnExportReport.Text = 'Ayrıntılı Raporu Dışa Aktar'
    $btnExportReport.Width = 224; $btnExportReport.Height = 30
    $btnCancelMaint.ForeColor = [System.Drawing.Color]::FromArgb(145, 48, 48)
    foreach ($b in @($btnStartMaint, $btnToggleMonitor, $btnCancelMaint, $btnRepair, $btnRamRepair, $btnDefenderFullScan, $btnDesktopMaint, $btnExportReport)) {
        $b.FlatStyle = 'Flat'
        $b.FlatAppearance.BorderColor = [System.Drawing.Color]::FromArgb(207, 216, 227)
        $b.Margin = [System.Windows.Forms.Padding]::new(4, 1, 5, 1)
    }
    foreach ($b in @($btnStartMaint, $btnToggleMonitor, $btnCancelMaint)) { [void]$watchButtons.Controls.Add($b) }
    foreach ($b in @($btnRepair, $btnRamRepair, $btnDefenderFullScan)) { [void]$watchRepairButtons.Controls.Add($b) }
    foreach ($b in @($btnDesktopMaint, $btnExportReport)) { [void]$watchToolsButtons.Controls.Add($b) }
    $watchHint = New-Object System.Windows.Forms.Label
    $watchHint.Dock = 'Fill'
    $watchHint.Padding = [System.Windows.Forms.Padding]::new(8, 2, 4, 0)
    $watchHint.ForeColor = [System.Drawing.Color]::FromArgb(91, 105, 122)
    $watchHint.Font = [System.Drawing.Font]::new('Segoe UI', 8.5)
    $watchHint.Text = 'RAM Tamir, Windows Bellek Tanılama aracını açar; yeniden başlatma seçimini sen yaparsın. Defender tam taraması uzun sürebilir.'
    [void]$watchFooter.Controls.Add($watchButtons, 0, 0)
    [void]$watchFooter.Controls.Add($watchRepairButtons, 0, 1)
    [void]$watchFooter.Controls.Add($watchToolsButtons, 0, 2)
    [void]$watchFooter.Controls.Add($watchHint, 0, 3)
    [void]$statusLayout.Controls.Add($watchPanel, 0, 0)
    [void]$statusLayout.Controls.Add($watchFooter, 0, 1)
    $tStatus.Controls.Add($statusLayout)
    $watchTimer = New-Object System.Windows.Forms.Timer
    # Daha seyrek yenileme, durum görünümünü akıcı tutarken arka plan sorgularını azaltır.
    $watchTimer.Interval = 5000
    $watchTimer.Add_Tick({
        try {
            [void][IdleCareUiNative]::SendMessage($watch.Handle, 0x000B, [IntPtr]::Zero, [IntPtr]::Zero)
            $script:CaptureFrame = $true
            try { Show-Status $false; $frame = $script:Frame } finally { $script:CaptureFrame = $false }
            $watch.Clear()
            foreach ($line in $frame) {
                $lineText = (($line | ForEach-Object { [string]$_.T }) -join '')
                $isHeading = ($lineText -match '^\s*(IdleCare|Adımlar|Bu bakımın sonuçları|Son bakımın sonuçları|Son olaylar)')
                $baseFont = if ($isHeading) { $watchBoldFont } else { $watch.Font }
                foreach ($seg in $line) {
                    $watch.SelectionFont = $baseFont
                    $segColor = $script:WatchPalette[[string]$seg.C]
                    $watch.SelectionColor = if ($segColor) { $segColor } else { $watch.ForeColor }
                    $watch.AppendText((ConvertTo-IdleCareLocalizedUiText ([string]$seg.T)))
                }
                $watch.AppendText([Environment]::NewLine)
            }
            $watch.SelectionFont = $watch.Font
            $watch.SelectionStart = 0
            $watch.ScrollToCaret()
            $taskNow = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
            $btnToggleMonitor.Text = if ($taskNow -and "$($taskNow.State)" -eq 'Running') { ConvertTo-IdleCareLocalizedUiText 'Otomatik İzlemeyi Durdur' } else { ConvertTo-IdleCareLocalizedUiText 'Otomatik İzlemeyi Başlat' }
            $activeNow = $false
            foreach ($d in @((Read-StatusFile 'durum-elle.json'), (Read-StatusFile 'durum.json'))) {
                if ($d -and $d.Phase -eq 'Bakim' -and $d.Pid -and (Get-Process -Id $d.Pid -ErrorAction SilentlyContinue)) { $activeNow = $true; break }
            }
            $restartNow = Read-StatusFile 'restart.json'
            $restartPending = $restartNow -and $restartNow.Pid -and (Get-Process -Id $restartNow.Pid -ErrorAction SilentlyContinue)
            if ($restartPending) {
                $btnCancelMaint.Text = ConvertTo-IdleCareLocalizedUiText 'Yeniden Başlatmayı İptal Et'
                $btnCancelMaint.Width = 160
            } else {
                $btnCancelMaint.Text = ConvertTo-IdleCareLocalizedUiText 'Bakımı İptal Et'
                $btnCancelMaint.Width = 126
            }
            $btnCancelMaint.Enabled = ($activeNow -or $restartPending)
            $btnStartMaint.Enabled = -not ($activeNow -or $restartPending)
        } catch { $watch.Text = ConvertTo-IdleCareLocalizedUiText ('İzleme bilgisi okunamadı: ' + $_.Exception.Message) }
        finally {
            [void][IdleCareUiNative]::SendMessage($watch.Handle, 0x000B, [IntPtr]::new(1), [IntPtr]::Zero)
            $watch.Invalidate()
        }
    })

    $btnStartMaint.Add_Click({
        try {
            Save-Settings
            Remove-Item -LiteralPath $CancelFile -Force -ErrorAction SilentlyContinue
            $scriptPath = $script:EntryScript
            $launchArgs = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}" -RunNow' -f $scriptPath
            Start-Process -FilePath 'powershell.exe' -ArgumentList $launchArgs -Verb RunAs -WindowStyle Hidden
            $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Bakım başlatıldı. İlerlemeyi bu İzleme ekranından takip edebilirsin.'
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Bakım başlatılamadı: ' + $_.Exception.Message) }
    })
    $repairTip = New-Object System.Windows.Forms.ToolTip
    $repairTip.SetToolTip($btnRepair, 'DISM + SFC onarımı ve C: sürücüsü için çevrimiçi CHKDSK taraması. Yalnızca sistemde sorun varsa çalıştır.')
    $repairTip.SetToolTip($btnRamRepair, 'Windows Bellek Tanılama aracını açar. RAM donanımını otomatik onarmaz; test için yeniden başlatma gerekir.')
    $repairTip.SetToolTip($btnDefenderFullScan, 'Microsoft Defender ile tüm dosya ve çalışan programları tarar. Uzun sürebilir; İzleme sekmesinden iptal edilebilir.')
    $btnRepair.Add_Click({
        try {
            $repairArgs = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -RepairSystem' -f $script:EntryScript
            Start-Process -FilePath 'powershell.exe' -ArgumentList $repairArgs -Verb RunAs -WindowStyle Normal
            $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Tamir aracı Yönetici izniyle açıldı; başlamadan önce işlemler onaylanacak.'
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Tamir aracı başlatılamadı: ' + $_.Exception.Message) }
    })
    $btnRamRepair.Add_Click({
        $answer = [System.Windows.Forms.MessageBox]::Show(
            $form,
            (ConvertTo-IdleCareLocalizedUiText 'Windows Bellek Tanılama aracı açılacak. Testi başlatmayı seçersen bilgisayar yeniden başlar; önce açık çalışmalarını kaydet. Aracı açayım mı?'),
            (ConvertTo-IdleCareLocalizedUiText 'IdleCare · RAM Tanılama'),
            [System.Windows.Forms.MessageBoxButtons]::YesNo,
            [System.Windows.Forms.MessageBoxIcon]::Warning
        )
        if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { return }
        try {
            $memoryDiagnostic = Join-Path $env:WINDIR 'System32\mdsched.exe'
            if (-not (Test-Path -LiteralPath $memoryDiagnostic)) { throw 'Windows Bellek Tanılama aracı bulunamadı.' }
            Start-Process -FilePath $memoryDiagnostic -ErrorAction Stop
            $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Bellek Tanılama açıldı. Test ve yeniden başlatma zamanını Windows penceresinden seç.'
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Bellek Tanılama başlatılamadı: ' + $_.Exception.Message) }
    })
    $btnDefenderFullScan.Add_Click({
        try {
            $scanArgs = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -DefenderFullScan' -f $script:EntryScript
            Start-Process -FilePath 'powershell.exe' -ArgumentList $scanArgs -Verb RunAs -WindowStyle Normal
            $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Defender tam taraması Yönetici izniyle açıldı; tarama başlamadan önce süre uyarısı gösterilecek.'
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Defender tam taraması başlatılamadı: ' + $_.Exception.Message) }
    })
    $btnToggleMonitor.Add_Click({
        try {
            $taskNow = Get-ScheduledTask -TaskName $TaskName -ErrorAction Stop
            $maintenanceActive = $false
            foreach ($d in @((Read-StatusFile 'durum-elle.json'), (Read-StatusFile 'durum.json'))) {
                if ($d -and $d.Phase -eq 'Bakim' -and $d.Pid -and (Get-Process -Id $d.Pid -ErrorAction SilentlyContinue)) { $maintenanceActive = $true; break }
            }
            if ("$($taskNow.State)" -eq 'Running' -and $maintenanceActive) { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Bakım sürerken izleme kapatılamaz; gerekirse “Bakımı İptal Et” düğmesini kullanın.' }
            elseif ("$($taskNow.State)" -eq 'Running') { Stop-ScheduledTask -TaskName $TaskName -ErrorAction Stop; $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Otomatik izleme durduruldu.' }
            else { Start-ScheduledTask -TaskName $TaskName -ErrorAction Stop; $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Otomatik izleme başlatıldı.' }
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('İzleme değiştirilemedi: ' + $_.Exception.Message) }
    })
    $btnCancelMaint.Add_Click({
        if ($btnCancelMaint.Enabled) {
            try {
                $restartNow = Read-StatusFile 'restart.json'
                if ($restartNow -and $restartNow.Pid -and (Get-Process -Id $restartNow.Pid -ErrorAction SilentlyContinue)) {
                    Set-Content -LiteralPath $RestartCancelFile -Value (Get-Date).ToString('o') -Encoding ASCII
                    & shutdown.exe /a 2>$null | Out-Null
                    $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'Yeniden başlatma iptal edildi.'
                } else {
                    Set-Content -LiteralPath $CancelFile -Value (Get-Date).ToString('o') -Encoding ASCII
                    $watchHint.Text = ConvertTo-IdleCareLocalizedUiText 'İptal istendi; çalışan adım güvenli biçimde tamamlanınca duracak.'
                }
            }
            catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('İptal isteği gönderilemedi: ' + $_.Exception.Message) }
        }
    })
    $btnDesktopMaint.Add_Click({
        try {
            $desktop = [Environment]::GetFolderPath('Desktop')
            New-DesktopShortcut 'Bakımı Çalıştır' ('-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}" -RunNow' -f $script:EntryScript) $true 'IdleCare bakımını yönetici izniyle hemen başlatır'
            $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ("Masaüstü kısayolu oluşturuldu: $desktop\Bakımı Çalıştır.lnk")
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Kısayol oluşturulamadı: ' + $_.Exception.Message) }
    })
    $btnExportReport.Add_Click({
        $dialog = New-Object System.Windows.Forms.SaveFileDialog
        $dialog.Title = ConvertTo-IdleCareLocalizedUiText 'Ayrıntılı bakım raporunu kaydet'
        $dialog.Filter = ConvertTo-IdleCareLocalizedUiText 'HTML raporu (*.html)|*.html|Metin raporu (*.txt)|*.txt'
        $dialog.FileName = 'IdleCare-Rapor-{0}' -f (Get-Date -Format 'yyyyMMdd-HHmm')
        $dialog.AddExtension = $true
        $dialog.DefaultExt = 'html'
        try {
            if ($dialog.ShowDialog($form) -eq [System.Windows.Forms.DialogResult]::OK) {
                Export-MaintenanceReport $dialog.FileName
                $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Bakım raporu kaydedildi: ' + $dialog.FileName)
            }
        } catch { $watchHint.Text = ConvertTo-IdleCareLocalizedUiText ('Rapor kaydedilemedi: ' + $_.Exception.Message) }
        finally { $dialog.Dispose() }
    })

    # ---- Sekme 2: Temizlik ----
    $t2 = New-TabPage '🧹 Temizlik'
    Add-Header $t2 'Geçici Dosyalar ve Önbellekler'
    Add-Num $t2 'TempEskiGun' 'Geçici dosyalar (Temp) kaç günden eskiyse silinsin' 1 365 'gün'
    Add-Check $t2 'DnsOnbellegiTemizle' 'DNS önbelleğini temizle (ipconfig /flushdns)'
    Add-Check $t2 'StoreOnbellegiTemizle' 'Microsoft Store önbelleğini sıfırla (WSReset & LocalCache)'
    Add-Check $t2 'TeslimOptimizasyonuTemizle' 'Teslim İyileştirme (Delivery Optimization) önbellek dosyalarını temizle'
    Add-Check $t2 'TarayiciOnbellegiTemizle' 'Kurulu Chrome, Edge, Brave, Opera ve Firefox tarayıcılarının önbelleğini temizle (tarayıcı kapalıysa)'
    Add-Check $t2 'KucukResimOnbellegiTemizle' 'Windows küçük resim ve simge önbelleklerini temizle (ilk açılışta yeniden oluşturulur)'
    Add-Check $t2 'DirectXShaderOnbellegiTemizle' 'DirectX shader önbelleğini temizle (oyunların ilk açılışı uzayabilir)'
    Add-Check $t2 'EkUygulamaOnbellegiTemizle' 'Kullanıcı profillerindeki uygulama önbelleklerini ve günlüklerini tara, temizle (çalıştığı algılanan uygulamalar atlanır)'
    Add-Check $t2 'WindowsGunlukleriniTemizle' 'Eski Windows CBS/DISM bakım günlüklerini temizle (sorun incelemesi için varsayılan kapalı)'
    Add-Header $t2 'Gizlilik ve Kullanım İzleri'
    Add-Check $t2 'SonKullanilanlariTemizle' 'Windows Son Kullanılanlar listesini temizle'
    Add-Check $t2 'PanoGecmisiniTemizle' 'Windows pano içeriğini temizle'
    Add-Check $t2 'TarayiciGecmisiniTemizle' 'Chrome, Edge ve Brave geçmişini temizle (tarayıcı kapalıysa; oturum/parolalar silinmez)'
    Add-Check $t2 'TarayiciOturumlariniTemizle' 'Chrome, Edge ve Brave oturum/sekme geri yükleme verilerini temizle (son oturumdaki sekmeler geri alınamaz)'
    Add-Header $t2 'İndirilenler ve Geri Dönüşüm Kutusu'
    Add-Num $t2 'IndirilenlerGun' 'İndirilenler klasöründeki dosyalar kaç günden eskiyse silinsin (0 = kapalı)' 0 3650 'gün'
    Add-Check $t2 'IndirilenlerGeriDonusumeGonder' "İndirilenler klasöründeki eski dosyaları kalıcı silmek yerine Geri Dönüşüm Kutusu'na gönder"
    Add-Num $t2 'GeriDonusumGun' 'Geri Dönüşüm Kutusu''nda kaç günden eski öğeler kalıcı silinsin (0 = dokunma)' 0 365 'gün'

    # ---- Sekme 3: Sistem & Güncellemeler ----
    $t3 = New-TabPage '⚙️ Sistem & Güncellemeler'
    Add-Header $t3 'Windows Update & Sürücüler'
    Add-Combo $t3 'WindowsGuncelle' 'Windows Güncellemeleri' @('Otomatik İndir ve Kur', 'Sadece Listele', 'Kapalı') @('kur', 'listele', 'kapali')
    Add-Combo $t3 'SurucuGuncelle' 'Sürücü Güncellemeleri (Windows Update)' @('Otomatik İndir ve Kur', 'Sadece Listele', 'Kapalı') @('kur', 'listele', 'kapali')
    Add-Header $t3 'Sistem Geri Yükleme Noktası'
    $restoreHint = New-Object System.Windows.Forms.Label
    $restoreHint.Text = 'Her bakım öncesi yeni nokta oluşturulur. Toplam sayı 10 olunca, en eskiden yeniye 6., 7. ve 8. sıra silinir.' + "`r`n" + 'Windows ve diğer uygulamaların noktaları da bu sıralamaya dahil olabilir.'
    $restoreHint.AutoSize = $true
    $restoreHint.Location = [System.Drawing.Point]::new(28, [int]$t3.Tag)
    $t3.Controls.Add($restoreHint)
    $t3.Tag = [int]$t3.Tag + 44
    $t3.Tag = [int]$t3.Tag + 14
    Add-Header $t3 'Windows Bileşen Deposu (DISM)'
    Add-Check $t3 'EskiBilesenleriTemizle' 'Eski Windows bileşenlerini temizle (DISM /StartComponentCleanup - Yer açar)'
    Add-Check $t3 'ResetBase' 'ResetBase: ağır bakımda çalıştır (eski Windows güncellemeleri kaldırılamaz)'
    $ctl['ResetBase'].Enabled = [bool]$ctl['EskiBilesenleriTemizle'].Checked
    if (-not $ctl['ResetBase'].Enabled) { $ctl['ResetBase'].Checked = $false }
    $componentCleanupChanged = {
        $enabled = [bool]$ctl['EskiBilesenleriTemizle'].Checked
        $ctl['ResetBase'].Enabled = $enabled
        if (-not $enabled) { $ctl['ResetBase'].Checked = $false }
    }.GetNewClosure()
    $ctl['EskiBilesenleriTemizle'].Add_CheckedChanged($componentCleanupChanged)
    $resetHint = New-Object System.Windows.Forms.Label
    $resetHint.Text = 'Varsayılan kapalıdır. Açılırsa haftalık ağır bakımda da çalışır ve ayar açık kalır.' + "`r`n" + 'Eski Windows güncellemeleri kaldırılamaz.'
    $resetHint.AutoSize = $true
    $resetHint.Location = [System.Drawing.Point]::new(28, [int]$t3.Tag)
    $t3.Controls.Add($resetHint)
    $t3.Tag = [int]$t3.Tag + 42
    # ---- Sekme 4: Uygulamalar (Winget & Store) ----
    $t4 = New-Object System.Windows.Forms.TabPage
    $t4.Text = '📦 Uygulamalar'
    [void]$tabs.TabPages.Add($t4)

    $tl = New-Object System.Windows.Forms.TableLayoutPanel
    $tl.Dock        = 'Fill'
    $tl.ColumnCount = 1
    $tl.RowCount    = 3
    [void]$tl.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::AutoSize))
    [void]$tl.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))
    [void]$tl.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::AutoSize))

    $opts = New-Object System.Windows.Forms.FlowLayoutPanel
    $opts.Dock          = 'Fill'
    $opts.AutoSize      = $true
    $opts.FlowDirection = 'LeftToRight'
    $opts.WrapContents  = $true
    $opts.Padding       = [System.Windows.Forms.Padding]::new(10, 6, 10, 4)

    $languageLabel = New-Object System.Windows.Forms.Label
    $languageLabel.Text = 'Uygulama dili'
    $languageLabel.AutoSize = $true
    $languageLabel.Margin = [System.Windows.Forms.Padding]::new(4, 8, 4, 3)
    $languageCombo = New-Object System.Windows.Forms.ComboBox
    $languageCombo.DropDownStyle = 'DropDownList'
    $languageCombo.Width = 230
    $languageCombo.Height = 28
    $languageCombo.Margin = [System.Windows.Forms.Padding]::new(4, 3, 16, 3)
    $languageValues = @('tr-TR', 'en-GB', 'en-US', 'ru-RU')
    foreach ($languageName in @('Türkçe', 'English (United Kingdom)', 'English (United States)', 'Русский')) {
        [void]$languageCombo.Items.Add($languageName)
    }
    $languageIndex = [array]::IndexOf($languageValues, [string]$cfg.Language)
    if ($languageIndex -lt 0) { $languageIndex = 1 }
    $languageCombo.SelectedIndex = $languageIndex
    $opts.Controls.Add($languageLabel)
    $opts.Controls.Add($languageCombo)

    function Add-FlowCheck([string]$key, [string]$text) {
        $c = New-Object System.Windows.Forms.CheckBox
        $c.Text     = $text
        $c.AutoSize = $true
        $c.Margin   = [System.Windows.Forms.Padding]::new(4, 3, 16, 3)
        $c.Checked  = [bool]$cfg[$key]
        $opts.Controls.Add($c)
        $ctl[$key] = $c
    }

    Add-FlowCheck 'UygulamalariOtomatikGuncelle' 'Uygulamaları otomatik güncelle'
    Add-FlowCheck 'MicrosoftUygulamalari' 'Microsoft ve Store uygulamalarını da güncelle'
    Add-FlowCheck 'AcikUygulamalariKapat' 'Güncellenecek uygulama açıksa kapat'
    Add-FlowCheck 'ZorlaKapat' 'Kapanmazsa zorla kapat'
    Add-FlowCheck 'GuncellemeSonrasiAcilanUygulamalariKapat' 'Güncelleme sonrası açılan uygulamaları kapat'
    Add-FlowCheck 'BilinmeyenSurumluleriDeGuncelle' 'Kurulu sürüm Unknown olsa da güncellemeyi dene'
    $btnOpenHistory = New-Object System.Windows.Forms.Button
    $btnOpenHistory.Text = 'Güncelleme Geçmişi (Beta)'
    $btnOpenHistory.AutoSize = $true
    $btnOpenHistory.Height = 28
    $btnOpenHistory.Enabled = $false
    $opts.Controls.Add($btnOpenHistory)
    $btnUpdateAllApps = New-Object System.Windows.Forms.Button
    $btnUpdateAllApps.Text = 'Tüm Uygulamaları Güncelle'
    $btnUpdateAllApps.AutoSize = $true
    $btnUpdateAllApps.Height = 30
    $btnUpdateAllApps.FlatStyle = 'Flat'
    $btnUpdateAllApps.FlatAppearance.BorderColor = [System.Drawing.Color]::FromArgb(65, 145, 95)
    $btnUpdateAllApps.BackColor = [System.Drawing.Color]::FromArgb(231, 246, 235)
    $btnUpdateAllApps.ForeColor = [System.Drawing.Color]::FromArgb(35, 105, 60)
    $btnUpdateAllApps.Font = [System.Drawing.Font]::new('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
    $opts.Controls.Add($btnUpdateAllApps)

    # Arama ve Hızlı Seçim Çubuğu
    $searchPanel = New-Object System.Windows.Forms.Panel
    $searchPanel.Height  = 38
    $searchPanel.Dock    = 'Top'
    $searchPanel.Padding = [System.Windows.Forms.Padding]::new(10, 4, 10, 4)

    $lblSearch = New-Object System.Windows.Forms.Label
    $lblSearch.Text     = '🔍 Uygulama Ara:'
    $lblSearch.AutoSize = $true
    $lblSearch.Location = [System.Drawing.Point]::new(10, 10)

    $txtSearch = New-Object System.Windows.Forms.TextBox
    $txtSearch.Location = [System.Drawing.Point]::new(125, 7)
    $txtSearch.Width    = 240

    $btnAllUpd = New-Object System.Windows.Forms.Button
    $btnAllUpd.Text     = 'Tümünü Seç'
    $btnAllUpd.Location = [System.Drawing.Point]::new(380, 5)
    $btnAllUpd.Width    = 120

    $btnNoUpd = New-Object System.Windows.Forms.Button
    $btnNoUpd.Text     = 'Hiçbirini Güncelleme'
    $btnNoUpd.Location = [System.Drawing.Point]::new(505, 5)
    $btnNoUpd.Width    = 135

    $btnReload = New-Object System.Windows.Forms.Button
    $btnReload.Text     = 'Listeyi Yenile'
    $btnReload.Location = [System.Drawing.Point]::new(645, 5)
    $btnReload.Width    = 115
    $btnReload.Height   = 28
    $btnReload.FlatStyle = 'Flat'
    $btnReload.FlatAppearance.BorderColor = [System.Drawing.Color]::FromArgb(207, 216, 227)

    $searchPanel.Controls.Add($lblSearch)
    $searchPanel.Controls.Add($txtSearch)
    $searchPanel.Controls.Add($btnAllUpd)
    $searchPanel.Controls.Add($btnNoUpd)
    $searchPanel.Controls.Add($btnReload)

    $grid = New-Object System.Windows.Forms.DataGridView
    $grid.Dock                  = 'Fill'
    $grid.AllowUserToAddRows    = $false
    $grid.AllowUserToDeleteRows = $false
    $grid.RowHeadersVisible     = $false
    $grid.SelectionMode         = 'FullRowSelect'
    $grid.AutoSizeColumnsMode   = 'Fill'
    $grid.BackgroundColor       = [System.Drawing.SystemColors]::Window
    $grid.BorderStyle            = 'None'
    $grid.EnableHeadersVisualStyles = $false
    $grid.ColumnHeadersHeight = 36
    $grid.ColumnHeadersDefaultCellStyle.BackColor = [System.Drawing.Color]::FromArgb(231, 238, 247)
    $grid.ColumnHeadersDefaultCellStyle.ForeColor = [System.Drawing.Color]::FromArgb(42, 57, 76)
    $grid.ColumnHeadersDefaultCellStyle.Font = [System.Drawing.Font]::new('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
    $grid.DefaultCellStyle.Font = [System.Drawing.Font]::new('Segoe UI', 9)
    $grid.DefaultCellStyle.SelectionBackColor = [System.Drawing.Color]::FromArgb(210, 231, 250)
    $grid.DefaultCellStyle.SelectionForeColor = [System.Drawing.Color]::FromArgb(32, 48, 66)
    $grid.AlternatingRowsDefaultCellStyle.BackColor = [System.Drawing.Color]::FromArgb(247, 249, 252)
    $grid.RowTemplate.Height = 29
    try {
        $gridType = $grid.GetType()
        $doubleBuffered = $gridType.GetProperty('DoubleBuffered', [Reflection.BindingFlags]'Instance,NonPublic')
        if ($doubleBuffered) { $doubleBuffered.SetValue($grid, $true, $null) }
    } catch {}

    $cUpd = New-Object System.Windows.Forms.DataGridViewCheckBoxColumn
    $cUpd.Name = 'upd'; $cUpd.HeaderText = 'Güncelle'; $cUpd.FillWeight = 18
    $cCls = New-Object System.Windows.Forms.DataGridViewCheckBoxColumn
    $cCls.Name = 'cls'; $cCls.HeaderText = 'Açıksa Kapat'; $cCls.FillWeight = 22
    $cName = New-Object System.Windows.Forms.DataGridViewTextBoxColumn
    $cName.Name = 'name'; $cName.HeaderText = 'Uygulama Adı'; $cName.FillWeight = 60; $cName.ReadOnly = $true
    $cId = New-Object System.Windows.Forms.DataGridViewTextBoxColumn
    $cId.Name = 'id'; $cId.HeaderText = 'Paket Kimliği'; $cId.FillWeight = 50; $cId.ReadOnly = $true
    $cVer = New-Object System.Windows.Forms.DataGridViewTextBoxColumn
    $cVer.Name = 'ver'; $cVer.HeaderText = 'Mevcut Sürüm'; $cVer.FillWeight = 25; $cVer.ReadOnly = $true
    $cNew = New-Object System.Windows.Forms.DataGridViewTextBoxColumn
    $cNew.Name = 'new'; $cNew.HeaderText = 'Yeni Sürüm'; $cNew.FillWeight = 25; $cNew.ReadOnly = $true

    foreach ($col in @($cUpd, $cCls, $cName, $cId, $cVer, $cNew)) { [void]$grid.Columns.Add($col) }

    $gridContainer = New-Object System.Windows.Forms.Panel
    $gridContainer.Dock = 'Fill'
    $gridContainer.Controls.Add($grid)
    $gridContainer.Controls.Add($searchPanel)

    $hintLabel = New-Object System.Windows.Forms.Label
    $hintLabel.Dock      = 'Fill'
    $hintLabel.Height    = 24
    $hintLabel.ForeColor = [System.Drawing.Color]::DimGray
    $hintLabel.Text      = ' İpucu: Güncellenmesini istemediğiniz uygulamanın "Güncelle" kutucuğundaki işaretini kaldırmanız yeterlidir.'

    [void]$tl.Controls.Add($opts, 0, 0)
    [void]$tl.Controls.Add($gridContainer, 0, 1)
    [void]$tl.Controls.Add($hintLabel, 0, 2)
    $t4.Controls.Add($tl)

    function Load-AppList {
        if ($script:AppInventoryProcess -and -not $script:AppInventoryProcess.HasExited) {
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Uygulama listesi arka planda alınıyor...'
            return
        }
        $wingetState = Get-WingetAvailability
        if (-not $wingetState.Available) {
            $status.Text = ConvertTo-IdleCareLocalizedUiText ([string]$wingetState.Reason)
            $script:AppListLoaded = $true
            return
        }
        try {
            $token = [guid]::NewGuid().ToString('N')
            $script:AppInventoryPath = Join-Path $env:TEMP ("IdleCare-apps-{0}.json" -f $token)
            $script:AppInventoryErrorPath = Join-Path $env:TEMP ("IdleCare-apps-{0}.err" -f $token)
            $childArgs = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}" -AppInventory -InventoryOutPath "{1}"' -f $script:EntryScript, $script:AppInventoryPath
            $script:AppInventoryProcess = Start-Process -FilePath 'powershell.exe' -ArgumentList $childArgs -WindowStyle Hidden -PassThru -RedirectStandardError $script:AppInventoryErrorPath
            $form.Cursor = [System.Windows.Forms.Cursors]::Default
            $btnReload.Enabled = $false
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Uygulama listesi arka planda yükleniyor; sekmeyi kullanmaya devam edebilirsiniz.'
            $appLoadTimer.Start()
        } catch {
            $status.Text = ConvertTo-IdleCareLocalizedUiText ('Uygulama listesi alınamadı: ' + $_.Exception.Message)
            $form.Cursor = [System.Windows.Forms.Cursors]::Default
            $btnReload.Enabled = $true
        }
    }

    $retryTimer = New-Object System.Windows.Forms.Timer
    $retryTimer.Interval = 750
    $retryTimer.Add_Tick({
        $retryProcess = $script:RetryProcess
        if (-not $retryProcess -or -not $retryProcess.HasExited) { return }
        $retryTimer.Stop()
        try {
            if (-not (Test-Path -LiteralPath $script:RetryOutputPath)) { throw 'Yeniden deneme sonucu alınamadı.' }
            $retryPayload = Get-Content -LiteralPath $script:RetryOutputPath -Raw -Encoding UTF8 | ConvertFrom-Json
            $status.Text = ConvertTo-IdleCareLocalizedUiText ([string]$retryPayload.Message)
        } catch { $status.Text = ConvertTo-IdleCareLocalizedUiText ('Yeniden deneme sonucu okunamadı: ' + $_.Exception.Message) }
        finally {
            $form.Cursor = [System.Windows.Forms.Cursors]::Default
            Remove-Item -LiteralPath $script:RetryOutputPath, $script:RetryErrorPath -Force -ErrorAction SilentlyContinue
            try { $retryProcess.Dispose() } catch {}
            $script:RetryProcess = $null
            $script:RetryOutputPath = $null
            $script:RetryErrorPath = $null
            & $refreshHistory
        }
    })

    $appLoadTimer = New-Object System.Windows.Forms.Timer
    $appLoadTimer.Interval = 750
    $appLoadTimer.Add_Tick({
        $worker = $script:AppInventoryProcess
        if (-not $worker -or -not $worker.HasExited) { return }
        $appLoadTimer.Stop()
        try {
            if (-not (Test-Path -LiteralPath $script:AppInventoryPath)) {
                $errText = if (Test-Path -LiteralPath $script:AppInventoryErrorPath) { (Get-Content -LiteralPath $script:AppInventoryErrorPath -Raw -ErrorAction SilentlyContinue).Trim() } else { '' }
                throw $(if ($errText) { $errText } else { 'Uygulama listesi sonucu alınamadı.' })
            }
            $payload = Get-Content -LiteralPath $script:AppInventoryPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($payload.Error) { throw [string]$payload.Error }
            $grid.Rows.Clear()
            foreach ($item in @($payload.Rows)) {
                [void]$grid.Rows.Add([bool]$item.Update, [bool]$item.Close, [string]$item.Name, [string]$item.Id, [string]$item.Version, [string]$item.Available)
            }
            $status.Text = ConvertTo-IdleCareLocalizedUiText ("{0} uygulama listelendi, {1} tanesi için yeni güncelleme mevcut." -f $grid.Rows.Count, [int]$payload.UpgradeCount)
            $script:AppListLoaded = $true
        } catch {
            $status.Text = ConvertTo-IdleCareLocalizedUiText ('Uygulama listesi alınamadı: ' + $_.Exception.Message)
        } finally {
            $btnReload.Enabled = $true
            $form.Cursor = [System.Windows.Forms.Cursors]::Default
            Remove-Item -LiteralPath $script:AppInventoryPath, $script:AppInventoryErrorPath -Force -ErrorAction SilentlyContinue
            $script:AppInventoryProcess.Dispose()
            $script:AppInventoryProcess = $null
        }
    })

    # Arama filtresi
    $txtSearch.Add_TextChanged({
        $filter = $txtSearch.Text.Trim().ToLower()
        $grid.CurrentCell = $null
        foreach ($row in $grid.Rows) {
            if (-not $filter) {
                $row.Visible = $true
                continue
            }
            $name = "$($row.Cells['name'].Value)".ToLower()
            $id   = "$($row.Cells['id'].Value)".ToLower()
            $row.Visible = ($name.Contains($filter) -or $id.Contains($filter))
        }
    })

    function Save-Settings {
        $settingsFilePath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'temizle geçmişi\ayarlar.json'
        foreach ($k in @($ctl.Keys)) {
            $c = $ctl[$k]
            if ($c -is [System.Windows.Forms.CheckBox])          { $cfg[$k] = [bool]$c.Checked }
            elseif ($c -is [System.Windows.Forms.NumericUpDown]) { $cfg[$k] = [int]$c.Value }
            elseif ($c -is [System.Windows.Forms.ComboBox])       { $cfg[$k] = $comboVals[$k][$c.SelectedIndex] }
        }
        $cfg.EkOlculuAglar = @($ctl['EkOlculuAglarInput'].Text -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
        if ($languageCombo.SelectedIndex -ge 0) { $cfg.Language = $languageValues[$languageCombo.SelectedIndex] }
        if ($grid.Rows.Count -gt 0) {
            $gridIds = @{}
            $excl    = @()
            $noClose = @()
            foreach ($row in $grid.Rows) {
                $id = "$($row.Cells['id'].Value)"
                $gridIds[$id] = $true
                if (-not [bool]$row.Cells['upd'].Value) { $excl += $id }
                if (-not [bool]$row.Cells['cls'].Value) { $noClose += $id }
            }
            foreach ($id in @($cfg.UygulamaHaricListesi))      { if (-not $gridIds.ContainsKey($id)) { $excl += $id } }
            foreach ($id in @($cfg.KapatilmayacakUygulamalar)) { if (-not $gridIds.ContainsKey($id)) { $noClose += $id } }
            $cfg.UygulamaHaricListesi      = @($excl | Select-Object -Unique)
            $cfg.KapatilmayacakUygulamalar = @($noClose | Select-Object -Unique)
        }
        try {
            $settingsDirectory = Split-Path -Parent $settingsFilePath
            New-Item -ItemType Directory -Force -Path $settingsDirectory -ErrorAction Stop | Out-Null
            $cfg | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsFilePath -Encoding UTF8 -ErrorAction Stop
            $status.Text = ConvertTo-IdleCareLocalizedUiText ("Ayarlar başarıyla kaydedildi ({0:HH:mm:ss})." -f (Get-Date))
            $status.ForeColor = [System.Drawing.Color]::DarkGreen
        } catch {
            $status.Text = ConvertTo-IdleCareLocalizedUiText ('Kaydedilemedi: ' + $_.Exception.Message)
            $status.ForeColor = [System.Drawing.Color]::Red
        }
    }

    $btnReload.Add_Click({ Load-AppList })
    $btnUpdateAllApps.Add_Click({
        if ($script:AppInventoryProcess -and -not $script:AppInventoryProcess.HasExited) {
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Uygulama listesi yükleniyor; tamamlanınca yeniden deneyin.'
            return
        }
        if (-not $script:AppListLoaded) {
            Load-AppList
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Uygulama listesi yenileniyor; tamamlanınca güncellemeyi başlatın.'
            return
        }
        $warning = 'Winget''in bulduğu tüm uygun uygulama güncellemeleri yüklenecek. Otomatik güncelleme dışında bıraktığınız uygulamalar da bu tek seferlik işlemde güncellenir. Açık uygulamalar ayarlarınıza göre kapatılabilir; kaydedilmemiş çalışmalarınızı kaydedin.' + [Environment]::NewLine + [Environment]::NewLine + 'Devam edilsin mi?'
        $warning = ConvertTo-IdleCareLocalizedUiText $warning
        $answer = [System.Windows.Forms.MessageBox]::Show($warning, (ConvertTo-IdleCareLocalizedUiText 'Tüm uygulamaları güncelle'), [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Warning)
        if ($answer -ne [System.Windows.Forms.DialogResult]::Yes) { return }
        Save-Settings
        $updateArgs = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -UpdateAppsNow' -f $script:EntryScript
        try {
            Start-Process -FilePath 'powershell.exe' -ArgumentList $updateArgs -Verb RunAs -WindowStyle Normal
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Yönetici izni istendi; uygulama güncellemeleri yeni pencerede başlayacak.'
        } catch {
            $status.Text = ConvertTo-IdleCareLocalizedUiText ('Güncelleme başlatılamadı: ' + $_.Exception.Message)
            $status.ForeColor = [System.Drawing.Color]::Red
        }
    })
    $btnAllUpd.Add_Click({
        foreach ($row in $grid.Rows) { if ($row.Visible) { $row.Cells['upd'].Value = $true } }
    })
    $btnNoUpd.Add_Click({
        foreach ($row in $grid.Rows) { if ($row.Visible) { $row.Cells['upd'].Value = $false } }
    })
    $btnSave.Add_Click({ Save-Settings })
    $btnReset.Add_Click({
        $ans = [System.Windows.Forms.MessageBox]::Show((ConvertTo-IdleCareLocalizedUiText 'Tüm ayarları varsayılan fabrika ayarlarına döndürmek istiyor musunuz?'), (ConvertTo-IdleCareLocalizedUiText 'Varsayılana Sıfırla'), [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Question)
        if ($ans -eq [System.Windows.Forms.DialogResult]::Yes) {
            $settingsFilePath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'temizle geçmişi\ayarlar.json'
            $def = Get-DefaultConfig
            foreach ($k in $def.Keys) { $cfg[$k] = $def[$k] }
            $languageCombo.SelectedIndex = [array]::IndexOf($languageValues, [string]$def.Language)
            foreach ($k in @($ctl.Keys)) {
                $c = $ctl[$k]
                if ($c -is [System.Windows.Forms.CheckBox]) { $c.Checked = [bool]$cfg[$k] }
                elseif ($c -is [System.Windows.Forms.NumericUpDown]) { $c.Value = [math]::Min($c.Maximum, [math]::Max($c.Minimum, [int]$cfg[$k])) }
                elseif ($c -is [System.Windows.Forms.ComboBox]) {
                    $idx = [array]::IndexOf($comboVals[$k], "$($cfg[$k])".ToLower())
                    if ($idx -ge 0) { $c.SelectedIndex = $idx }
                }
            }
            $cfg.UygulamaHaricListesi = @()
            $cfg.KapatilmayacakUygulamalar = @()
            $ctl['EkOlculuAglarInput'].Text = ''
            foreach ($row in $grid.Rows) { $row.Cells['upd'].Value = $true; $row.Cells['cls'].Value = $true }
            try {
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $settingsFilePath) -ErrorAction Stop | Out-Null
                $cfg | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsFilePath -Encoding UTF8 -ErrorAction Stop
            } catch {}
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Varsayılan ayarlar uygulandı ve kaydedildi.'
        }
    })

    # ---- Güncelleme geçmişi ----
    $tHistory = New-TabPage '🕘 Güncelleme Geçmişi (Beta)'
    $tHistory.Enabled = $false
    $historyHeader = New-Object System.Windows.Forms.Panel
    $historyHeader.Dock = 'Top'
    $historyHeader.Height = 58
    $historyHeader.Padding = [System.Windows.Forms.Padding]::new(14, 10, 14, 8)
    $historyTitle = New-Object System.Windows.Forms.Label
    $historyTitle.Text = 'Uygulama ve sürücü güncellemeleri'
    $historyTitle.AutoSize = $true
    $historyTitle.Font = [System.Drawing.Font]::new('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
    $historyTitle.Location = [System.Drawing.Point]::new(4, 15)
    $retryFailedButton = New-Object System.Windows.Forms.Button
    $retryFailedButton.Text = 'Seçileni Tekrar Dene'
    $retryFailedButton.Size = [System.Drawing.Size]::new(150, 30)
    $retryFailedButton.Enabled = $false
    $historyRefresh = New-Object System.Windows.Forms.Button
    $historyRefresh.Text = 'Yenile'
    $historyRefresh.Size = [System.Drawing.Size]::new(80, 30)
    $historyActions = New-Object System.Windows.Forms.FlowLayoutPanel
    $historyActions.Dock = 'Right'
    $historyActions.Width = 250
    $historyActions.Height = 38
    $historyActions.FlowDirection = 'RightToLeft'
    $historyActions.WrapContents = $false
    $historyActions.Padding = [System.Windows.Forms.Padding]::new(0, 2, 4, 2)
    $historyActions.Controls.Add($historyRefresh)
    $historyActions.Controls.Add($retryFailedButton)
    $historyHeader.Controls.Add($historyTitle)
    $historyHeader.Controls.Add($historyActions)
    $historyGrid = New-Object System.Windows.Forms.DataGridView
    $historyGrid.Dock = 'Fill'
    $historyGrid.ReadOnly = $true
    $historyGrid.AllowUserToAddRows = $false
    $historyGrid.AllowUserToDeleteRows = $false
    $historyGrid.RowHeadersVisible = $false
    $historyGrid.AutoSizeColumnsMode = 'Fill'
    $historyGrid.SelectionMode = 'FullRowSelect'
    $historyGrid.BackgroundColor = [System.Drawing.Color]::White
    $historyGrid.Columns.Add('date', 'Tarih') | Out-Null
    $historyGrid.Columns.Add('source', 'Kaynak') | Out-Null
    $historyGrid.Columns.Add('name', 'Güncelleme') | Out-Null
    $historyGrid.Columns.Add('result', 'Sonuç') | Out-Null
    $historyGrid.Columns.Add('details', 'Ayrıntı') | Out-Null
    $historyGrid.Columns['date'].FillWeight = 22
    $historyGrid.Columns['source'].FillWeight = 15
    $historyGrid.Columns['name'].FillWeight = 28
    $historyGrid.Columns['result'].FillWeight = 13
    $historyGrid.Columns['details'].FillWeight = 22
    $tHistory.Controls.Add($historyGrid)
    $tHistory.Controls.Add($historyHeader)
    $refreshHistory = {
        $historyGrid.Rows.Clear()
        $historyCount = 0
        $historyFilePath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'temizle geçmişi\guncelleme-gecmisi.json'
        try {
            if (Test-Path -LiteralPath $historyFilePath) {
                $historyContent = Get-Content -LiteralPath $historyFilePath -Raw -Encoding UTF8
                if ($historyContent.Trim()) {
                    $historyItems = @($historyContent | ConvertFrom-Json)
                    foreach ($entry in @($historyItems | Sort-Object Date -Descending)) {
                        $rowIndex = $historyGrid.Rows.Add([string]$entry.Date, [string]$entry.Source, [string]$entry.Name, [string]$entry.Result, [string]$entry.Details)
                        $historyGrid.Rows[$rowIndex].Tag = $entry
                        $historyCount++
                    }
                }
            }
            if ($historyCount -eq 0) { $historyTitle.Text = 'Henüz güncelleme kaydı yok' }
            else { $historyTitle.Text = "Uygulama ve sürücü güncellemeleri · $historyCount kayıt" }
        } catch { $status.Text = ConvertTo-IdleCareLocalizedUiText ('Güncelleme geçmişi okunamadı: ' + $_.Exception.Message) }
    }.GetNewClosure()
    $historyRefresh.Add_Click($refreshHistory)
    $historyGrid.Add_SelectionChanged({
        $selectedEntry = if ($historyGrid.CurrentRow) { $historyGrid.CurrentRow.Tag } else { $null }
        $retryFailedButton.Enabled = [bool]($selectedEntry -and $selectedEntry.Source -eq 'winget' -and $selectedEntry.Result -eq 'Başarısız' -and $selectedEntry.Id)
    })
    $retryFailedButton.Add_Click({
        $entry = if ($historyGrid.CurrentRow) { $historyGrid.CurrentRow.Tag } else { $null }
        if (-not $entry -or $entry.Source -ne 'winget' -or $entry.Result -ne 'Başarısız' -or -not $entry.Id) { return }
        foreach ($statusFile in @('durum-elle.json', 'durum.json')) {
            $maintenanceNow = Read-StatusFile $statusFile
            if ($maintenanceNow -and $maintenanceNow.Phase -eq 'Bakim' -and $maintenanceNow.Pid -and (Get-Process -Id $maintenanceNow.Pid -ErrorAction SilentlyContinue)) {
                $status.Text = ConvertTo-IdleCareLocalizedUiText 'Bakım devam ederken güncelleme yeniden denenemez. Bakım bitince tekrar dene.'
                return
            }
        }
        $retryFailedButton.Enabled = $false
        $form.Cursor = [System.Windows.Forms.Cursors]::WaitCursor
        $status.Text = ConvertTo-IdleCareLocalizedUiText ("{0} güncellemesi yeniden deneniyor..." -f $entry.Name)
        try {
            $script:RetryOutputPath = Join-Path $env:TEMP ("IdleCare-retry-{0}.json" -f [guid]::NewGuid().ToString('N'))
            $script:RetryErrorPath = Join-Path $env:TEMP ("IdleCare-retry-{0}.err" -f [guid]::NewGuid().ToString('N'))
            $retryArgs = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "{0}" -RetryWingetId "{1}" -RetryOutputPath "{2}"' -f $script:EntryScript, [string]$entry.Id, $script:RetryOutputPath
            $script:RetryProcess = Start-Process -FilePath 'powershell.exe' -ArgumentList $retryArgs -WindowStyle Hidden -PassThru -RedirectStandardError $script:RetryErrorPath
            $retryTimer.Start()
        } catch {
            $form.Cursor = [System.Windows.Forms.Cursors]::Default
            $status.Text = ConvertTo-IdleCareLocalizedUiText ('Güncelleme yeniden başlatılamadı: ' + $_.Exception.Message)
            $retryFailedButton.Enabled = $true
        }
    })
    $btnOpenHistory.Add_Click({ $tabs.SelectedTab = $tHistory; & $refreshHistory })
    & $refreshHistory

    # ---- Sağlık geçmişi: zaman serisi ve kısa grafikler ----
    $tHealth = New-TabPage '📈 Sağlık Geçmişi (Beta)'
    $tHealth.Enabled = $false
    $healthLayout = New-Object System.Windows.Forms.TableLayoutPanel
    $healthLayout.Dock = 'Fill'
    $healthLayout.ColumnCount = 1
    $healthLayout.RowCount = 3
    [void]$healthLayout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 42))
    [void]$healthLayout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Absolute, 78))
    [void]$healthLayout.RowStyles.Add([System.Windows.Forms.RowStyle]::new([System.Windows.Forms.SizeType]::Percent, 100))

    $healthHeader = New-Object System.Windows.Forms.Panel
    $healthHeader.Dock = 'Fill'
    $healthTitle = New-Object System.Windows.Forms.Label
    $healthTitle.Text = 'Son 365 tam bakım döngüsü · veriler her bakım tamamlandığında kaydedilir'
    $healthTitle.AutoSize = $true
    $healthTitle.Location = [System.Drawing.Point]::new(12, 12)
    $healthRefresh = New-Object System.Windows.Forms.Button
    $healthRefresh.Text = 'Yenile'
    $healthRefresh.Size = [System.Drawing.Size]::new(90, 28)
    $healthRefresh.Dock = 'Right'
    $healthHeader.Controls.Add($healthTitle)
    $healthHeader.Controls.Add($healthRefresh)
    [void]$healthLayout.Controls.Add($healthHeader, 0, 0)

    $healthStats = New-Object System.Windows.Forms.Label
    $healthStats.Dock = 'Fill'
    $healthStats.Padding = [System.Windows.Forms.Padding]::new(14, 8, 10, 4)
    $healthStats.BackColor = [System.Drawing.Color]::White
    $healthStats.Font = [System.Drawing.Font]::new('Consolas', 10)
    $healthStats.Text = 'Sağlık geçmişi hazırlanıyor…'
    [void]$healthLayout.Controls.Add($healthStats, 0, 1)

    $healthGrid = New-Object System.Windows.Forms.DataGridView
    $healthGrid.Dock = 'Fill'
    $healthGrid.ReadOnly = $true
    $healthGrid.AllowUserToAddRows = $false
    $healthGrid.AllowUserToDeleteRows = $false
    $healthGrid.RowHeadersVisible = $false
    $healthGrid.AutoSizeColumnsMode = 'Fill'
    $healthGrid.SelectionMode = 'FullRowSelect'
    $healthGrid.BackgroundColor = [System.Drawing.Color]::White
    $healthHasBattery = Test-HasBattery
    $healthColumns = New-Object 'System.Collections.Generic.List[object]'
    $healthColumns.Add(@('date', 'Tarih', 22))
    $healthColumns.Add(@('free', 'C: boş alan', 14))
    $healthColumns.Add(@('freePct', 'C: boş %', 11))
    if ($healthHasBattery) { $healthColumns.Add(@('battery', 'Pil sağlığı', 12)) }
    $healthColumns.Add(@('restart', 'Yeniden başlatma', 16))
    $healthColumns.Add(@('uptime', 'Çalışma süresi', 13))
    $healthColumns.Add(@('errors', 'Hata 24 sa', 10))
    $healthColumns.Add(@('critical', 'Kritik 24 sa', 10))
    $healthColumns.Add(@('serious', 'Ciddi olay', 10))
    foreach ($column in $healthColumns) {
        $columnIndex = $healthGrid.Columns.Add([string]$column[0], [string]$column[1])
        $healthGrid.Columns[$columnIndex].FillWeight = [float]$column[2]
    }
    [void]$healthLayout.Controls.Add($healthGrid, 0, 2)
    $tHealth.Controls.Add($healthLayout)

    $loadHealthHistory = {
        $healthGrid.Rows.Clear()
        $records = @(Get-HealthHistory | Sort-Object CapturedAt)
        if ($records.Count -eq 0) {
            if ($healthHasBattery) {
                $batteryHealth = Get-BatteryHealth
                $batteryText = if ($batteryHealth) { '%{0}' -f $batteryHealth.Percent } else { 'kapasite verisi alınamadı' }
                $healthStats.Text = "Henüz bakım geçmişi yok.`r`nPil sağlığı  $batteryText"
            } else {
                $healthStats.Text = 'Henüz tamamlanmış bakım kaydı yok. İlk bakım tamamlandığında sağlık eğilimleri burada görünür.'
            }
            return
        }
        $cFreeValues = @()
        $batteryValues = @()
        $seriousValues = @()
        foreach ($record in $records) {
            $c = @($record.Volumes | Where-Object { $_.Drive -eq 'C' } | Select-Object -First 1)
            $cFreeValues += $(if ($c.Count -gt 0) { [double]$c[0].FreeBytes / 1GB } else { $null })
            if ($healthHasBattery) { $batteryValues += $(if ($null -ne $record.BatteryPercent) { [double]$record.BatteryPercent } else { $null }) }
            $seriousValues += [double]$record.SeriousEvents24h
        }
        $latest = $records[-1]
        $latestC = @($latest.Volumes | Where-Object { $_.Drive -eq 'C' } | Select-Object -First 1)
        $latestFree = if ($latestC.Count -gt 0) { '{0:N1} GB' -f ([double]$latestC[0].FreeBytes / 1GB) } else { 'yok' }
        $summaryLines = @("C: boş alan  $latestFree  $(Format-HealthSparkline $cFreeValues)")
        if ($healthHasBattery) {
            $batteryRecord = @($records | Where-Object { $null -ne $_.BatteryPercent } | Select-Object -Last 1)
            $batteryHealth = if ($batteryRecord.Count -gt 0) { [pscustomobject]@{ Percent = [int]$batteryRecord[0].BatteryPercent } } else { Get-BatteryHealth }
            $latestBattery = if ($batteryHealth) { '%{0}' -f $batteryHealth.Percent } else { 'kapasite verisi alınamadı' }
            $summaryLines += "Pil sağlığı  $latestBattery  $(Format-HealthSparkline $batteryValues)"
        }
        $summaryLines += "Ciddi olaylar (24 sa)  $($latest.SeriousEvents24h)  $(Format-HealthSparkline $seriousValues)"
        $healthStats.Text = $summaryLines -join "`r`n"

        foreach ($record in @($records | Sort-Object CapturedAt -Descending)) {
            $c = @($record.Volumes | Where-Object { $_.Drive -eq 'C' } | Select-Object -First 1)
            $cFree = if ($c.Count -gt 0) { '{0:N1} GB' -f ([double]$c[0].FreeBytes / 1GB) } else { '—' }
            $cPct = if ($c.Count -gt 0) { '%{0:N1}' -f [double]$c[0].FreePercent } else { '—' }
            $batteryText = if ($null -ne $record.BatteryPercent) { '%{0}' -f $record.BatteryPercent } else { '—' }
            $restartText = if ($record.RestartPending) { 'Gerekli' } else { '' }
            $uptimeText = if ($null -ne $record.UptimeDays) { '{0:N1} gün' -f [double]$record.UptimeDays } else { '—' }
            $dateText = [string]$record.CapturedAt
            try { $dateText = ([datetime]$record.CapturedAt).ToString('dd.MM.yyyy HH:mm') } catch {}
            if ($healthHasBattery) {
                [void]$healthGrid.Rows.Add($dateText, $cFree, $cPct, $batteryText, $restartText, $uptimeText,
                    [string]$record.SystemErrors24h, [string]$record.SystemCritical24h, [string]$record.SeriousEvents24h)
            } else {
                [void]$healthGrid.Rows.Add($dateText, $cFree, $cPct, $restartText, $uptimeText,
                    [string]$record.SystemErrors24h, [string]$record.SystemCritical24h, [string]$record.SeriousEvents24h)
            }
        }
    }.GetNewClosure()
    $healthRefresh.Add_Click({ & $loadHealthHistory })
    & $loadHealthHistory

    $script:AppListLoaded = $false
    $t4.BackColor = [System.Drawing.Color]::FromArgb(248, 250, 253)
    $tabs.Add_Selected({ if ($tabs.SelectedTab -eq $t4 -and -not $script:AppListLoaded) { Load-AppList } })
    $tabs.Add_Selected({ if ($tabs.SelectedTab -eq $tHealth) { & $loadHealthHistory } })
    $tabs.Add_Selecting({
        if ($_.TabPage -eq $tHistory -or $_.TabPage -eq $tHealth) {
            $_.Cancel = $true
            $status.Text = ConvertTo-IdleCareLocalizedUiText 'Bu bölüm Beta aşamasında ve şimdilik kapalı.'
        }
    }.GetNewClosure())
    $tabs.Add_Selected({
        if ($tabs.SelectedTab -eq $tStatus) { $watchTimer.Start() }
        else { $watchTimer.Stop() }
    })
    $tabs.SelectedTab = $tStatus
    $form.Add_Shown({ $watchTimer.Start() })
    $form.Add_FormClosed({
        $watchTimer.Stop(); $appLoadTimer.Stop(); $retryTimer.Stop()
        if ($script:AppInventoryProcess) {
            try { if (-not $script:AppInventoryProcess.HasExited) { $script:AppInventoryProcess.Kill() } } catch {}
            try { $script:AppInventoryProcess.Dispose() } catch {}
            Remove-Item -LiteralPath $script:AppInventoryPath, $script:AppInventoryErrorPath -Force -ErrorAction SilentlyContinue
            $script:AppInventoryProcess = $null
        }
        $watchTimer.Dispose(); $appLoadTimer.Dispose(); $retryTimer.Dispose(); $watchBoldFont.Dispose(); $repairTip.Dispose()
    })
    $form.Controls.Add($tabs)
    $form.Controls.Add($bottom)
    $uiTranslations = Get-IdleCareUiTranslations
    $script:UiTranslationMap = $uiTranslations
    $translateUi = {
        param([string]$text, [string]$language)
        if ($language -eq 'tr-TR' -or -not $uiTranslations.ContainsKey($text)) { return $text }
        $row = $uiTranslations[$text]
        switch ($language) {
            'en-GB' { return [string]$row[1] }
            'en-US' { return [string]$row[2] }
            'ru-RU' { return [string]$row[3] }
            default { return $text }
        }
    }.GetNewClosure()
    $localizedUi = New-Object System.Collections.ArrayList
    foreach ($tabPage in $tabs.TabPages) {
        [void]$localizedUi.Add([pscustomobject]@{ Kind = 'Text'; Control = $tabPage; Source = [string]$tabPage.Text })
    }
    $pendingControls = New-Object System.Collections.Stack
    $pendingControls.Push($form)
    foreach ($tabPage in $tabs.TabPages) { $pendingControls.Push($tabPage) }
    while ($pendingControls.Count -gt 0) {
        $parent = $pendingControls.Pop()
        foreach ($control in $parent.Controls) {
            if ($control -eq $languageCombo) { continue }
            if ($control -is [System.Windows.Forms.DataGridView]) {
                foreach ($column in $control.Columns) {
                    [void]$localizedUi.Add([pscustomobject]@{ Kind = 'Column'; Control = $column; Source = [string]$column.HeaderText })
                }
            } elseif ($control -is [System.Windows.Forms.ComboBox]) {
                $items = @($control.Items | ForEach-Object { [string]$_ })
                [void]$localizedUi.Add([pscustomobject]@{ Kind = 'Combo'; Control = $control; Source = $items; Selected = [int]$control.SelectedIndex })
            } elseif (-not [string]::IsNullOrWhiteSpace([string]$control.Text)) {
                [void]$localizedUi.Add([pscustomobject]@{ Kind = 'Text'; Control = $control; Source = [string]$control.Text })
            }
            if ($control.Controls -and $control.Controls.Count -gt 0) { $pendingControls.Push($control) }
        }
    }
    $applyUiLanguage = {
        param([string]$language)
        foreach ($item in $localizedUi) {
            if ($item.Kind -eq 'Combo') {
                $combo = $item.Control
                $selected = [int]$item.Selected
                $combo.Items.Clear()
                foreach ($choice in $item.Source) { [void]$combo.Items.Add((& $translateUi ([string]$choice) $language)) }
                if ($selected -ge 0 -and $selected -lt $combo.Items.Count) { $combo.SelectedIndex = $selected }
            } elseif ($item.Kind -eq 'Column') {
                $item.Control.HeaderText = (& $translateUi ([string]$item.Source) $language)
            } else {
                $item.Control.Text = (& $translateUi ([string]$item.Source) $language)
            }
        }
    }.GetNewClosure()
    & $applyUiLanguage $script:UiLanguage
    $languageCombo.Add_SelectedIndexChanged({
        if ($languageCombo.SelectedIndex -lt 0) { return }
        $selectedLanguage = $languageValues[$languageCombo.SelectedIndex]
        $settingsFilePath = Join-Path ([Environment]::GetFolderPath('Desktop')) 'temizle geçmişi\ayarlar.json'
        $script:UiLanguage = $selectedLanguage
        $cfg.Language = $selectedLanguage
        & $applyUiLanguage $selectedLanguage
        $status.Text = (& $translateUi 'Language saved.' $selectedLanguage)
        try {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $settingsFilePath) -ErrorAction Stop | Out-Null
            $cfg | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $settingsFilePath -Encoding UTF8 -ErrorAction Stop
            $status.ForeColor = [System.Drawing.Color]::DarkGreen
        } catch {
            $status.Text = (& $translateUi 'Language could not be saved.' $selectedLanguage) + ' ' + $_.Exception.Message
            $status.ForeColor = [System.Drawing.Color]::Red
        }
    }.GetNewClosure())
    [void]$form.ShowDialog()
}

# ================= BAŞLANGIÇ KONTROLÜ =================
$script:Cfg   = Get-Config
$script:UiLanguage = [string]$script:Cfg.Language
$script:UiTranslationMap = Get-IdleCareUiTranslations
$script:State = Get-State

if ($PreviewCleanup) {
    try { [void](Show-CleanupPreviewDialog $false) }
    catch { Write-Host ("Temizlik önizlemesi açılamadı: " + $_.Exception.Message) -ForegroundColor Yellow }
    return
}

if ($RepairSystem) {
    Invoke-SystemRepair
    return
}

if ($DefenderFullScan) {
    Invoke-DefenderFullScan
    return
}

if ($UpdateAppsNow) {
    Invoke-AppsUpdateNow
    return
}

if ($RetryWingetId) {
    $retryPayload = [ordered]@{ Success = $false; Message = '' }
    try {
        if ($RetryWingetId -cnotmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw 'Paket kimliği geçersiz.' }
        $check = Invoke-Winget @('upgrade', '--include-unknown', '--accept-source-agreements') 5
        if ($check.ExitCode -ne 0 -or $check.TimedOut) { throw 'Güncelleme listesi yeniden alınamadı; ayrıntı loglarını kontrol edin.' }
        $checkTables = ConvertFrom-WingetTables $check.Output
        $availableRows = @(@($checkTables.Upgrade) + @($checkTables.Explicit))
        $targetRow = $availableRows | Where-Object { $_.Id -eq $RetryWingetId } | Select-Object -First 1
        if (-not $targetRow) {
            $retryPayload.Message = 'winget artık bu uygulama için güncelleme sunmuyor; liste yenilenmiş olabilir.'
        } else {
            $script:Manual = $true
            $retryStartedAt = Get-Date
            $script:Cfg.UygulamalariOtomatikGuncelle = $true
            $script:Cfg.UygulamaHaricListesi = @(@($script:Cfg.UygulamaHaricListesi) + @($availableRows | Where-Object { $_.Id -ne $RetryWingetId } | ForEach-Object { $_.Id }) | Select-Object -Unique)
            Step-Apps
            $historyEntry = $null
            if (Test-Path -LiteralPath $UpdateHistoryPath) {
                $historyEntry = @((Get-Content -LiteralPath $UpdateHistoryPath -Raw -Encoding UTF8 | ConvertFrom-Json) | Where-Object { $_.Id -eq $RetryWingetId -and ([datetime]$_.Date) -ge $retryStartedAt.AddSeconds(-2) } | Sort-Object Date -Descending | Select-Object -First 1)
                if ($historyEntry.Count -gt 0) { $historyEntry = $historyEntry[0] }
            }
            if ($historyEntry) {
                $retryPayload.Success = ($historyEntry.Result -eq 'Kuruldu')
                $retryPayload.Message = if ($retryPayload.Success) { "$($targetRow.Name): güncelleme tamamlandı." } else { "$($targetRow.Name): $($historyEntry.Details)" }
            } else {
                $retryPayload.Message = "$($targetRow.Name): yeniden deneme tamamlandı, ancak winget bir kurulum sonucu kaydetmedi. Ayarlardaki hariç tutma seçeneklerini kontrol edin."
            }
        }
    } catch { $retryPayload.Message = 'Yeniden deneme başarısız: ' + $_.Exception.Message }
    if ($RetryOutputPath) {
        try { $retryPayload | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $RetryOutputPath -Encoding UTF8 } catch {}
    }
    return
}

if ($AppInventory) {
    try {
        $cfg = Get-Config
        $lst = Invoke-Winget @('list', '--accept-source-agreements') 3
        $upg = Invoke-Winget @('upgrade', '--include-unknown', '--accept-source-agreements') 3
        $installed = ConvertFrom-WingetTables $lst.Output
        $upTables = ConvertFrom-WingetTables $upg.Output
        $robloxLatest = Get-LatestRobloxVersion
        $avail = @{}
        foreach ($u in (@($upTables.Upgrade) + @($upTables.Explicit))) {
            if ($u.Id -eq 'CreativeTechnology.OpenAL' -and "$($u.Version)" -match '^(Unknown|<unknown>)$' -and "$($u.Available)" -eq '1.1') { continue }
            if ($u.Id -eq 'Roblox.Roblox') {
                $userInstall = Get-RobloxPerUserInstall
                $targetVersion = if ($robloxLatest) { $robloxLatest } else { ConvertTo-RobloxVersion "$($u.Available)" }
                if ($userInstall -and $targetVersion -and $userInstall.Version -and $userInstall.Version -ge $targetVersion) { continue }
            }
            $avail[$u.Id] = $u.Available
        }
        $items = @(@($installed.Upgrade) + @($installed.Explicit)) | Where-Object { $_.Id -and ($_.Id -notmatch '^(ARP|MSIX)\\') }
        $items = @($items | Sort-Object @{ Expression = { -not $avail.ContainsKey($_.Id) } }, Name)
        $excluded = @($cfg.UygulamaHaricListesi); $noClose = @($cfg.KapatilmayacakUygulamalar); $rows = @(); $seen = @{}
        foreach ($it in $items) {
            if ($seen.ContainsKey($it.Id)) { continue }
            $seen[$it.Id] = $true
            $shownVersion = $it.Version
            if ($it.Id -eq 'Roblox.Roblox') {
                $userInstall = Get-RobloxPerUserInstall
                if ($userInstall -and $userInstall.VersionText) { $shownVersion = $userInstall.VersionText }
            } elseif ($it.Id -eq 'CreativeTechnology.OpenAL' -and "$shownVersion" -match '^(Unknown|<unknown>)$') { $shownVersion = '1.1 (winget sürüm kaydı yok)' }
            $rows += [pscustomobject]@{ Id = $it.Id; Name = $it.Name; Version = $shownVersion; Available = $(if ($avail.ContainsKey($it.Id)) { $avail[$it.Id] } else { '' }); Update = ($excluded -notcontains $it.Id); Close = ($noClose -notcontains $it.Id) }
        }
        $payload = [pscustomobject]@{ Rows = @($rows); UpgradeCount = $avail.Count }
        $payload | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $InventoryOutPath -Encoding UTF8
    } catch {
        [pscustomobject]@{ Error = $_.Exception.Message } | ConvertTo-Json -Compress | Set-Content -LiteralPath $InventoryOutPath -Encoding UTF8
    }
    return
}

if ($Ayarlar) {
    Show-SettingsWindow
    return
}

if ($Durum -or $Izle) {
    if ($Izle) {
        $script:RefreshSec = [math]::Min(30, [math]::Max(1, $Aralik))
        try {
            try { [Console]::CursorVisible = $false } catch {}
            Clear-Host
            $script:Origin = $Host.UI.RawUI.CursorPosition
            $quit = $false
            while (-not $quit) {
                Show-Status $true
                $until = (Get-Date).AddSeconds($script:RefreshSec)
                while ((Get-Date) -lt $until) {
                    try {
                        if ([Console]::KeyAvailable) {
                            $k = [Console]::ReadKey($true)
                            if (($k.KeyChar -in 'q', 'Q') -or ($k.Key -eq 'Escape')) { $quit = $true; break }
                            if ($k.KeyChar -in 'r', 'R') { $script:UiCacheAt = $null; break }
                            if ($k.KeyChar -eq '+') { $script:RefreshSec = [math]::Min(30, $script:RefreshSec + 1); break }
                            if ($k.KeyChar -eq '-') { $script:RefreshSec = [math]::Max(1, $script:RefreshSec - 1); break }
                        }
                    } catch {}
                    Start-Sleep -Milliseconds 50
                }
            }
        } finally {
            try { [Console]::CursorVisible = $true } catch {}
            Write-Host ''
        }
    } else {
        Show-Status $false
    }
    return
}

if ($RunNow) {
    $script:Manual     = $true
    Ensure-GameMode
    $script:State.Done = @()
    Write-Host "IdleCare bakımı başlatılıyor... İlerleme IdleCare İzleme sekmesinde görünür." -ForegroundColor Cyan
    Invoke-Maintenance
    Write-Host ''
    Write-Host '─────────────────────── BAKIM ÖZETİ ───────────────────────' -ForegroundColor Cyan
    foreach ($it in (Get-SummaryItems $script:State)) {
        if ($it.Warn) { Write-Host ("  ! " + $it.Text) -ForegroundColor Yellow }
        else          { Write-Host ("  ✓ " + $it.Text) -ForegroundColor Green }
    }
    Write-Host ("  Ayrıntılı Günlük: " + $Log) -ForegroundColor DarkGray
    if ($Kapat) { Wait-Close 8 }
    return
}

Write-Log "IdleCare arka plan izleme servisi başladı"
Set-Status 'Bekliyor' '' 'İzleme başladı'

# Ana Boşta Kalma Döngüsü
while ($true) {
    try {
        $script:Cfg = Get-Config
        if ($IdleMinutes -gt 0)         { $script:Cfg.BostaDakika      = $IdleMinutes }
        if ($MinHoursBetweenRuns -gt 0) { $script:Cfg.BakimAraligiSaat = $MinHoursBetweenRuns }
        Ensure-GameMode
        $script:State = Get-State

        $last    = $script:State.LastRun
        $due     = (((Get-Date) - $last).TotalHours -ge $script:Cfg.BakimAraligiSaat)
        $idleSec = [IdleTime]::Seconds()
        $need    = $script:Cfg.BostaDakika
        $why     = $null

        if (-not $due) {
            $why = "Bir sonraki bakım zamanı bekleniyor"
        } elseif ($idleSec -lt ($need * 60)) {
            $why = "Bilgisayarın boşta kalması bekleniyor"
        } elseif (Test-OnBattery) {
            $why = "Cihaz pilde çalışıyor, şarja takılması bekleniyor"
        } elseif (Test-Busy) {
            $why = "Kullanıcı meşgul (tam ekran uygulama, sesli görüşme veya yüksek CPU/indirme)"
        }

        if ($why) {
            if ($due) { Set-Status 'Bekliyor' '' $why '' ($idleSec / 60) $need } else { Set-Status 'Bekliyor' '' $why }
        } else {
            Invoke-Maintenance
        }
    } catch {
        $loopErr = $_.Exception.Message
        if ($script:LastLoopErr -ne $loopErr) {
            Write-Log "Döngü hatası: $loopErr"
            $script:LastLoopErr = $loopErr
        }
    }
    Start-Sleep -Seconds 15
}



