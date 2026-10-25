# IdleCare

**Beta** · Windows 10 and Windows 11 maintenance tool. The app uses English by default on a fresh install. Change the language in Settings.

## Install

Download `IdleCare.ps1` and `Uninstall.ps1` from [Releases](../../releases) and save them in the same folder. Open PowerShell as Administrator and run (this example uses the Downloads folder; change the path if you saved the file elsewhere):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\Downloads\IdleCare.ps1" -Install
```

## Uninstall

Open PowerShell as Administrator and run (change the path if needed):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\Downloads\Uninstall.ps1"
```

The uninstaller removes the scheduled task, program files, and desktop shortcuts. Logs and personal settings are kept.

See [README.tr.md](README.tr.md) for the Turkish guide. Licensed under the [MIT License](LICENSE).

