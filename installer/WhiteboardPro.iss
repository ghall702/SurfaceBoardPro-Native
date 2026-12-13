; Whiteboard Pro installer (Inno Setup 6). Build with build.ps1, or:
;   iscc /DArch=x64 /DSourceDir=..\artifacts\publish\x64 /DAppVersion=1.0.0 WhiteboardPro.iss
; Installs per user by default (no admin needed); IT can choose "all users" in the dialog.
; Settings and the unsent-writes outbox (%LOCALAPPDATA%\WhiteboardPro) are left alone by install and
; uninstall, so an update never loses queued work. The device key lives in Windows Credential Manager.

#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\" + Arch
#endif
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

[Setup]
AppId={{110A5CC0-F30D-40AD-833C-0565A623DADD}
AppName=Whiteboard Pro
AppVersion={#AppVersion}
AppVerName=Whiteboard Pro {#AppVersion}
AppPublisher=George Hall Tuition
DefaultDirName={autopf}\Whiteboard Pro
DefaultGroupName=Whiteboard Pro
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename=WhiteboardPro-{#AppVersion}-{#Arch}-setup
SetupIconFile=WhiteboardPro.ico
UninstallDisplayIcon={app}\WhiteboardPro.exe
UninstallDisplayName=Whiteboard Pro
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.19041
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Files from an older version that the new one no longer ships.
Type: filesandordirs; Name: "{app}\*.pdb"

[Icons]
Name: "{group}\Whiteboard Pro"; Filename: "{app}\WhiteboardPro.exe"; AppUserModelID: "GHT.WhiteboardPro"
Name: "{autodesktop}\Whiteboard Pro"; Filename: "{app}\WhiteboardPro.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\WhiteboardPro.exe"; Description: "Launch Whiteboard Pro"; Flags: nowait postinstall skipifsilent runasoriginaluser
; In-app updates run the installer silently with /RELAUNCH=1: start Whiteboard Pro again afterwards.
Filename: "{app}\WhiteboardPro.exe"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM WhiteboardPro.exe /F"; Flags: runhidden; RunOnceId: "StopApp"

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
