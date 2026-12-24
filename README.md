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
  <a href="https://github.com/AtakanBaba29/IdleCare/releases/download/v4.6.0/IdleCare-4.6.0-Setup.exe"><img src="docs/images/download-en.png" width="290" alt="Download IdleCare for Windows x64"></a>
</p>

<p align="center">
  <strong>v4.6.0</strong> · 42.1 MiB · <a href="https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.6.0">Release notes</a> · <a href="https://github.com/AtakanBaba29/IdleCare/releases">All releases</a>
</p>

<details>
<summary><strong>Download with PowerShell</strong></summary>

This opens the installer link in your default browser. No GitHub account or GitHub CLI is required.

~~~powershell
Start-Process 'https://github.com/AtakanBaba29/IdleCare/releases/download/v4.6.0/IdleCare-4.6.0-Setup.exe'
~~~

</details>

## What’s new in 4.6.0

- **Live time remaining.** Monitor tracks Windows downloads and installations separately and accounts for the app queue. If progress stalls or the estimate runs out, the timer switches to “In progress · Unable to estimate time remaining”. Only a successful run shows zero.
- **Resume automatic maintenance.** If you return to your PC, IdleCare rechecks the plan the next time the PC is idle and runs the remaining steps. Manual cancellation, changed settings or a 24-hour timeout discard the plan.
- **Check for IdleCare updates** in **General**. IdleCare verifies the installer against the SHA-256 checksum on GitHub. **Cleanup History** now summarizes space freed and time spent over the last 30 days.

## Your first cleanup

Open [`IdleCare-4.6.0-Setup.exe`](https://github.com/AtakanBaba29/IdleCare/releases/download/v4.6.0/IdleCare-4.6.0-Setup.exe) to install IdleCare. Setup needs administrator privileges and includes the .NET 10 runtime. Choose English, Turkish or Russian.

The installer is unsigned. Windows may show an unknown publisher warning. The [release notes](https://github.com/AtakanBaba29/IdleCare/releases/tag/v4.6.0) include the SHA-256 checksum.

1. In **Cleanup**, choose which caches to clear and how long to keep old files.
2. Select **Save**, then open **Monitor → Start Maintenance** to review the proposed changes.
3. Confirm the preview to start. Follow the active step and time estimate in **Monitor**, then open **Cleanup History** for results.

![IdleCare cleanup settings with Downloads and Recycle Bin cleanup disabled](docs/images/cleanup-en.png)

On a new profile, **0 days** keeps cleanup off for Downloads and the Recycle Bin. Browsing history and saved tabs are also preserved by default.

## What you can control

| Task | Where to find it |
| --- | --- |
| Run only when the PC is idle | **General** sets idle time, maintenance interval, CPU and network thresholds. |
| Choose which apps to update | **Apps** previews available updates and lets you exclude packages by ID. WinGet, Microsoft Store and supported vendor tools are checked separately. |
| Manage Windows updates | **System and Updates** lets you set Windows and driver update preferences. |
| Check system health | **Diagnostics and Repair** includes drive health checks, battery information when available and Windows repair tools. |
| Review a run | **Monitor** shows the share of verified updates. **Cleanup History** records how many files were removed, how much space was freed and which steps need attention. |

## Installation and data

<details>
<summary>Which Windows versions have been tested?</summary>

This build was tested on Windows 11 x64. Installation and startup on Windows 10 x64 have not been verified. App update sources depend on the tools installed on the PC.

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

[Source for v4.6.0](https://github.com/AtakanBaba29/IdleCare/tree/v4.6.0) · [Build guide](IdleCare.Desktop/README.md) · [Tests](IdleCare.CompatibilityTests) · [Installer](IdleCare.Installer) · [Changelog](History.txt) · [Report a bug](https://github.com/AtakanBaba29/IdleCare/issues/new)

IdleCare is a C# and WPF app developed with AI-generated code and released under the [MIT License](LICENSE).
