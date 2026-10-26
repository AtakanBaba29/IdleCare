# IdleCare

**Simple maintenance for Windows.** IdleCare helps keep your PC tidy with configurable cleanup, monitoring, and update tools.

> **Beta software:** features and instructions may change between releases. The app opens in English on a fresh install; you can change the language in Settings.

[![Latest release](https://img.shields.io/github/v/release/AtakanBaba29/IdleCare?label=latest%20release)](https://github.com/AtakanBaba29/IdleCare/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

## Quick install

Open PowerShell and paste this block. It downloads the latest release scripts to a temporary folder and asks Windows for administrator access to install:

```powershell
$installDir = Join-Path $env:TEMP 'IdleCare'
$releaseUrl = 'https://github.com/AtakanBaba29/IdleCare/releases/latest/download'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Invoke-WebRequest "$releaseUrl/IdleCare.ps1" -OutFile (Join-Path $installDir 'IdleCare.ps1')
Invoke-WebRequest "$releaseUrl/Uninstall.ps1" -OutFile (Join-Path $installDir 'Uninstall.ps1')
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$installDir\IdleCare.ps1`" -Install"
```

After installation, launch IdleCare from its desktop shortcut to open Settings and monitoring.

## Uninstall

Open PowerShell and run:

```powershell
$uninstallScript = Join-Path $env:TEMP 'IdleCare\Uninstall.ps1'
if (-not (Test-Path -LiteralPath $uninstallScript)) {
    $releaseUrl = 'https://github.com/AtakanBaba29/IdleCare/releases/latest/download'
    New-Item -ItemType Directory -Force -Path (Split-Path $uninstallScript) | Out-Null
    Invoke-WebRequest "$releaseUrl/IdleCare.ps1" -OutFile (Join-Path (Split-Path $uninstallScript) 'IdleCare.ps1')
    Invoke-WebRequest "$releaseUrl/Uninstall.ps1" -OutFile $uninstallScript
}
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`""
```

The uninstaller removes IdleCare's scheduled task, installed program files, and desktop shortcuts. Your logs and personal settings are kept.

## Features

- Automatic maintenance when the computer is idle
- Configurable cleanup for temporary files, caches, shader caches, and application logs
- Live system monitoring and maintenance controls
- Windows Defender scans and system repair tools
- Application updates through WinGet
- Detailed reports and system health history

## Requirements

- Windows 10 version 1607 or later, or Windows 11
- Administrator access for installation and system-level maintenance
- WinGet features require Windows 10 version 1809 or later

Cleanup options are configurable in Settings. Browser history and session cleanup are optional.

See the [Turkish guide](README.tr.md) or browse [all releases](https://github.com/AtakanBaba29/IdleCare/releases). Licensed under the [MIT License](LICENSE).

