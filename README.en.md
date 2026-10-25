# IdleCare

[Türkçe](README.tr.md) · [English quick start](README.md)

A maintenance, cleanup, application update, and monitoring tool for Windows 10 and Windows 11 that can run while your computer is idle.

## Installation

1. Download `IdleCare.ps1` and `Uninstall.ps1` from [Releases](../../releases) and save them in the same folder.
2. Open PowerShell as Administrator and run (this example uses Downloads; change the path if you saved the files elsewhere):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\Downloads\IdleCare.ps1" -Install
```

Installation copies IdleCare to Program Files, creates the required background task, and adds a desktop shortcut. To uninstall, open PowerShell as Administrator and run (adjust the path if needed):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\Downloads\Uninstall.ps1"
```

## Run from source

Open PowerShell as Administrator and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Install
```

## Features

- Automatic maintenance while the computer is idle
- Cleanup for temporary files, thumbnails, and application caches
- General discovery of shader caches (`DXCache`, `GLCache`) and application log folders
- Windows Defender scans and system repair tools
- Application updates through WinGet
- Live monitoring, maintenance reports, and system health history

## Requirements

- Windows 10 version 1607 or later, or Windows 11
- Windows PowerShell 5.1
- Administrator privileges for installation and maintenance operations

## Security

Default settings are cautious. Browser history, session data, and password stores are cleaned only if explicitly enabled in settings.

## License

[MIT License](LICENSE)

