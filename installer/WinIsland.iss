; WinIsland setup + uninstaller (Inno Setup 6.3 or newer).
;
; Build it with installer\build-setup.ps1, which publishes the app and then runs ISCC on this file, or by hand:
;   ISCC.exe /DSourceDir=<folder with the published WinIsland.exe> /DAppVersion=1.0.0 installer\WinIsland.iss
;
; Per-user install: no administrator prompt, files in %LOCALAPPDATA%\Programs\WinIsland, everything else in HKCU.
; The uninstaller (unins000.exe) is created by Inno Setup and listed under Settings > Apps > Installed apps.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef AppVersion4
  #define AppVersion4 "1.0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\setup-payload"
#endif

#define AppName      "WinIsland"
#define AppExe       "WinIsland.exe"
#define AppPublisher "ARC"

[Setup]
; Never change AppId: it is how a newer setup recognises (and upgrades in place) an existing install.
AppId={{3089A61E-F4EE-465A-9951-229D058F9360}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppComments=A Dynamic Island, top bar, macOS-style dock, magic lamp and Stage Manager for Windows 11

; No administrator rights: the app, its settings and its autostart entry are all per-user.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
; The payload is a 64-bit build; x64compatible also admits Windows 11 on ARM (it runs x64 programs).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

; Setup closes a running WinIsland itself (see StopApp below), so Windows' own "close applications" prompt is off.
CloseApplications=no
RestartApplications=no

OutputBaseFilename={#AppName}-Setup-{#AppVersion}
SetupIconFile=..\WinIsland.App\Assets\WinIsland.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=no

VersionInfoVersion={#AppVersion4}
VersionInfoProductVersion={#AppVersion4}
VersionInfoCompany={#AppPublisher}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This will install [name/ver] on your computer.%n%nWinIsland puts a translucent bar across the top of your screen with a Dynamic Island in its middle, a macOS-style dock along the bottom (a real task manager with live window previews, minimised windows that stay alive as live tiles, a magic-lamp animation and an optional Stage Manager) and a Control Center for Wi-Fi, Bluetooth, sound, brightness and power. It never hides or moves the Windows taskbar; at most it can switch on Windows' own auto-hide, and it puts everything back when you exit or uninstall it. After setup, look for WinIsland's icon in the notification area.%n%nIt is recommended that you close other applications before continuing.
FinishedLabel=Setup has finished installing [name] on your computer.%n%nPoint at the island in the middle of the top bar to open it, or press Ctrl+Alt+I. The tray icon has a menu with Settings, the Control Center, the dock, magic lamp, live minimized windows, Stage Manager and taskbar switches, the dock report and Exit.
FinishedLabelNoIcons=Setup has finished installing [name] on your computer.%n%nPoint at the island in the middle of the top bar to open it, or press Ctrl+Alt+I. The tray icon has a menu with Settings, the Control Center, the dock, magic lamp, live minimized windows, Stage Manager and taskbar switches, the dock report and Exit.

[Tasks]
Name: "startup"; Description: "Start {#AppName} when I sign in to Windows"; GroupDescription: "Startup:"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; "Start with Windows". The Run entry is what Windows reads at sign-in. The second value is a one-shot request: the app
; keeps this switch in its settings file (the source of truth) and would otherwise remove the Run entry at its next
; start, so on its first start it reads the request, turns the setting on and deletes the request.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; \
    ValueData: """{app}\{#AppExe}"""; Tasks: startup; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\{#AppName}"; ValueType: dword; ValueName: "EnableStartWithWindows"; ValueData: 1; \
    Tasks: startup; Flags: uninsdeletekeyifempty

[UninstallDelete]
; Anything the app left inside its own folder.
Type: filesandordirs; Name: "{app}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser
; A silent upgrade (/VERYSILENT) has no finish page: if WinIsland was running, start it again.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: RestartAfterSilentUpgrade

[Code]
const
  AppMutex = 'Local\WinIsland.SingleInstance';   // held by the running app; must match SingleInstance.DefaultName
  RunKey   = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = '{#AppName}';
  AppKey   = 'Software\{#AppName}';
  ApprovedKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  NotifyKey   = 'Control Panel\NotifyIconSettings';
  CompatStore = 'Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store';
  CompatLayers = 'Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers';

var
  WasRunning: Boolean;

function IsAppRunning: Boolean;
begin
  Result := CheckForMutexes(AppMutex);
end;

// True when the app has gone, False if it was still there after the given time.
function WaitForExit(Milliseconds: Integer): Boolean;
var
  Waited: Integer;
begin
  Waited := 0;
  while IsAppRunning and (Waited < Milliseconds) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
  Result := not IsAppRunning;
end;

// Runs taskkill with the given arguments and says whether WinIsland is gone a moment later.
function Taskkill(const Arguments: String): Boolean;
var
  ResultCode: Integer;
begin
  Log('taskkill ' + Arguments);
  Exec(ExpandConstant('{sys}\taskkill.exe'), Arguments, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := WaitForExit(4000);
end;

// Closes a running WinIsland so its files can be replaced or removed. False if it would not go away.
function StopApp(const ExePath: String): Boolean;
var
  ResultCode: Integer;
  Account: String;
begin
  Result := True;
  if not IsAppRunning then Exit;
  Log('WinIsland is running');

  // 1. Ask nicely: a second copy started with --quit tells the running one to exit cleanly. Only a copy installed
  //    by this setup is known to understand the switch (a build that predates it would open its Settings window).
  if FileExists(ExePath) then
  begin
    Log('Asking it to quit');
    Exec(ExePath, '--quit', '', SW_HIDE, ewNoWait, ResultCode);
    if WaitForExit(6000) then Exit;
    Log('WinIsland did not quit');
  end;

  // 2. A copy from somewhere else (the zip, the MSIX build), an older build, or one that is stuck: end it. The
  //    signed-in account's copy only, so that an elevated setup cannot end another user's WinIsland ...
  Account := '';
  if (GetEnv('USERDOMAIN') <> '') and (GetEnv('USERNAME') <> '') then
    Account := GetEnv('USERDOMAIN') + '\' + GetEnv('USERNAME');
  if Account <> '' then
  begin
    if Taskkill('/F /IM {#AppExe} /FI "USERNAME eq ' + Account + '"') then Exit;
    Log('WinIsland is still running after taskkill with the account filter');
  end;

  // 3. ... but should taskkill not accept the filter, try without it. Without administrator rights that can
  //    only end processes of the current account anyway.
  Result := Taskkill('/F /IM {#AppExe}');
end;

// ---- install ----

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  WasRunning := IsAppRunning;
  if not StopApp(ExpandConstant('{app}\{#AppExe}')) then
    Result := '{#AppName} is still running and could not be closed.' + #13#10 + #13#10 +
              'Please exit it (right-click its tray icon, then Exit {#AppName}) and run Setup again.';
end;

function RestartAfterSilentUpgrade: Boolean;
begin
  Result := WasRunning and WizardSilent;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Current: String;
begin
  // An existing "start with Windows" entry has to follow the app if it was installed to a different folder.
  if CurStep = ssPostInstall then
    if RegQueryStringValue(HKCU, RunKey, RunValue, Current) then
      RegWriteStringValue(HKCU, RunKey, RunValue, '"' + ExpandConstant('{app}\{#AppExe}') + '"');
end;

// ---- uninstall ----

function SwitchGiven(const Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then Result := True;
end;

// Uninstalling leaves no trace by default: settings, the to-do list and the logs go too. Choose No (or pass
// /KEEPDATA to a silent uninstall) to keep them, for example when you plan to install WinIsland again.
function RemoveUserData: Boolean;
begin
  if UninstallSilent then
    Result := not SwitchGiven('/KEEPDATA')
  else
    Result := MsgBox('Remove everything {#AppName} created on this PC (settings, to-do list and logs)?' + #13#10 + #13#10 +
                     'Choose No to keep them, for example if you plan to install {#AppName} again.',
                     mbConfirmation, MB_YESNO) = IDYES;
end;

// The app puts Windows back by itself when it exits. This covers the other case (it was killed or crashed): it
// brings back windows left out of sight, shows the Windows taskbar again and restores the minimise animation. It
// has to run before the app's registry key (where the original values are kept) is deleted.
procedure RestoreWindowsState;
var
  Exe: String;
  ResultCode: Integer;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  if not FileExists(Exe) then Exit;
  Log('Putting windows, taskbar and animation back');
  Exec(Exe, '--restore-all', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

// Entries Windows itself made about the app: its tray icon history, the start-up approval flag and the
// compatibility records.
procedure RemoveWindowsTraces;
var
  Names: TArrayOfString;
  I: Integer;
  Exe, Path: String;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  RegDeleteValue(HKCU, ApprovedKey, RunValue);
  RegDeleteValue(HKCU, CompatStore, Exe);
  RegDeleteValue(HKCU, CompatLayers, Exe);
  if RegGetSubkeyNames(HKCU, NotifyKey, Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if RegQueryStringValue(HKCU, NotifyKey + '\' + Names[I], 'ExecutablePath', Path) then
        if CompareText(Path, Exe) = 0 then
          RegDeleteKeyIncludingSubkeys(HKCU, NotifyKey + '\' + Names[I]);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopApp(ExpandConstant('{app}\{#AppExe}'));
    RestoreWindowsState;
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    RemoveWindowsTraces;
    // Whatever the app wrote itself: the "start with Windows" entry (also set from its Settings window)
    // and anything left under its own registry key.
    RegDeleteValue(HKCU, RunKey, RunValue);
    RegDeleteKeyIncludingSubkeys(HKCU, AppKey);

    if RemoveUserData then
    begin
      DelTree(ExpandConstant('{userappdata}\{#AppName}'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\{#AppName}'), True, True, True);
    end;
  end;
end;
