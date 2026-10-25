# IdleCare

**Beta** · Windows 10 and Windows 11 maintenance tool. The app uses English by default on a fresh install. Change the language in Settings.

## Install

Download `IdleCare.ps1` and `Uninstall.ps1` from [Releases](../../releases) and save them in the same folder. Open PowerShell as Administrator in that folder and run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\IdleCare.ps1 -Install
```

## Uninstall

In the same folder, run PowerShell as Administrator and execute:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall.ps1
```

The uninstaller removes the scheduled task, program files, and desktop shortcuts. Logs and personal settings are kept.

See [README.tr.md](README.tr.md) for the Turkish guide. Licensed under the [MIT License](LICENSE).

