#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PayloadDir
  #error PayloadDir must point to the validated release payload
#endif
#ifndef OutputDir
  #error OutputDir must be supplied
#endif

[Setup]
AppId={{952DB570-FD58-4A77-A60D-ED68FC37E032}
AppName=Agent Monitor
AppVersion={#AppVersion}
AppPublisher=mainred
AppPublisherURL=https://github.com/mainred/agent-monitor
AppSupportURL=https://github.com/mainred/agent-monitor/issues
AppUpdatesURL=https://github.com/mainred/agent-monitor/releases
DefaultDirName={localappdata}\Programs\Agent Monitor
DefaultGroupName=Agent Monitor
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir={#OutputDir}
OutputBaseFilename=AgentMonitor-{#AppVersion}-win-x64-Setup
SetupIconFile=..\Assets\agent-monitor.ico
UninstallDisplayIcon={app}\AgentMonitor.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
InfoBeforeFile=..\PRIVACY.md
DisableProgramGroupPage=yes
CloseApplications=yes
CloseApplicationsFilter=AgentMonitor.exe
RestartApplications=no
ChangesAssociations=no
ChangesEnvironment=no
SetupLogging=no
VersionInfoVersion={#AppVersion}
VersionInfoCompany=mainred
VersionInfoDescription=Agent Monitor per-user installer

[Tasks]
Name: "startmenuicon"; Description: "Create a Start menu shortcut"
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "startup"; Description: "Start Agent Monitor in mini mode when I sign in"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\AgentMonitor.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\PRIVACY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\SECURITY.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\Notices\*"; DestDir: "{app}\Notices"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Agent Monitor"; Filename: "{app}\AgentMonitor.exe"; Parameters: "--mini"; WorkingDir: "{app}"; AppUserModelID: "AgentMonitor.Desktop"; Tasks: startmenuicon
Name: "{userdesktop}\Agent Monitor"; Filename: "{app}\AgentMonitor.exe"; Parameters: "--mini"; WorkingDir: "{app}"; AppUserModelID: "AgentMonitor.Desktop"; Tasks: desktopicon
Name: "{userstartup}\Agent Monitor"; Filename: "{app}\AgentMonitor.exe"; Parameters: "--mini"; WorkingDir: "{app}"; AppUserModelID: "AgentMonitor.Desktop"; Tasks: startup

[Run]
Filename: "{app}\AgentMonitor.exe"; Parameters: "--mini"; Description: "Launch Agent Monitor"; Flags: nowait postinstall skipifsilent

; Inno removes only installed files/shortcuts. User history and alert state live
; outside {app}; there are deliberately no [UninstallDelete] entries for user data.
