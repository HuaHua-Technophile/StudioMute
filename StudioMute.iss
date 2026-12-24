[Setup]
AppId={{4C735B01-94D1-4DBD-9D7C-3E8DC9C12B4B}
AppName=StudioMute
AppVersion=0.3.0
AppPublisher=StudioMute contributors
DefaultDirName={localappdata}\Programs\StudioMute
DisableDirPage=yes
UsePreviousAppDir=no
UsePreviousTasks=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=assets\StudioMute.ico
UninstallDisplayIcon={app}\StudioMute.Settings.exe
OutputDir=release
OutputBaseFilename=StudioMute-0.3.0-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
RestartApplications=no
CloseApplications=yes
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"
Name: "hostmidi"; Description: "Studio One host: save permanent MIDI ports and set Windows MIDI Service to Automatic (admin; kept after uninstall)"; Flags: unchecked; Check: NewHost
Name: "boundmidi"; Description: "Existing Studio One binding: keep permanent MIDI ports and automatic Windows MIDI Service after uninstall (admin)"; Check: ExistingHost
[Files]
Source: "dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "*.pdb,portable.flag,data\*"
[Icons]
Name: "{userprograms}\StudioMute"; Filename: "{app}\StudioMute.Settings.exe"; WorkingDir: "{app}"; IconFilename: "{app}\StudioMute.ico"; AppUserModelID: "StudioMute.Desktop.Settings"; Comment: "StudioMute - Studio One"
Name: "{userdesktop}\StudioMute"; Filename: "{app}\StudioMute.Settings.exe"; WorkingDir: "{app}"; IconFilename: "{app}\StudioMute.ico"; AppUserModelID: "StudioMute.Desktop.Settings"; Comment: "StudioMute - Studio One"; Tasks: desktopicon
[Run]
Filename: "{app}\StudioMute.Settings.exe"; Description: "{cm:LaunchProgram,StudioMute}"; Flags: postinstall nowait skipifsilent unchecked
[UninstallRun]
Filename: "{app}\StudioMute.Startup.exe"; Parameters: "set none serve"; RunOnceId: "StudioMute.RemoveStartup"; Flags: runhidden waituntilterminated
Filename: "{app}\studiomute-core.exe"; Parameters: "stop"; RunOnceId: "StudioMute.StopCore"; Flags: runhidden waituntilterminated

[Code]
var
  BoundHost, Provisioned, RebootForMidi: Boolean;

function HasStudioMuteBinding: Boolean;
var
  Base, FileName: String;
  Data: AnsiString;
  Rec: TFindRec;
begin
  Result := False;
  Base := ExpandConstant('{userappdata}\PreSonus\');
  if FindFirst(Base + 'Studio One*', Rec) then
  try
    repeat
      FileName := Base + Rec.Name + '\MusicDevices.settings';
      if FileExists(FileName) and LoadStringFromFile(FileName, Data) then
        if (Pos('WinMidi/Receive/StudioMute B"', String(Data)) > 0) or
           (Pos('WinMidi/Send/StudioMute B"', String(Data)) > 0) then
        begin
          Result := True;
          Exit;
        end;
    until not FindNext(Rec);
  finally
    FindClose(Rec);
  end;
end;

function InitializeSetup: Boolean;
begin
  BoundHost := HasStudioMuteBinding;
  Log('Existing Studio One binding: ' + IntToStr(Ord(BoundHost)));
  Result := True;
end;

function NewHost: Boolean;
begin
  Result := not BoundHost;
end;

function ExistingHost: Boolean;
begin
  Result := BoundHost;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if Provisioned or not (BoundHost or WizardIsTaskSelected('hostmidi')) then Exit;
  if BoundHost and not WizardIsTaskSelected('boundmidi') then
  begin
    Result := 'Studio One already uses StudioMute B. Select the existing binding task to verify persistent ports before upgrading.';
    Exit;
  end;
  Log('Configuring persistent Windows MIDI Services ports for Studio One');
  if not FileExists(ExpandConstant('{tmp}\studiomute-core.exe')) then
    ExtractTemporaryFile('studiomute-core.exe');
  if not FileExists(ExpandConstant('{tmp}\Windows.Devices.Midi2.dll')) then
    ExtractTemporaryFile('Windows.Devices.Midi2.dll');
  if not ShellExec('runas', ExpandConstant('{tmp}\studiomute-core.exe'),
    'provision', ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code) then
  begin
    Result := 'MIDI setup needs administrator approval. ' + SysErrorMessage(Code);
    Exit;
  end;
  Log('MIDI provisioning exit code: ' + IntToStr(Code));
  if (Code <> 0) and (Code <> 10) then
  begin
    Result := 'Cannot verify persistent MIDI ports. Check Windows MIDI Services and %TEMP%\StudioMute-core.log. Do not bind the DAW until setup succeeds.';
    Exit;
  end;
  RebootForMidi := Code = 10;
  Provisioned := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssDone) and RebootForMidi then
    SuppressibleMsgBox('Ports saved. Restart Windows before opening Studio One.', mbInformation, MB_OK, IDOK);
end;


