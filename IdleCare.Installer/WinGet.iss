{ Embed the fixed helper in Setup. There is no script to deploy or load from a
  writable path. Only literal mode names are passed on the command line. }
const
  WinGetHelper =
#define WinGetFile FileOpen(AddBackslash(SourcePath) + "WinGet.ps1")
#if !WinGetFile
  #error Unable to read WinGet.ps1
#endif
#sub EmbedWinGetLine
  #define Line FileRead(WinGetFile)
  #if Pos('"', Line)
    #error WinGet.ps1 must use single quotes inside the PowerShell command
  #endif
  #emit "    '" + StringChange(Line, "'", "''") + "'#13#10 +"
#endsub
#for {""; !FileEof(WinGetFile); ""} EmbedWinGetLine
#expr FileClose(WinGetFile)
    '';
  WinGetMissing = 10;
  WinGetBundle = 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle';

var
  WinGetChecked, WinGetOffered: Boolean;

function RunWinGetHelper(const Mode: String): Integer;
var
  Params, Directory: String;
  Code: Integer;
begin
  Result := 20;
  Directory := ExpandConstant('{sys}');
  if Mode = 'Install' then Directory := ExpandConstant('{tmp}');
  Params := '-NoLogo -NoProfile -NonInteractive -Command "$code = & {' + #13#10 +
    WinGetHelper + '} -Mode ' + Mode + '; exit $code"';
  try
    if ExecAsOriginalUser(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
        Params, Directory, SW_HIDE, ewWaitUntilTerminated, Code) then Result := Code;
  except
    Log('Could not run the WinGet helper for the original user.');
  end;
  Log(Format('WinGet %s returned %d.', [Mode, Result]));
end;

function OfferWinGet: Boolean;
begin
  Result := False;
  if WizardSilent then Exit;
  if not WinGetChecked then begin
    WinGetChecked := True;
    WinGetOffered := RunWinGetHelper('Check') = WinGetMissing;
  end;
  Result := WinGetOffered;
end;

procedure InstallOptionalWinGet;
var
  Page: TDownloadWizardPage;
  Code: Integer;
begin
  if WizardSilent or not WinGetOffered or not WizardIsTaskSelected('winget') then Exit;
  try
    WizardForm.StatusLabel.Caption := CustomMessage('WinGetStatus');
    Code := RunWinGetHelper('Register');
    if Code = 0 then Exit;
    if Code = WinGetMissing then begin
      Page := CreateDownloadPage(CustomMessage('WinGetStatus'), WinGetBundle, nil);
      Page.Add('https://aka.ms/getwinget', WinGetBundle, '');
      Page.Show;
      try
        try
          Page.Download;
        except
          if Page.AbortedByUser then Exit;
          RaiseException('WinGet download failed.');
        end;
      finally
        Page.Hide;
      end;
      if RunWinGetHelper('Install') = 0 then Exit;
    end;
  except
    Log('Optional WinGet setup failed. Continuing IdleCare installation.');
  end;
  if SuppressibleMsgBox(CustomMessage('WinGetFailed'), mbInformation, MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then Exit;
  try
    if ShellExecAsOriginalUser('open', 'https://apps.microsoft.com/detail/9nblggh4nns1',
        '', '', SW_SHOWNORMAL, ewNoWait, Code) then Exit;
  except
    Log('Could not open the Microsoft Store page.');
  end;
  SuppressibleMsgBox(CustomMessage('WinGetManual'), mbInformation, MB_OK, IDOK);
end;
