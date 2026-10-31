# IdleCare

<p align="center">
  <strong>Configurable maintenance and monitoring for Windows.</strong><br>
  Cleanup, updates and repair tools that fit your schedule.
</p>

<p align="center">
  <a href="README.tr.md">🇹🇷 Türkçe</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/latest">⬇ Latest release</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases">All releases</a>
</p>

<p align="center">
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/latest"><img src="https://img.shields.io/badge/latest-v3.4%20Beta-blue" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License"></a>
</p>

> **Beta software:** IdleCare is still evolving. Review the selected cleanup options before the first maintenance run. Browser history and session cleanup are optional.

## What IdleCare does

IdleCare brings routine Windows maintenance into one configurable desktop app.

| Area | Included |
| --- | --- |
| **Automatic maintenance** | Starts after the configured idle period and checks the minimum interval, CPU load and network activity. |
| **Monitoring** | Shows background status and progress. The remaining-time estimate is recalculated every two seconds; start, stop and cancel controls are available. Notifications are deferred while a full-screen app or game is active. |
| **Cleanup** | Removes aged temporary files and selected browser, thumbnail, shader and app caches. Optional privacy cleanup covers recent items, clipboard history, browser history and restored sessions. |
| **Downloads & Recycle Bin** | Applies age limits to old downloads and Recycle Bin contents; older downloads can be moved to the Recycle Bin instead of permanently deleted. |
| **Updates** | Checks Windows and driver updates and updates selected applications with WinGet. |
| **Repair & reports** | Provides system repair and Defender tools, restore-point handling, event and health checks, and report export. |

IdleCare includes Turkish, English and Russian interface options. Maintenance thresholds and cleanup actions can be adjusted in Settings.

## Install

1. Open [the latest release](https://github.com/AtakanBaba29/IdleCare/releases/latest).
2. Download `IdleCare.ps1` and `Uninstall.ps1` from its assets.
3. Open PowerShell and run:

```powershell
$installDir = Join-Path $env:TEMP 'IdleCare'
$releaseUrl = 'https://github.com/AtakanBaba29/IdleCare/releases/latest/download'
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Invoke-WebRequest "$releaseUrl/IdleCare.ps1" -OutFile (Join-Path $installDir 'IdleCare.ps1')
Invoke-WebRequest "$releaseUrl/Uninstall.ps1" -OutFile (Join-Path $installDir 'Uninstall.ps1')
Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$installDir\IdleCare.ps1`" -Install"
```

Windows asks for administrator approval for installation. Depending on Windows and the network checks, a PowerShell window may appear briefly while IdleCare starts.

## Uninstall

Run the uninstaller downloaded during setup. If you no longer have it, download Uninstall.ps1 from the [latest release](https://github.com/AtakanBaba29/IdleCare/releases/latest).

The uninstaller removes IdleCare's scheduled task, installed program files and shortcuts. Personal settings and logs are kept.

## Requirements

- Windows 10 version 1607 or later, or Windows 11
- Administrator approval for installation and system-level maintenance
- WinGet / App Installer (Windows 10 version 1809 or later) for application updates

## Support

For help or issue reports, contact **GitHub: https://github.com/AtakanBaba29/IdleCare**.

Licensed under the [MIT License](LICENSE).
