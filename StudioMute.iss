[Setup]
AppId={{4C735B01-94D1-4DBD-9D7C-3E8DC9C12B4B}
AppName=StudioMute
AppVersion=0.9.22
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
OutputBaseFilename=StudioMute-0.9.22-Setup-x64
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
Source: "dist\App.xbf"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Graphics.Canvas.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Graphics.Canvas.Interop.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Graphics.Imaging.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.InteractiveExperiences.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.ML.OnnxRuntime.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Security.Authentication.OAuth.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Web.WebView2.Core.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AI.ContentSafety.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AI.Foundation.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AI.Imaging.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AI.MachineLearning.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AI.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AI.Text.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.ApplicationModel.Background.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.ApplicationModel.Background.UniversalBGTask.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.ApplicationModel.DynamicDependency.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.ApplicationModel.Resources.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.ApplicationModel.WindowsAppRuntime.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AppLifecycle.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AppNotifications.Builder.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.AppNotifications.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.BadgeNotifications.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Foundation.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Management.Deployment.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Media.Capture.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.PushNotifications.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.SDK.NET.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Security.AccessControl.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Storage.Pickers.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Storage.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.System.Power.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.System.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.Windows.Widgets.Projection.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.WindowsAppRuntime.Bootstrap.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.WindowsAppRuntime.Bootstrap.Net.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Microsoft.WinUI.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\studiomute-core.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.png"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.Settings.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.Settings.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.Settings.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.Settings.pri"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.Settings.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\StudioMute.Startup.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\System.Numerics.Tensors.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\WebView2Loader.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Windows.Devices.Midi2.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\Windows.Devices.Midi2.LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\WinRT.Runtime.dll"; DestDir: "{app}"; Flags: ignoreversion
[InstallDelete]
Type: files; Name: "{app}\Vortice.Direct3D11.dll"; Check: RetiredRenderer('Vortice.Direct3D11.dll', 'EAD89D0F9C475527ABCB373C10B1D04C2BFA727070F126105430040B525AE2BC')
Type: files; Name: "{app}\Vortice.DirectX.dll"; Check: RetiredRenderer('Vortice.DirectX.dll', '8DF93389DE7C8A89A9B0E7EFECF3F9F469F354668D0523781E7080BC325DB525')
Type: files; Name: "{app}\Vortice.DXGI.dll"; Check: RetiredRenderer('Vortice.DXGI.dll', '6265AA8BA6888CF8E57EECDACD7EB628694787A2D78B26721A1109F218C4EDEC')
Type: files; Name: "{app}\Vortice.Mathematics.dll"; Check: RetiredRenderer('Vortice.Mathematics.dll', 'A553C1C90D2D8BDE2D7613306B994B585ACF22284BE009F4151381F7308476CB')
Type: files; Name: "{app}\SharpGen.Runtime.COM.dll"; Check: RetiredRenderer('SharpGen.Runtime.COM.dll', '35282958014C210BFDE28399C9FA3841B6D51F81FF1DA23AD0EDAD985DFA5B0C')
Type: files; Name: "{app}\SharpGen.Runtime.dll"; Check: RetiredRenderer('SharpGen.Runtime.dll', '0DC12AB829852555CCC9D8193E4422CD4CA389741DE0A54A189DE8A1C9B6BF4A')
Type: files; Name: "{userdesktop}\StudioMute.lnk"; Check: RemoveDesktopShortcut
[Icons]
Name: "{userprograms}\StudioMute"; Filename: "{app}\StudioMute.Settings.exe"; WorkingDir: "{app}"; IconFilename: "{app}\StudioMute.ico"; AppUserModelID: "StudioMute.Desktop.Settings"; Comment: "StudioMute - Studio One"; Flags: uninsneveruninstall
Name: "{userdesktop}\StudioMute"; Filename: "{app}\StudioMute.Settings.exe"; WorkingDir: "{app}"; IconFilename: "{app}\StudioMute.ico"; AppUserModelID: "StudioMute.Desktop.Settings"; Comment: "StudioMute - Studio One"; Tasks: desktopicon; Flags: uninsneveruninstall
Name: "{userprograms}\StudioMute - 仅启动后台"; Filename: "{app}\StudioMute.Startup.exe"; Parameters: "launch ensure"; WorkingDir: "{app}"; IconFilename: "{app}\StudioMute.ico"; AppUserModelID: "StudioMute.Desktop.Background"; Comment: "启动或复用托盘后台，不打开设置窗口"; Flags: uninsneveruninstall
[Run]
Filename: "{app}\StudioMute.Settings.exe"; Description: "{cm:LaunchProgram,StudioMute}"; Flags: postinstall nowait skipifsilent unchecked
[Code]
var
  BoundHost, Provisioned, RebootForMidi, Upgrading: Boolean;

// Only remove known, unmodified binaries from a registered in-place upgrade.
function RetiredRenderer(const Name, Digest: String): Boolean;
var
  FilePath: String;
begin
  Result := False;
  if not Upgrading then Exit;
  FilePath := AddBackslash(ExpandConstant('{app}')) + Name;
  if not FileExists(FilePath) then Exit;
  try
    Result := CompareText(GetSHA256OfFile(FilePath), Digest) = 0;
  except
    Log('Skipped unreadable retired file: ' + Name);
  end;
end;


function PortableFolder: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\portable.flag')) or
            DirExists(ExpandConstant('{app}\portable.flag'));
end;

function IsOwnedShortcut(const Path: String): Boolean;
var
  Shell, Link: Variant;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(Path);
    if CompareText(Path, ExpandConstant('{userprograms}\StudioMute - 仅启动后台.lnk')) = 0 then
      Result := (CompareText(Link.TargetPath, ExpandConstant('{app}\StudioMute.Startup.exe')) = 0)
        and (Link.Arguments = 'launch ensure')
    else
      Result := (CompareText(Link.TargetPath, ExpandConstant('{app}\StudioMute.Settings.exe')) = 0)
      and (Link.Arguments = '');
  except
    Log('Unrecognized shortcut kept: ' + Path);
  end;
end;

function RemoveDesktopShortcut: Boolean;
begin
  Result := not WizardIsTaskSelected('desktopicon') and
    IsOwnedShortcut(ExpandConstant('{userdesktop}\StudioMute.lnk'));
end;

function CheckShortcut(const Path: String): String;
begin
  Result := '';
  if DirExists(Path) or (FileExists(Path) and not IsOwnedShortcut(Path)) then
    Result := 'A different shortcut or file already uses this name. Rename it and retry: ' + Path;
end;

procedure RemoveOwnedShortcut(const Path: String);
begin
  if IsOwnedShortcut(Path) then
    if not DeleteFile(Path) then RaiseException('Could not remove the StudioMute shortcut: ' + Path);
end;

function VerifyStop(const ExeName: String): String;
var
  Code: Integer;
begin
  Result := '';
  if not FileExists(ExeName) then Exit;
  if not Exec(ExeName, 'stop', ExtractFileDir(ExeName), SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := 'Unable to stop StudioMute. ' + SysErrorMessage(Code)
  else if Code <> 0 then
    Result := 'Exit StudioMute from the tray before continuing.';
  Log('StudioMute stop return code: ' + IntToStr(Code));
end;

// At usUninstall the user has confirmed removal but Inno has not deleted files.
// Failure must keep the installed tools available for recovery, including UAC cancellation.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Helper, ErrorText: String;
  Code: Integer;
begin
  if CurUninstallStep <> usUninstall then Exit;
  if PortableFolder then
    RaiseException('Move the portable copy and its data to a separate folder before uninstalling.');
  Helper := ExpandConstant('{app}\StudioMute.Startup.exe');
  if not FileExists(Helper) then
    RaiseException('The StudioMute startup helper is missing. Reinstall StudioMute in this folder to repair it, then retry uninstall.');
  if not Exec(Helper, 'set none serve', ExpandConstant('{app}'), SW_HIDE,
      ewWaitUntilTerminated, Code) then
    RaiseException('Unable to remove StudioMute startup registrations. ' + SysErrorMessage(Code));
  Log('Remove StudioMute startup return code: ' + IntToStr(Code));
  if Code <> 0 then
    RaiseException('Startup cleanup was not confirmed. Disable StudioMute startup and retry uninstall.');
  ErrorText := VerifyStop(ExpandConstant('{app}\studiomute-core.exe'));
  if ErrorText <> '' then RaiseException(ErrorText);
  // An unrelated shortcut may have been placed here after installation.
  RemoveOwnedShortcut(ExpandConstant('{userprograms}\StudioMute.lnk'));
  RemoveOwnedShortcut(ExpandConstant('{userprograms}\StudioMute - 仅启动后台.lnk'));
  RemoveOwnedShortcut(ExpandConstant('{userdesktop}\StudioMute.lnk'));
end;
function UsesPort(const Filename: String): Boolean;
var
  Document, Matches: Variant;
begin
  Result := False;
  try
    Document := CreateOleObject('Msxml2.DOMDocument.6.0');
    Document.async := False;
    Document.resolveExternals := False;
    Document.validateOnParse := False;
    Document.setProperty('ProhibitDTD', True);
    if Document.load(Filename) then
    begin
      Matches := Document.selectNodes('//*[@receivePortID="WinMidi/Receive/StudioMute B" or @sendPortID="WinMidi/Send/StudioMute B"]');
      Result := Matches.length > 0;
    end
    else Log('Could not parse MIDI device settings; host setup remains available manually.');
  except
    Log('Could not inspect MIDI devices; host setup remains available manually.');
  end;
end;


function HasStudioMuteBinding: Boolean;
var
  Base, FileName: String;

  Rec: TFindRec;
begin
  Result := False;
  Base := ExpandConstant('{userappdata}\PreSonus\');
  if FindFirst(Base + 'Studio One*', Rec) then
  try
    repeat
      FileName := Base + Rec.Name + '\MusicDevices.settings';
      if FileExists(FileName) and UsesPort(FileName) then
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

function FreshTargetConflict(const Name: String): String;
var
  Path: String;
begin
  Result := '';
  Path := AddBackslash(ExpandConstant('{app}')) + Name;
  if FileExists(Path) or DirExists(Path) then
    Result := 'The new installation would replace an existing file or directory. Move it first: ' + Path;
end;

function CheckFreshTarget: String;
begin
  Result := '';
  if not DirExists(ExpandConstant('{app}')) then Exit;
  // Generate these checks from the flat [Files] list at compile time.
  // Unrelated files in a custom install directory are not a conflict.
#define PayloadScript FileOpen(AddBackslash(SourcePath) + "StudioMute.iss")
#if !PayloadScript
  #error Could not read StudioMute.iss to generate the installation checks
#endif
#define PayloadPrefix 'Source: "dist\'
#sub CheckPayloadFile
  #define Line FileRead(PayloadScript)
  #if Pos(PayloadPrefix, Line) == 1
    #define Tail Copy(Line, Len(PayloadPrefix) + 1, Len(Line))
    #define Name Copy(Tail, 1, Pos('";', Tail) - 1)
  if Result = '' then Result := FreshTargetConflict('{#Name}');
  #endif
#endsub
#for {""; !FileEof(PayloadScript); ""} CheckPayloadFile
#expr FileClose(PayloadScript)
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  RegisteredDir: String;
begin
  Result := '';
  if PortableFolder then
  begin
    Result := 'The target contains a portable StudioMute copy. Keep it in a separate folder.';
    Exit;
  end;
  // Never run an executable found at a fresh installation destination.
  if RegQueryStringValue(HKCU,
     'Software\Microsoft\Windows\CurrentVersion\Uninstall\{4C735B01-94D1-4DBD-9D7C-3E8DC9C12B4B}_is1',
     'InstallLocation', RegisteredDir) and (RegisteredDir <> '') then
  begin
    if CompareText(AddBackslash(RegisteredDir), AddBackslash(ExpandConstant('{app}'))) <> 0 then
      Result := 'Uninstall the existing StudioMute installation before changing its location.';
  end
  else Result := CheckFreshTarget;
  Upgrading := (RegisteredDir <> '') and (Result = '');
  if Result <> '' then Exit;
  Result := CheckShortcut(ExpandConstant('{userprograms}\StudioMute.lnk'));
  if Result = '' then Result := CheckShortcut(ExpandConstant('{userprograms}\StudioMute - 仅启动后台.lnk'));
  if (Result = '') and WizardIsTaskSelected('desktopicon') then
    Result := CheckShortcut(ExpandConstant('{userdesktop}\StudioMute.lnk'));
  if Result <> '' then Exit;
  if Provisioned or not (BoundHost or WizardIsTaskSelected('hostmidi')) then
  begin
    Result := VerifyStop(ExpandConstant('{app}\studiomute-core.exe'));
    Exit;
  end;
  if BoundHost and not WizardIsTaskSelected('boundmidi') then
  begin
    Result := 'Studio One already uses StudioMute B. Select the existing binding task to verify persistent ports before upgrading.';
    Exit;
  end;
  Log('Configuring persistent Windows MIDI Services ports for Studio One');
  ExtractTemporaryFile('studiomute-core.exe');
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
  Result := VerifyStop(ExpandConstant('{app}\studiomute-core.exe'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssDone) and RebootForMidi then
    SuppressibleMsgBox('Ports saved. Restart Windows before opening Studio One.', mbInformation, MB_OK, IDOK);
end;
