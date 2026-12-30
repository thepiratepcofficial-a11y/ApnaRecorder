; Inno Setup installer script. Build the portable package first
; (scripts\build.ps1), then compile this with Inno Setup 6 (free).
; GitHub Actions passes the version from ApnaRecorder.csproj with /DAppVersion=...
; and signs the result when SignPath is set up (see docs/CODE-SIGNING.md).

#define AppName "ApnaRecorder"
#ifndef AppVersion
  #define AppVersion "0.6.2"
#endif
#define AppExe "ApnaRecorder.exe"

[Setup]
AppId={{8F2C1E44-7A3B-4D9E-B1C6-5A0E9D2F4B71}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
UninstallDisplayName={#AppName} {#AppVersion}
AppPublisher=ApnaRecorder contributors
AppPublisherURL=https://github.com/thepiratepcofficial-a11y/ApnaRecorder
AppSupportURL=https://github.com/thepiratepcofficial-a11y/ApnaRecorder/issues
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
OutputBaseFilename=ApnaRecorder-Setup
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern
SetupIconFile=..\src\ApnaRecorder\app.ico
UninstallDisplayIcon={app}\{#AppExe}
PrivilegesRequired=lowest
MinVersion=10.0.17763
CloseApplications=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

; The version is visible in the title of the installer window and in its texts.
[Messages]
SetupAppTitle={#AppName} {#AppVersion} Setup
SetupWindowTitle={#AppName} {#AppVersion} Setup

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
