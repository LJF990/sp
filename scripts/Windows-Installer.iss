#define AppName "安全视频播放器"
#define AppExe "Player.exe"
#define AppIcon "secure-video-pixel-beads.ico"
#ifndef PlayerPayload
  #define PlayerPayload "..\artifacts\windows-installer-payload"
#endif

[Setup]
AppId={{16F9E173-1D06-4A2C-B6EB-5E8A4A35D0B4}
AppName={#AppName}
AppVersion=1.2.15
DefaultDirName={code:PlayerDirectory}
UsePreviousAppDir=yes
UsePreviousTasks=yes
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
DisableFinishedPage=yes
CloseApplications=yes
RestartApplications=no
DefaultGroupName={#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=SecureVideo-Setup-x64
SetupIconFile=..\Player\Assets\app-icon.ico
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppIcon}

[Files]
Source: "..\Player\Assets\app-icon.ico"; DestDir: "{app}"; DestName: "{#AppIcon}"; Flags: ignoreversion
Source: "{#PlayerPayload}\*"; DestDir: "{app}"; Excludes: "Server.exe,Server.deps.json,Server.runtimeconfig.json,player.json"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppIcon}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#AppIcon}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "其他选项："

[Registry]
Root: HKCU; Subkey: "Software\SecureVideo\Player"; ValueType: string; ValueName: "Path"; ValueData: "{app}\{#AppExe}"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Run]
Filename: "{app}\{#AppExe}"; Flags: nowait skipifsilent

[Code]
function PlayerDirectory(Param: String): String;
var
  Exe: String;
begin
  Result := ExpandConstant('{localappdata}\Programs\SecureVideoPlayer');
  if RegQueryStringValue(HKCU, 'Software\SecureVideo\Player', 'Path', Exe) and
     (CompareText(ExtractFileName(Exe), '{#AppExe}') = 0) and FileExists(Exe) and
     FileExists(ExtractFilePath(Exe) + 'Player.dll') then
    Result := ExtractFileDir(Exe);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := PageID = wpSelectTasks;
end;

procedure CurPageChanged(PageID: Integer);
begin
  { Inno keeps a confirmation page when all other wizard pages are skipped. }
  if (PageID = wpReady) and not WizardSilent then
    PostMessage(WizardForm.NextButton.Handle, $00F5, 0, 0);
end;
