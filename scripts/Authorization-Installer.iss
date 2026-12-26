#define AppName "授权"

[Setup]
AppId=SecureVideo.Authorization
AppName={#AppName}
AppVersion=1.1.0
DefaultDirName={localappdata}\Programs\SecureVideoAuthorization
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts
OutputBaseFilename=授权
SetupIconFile=..\Player\Assets\app-icon.ico
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\Authorization.exe

[Files]
Source: "..\artifacts\offline-authorization-payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\Authorization.exe"

[Run]
Filename: "{app}\Authorization.exe"; Description: "打开授权"; Flags: nowait postinstall skipifsilent
