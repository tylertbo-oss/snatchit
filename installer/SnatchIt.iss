; SnatchIt installer (Inno Setup 6.3 or later).
; Build with build\build.ps1, which publishes the app and then runs:
;   ISCC.exe /DAppVersion=2.8.0 /DPublishDir=..\artifacts\publish /DFfmpegDir=..\artifacts\ffmpeg installer\SnatchIt.iss
; The result is artifacts\installer\SnatchIt-Setup-<version>.exe

#ifndef AppVersion
  #define AppVersion "2.8.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif
#ifndef FfmpegDir
  #define FfmpegDir "..\artifacts\ffmpeg"
#endif
#define AppName "SnatchIt"
#define AppExe "SnatchIt.exe"

[Setup]
AppId={{B2D4E8A1-70C6-4F39-A5D7-1E93C64F0B28}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=SnatchIt
AppPublisherURL=https://github.com/tylertbo-oss/snatchit
AppSupportURL=https://github.com/tylertbo-oss/snatchit/issues
AppUpdatesURL=https://github.com/tylertbo-oss/snatchit/releases
AppCopyright=Copyright (C) 2026 The SnatchIt authors
VersionInfoVersion={#AppVersion}
; Per-user install by default (no admin prompt); the dialog lets you install for all users instead.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 11 is checked in InitializeSetup, which can say so in plain words.
MinVersion=10.0
OutputDir=..\artifacts\installer
OutputBaseFilename=SnatchIt-Setup-{#AppVersion}
SetupIconFile=..\src\SnatchIt.App\Assets\SnatchIt.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern
WizardImageFile=wizard-100.bmp,wizard-150.bmp,wizard-200.bmp
WizardSmallImageFile=wizard-small-100.bmp,wizard-small-150.bmp,wizard-small-200.bmp
; SnatchIt holds the mutex SnatchItAppMutex while it runs; [Code] asks it to exit before files change.
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes
ShowLanguageDialog=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
SelectTasksLabel2=Select the additional tasks you would like Setup to perform while installing [name], then click Next.%n%nPrivacy: SnatchIt keeps your captures on this PC. It checks GitHub daily and downloads updates only on request. Turn off automatic checks in Settings › About. Full statement: github.com/tylertbo-oss/snatchit/blob/main/PRIVACY.md

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "assoc"; Description: "Open SnatchIt projects (.snatchit) and instructions (.sdsteps) with SnatchIt"; GroupDescription: "File types:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#FfmpegDir}\*"; DestDir: "{app}\ffmpeg"; Flags: ignoreversion
Source: "licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Parameters: "--show"; Comment: "Screen capture, recording and step-by-step instructions"
Name: "{autoprograms}\{#AppName} Editor"; Filename: "{app}\{#AppExe}"; Parameters: "--editor"; IconFilename: "{app}\{#AppExe}"
Name: "{autoprograms}\{#AppName} Library"; Filename: "{app}\{#AppExe}"; Parameters: "--library"; IconFilename: "{app}\{#AppExe}"
Name: "{autoprograms}\{#AppName} Instructions"; Filename: "{app}\{#AppExe}"; Parameters: "--instructions"; IconFilename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Parameters: "--show"; Tasks: desktopicon

[Registry]
; File types. HKA = HKCU for a per-user install, HKLM for an all-users install.
Root: HKA; Subkey: "Software\Classes\.snatchit"; ValueType: string; ValueName: ""; ValueData: "SnatchIt.Project"; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.snatchit\OpenWithProgids"; ValueType: string; ValueName: "SnatchIt.Project"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\SnatchIt.Project"; ValueType: string; ValueName: ""; ValueData: "SnatchIt project"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\SnatchIt.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\SnatchIt.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --open ""%1"""; Tasks: assoc
; Projects saved when the app was called SnapDesk.
Root: HKA; Subkey: "Software\Classes\.snapdesk"; ValueType: string; ValueName: ""; ValueData: "SnatchIt.Project"; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.sdsteps"; ValueType: string; ValueName: ""; ValueData: "SnatchIt.Instructions"; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.sdsteps\OpenWithProgids"; ValueType: string; ValueName: "SnatchIt.Instructions"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\SnatchIt.Instructions"; ValueType: string; ValueName: ""; ValueData: "SnatchIt instructions"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\SnatchIt.Instructions\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\SnatchIt.Instructions\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --open ""%1"""; Tasks: assoc
; "Open with" entry for images.
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".png"; ValueData: ""; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".jpg"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" --open ""%1"""
; All-users installs (Intune, /ALLUSERS): start SnatchIt at everyone's sign-in. "--autostart" quits at once for anyone
; who turned "Start SnatchIt when I sign in" off. Per-user installs get a per-user entry from the app itself.
Root: HKLM; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "SnatchIt"; ValueData: """{app}\{#AppExe}"" --autostart"; Flags: uninsdeletevalue; Check: IsAdminInstallMode

[Run]
Filename: "{app}\{#AppExe}"; Parameters: "--show"; Description: "Start SnatchIt now"; Flags: nowait postinstall skipifsilent
; After a silent update, start it again for the person who ran it, never as SYSTEM (Intune, SCCM).
Filename: "{app}\{#AppExe}"; Parameters: "--tray"; Flags: nowait runasoriginaluser; Check: SilentForAPerson

[InstallDelete]
; Files 2.0 had that 2.1 replaces or moved.
Type: filesandordirs; Name: "{app}\ffmpeg"
Type: files; Name: "{app}\THIRD-PARTY-NOTICES.txt"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses"
Type: dirifempty; Name: "{app}"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function InitializeSetup(): Boolean;
var
  V: TWindowsVersion;
begin
  GetWindowsVersionEx(V);
  Result := (V.Major > 10) or ((V.Major = 10) and (V.Build >= 22000));
  if not Result then
    SuppressibleMsgBox('SnatchIt needs Windows 11.' + #13#10#13#10 + 'This PC is running an older version of Windows, so nothing was installed.', mbInformation, MB_OK, IDOK);
end;

function SilentForAPerson(): Boolean;
var
  User: String;
begin
  User := GetUserNameString();
  Result := WizardSilent and (CompareText(User, 'SYSTEM') <> 0) and (Copy(User, Length(User), 1) <> '$');
end;

function IsAppRunning(): Boolean;
begin
  Result := CheckForMutexes('SnatchItAppMutex');
end;

{ Asks a running SnatchIt to exit cleanly (it saves its state, asks about unsaved edits and removes its
  tray icon), then waits for it. If it is still running, asks the user to close it, with Retry or Cancel. }
function EnsureAppClosed(): Boolean;
var
  ResultCode, Waited: Integer;
  Exe: String;
begin
  Result := True;
  if not IsAppRunning() then Exit;
  Exe := ExpandConstant('{app}\{#AppExe}');
  if FileExists(Exe) then
  begin
    Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Waited := 0;
    while IsAppRunning() and (Waited < 15000) do
    begin
      Sleep(250);
      Waited := Waited + 250;
    end;
  end;
  while IsAppRunning() do
  begin
    { Suppressible, so an unattended install (Intune) gives up instead of waiting on a box nobody sees. }
    if SuppressibleMsgBox('SnatchIt is still running.' + #13#10#13#10 +
              'Close it (right-click the SnatchIt icon in the system tray and choose Quit), then click Retry.',
              mbError, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
    begin
      Result := False;
      Exit;
    end;
  end;
end;

const
  OldKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2B7A-3E54-4C1D-9B8E-5A2D7C9E41F3}_is1';

{ SnatchIt used to be SnapDesk. Removes the old program silently, which keeps its settings and library index
  (SnatchIt copies those on first start) and never touches captures. Runs before our files and file types go in. }
function RemoveSnapDesk(): String;
var
  Cmd, Exe, Dir: String;
  Code, Waited: Integer;
begin
  Result := '';
  if not RegQueryStringValue(HKCU, OldKey, 'UninstallString', Cmd) then Exit;
  RegQueryStringValue(HKCU, OldKey, 'InstallLocation', Dir);
  Exe := RemoveQuotes(Cmd);
  { Ask it to quit first; it saves open work and says so if something is unsaved. }
  if CheckForMutexes('SnapDeskAppMutex') and FileExists(Dir + 'SnapDesk.exe') then
  begin
    Exec(Dir + 'SnapDesk.exe', '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Waited := 0;
    while CheckForMutexes('SnapDeskAppMutex') and (Waited < 20000) do begin Sleep(250); Waited := Waited + 250; end;
  end;
  if CheckForMutexes('SnapDeskAppMutex') then
  begin
    Result := 'SnapDesk is still running. Right-click its icon in the system tray, choose Quit, then run setup again.';
    Exit;
  end;
  if not FileExists(Exe) then Exit;
  Exec(Exe, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Waited := 0;
  while RegKeyExists(HKCU, OldKey) and (Waited < 60000) do begin Sleep(250); Waited := Waited + 250; end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := RemoveSnapDesk();
  if Result <> '' then Exit;
  if EnsureAppClosed() then Result := ''
  else Result := 'Setup can''t continue while SnatchIt is running. Close SnatchIt and run setup again.';
end;

function InitializeUninstall(): Boolean;
begin
  Result := EnsureAppClosed();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir, CacheDir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { SnatchIt adds itself to sign-in startup from its own settings; remove that entry. }
    RegDeleteValue(HKCU, RunKey, 'SnatchIt');
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    CacheDir := ExpandConstant('{localappdata}\SnatchIt');
    if DirExists(CacheDir) then DelTree(CacheDir, True, True, True);
    DataDir := ExpandConstant('{userappdata}\SnatchIt');
    if DirExists(DataDir) and not UninstallSilent() then
    begin
      if MsgBox('Also remove your SnatchIt settings, templates and library index?' + #13#10#13#10 +
                'Your captures, recordings and exported documents are NOT deleted either way. ' +
                'They stay in your SnatchIt folder (by default Pictures\SnatchIt).',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
