; Inno Setup installer script. Build the portable package first
; (scripts\build.ps1), then compile this with Inno Setup 6 (free).
; GitHub Actions passes the version from ApnaRecorder.csproj with /DAppVersion=...
; and signs the result when SignPath is set up (see docs/CODE-SIGNING.md).
; /DSigning=1: the uninstaller gets a signature too. The first run of the compiler then stops and leaves the
; uninstaller in installer\uninstaller; when that file has been signed, the second run finishes.

#define AppName "ApnaRecorder"
#ifndef AppVersion
  #define AppVersion "0.7.6"
#endif
#define AppExe "ApnaRecorder.exe"
#define AppUrl "https://github.com/thepiratepcofficial-a11y/ApnaRecorder"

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
OutputBaseFilename=ApnaRecorder-Setup-v{#AppVersion}
#ifdef Signing
SignedUninstaller=yes
SignedUninstallerDir=uninstaller
#endif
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

; Windows 11 with Smart App Control lets only programs run that are signed or that Microsoft already knows. An
; installer that is allowed to run says nothing about the programs inside it. So on such a PC every program is
; started once from the temporary folder BEFORE anything is installed. If Windows blocks one, Setup says so and stops.
[Code]
function SmartAppControlIsOn: Boolean;
var
  State: Cardinal;
begin
  // 0 = off, 1 = on, 2 = Windows is still watching and blocks nothing
  Result := RegQueryDWordValue(HKLM64, 'SYSTEM\CurrentControlSet\Control\CI\Policy', 'VerifiedAndReputablePolicyState', State) and (State = 1);
end;

function IsBlocked(const FileName, Parameters: String): Boolean;
var
  Code: Integer;
begin
  Result := False;
  if not Exec(FileName, Parameters, '', SW_HIDE, ewWaitUntilTerminated, Code) then
  begin
    Log(Format('%s does not start, error %d: %s', [FileName, Code, SysErrorMessage(Code)]));
    Result := (Code = 4551) or (Code = 1260); // blocked by Application Control / by a group policy
  end
  else if Code <> 0 then
  begin
    Log(Format('%s ended with code %d', [FileName, Code]));
    Result := True; // it starts on every PC, so here a part of it was blocked
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Page: TOutputProgressWizardPage;
  Folder, Blocked: String;
begin
  Result := '';
  if not SmartAppControlIsOn then exit;
  Page := CreateOutputProgressPage('Checking this PC', 'Smart App Control is switched on. Setup checks if Windows allows {#AppName}.');
  Page.SetText('This takes a few seconds. Nothing is installed yet.', '');
  Page.SetProgress(1, 3);
  Page.Show;
  try
    Folder := ExpandConstant('{tmp}') + '\{app}';
    try
      ExtractTemporaryFiles('{app}\*.dll');
    except
      Log('No libraries in the package');
    end;
    ExtractTemporaryFiles('{app}\*.exe');
    Page.SetProgress(2, 3);
    if IsBlocked(Folder + '\ffmpeg\ffmpeg.exe', '-hide_banner -version') then Blocked := 'ffmpeg.exe (makes the video)';
    if IsBlocked(Folder + '\{#AppExe}', '--check') then
    begin
      if Blocked <> '' then Blocked := Blocked + ' and ';
      Blocked := Blocked + '{#AppExe}';
    end;
    Page.SetProgress(3, 3);
  finally
    Page.Hide;
  end;
  if Blocked = '' then exit;
  Result := 'Windows does not allow {#AppName} {#AppVersion} on this PC.' + #13#10#13#10 +
    'Smart App Control is switched on here. It only lets programs run that have a digital signature Windows trusts, or that Microsoft already knows. It blocked: ' + Blocked + '.' + #13#10#13#10 +
    'Nothing was installed. Installing as administrator does not help, and nothing is wrong with your PC.' + #13#10#13#10 +
    'What you can do: please leave the protection as it is and look at the download page for a newer, signed version: {#AppUrl}/releases';
end;
