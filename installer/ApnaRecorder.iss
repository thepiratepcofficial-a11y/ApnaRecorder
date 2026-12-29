; Inno Setup installer script (Stage 4). Build the portable package first
; (scripts\build.ps1), then compile this with Inno Setup 6 (free).
; Note: the installer is unsigned until free SignPath signing is set up for
; the public open-source repo, so Windows SmartScreen may show
; "More info -> Run anyway" on first install.

#define AppName "ApnaRecorder"
#define AppVersion "0.3.1"
#define AppExe "ApnaRecorder.exe"

[Setup]
AppId={{8F2C1E44-7A3B-4D9E-B1C6-5A0E9D2F4B71}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=ApnaRecorder contributors
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
OutputBaseFilename=ApnaRecorder-Setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\ApnaRecorder\app.ico
UninstallDisplayIcon={app}\{#AppExe}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#AppName}"; Flags: nowait postinstall skipifsilent
