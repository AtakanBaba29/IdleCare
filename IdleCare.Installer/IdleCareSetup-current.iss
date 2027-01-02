#define AppName "IdleCare"
#define AppVersion "4.10.1"
#define PayloadDir "..\..\outputs\IdleCare-" + AppVersion + "-current"

[Setup]
AppId={{7F24E73B-BE7D-4E07-9775-A8C45D4D1F5C}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=IdleCare
DefaultDirName={autopf}\IdleCare
DefaultGroupName=IdleCare
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#PayloadDir}
OutputBaseFilename=IdleCare-{#AppVersion}-Setup
SetupIconFile=..\IdleCare.Desktop\app.ico
UninstallDisplayName=IdleCare {#AppVersion}
UninstallDisplayIcon={app}\IdleCare.exe
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany=IdleCare
VersionInfoDescription=IdleCare Setup
VersionInfoProductName=IdleCare
VersionInfoProductVersion={#AppVersion}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
Uninstallable=yes

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
turkish.WinGetGroup=İsteğe bağlı bileşen
english.WinGetGroup=Optional component
russian.WinGetGroup=Дополнительный компонент
turkish.WinGetTask=Uygulama güncellemeleri için WinGet’i kur (internet gerekebilir)
turkish.WinGetStatus=WinGet için Microsoft Uygulama Yükleyicisi hazırlanıyor…
turkish.WinGetFailed=IdleCare kuruldu ancak WinGet kurulumu doğrulanamadı. Microsoft Store’daki Uygulama Yükleyicisi sayfasını açmak ister misiniz?
turkish.WinGetManual=Microsoft Store’da “Uygulama Yükleyicisi”ni arayın.
english.WinGetTask=Install WinGet for app updates (may require internet access)
english.WinGetStatus=Preparing Microsoft App Installer for WinGet…
english.WinGetFailed=IdleCare is installed, but WinGet setup could not be verified. Open the App Installer page in Microsoft Store?
english.WinGetManual=Search for “App Installer” in Microsoft Store.
russian.WinGetTask=Установить WinGet для обновления приложений (может потребоваться интернет)
russian.WinGetStatus=Подготовка установщика приложений Microsoft для WinGet…
russian.WinGetFailed=IdleCare установлен, но подтвердить установку WinGet не удалось. Открыть страницу установщика приложений в Microsoft Store?
russian.WinGetManual=Найдите «Установщик приложений» в Microsoft Store.
turkish.MonitorTask=Oturum açıldığında IdleCare otomatik izlemeyi başlatsın
turkish.MonitorGroup=Arka plan izleme
turkish.ConfigureMonitor=IdleCare otomatik izleme hazırlanıyor...
turkish.MonitorWarning=Otomatik başlatma ayarı uygulanamadı. Windows Görev Zamanlayıcısı'nda IdleCare görevini kontrol edin.
turkish.InProgress=Bakım sürüyor. Bakım tamamlanınca kurulumu yeniden deneyin.
turkish.InfoHeader=Kısa bilgilendirme
turkish.InfoTitle=IdleCare bilgisayarınızda nasıl çalışır?
turkish.InfoBody=Otomatik izlemeyi seçerseniz IdleCare, oturum açtığınızda arka planda çalışır ve bilgisayar boştayken bakım yapar.%n%nBakımı kendiniz başlatmak isterseniz görevler sayfasında otomatik izleme seçimini kaldırın.%n%nUygulama güncellemeleri bu bilgisayarda bulunan WinGet, Microsoft Store ve desteklenen yayıncı araçlarına bağlıdır.
english.MonitorTask=Start IdleCare monitoring when I sign in
english.MonitorGroup=Background monitoring
english.ConfigureMonitor=Setting up IdleCare monitoring...
english.MonitorWarning=Could not apply the automatic startup setting. Check the IdleCare task in Windows Task Scheduler.
english.InProgress=Maintenance is running. Try installing again when it finishes.
english.InfoHeader=Before you start
english.InfoTitle=How does IdleCare work on this PC?
english.InfoBody=If you select automatic monitoring, IdleCare runs in the background when you sign in and performs maintenance while the PC is idle.%n%nFor manual maintenance only, clear the monitoring option on the tasks page.%n%nApp updates depend on WinGet, Microsoft Store and supported vendor tools available on this PC.
russian.MonitorTask=Запускать мониторинг IdleCare при входе в систему
russian.MonitorGroup=Фоновый мониторинг
russian.ConfigureMonitor=Настройка мониторинга IdleCare...
russian.MonitorWarning=Не удалось применить настройку автозапуска. Проверьте задачу IdleCare в планировщике заданий Windows.
russian.InProgress=Идёт обслуживание. Повторите установку после его завершения.
russian.InfoHeader=Перед началом работы
russian.InfoTitle=Как работает IdleCare на этом компьютере?
russian.InfoBody=Если включить мониторинг, IdleCare будет запускаться в фоновом режиме при входе в систему и выполнять обслуживание во время простоя.%n%nДля ручного запуска отключите мониторинг на странице выбора задач.%n%nОбновление приложений зависит от доступности WinGet, Microsoft Store и поддерживаемых средств издателей на этом компьютере.

[Tasks]
Name: "autostart"; Description: "{cm:MonitorTask}"; GroupDescription: "{cm:MonitorGroup}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "winget"; Description: "{cm:WinGetTask}"; GroupDescription: "{cm:WinGetGroup}"; MinVersion: 10.0.17763; Flags: unchecked checkedonce; Check: OfferWinGet

[Files]
Source: "{#PayloadDir}\IdleCare.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\History.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\IdleCare"; Filename: "{app}\IdleCare.exe"; WorkingDir: "{app}"; AppUserModelID: "IdleCare.Desktop"; AppUserModelToastActivatorCLSID: "A01996C6-F7DE-4367-90E8-3E4E8A34E67D"
Name: "{autoprograms}\{cm:UninstallProgram,IdleCare}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\IdleCare"; Filename: "{app}\IdleCare.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\IdleCare.exe"; Parameters: "--install-monitoring-task"; WorkingDir: "{app}"; StatusMsg: "{cm:ConfigureMonitor}"; Flags: runhidden waituntilterminated; Check: ShouldRegisterMonitor
Filename: "{app}\IdleCare.exe"; Description: "{cm:LaunchProgram,IdleCare}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]

var
  MaintenanceGuard: LongWord;
  MonitorWasStopped: Boolean;
  ExistingMonitor, OtherTask: Boolean;

#include "WinGet.iss"

function ShouldRegisterMonitor: Boolean;
begin
  Result := WizardIsTaskSelected('autostart') and not ExistingMonitor and not OtherTask;
end;

function IsIdleCareMonitor(Registered: Variant): Boolean;
var
  Definition, Action: Variant;
  TaskXml, ActionPath, Arguments: String;
begin
  Result := False;
  Definition := Registered.Definition;
  if (Definition.Actions.Count <> 1) or (Definition.Triggers.Count <> 1) then Exit;
  TaskXml := Definition.XmlText;
  if (Definition.Principal.LogonType <> 3) or (Pos('<LogonTrigger', TaskXml) = 0) then Exit;
  Action := Definition.Actions.Item(1);
  ActionPath := Action.Path;
  Arguments := Action.Arguments;
  Result := (CompareText(RemoveQuotes(ActionPath), ExpandConstant('{app}\IdleCare.exe')) = 0)
    and (CompareText(Trim(Arguments), '--background') = 0);
end;

function CreateMutex(lpAttributes: LongWord; InitialOwner: Boolean; Name: String): LongWord;
  external 'CreateMutexW@kernel32.dll stdcall';
function WaitForSingleObject(Handle: LongWord; Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function ReleaseMutex(Handle: LongWord): Boolean;
  external 'ReleaseMutex@kernel32.dll stdcall';
function CloseHandle(Handle: LongWord): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  WaitCode: LongWord;
  Attempt: Integer;
  Scheduler, Registered: Variant;
begin
  if MaintenanceGuard <> 0 then Exit;
  MaintenanceGuard := CreateMutex(0, False, 'Local\IdleCare.Maintenance');
  WaitCode := WaitForSingleObject(MaintenanceGuard, 0);
  if (WaitCode <> 0) and (WaitCode <> 128) then begin
    CloseHandle(MaintenanceGuard);
    MaintenanceGuard := 0;
    Result := CustomMessage('InProgress');
    Exit;
  end;
  try
    Scheduler := CreateOleObject('Schedule.Service');
    Scheduler.Connect;
    Registered := Scheduler.GetFolder('\').GetTask('IdleCare');
  except
    Exit;
  end;
  OtherTask := True;
  try
    if not IsIdleCareMonitor(Registered) then Exit;
  except
    Exit;
  end;
  OtherTask := False;
  ExistingMonitor := True;
  if Registered.State = 4 then begin
    Log('Waiting for the existing IdleCare monitoring process to exit.');
    Registered.Stop(0);
    MonitorWasStopped := True;
    for Attempt := 1 to 50 do begin
      Sleep(200);
      if Registered.State <> 4 then Break;
    end;
    Sleep(1500);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Params: String;
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;
  InstallOptionalWinGet;
  if OtherTask then begin
    SuppressibleMsgBox(CustomMessage('MonitorWarning'), mbInformation, MB_OK, IDOK);
    Exit;
  end;
  if not ExistingMonitor then Exit;
  if WizardIsTaskSelected('autostart') then
    Params := '--refresh-stopped-monitor --autostart'
  else begin
    Params := '--refresh-stopped-monitor --manual-only';
    { Only a completed file install commits the choice. Cancelling earlier restores the running monitor. }
    MonitorWasStopped := False;
  end;
  if not Exec(ExpandConstant('{app}\IdleCare.exe'), Params, ExpandConstant('{app}'),
      SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    SuppressibleMsgBox(CustomMessage('MonitorWarning'), mbInformation, MB_OK, IDOK);
end;

procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if MaintenanceGuard <> 0 then begin
    ReleaseMutex(MaintenanceGuard);
    CloseHandle(MaintenanceGuard);
  end;
  if MonitorWasStopped then
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Run /TN IdleCare', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure InitializeWizard;
var
  InfoPage: TWizardPage;
  InfoText: TNewStaticText;
begin
  InfoPage := CreateCustomPage(wpWelcome, CustomMessage('InfoHeader'), CustomMessage('InfoTitle'));
  InfoText := TNewStaticText.Create(InfoPage);
  InfoText.Parent := InfoPage.Surface;
  InfoText.Left := ScaleX(0);
  InfoText.Top := ScaleY(0);
  InfoText.Width := InfoPage.SurfaceWidth;
  InfoText.Height := InfoPage.SurfaceHeight;
  InfoText.AutoSize := False;
  InfoText.WordWrap := True;
  InfoText.Caption := CustomMessage('InfoBody');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Scheduler, Folder, Registered: Variant;
begin
  if CurUninstallStep = usUninstall then
  begin
    try
      Scheduler := CreateOleObject('Schedule.Service');
      Scheduler.Connect;
      Folder := Scheduler.GetFolder('\');
      Registered := Folder.GetTask('IdleCare');
      if not IsIdleCareMonitor(Registered) then Exit;
      if Registered.State = 4 then Registered.Stop(0);
      Folder.DeleteTask('IdleCare', 0);
    except
      Log('No matching IdleCare task could be removed.');
    end;
  end;
end;
