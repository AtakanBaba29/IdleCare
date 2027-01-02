<p align="center">
  <img src="docs/images/header.png" width="100%" alt="IdleCare">
</p>

<p align="center">
  <strong>English</strong> · <a href="README.tr.md">Türkçe</a>
</p>

<p align="center">
  <strong>Clear temporary files, update apps and check Windows health while your PC is idle.</strong><br>
  Choose what runs and when. Preview file counts and sizes before starting a manual cleanup.
</p>

<p align="center">
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/download/v4.10.1/IdleCare-4.10.1-Setup.exe"><img src="docs/images/download-en.png" width="290" alt="Download IdleCare for Windows x64"></a>
</p>

<p align="center">
  <strong>v4.10.1</strong> · 42.2 MiB · <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.10.1">Release notes</a> · <a href="https://github.com/AtakanBaba29/IdleCare/releases">All releases</a>
</p>

<details>
<summary><strong>Download with PowerShell</strong></summary>

This opens the installer link in your default browser. No GitHub account or GitHub CLI is required.

~~~powershell
Start-Process 'https://github.com/AtakanBaba29/IdleCare/releases/download/v4.10.1/IdleCare-4.10.1-Setup.exe'
~~~

</details>

## New in 4.10.1

- IdleCare skips conflicting WinGet offers and respects pins even when the target version is missing.
- After installation, IdleCare checks every registration for the same package and source before reporting a verified update.
- The monitor shows the most recent result when two operations finish close together and displays the automatic maintenance summary once.

## Tray icon

Under **General → Tray icon**, preview Blue tile, Time ring, Minimal digits or the Classic logo. Save to apply the style. Blue shows the earliest time until automatic maintenance can start. Green shows the estimated time left during maintenance. Hover for details.

## Backup and maintenance

**Backup and restore** keeps Standard mode as the default. Select Full to back up selected folders before maintenance. If the backup is incomplete, IdleCare skips Downloads and Recycle Bin cleanup.

### Update checks

- **General → Check for IdleCare updates** now reads release information directly from the latest stable release assets when GitHub rate-limits the API.
- Both paths verify the installer URL, size and SHA-256 checksum.
- If the release file is also unavailable, IdleCare displays the retry time in your local time zone.
- WinGet reuses the working executable for installation and verification. Microsoft Store keeps valid updates visible if another package cannot be checked.
- Diagnostics and Repair now shows individual repair steps and the last memory test result. You can cancel a connectivity test.
- Defender reports access errors separately. You can open the Windows battery report even if capacity readings are unavailable.
- Fixed a save failure when the background monitor was reading settings.

## Cleanup and update preferences

- **Smart cache cleanup** gives fast-refilling caches a seven-day break from automatic cleanup. You can still clear them manually or turn the feature off in **Cleanup**.
- **Skip this version** in the update preview lets you skip a specific release without blocking future versions. Select **Save skips** to save your choices without installing anything. Clear the box and save again to undo.
- **Cleanup History** shows both the size of deleted files and the net change in free disk space. Updates and other apps can use space during maintenance, so the figures can differ.

## Your first cleanup

Open [`IdleCare-4.10.1-Setup.exe`](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.10.1/IdleCare-4.10.1-Setup.exe) to install IdleCare. Setup needs administrator privileges and includes the .NET 10 runtime. Choose English, Turkish or Russian.

The installer is unsigned. Windows may show an unknown publisher warning. The [release notes](https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.10.1) include the SHA-256 checksum.

If you already have IdleCare, save any changes and wait for maintenance or a pending restart to finish. Choose **General → Check for IdleCare updates**. IdleCare checks the download against the published SHA-256 checksum before opening setup.

For manual maintenance only, clear the automatic monitoring option during setup. With monitoring enabled, IdleCare starts at sign-in. The default schedule requires 16 minutes of inactivity and at least 24 hours between runs. Other conditions, such as CPU load, network activity and battery level, can delay a run.

1. In **Cleanup**, choose which caches to clear and how long to keep old files. Select **Save** if you changed a setting.
2. Open **Monitor → Start Maintenance** to review the proposed changes.
3. Confirm the preview to start. Follow the active step and time estimate in **Monitor**, then open **Cleanup History** for results.

Before cleanup, IdleCare tries to enable System Protection on the Windows drive if necessary. Full maintenance stops if IdleCare cannot verify a restore point. IdleCare keeps the five newest restore points it can identify as its own and leaves your manual restore points alone.

If verification fails, check **Monitor → Maintenance notes** for the Windows error code. Go to **Diagnostics and Repair → Open System Protection** and check protection and disk space for the Windows drive.

![IdleCare with smart cache cleanup enabled and Downloads and Recycle Bin cleanup disabled](docs/images/cleanup-en.png)

On a new profile, **0 days** keeps cleanup off for Downloads and the Recycle Bin. Browsing history and saved tabs are also preserved by default. RAM cleanup is optional and off by default.

## What you can control

| Task | Where to find it |
| --- | --- |
| Run only when the PC is idle | **General** sets idle time, maintenance interval, CPU and network thresholds. |
| Choose which apps to update | **Apps** previews available updates and lets you exclude packages by ID. WinGet, Microsoft Store and supported vendor tools are checked separately. |
| Manage Windows updates | **System and Updates** lets you set Windows and driver update preferences. |
| Check system health | **Diagnostics and Repair** includes drive health checks, battery information when available and Windows repair tools. |
| Review a run | **Monitor** shows the percentage of apps reported as updated. **Cleanup History** records deleted files, net disk space changes and steps that need attention. |

## Installation and data

<details>
<summary>Which Windows versions have been tested?</summary>

The automated checks ran on Windows 11 x64. An upgrade to 4.10.1 has not been tested on a live installation. Installation and startup on Windows 10 x64 have not been verified. App update sources depend on the tools installed on the PC.

</details>

<details>
<summary>Where are my settings and logs?</summary>

- Settings — `%LOCALAPPDATA%\IdleCare\settings.json`
- Logs and maintenance history — `%LOCALAPPDATA%\IdleCare\temizle geçmişi`

</details>

<details>
<summary>How do I uninstall IdleCare?</summary>

If you disabled DiagTrack through IdleCare and want to undo that change, select **System and Updates → Windows privacy → Restore previous setting** before uninstalling.

Open **Settings → Apps** in Windows, find **IdleCare** in the installed apps list and select **Uninstall**. Your settings and logs stay on the PC.

</details>

## Source and development

<details>
<summary>Build and run the checks on Windows</summary>

Install the .NET 10 SDK and run these commands from the repository root.

~~~powershell
dotnet build .\IdleCare.Desktop\IdleCare.Desktop.csproj -c Release
dotnet run -c Release --project .\IdleCare.CompatibilityTests\IdleCare.CompatibilityTests.csproj
~~~

</details>

[Source for v4.10.1](https://github.com/AtakanBaba29/IdleCare/tree/v4.10.1) · [Build guide (Turkish)](IdleCare.Desktop/README.md) · [Tests](IdleCare.CompatibilityTests) · [Installer](IdleCare.Installer) · [Changelog](History.txt) · [Report a bug](https://github.com/AtakanBaba29/IdleCare/issues/new?template=bug_report.md)

IdleCare is a C# and WPF app developed with AI-generated code and released under the [MIT License](LICENSE).
