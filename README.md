# IdleCare

<p align="center">
  <strong>Windows maintenance, monitoring and repair in one desktop app.</strong><br>
  Configure when maintenance starts and choose what IdleCare should do.
</p>

<p align="center">
  <a href="README.tr.md">🇹🇷 Türkçe</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.2.8">Release 4.2.8</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases">All releases</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/version-4.2.8-1769aa" alt="Version 4.2.8">
  <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License"></a>
</p>

## Quick Install · Windows x64

**Recommended: use the installer.** Download [IdleCare-4.2.8-Setup.exe](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.2.8/IdleCare-4.2.8-Setup.exe), open it, then follow the setup prompts. Approve the Windows administrator prompt when it appears.

Or download and start the installer from PowerShell:

~~~powershell
$release = "https://github.com/AtakanBaba29/IdleCare/releases/download/v4.2.8"
$setup = Join-Path $env:TEMP "IdleCare-4.2.8-Setup.exe"
Invoke-WebRequest "$release/IdleCare-4.2.8-Setup.exe" -OutFile $setup
Start-Process -FilePath $setup -Verb RunAs -Wait
~~~

> The installer is not digitally signed yet. Windows SmartScreen may show an unknown-publisher warning.

## What IdleCare does

| Area | What it includes |
| --- | --- |
| **Automatic maintenance** | Waits for the configured idle time and checks the minimum interval, CPU load and network activity before starting. |
| **Live monitoring** | Shows background status, maintenance progress and an ETA that refreshes every two seconds. Start, stop and cancel controls stay in the app. |
| **Cleanup** | Removes aged temporary files and the caches you select, including browser, thumbnail, shader and app caches. Optional privacy cleanup covers recent items, clipboard history, browser history and restored sessions. |
| **Downloads & Recycle Bin** | Applies your age limits to old downloads and Recycle Bin contents. Old downloads can be moved to the Recycle Bin instead of permanently deleted. |
| **Updates** | Checks Windows and driver updates and updates selected desktop apps through WinGet. |
| **Repair & reports** | Includes system repair, Defender tools, restore-point handling, event and health checks, and report export. |
| **Languages & gaming** | Turkish, English (US and UK), and Russian interface options. Completion notifications wait while a game or full-screen app is active. |

## Settings and data

IdleCare keeps its maintenance options configurable: idle threshold, maintenance interval, CPU and network thresholds, cleanup ages, update behavior, protected apps, and more. Review the cleanup choices before the first run; browser history and session cleanup are optional.

Settings and the monitoring log are stored in the **temizle geçmişi** directory under the Windows Desktop folder (`ayarlar.json` and `idlecare.log`). Monitoring status files are stored under **%LOCALAPPDATA%/IdleCare** and **%PROGRAMDATA%/IdleCare**.

## Requirements

- Windows 11, or a Windows 10 Enterprise/LTSC release supported by .NET 10
- 64-bit Windows
- The .NET runtime is bundled with the installer
- WinGet / App Installer is required for desktop app updates; WinGet requires Windows 10 version 1809 or later, or Windows 11

## Uninstall

Use **Settings → Apps → Installed apps → IdleCare → Uninstall**, or the **Uninstall IdleCare** shortcut in the Start menu. Personal settings and logs are kept.

## Source code

The [updated 4.2.8 source archive](IdleCare.Desktop/IdleCare-4.2.8-source-updated.zip) contains the current C# / .NET 10 / WPF project and installer script. You can also download the [same archive from the 4.2.8 release](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.2.8/IdleCare-4.2.8-source-updated.zip). GitHub's generated **Source code (zip/tar.gz)** links on that release are snapshots of the older `v4.2.8` tag and contain the pre-C# PowerShell sources.

## Support

For help or issue reports, contact **GitHub: https://github.com/AtakanBaba29/IdleCare**.

Licensed under the [MIT License](LICENSE).
