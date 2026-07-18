; Inno Setup script for STS2 Path Overlay.
; Built in CI: iscc /DAppVersion=x.y.z /DPublishDir=<path to publish> installer\sts2-overlay.iss
; Per-user install (no admin): installs to {localappdata}\Programs\Sts2Overlay.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\src\Sts2Overlay.App\bin\Release\net9.0-windows\win-x64\publish"
#endif

[Setup]
AppId={{7C4B2E90-3A6D-4B1E-9C2F-0AB5D9F1E2C7}
AppName=STS2 Path Overlay
AppVersion={#AppVersion}
AppPublisher=Vito Pistelli
DefaultDirName={localappdata}\Programs\Sts2Overlay
DefaultGroupName=STS2 Path Overlay
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\artifacts
OutputBaseFilename=Sts2Overlay-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayName=STS2 Path Overlay

[Tasks]
Name: "startmenu"; Description: "Create a Start Menu shortcut"; GroupDescription: "Shortcuts:"
Name: "startup";  Description: "Start automatically when I log in"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\Sts2Overlay.exe";      DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\bind.manifest.json";   DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md";                        DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\LICENSE";                          DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\STS2 Path Overlay";        Filename: "{app}\Sts2Overlay.exe"; Tasks: startmenu
Name: "{userstartup}\STS2 Path Overlay";  Filename: "{app}\Sts2Overlay.exe"; Tasks: startup

[Run]
Filename: "{app}\Sts2Overlay.exe"; Description: "Launch STS2 Path Overlay now"; Flags: nowait postinstall skipifsilent
