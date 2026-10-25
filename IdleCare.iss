#define AppName "IdleCare"
#define AppVersion "3.3"
#define AppPublisher "Atakan"
#define AppScript "IdleCare.ps1"

[Setup]
AppId={{E3D03830-9E7E-451E-A59D-C9F19B27E0F0}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\IdleCare
DefaultGroupName=IdleCare
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=IdleCare-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName=IdleCare
VersionInfoVersion={#AppVersion}.0

[Files]
Source: "{#AppScript}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\IdleCare"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\{#AppScript}"" -Ayarlar"; WorkingDir: "{app}"
Name: "{autodesktop}\IdleCare"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\{#AppScript}"" -Ayarlar"; WorkingDir: "{app}"

[Run]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\{#AppScript}"" -Install"; Flags: runhidden waituntilterminated

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\{#AppScript}"" -Uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "IdleCareUninstall"

