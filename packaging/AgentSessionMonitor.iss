#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef PayloadDir
  #error PayloadDir must point to the validated release payload
#endif
#ifndef OutputDir
  #error OutputDir must be supplied
#endif

[Setup]
AppId={{952DB570-FD58-4A77-A60D-ED68FC37E032}
AppName=Agent Session Monitor
AppVersion={#AppVersion}
AppPublisher=mainred
AppPublisherURL=https://github.com/mainred/agent-session-monitor
AppSupportURL=https://github.com/mainred/agent-session-monitor/issues
AppUpdatesURL=https://github.com/mainred/agent-session-monitor/releases
DefaultDirName={localappdata}\Programs\Agent Session Monitor
DefaultGroupName=Agent Session Monitor
UsePreviousAppDir=yes
UsePreviousTasks=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir={#OutputDir}
OutputBaseFilename=AgentSessionMonitor-{#AppVersion}-win-x64-Setup
SetupIconFile=..\Assets\agent-session-monitor.ico
UninstallDisplayName=Agent Session Monitor
UninstallDisplayIcon={app}\AgentSessionMonitor.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
InfoBeforeFile=..\PRIVACY.md
DisableProgramGroupPage=yes
CloseApplications=yes
CloseApplicationsFilter=AgentMonitor.exe,AgentSessionMonitor.exe
RestartApplications=no
ChangesAssociations=no
ChangesEnvironment=no
SetupLogging=no
VersionInfoVersion={#AppVersion}
VersionInfoCompany=mainred
VersionInfoDescription=Agent Session Monitor per-user installer

[Tasks]
Name: "startmenuicon"; Description: "Create a Start menu shortcut"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "Start Agent Session Monitor in mini mode when I sign in"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\AgentSessionMonitor.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\PRIVACY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\SECURITY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\platform-aware-build-prompt.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\screenshots\overview.png"; DestDir: "{app}\docs\screenshots"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\screenshots\mini-window.png"; DestDir: "{app}\docs\screenshots"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\screenshots\dashboard.png"; DestDir: "{app}\docs\screenshots"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\screenshots\session-history.png"; DestDir: "{app}\docs\screenshots"; Flags: ignoreversion
Source: "{#PayloadDir}\docs\screenshots\attention-alerts.png"; DestDir: "{app}\docs\screenshots"; Flags: ignoreversion
Source: "{#PayloadDir}\packaging\Release-Notes-1.1.0.md"; DestDir: "{app}\packaging"; Flags: ignoreversion
Source: "{#PayloadDir}\Notices\Microsoft.NETCore.App.Runtime.win-x64-LICENSE.txt"; DestDir: "{app}\Notices"; Flags: ignoreversion
Source: "{#PayloadDir}\Notices\Microsoft.NETCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.txt"; DestDir: "{app}\Notices"; Flags: ignoreversion skipifsourcedoesntexist
Source: "{#PayloadDir}\Notices\Microsoft.WindowsDesktop.App.Runtime.win-x64-LICENSE.txt"; DestDir: "{app}\Notices"; Flags: ignoreversion
Source: "{#PayloadDir}\Notices\Microsoft.WindowsDesktop.App.Runtime.win-x64-THIRD-PARTY-NOTICES.txt"; DestDir: "{app}\Notices"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{userprograms}\Agent Session Monitor"; Filename: "{app}\AgentSessionMonitor.exe"; Parameters: "--mini"; WorkingDir: "{app}"; AppUserModelID: "AgentMonitor.Desktop"; Tasks: startmenuicon; Check: CanWriteShortcut('{userprograms}\Agent Session Monitor.lnk')
Name: "{userdesktop}\Agent Session Monitor"; Filename: "{app}\AgentSessionMonitor.exe"; Parameters: "--mini"; WorkingDir: "{app}"; AppUserModelID: "AgentMonitor.Desktop"; Tasks: desktopicon; Check: CanWriteShortcut('{userdesktop}\Agent Session Monitor.lnk')
Name: "{userstartup}\Agent Session Monitor"; Filename: "{app}\AgentSessionMonitor.exe"; Parameters: "--mini"; WorkingDir: "{app}"; AppUserModelID: "AgentMonitor.Desktop"; Tasks: startup; Check: CanWriteShortcut('{userstartup}\Agent Session Monitor.lnk')

[Run]
Filename: "{app}\AgentSessionMonitor.exe"; Parameters: "--mini"; Description: "Launch Agent Session Monitor"; Flags: nowait postinstall skipifsilent

; Inno removes only installed files/shortcuts. User history and alert state live
; outside {app}; both current and legacy data directories are deliberately untouched.

[Code]
const
  ProductKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{952DB570-FD58-4A77-A60D-ED68FC37E032}_is1';
var
  PreviousAppDir: String;
  ShortcutPaths: array[0..5] of String;
  PreservedLinks: array[0..5] of AnsiString;
  PreserveLink: array[0..5] of Boolean;

function SamePath(const Left, Right: String): Boolean;
begin
  Result := CompareText(RemoveBackslashUnlessRoot(ExpandFileName(Left)),
    RemoveBackslashUnlessRoot(ExpandFileName(Right))) = 0;
end;

function OwnedShortcut(const Path, AppDir: String): Boolean;
var
  Shell, Link: Variant;
  Target: String;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(Path);
    Target := Link.TargetPath;
    if Target <> '' then
      Result := SamePath(Target, AddBackslash(AppDir) + 'AgentMonitor.exe') or
        SamePath(Target, AddBackslash(AppDir) + 'AgentSessionMonitor.exe');
  except
    Log('Could not establish shortcut ownership; leaving it untouched: ' + Path);
  end;
end;

function CanWriteShortcut(const Path: String): Boolean;
var
  Expanded: String;
begin
  Expanded := ExpandConstant(Path);
  Result := not FileExists(Expanded) or OwnedShortcut(Expanded, ExpandConstant('{app}'));
  if not Result then Log('Preserving unrelated shortcut: ' + Expanded);
end;

procedure InitializeShortcutPaths;
begin
  ShortcutPaths[0] := ExpandConstant('{userprograms}\Agent Monitor.lnk');
  ShortcutPaths[1] := ExpandConstant('{userdesktop}\Agent Monitor.lnk');
  ShortcutPaths[2] := ExpandConstant('{userstartup}\Agent Monitor.lnk');
  ShortcutPaths[3] := ExpandConstant('{userprograms}\Agent Session Monitor.lnk');
  ShortcutPaths[4] := ExpandConstant('{userdesktop}\Agent Session Monitor.lnk');
  ShortcutPaths[5] := ExpandConstant('{userstartup}\Agent Session Monitor.lnk');
end;

function InitializeSetup: Boolean;
begin
  PreviousAppDir := '';
  if not RegQueryStringValue(HKCU, ProductKey, 'Inno Setup: App Path', PreviousAppDir) then
    RegQueryStringValue(HKCU, ProductKey, 'InstallLocation', PreviousAppDir);
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if PreviousAppDir <> '' then
    if not SamePath(PreviousAppDir, ExpandConstant('{app}')) then
      Result := 'Upgrade in the existing installation directory. To relocate the app, uninstall the previous installation first; saved history and preferences are preserved.';
end;

procedure RegisterExtraCloseApplicationsResources;
begin
  { The legacy executable is no longer in [Files], but may still be running. }
  if PreviousAppDir <> '' then
    if SamePath(PreviousAppDir, ExpandConstant('{app}')) then
      if FileExists(AddBackslash(PreviousAppDir) + 'AgentMonitor.exe') then
        RegisterExtraCloseApplicationsResource(AddBackslash(PreviousAppDir) + 'AgentMonitor.exe');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I: Integer;
  LegacyExe: String;
begin
  if CurStep <> ssPostInstall then Exit;
  if PreviousAppDir = '' then Exit;
  if not SamePath(PreviousAppDir, ExpandConstant('{app}')) then Exit;
  InitializeShortcutPaths;
  for I := 0 to 2 do
    if OwnedShortcut(ShortcutPaths[I], PreviousAppDir) then
      if not DeleteFile(ShortcutPaths[I]) then
        RaiseException('Could not remove an obsolete installed shortcut: ' + ShortcutPaths[I]);
  LegacyExe := AddBackslash(PreviousAppDir) + 'AgentMonitor.exe';
  if FileExists(LegacyExe) then
    if not DeleteFile(LegacyExe) then
      RaiseException('Close the previous monitor and rerun setup to remove its obsolete executable.');
end;

function CaptureUnrelatedShortcuts: Boolean;
var
  I: Integer;
begin
  Result := True;
  InitializeShortcutPaths;
  { Older uninstall logs can still contain these names after an upgrade.
    Keep unrelated replacements in memory before Inno processes that log. }
  for I := 0 to 5 do begin
    PreserveLink[I] := FileExists(ShortcutPaths[I]) and
      not OwnedShortcut(ShortcutPaths[I], ExpandConstant('{app}'));
    if PreserveLink[I] then
      if not LoadStringFromFile(ShortcutPaths[I], PreservedLinks[I]) then begin
        Log('Cannot preserve an unrelated shortcut; uninstall cancelled: ' + ShortcutPaths[I]);
        Result := False;
        Exit;
      end else
        Log('AgentSessionMonitor: captured unrelated shortcut ' + IntToStr(I) + '.');
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := CaptureUnrelatedShortcuts;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  I: Integer;
  CurrentLink: AnsiString;
begin
  { Snapshot in the worker immediately before it processes native uninstall logs. }
  if CurUninstallStep = usUninstall then
    if not CaptureUnrelatedShortcuts then
      RaiseException('Cannot preserve an unrelated shortcut; uninstall cancelled.');
  if CurUninstallStep = usPostUninstall then begin
    for I := 0 to 5 do
      if PreserveLink[I] then begin
        if not FileExists(ShortcutPaths[I]) then begin
          ForceDirectories(ExtractFileDir(ShortcutPaths[I]));
          if not SaveStringToFile(ShortcutPaths[I], PreservedLinks[I], False) then
            RaiseException('Could not restore an unrelated shortcut: ' + ShortcutPaths[I]);
          Log('AgentSessionMonitor: restored unrelated shortcut ' + IntToStr(I) + '.');
        end;
        if not LoadStringFromFile(ShortcutPaths[I], CurrentLink) then
          RaiseException('Could not verify an unrelated shortcut: ' + ShortcutPaths[I]);
        if CurrentLink <> PreservedLinks[I] then
          RaiseException('An unrelated shortcut changed during uninstall; its current contents were left untouched: ' + ShortcutPaths[I]);
      end;
    Log('AgentSessionMonitor: shortcut preservation complete.');
  end;
end;
