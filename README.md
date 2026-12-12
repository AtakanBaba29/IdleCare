# IdleCare

<p align="center">
  <strong>Windows maintenance, monitoring and repair in one desktop app.</strong><br>
  Configure when maintenance starts and choose what IdleCare should do.
</p>

<p align="center">
  <a href="README.tr.md">🇹🇷 Türkçe</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.5.10">Release 4.5.10</a> ·
  <a href="https://github.com/AtakanBaba29/IdleCare/releases">All releases</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/version-4.5.10-1769aa" alt="Version 4.5.10">
  <img src="https://img.shields.io/badge/platform-Windows-0078D4" alt="Windows">
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License"></a>
</p>

## Quick Install · Windows x64

[Download IdleCare-4.5.10-Setup.exe](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.5.10/IdleCare-4.5.10-Setup.exe) and follow the setup prompts. The installer needs administrator privileges. Sign in with a GitHub account that has access to this repository.

> The installer is unsigned. Windows may display an unknown-publisher warning. The release notes include the SHA-256 checksum.

### Download with PowerShell

This option requires an authenticated GitHub CLI (`gh`). It checks the downloaded installer and prints its path. Open that file to start setup.

~~~powershell
$dir = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
New-Item -Path $dir -ItemType Directory | Out-Null
gh release download v4.5.10 --repo AtakanBaba29/IdleCare --pattern "IdleCare-4.5.10-Setup.exe" --dir $dir
if ($LASTEXITCODE -ne 0) { throw "GitHub download failed." }
$setup = Join-Path $dir "IdleCare-4.5.10-Setup.exe"
if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne "756EE15D9BA33891198D21B17CF6A2A90C3087ECFCF54F1F75E6E4CFD53FE11B") {
    throw "SHA-256 mismatch."
}
Write-Output $setup
~~~

## What IdleCare does

| Area | What it includes |
| --- | --- |
| **Automatic maintenance** | Waits for the configured idle time and checks the minimum interval, CPU load and network activity before starting. |
| **Live monitoring** | Tracks active steps, shows an estimated time remaining and reports the share of apps with verified updates. |
| **Cleanup** | Removes aged temporary files and the caches you select, including browser, thumbnail, shader and app caches. Optional privacy cleanup covers recent items, clipboard history, browser history and restored sessions. |
| **Downloads & Recycle Bin** | Applies your age limits to old downloads and Recycle Bin contents. Old downloads can be moved to the Recycle Bin instead of permanently deleted. |
| **Updates** | Checks Windows and driver updates. Updates apps through WinGet, Microsoft Store and supported vendor tools. You can exclude packages by ID. |
| **Repair & reports** | Includes system repair, Defender tools, restore-point handling, event and health checks, and report export. |
| **Languages & gaming** | Turkish, English, and Russian interface options. Completion notifications wait while a game or full-screen app is active. |

## Settings and data

Review cleanup preferences before the first run. New profiles preserve Downloads, Recycle Bin contents, browsing history and browser sessions by default.

Settings are stored in `%LOCALAPPDATA%\IdleCare\settings.json`. Open **Cleanup History** in the app to view maintenance records. Logs and history are stored under `%LOCALAPPDATA%\IdleCare\temizle geçmişi`.

## Requirements

- Windows x64. The installer includes the .NET 10 runtime.
- This release was tested on Windows 11. Windows 10 installation and startup have not been verified.
- Each app update source needs its corresponding tool, such as WinGet or Microsoft Store.

## Uninstall

Use **Settings → Apps → Installed apps → IdleCare → Uninstall**, or the **Uninstall IdleCare** shortcut in the Start menu. Personal settings and logs are kept.

## Source code

The [v4.5.10 source tree](https://github.com/AtakanBaba29/IdleCare/tree/v4.5.10) contains the [WPF app](IdleCare.Desktop), [compatibility checks](IdleCare.CompatibilityTests) and [installer](IdleCare.Installer). GitHub generates both source archives on the release page from this tag. See the [build instructions](IdleCare.Desktop/README.md) and [release history](History.txt).

IdleCare was developed with AI-generated code.

Licensed under the [MIT License](LICENSE).
