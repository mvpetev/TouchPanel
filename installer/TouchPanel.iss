; TouchPanel installer (Inno Setup 6, https://jrsoftware.org/isinfo.php).
; Build: dotnet publish TouchPanel.csproj -p:PublishProfile=win-x64
;        ISCC.exe /DAppVersion=1.1.0 installer\TouchPanel.iss        -> dist\TouchPanel-Setup-1.1.0.exe
;
; Installs the self-contained TouchPanel.exe (no .NET needed), then runs scripts\Setup-Extras.ps1 for the free tools
; picked in the wizard: HWiNFO (winget) and Intel PresentMon (GitHub), each from its own publisher, and the WebView2
; Runtime only if it is missing. Settings end up in %LOCALAPPDATA%\TouchPanel and survive updates.

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#define AppName "TouchPanel"
#define AppExe "TouchPanel.exe"
#define AppUrl "https://github.com/mvpetev/TouchPanel"

[Setup]
AppId={{6F3A9E52-4C1B-4F7E-9B8A-2D5C7E1F0A33}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Mihail Petev
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
AppCopyright=Copyright (c) 2026 Mihail Petev
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE.md
InfoAfterFile=AfterInstall.txt
OutputDir=..\dist
OutputBaseFilename=TouchPanel-Setup-{#AppVersion}
SetupIconFile=..\assets\TouchPanel.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
CloseApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoCompany=Mihail Petev
VersionInfoDescription=TouchPanel setup
VersionInfoCopyright=Copyright (c) 2026 Mihail Petev

[Tasks]
Name: "autostart"; Description: "Start TouchPanel when I sign in"; GroupDescription: "TouchPanel:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "TouchPanel:"; Flags: unchecked
Name: "hwinfo"; Description: "HWiNFO (free, by REALiX) for temperatures and power: installed with winget if missing, set up for TouchPanel, started in the notification area at sign-in"; GroupDescription: "Free tools TouchPanel can use (downloaded from their publishers):"
Name: "presentmon"; Description: "Intel PresentMon (MIT licence) for the FPS counter in games"; GroupDescription: "Free tools TouchPanel can use (downloaded from their publishers):"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Excludes: "config.json"; Flags: ignoreversion recursesubdirs createallsubdirs
; default settings: copied to %LOCALAPPDATA%\TouchPanel\config.json when TouchPanel first starts
Source: "..\config.example.json"; DestDir: "{app}"; DestName: "config.json"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "Dashboard and control deck for your touchscreen"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon
Name: "{userstartup}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: autostart

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File ""{app}\scripts\Setup-Extras.ps1"" -WebView2{code:ExtrasArgs} -User ""{code:SignInUser}"""; StatusMsg: "Checking WebView2 and setting up the free tools you picked (this can take a minute)..."; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExe}"; Description: "Start TouchPanel now"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "ExitPanel"
Filename: "schtasks.exe"; Parameters: "/delete /tn ""TouchPanel HWiNFO"" /f"; Flags: runhidden; RunOnceId: "DeleteHwinfoTask"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\tools"

[Code]
function ExtrasArgs(Param: String): String;
begin
  Result := '';
  if WizardIsTaskSelected('hwinfo') then Result := Result + ' -HWiNFO';
  if WizardIsTaskSelected('presentmon') then Result := Result + ' -PresentMon';
end;

// The user who signs in and uses TouchPanel (the task that starts HWiNFO runs at their sign-in).
function SignInUser(Param: String): String;
begin
  Result := GetEnv('USERDOMAIN') + '\' + GetUserNameString;
end;

// A running TouchPanel is closed before its files are replaced ("--exit" closes it cleanly: it puts the taskbar back).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\{#AppExe}')) then
  begin
    Exec(ExpandConstant('{app}\{#AppExe}'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(2500);
  end;
  Result := '';
end;
