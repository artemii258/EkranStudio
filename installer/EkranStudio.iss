; EkranStudio — Russian Inno Setup 6 Installer
#define AppName "ЭкранСтудио"
#ifndef AppVersion
  #define AppVersion "1.0.3"
#endif
#define AppPublisher "ЭкранСтудио"
#define AppExeName "EkranStudio.exe"

[Setup]
AppId={{7E8B4A12-3C51-4F92-9D0A-1A2B3C4D5E6F}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\EkranStudio
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\release
OutputBaseFilename=EkranStudio-Setup-{#AppVersion}
SetupIconFile=..\assets\icons\app.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.17763

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\assets\icons\app.ico"
Name: "{group}\Удалить {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\assets\icons\app.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExeName}"; Flags: nowait skipifnotsilent; Check: ShouldRelaunchNormal
Filename: "{app}\{#AppExeName}"; Parameters: "--minimized"; Flags: nowait skipifnotsilent; Check: ShouldRelaunchMinimized

[Code]
function ShouldRelaunchNormal: Boolean;
begin
  Result := (ExpandConstant('{param:RELAUNCH|1}') <> '0') and (ExpandConstant('{param:MINIMIZED|0}') <> '1');
end;

function ShouldRelaunchMinimized: Boolean;
begin
  Result := (ExpandConstant('{param:RELAUNCH|1}') <> '0') and (ExpandConstant('{param:MINIMIZED|0}') = '1');
end;
