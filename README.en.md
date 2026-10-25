# IdleCare

[Türkçe](README.md)

A maintenance, cleanup, application update, and monitoring tool for Windows 10 and Windows 11 that can run while your computer is idle.

## Installation

1. Download the latest `IdleCare-Setup-*.exe` from [Releases](../../releases).
2. Run the installer and follow the setup wizard.
3. Open settings from the **IdleCare** desktop shortcut.

The installer places IdleCare under Program Files, creates the required background task, and adds a desktop shortcut.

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

