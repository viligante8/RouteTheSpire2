; Inno Setup script for RouteTheSpire2.
; Built in CI: iscc /DAppVersion=x.y.z /DPublishDir=<path to publish> installer\routethespire2.iss
; Per-user install (no admin): installs to {localappdata}\Programs\RouteTheSpire2.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\src\RouteTheSpire2.App\bin\Release\net9.0-windows\win-x64\publish"
#endif

[Setup]
AppId={{7C4B2E90-3A6D-4B1E-9C2F-0AB5D9F1E2C7}
AppName=RouteTheSpire2
AppVersion={#AppVersion}
AppPublisher=Vito Pistelli
DefaultDirName={localappdata}\Programs\RouteTheSpire2
DefaultGroupName=RouteTheSpire2
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\artifacts
OutputBaseFilename=RouteTheSpire2-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName=RouteTheSpire2
; Matches the app's own single-instance Mutex name (App.xaml.cs), so Restart Manager
; can find, gracefully close, and (with /RESTARTAPPLICATIONS) relaunch it during a
; silent self-update triggered from within the app.
AppMutex=RouteTheSpire2

[Tasks]
Name: "startmenu"; Description: "Create a Start Menu shortcut"; GroupDescription: "Shortcuts:"
Name: "startup";  Description: "Start automatically when I log in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\RouteTheSpire2.exe";      DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\bind.manifest.json";   DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md";                        DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\LICENSE";                          DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\RouteTheSpire2";        Filename: "{app}\RouteTheSpire2.exe"; Tasks: startmenu
Name: "{userstartup}\RouteTheSpire2";  Filename: "{app}\RouteTheSpire2.exe"; Tasks: startup

[Run]
Filename: "{app}\RouteTheSpire2.exe"; Description: "Launch RouteTheSpire2 now"; Flags: nowait postinstall skipifsilent
