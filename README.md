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
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/download/v4.8.0/IdleCare-4.8.0-Setup.exe"><img src="docs/images/download-en.png" width="290" alt="Download IdleCare for Windows x64"></a>
</p>

<p align="center">
  <strong>v4.8.0</strong> · 42.2 MiB · <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.8.0">Release notes</a> · <a href="https://github.com/AtakanBaba29/IdleCare/releases">All releases</a>
</p>

<details>
<summary><strong>Download with PowerShell</strong></summary>

This opens the installer link in your default browser. No GitHub account or GitHub CLI is required.

~~~powershell
Start-Process 'https://github.com/AtakanBaba29/IdleCare/releases/download/v4.8.0/IdleCare-4.8.0-Setup.exe'
~~~

</details>

## What’s new in 4.8.0

- Choose from eight RAM cleanup actions in **Cleanup**. RAM cleanup is off by default.
- IdleCare verifies the restore point before cleanup. Retention applies only to points that IdleCare can confirm it created.
- Brave, Firefox and Opera cache checks protect profiles when signed-in data cannot be isolated. Retries stop if the browser reopens.
- Battery reports show health as a percentage when data is reliable. Drive scans request administrator access directly. Metered network settings are hidden on Ethernet-only connections.
- Windows delivers notifications. A failed app update now appears as a warning when the rest of maintenance finishes.
- Locked, read-only graphics caches are retried after release.

## Cleanup and update preferences

- **Smart cache cleanup** gives fast-refilling caches a seven-day break from automatic cleanup. You can still clear them manually or turn the feature off in **Cleanup**.
- **Skip this version** in the update preview lets you skip a specific release without blocking future versions. Select **Save skips** to save your choices without installing anything. Clear the box and save again to undo.
- **Cleanup History** shows both the size of deleted files and the net change in free disk space. Updates and other apps can use space during maintenance, so the figures can differ.

## Your first cleanup

Open [`IdleCare-4.8.0-Setup.exe`](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.8.0/IdleCare-4.8.0-Setup.exe) to install IdleCare. Setup needs administrator privileges and includes the .NET 10 runtime. Choose English, Turkish or Russian.

The installer is unsigned. Windows may show an unknown publisher warning. The [release notes](https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.8.0) include the SHA-256 checksum.

If you already have IdleCare, save any changes and wait for maintenance or a pending restart to finish. Choose **General → Check for IdleCare updates**. IdleCare checks the download against the published SHA-256 checksum before opening setup.

1. In **Cleanup**, choose which caches to clear and how long to keep old files. Select **Save** if you changed a setting.
2. Open **Monitor → Start Maintenance** to review the proposed changes.
3. Confirm the preview to start. Follow the active step and time estimate in **Monitor**, then open **Cleanup History** for results.

Full maintenance starts by creating a Windows restore point. If System Protection is off or Windows cannot create the restore point, IdleCare stops before cleanup.

![IdleCare with smart cache cleanup enabled and Downloads and Recycle Bin cleanup disabled](docs/images/cleanup-en.png)

On a new profile, **0 days** keeps cleanup off for Downloads and the Recycle Bin. Browsing history and saved tabs are also preserved by default.

## What you can control

| Task | Where to find it |
| --- | --- |
| Run only when the PC is idle | **General** sets idle time, maintenance interval, CPU and network thresholds. |
| Choose which apps to update | **Apps** previews available updates and lets you exclude packages by ID. WinGet, Microsoft Store and supported vendor tools are checked separately. |
| Manage Windows updates | **System and Updates** lets you set Windows and driver update preferences. |
| Check system health | **Diagnostics and Repair** includes drive health checks, battery information when available and Windows repair tools. |
| Review a run | **Monitor** shows the share of verified updates. **Cleanup History** records deleted files, net disk space changes and steps that need attention. |

## Installation and data

<details>
<summary>Which Windows versions have been tested?</summary>

The automated checks ran on Windows 11 x64. An upgrade to 4.8.0 has not been tested on a live installation. Installation and startup on Windows 10 x64 have not been verified. App update sources depend on the tools installed on the PC.

</details>

<details>
<summary>Where are my settings and logs?</summary>

- Settings — `%LOCALAPPDATA%\IdleCare\settings.json`
- Logs and maintenance history — `%LOCALAPPDATA%\IdleCare\temizle geçmişi`

</details>

<details>
<summary>How do I uninstall IdleCare?</summary>

In Windows, open **Settings → Apps → Installed apps → IdleCare → Uninstall**. Your settings and logs stay on the PC.

</details>

## Source and development

[Source for v4.8.0](https://github.com/AtakanBaba29/IdleCare/tree/v4.8.0) · [Build guide](IdleCare.Desktop/README.md) · [Tests](IdleCare.CompatibilityTests) · [Installer](IdleCare.Installer) · [Changelog](History.txt) · [Report a bug](https://github.com/AtakanBaba29/IdleCare/issues/new)

IdleCare is a C# and WPF app developed with AI-generated code and released under the [MIT License](LICENSE).
