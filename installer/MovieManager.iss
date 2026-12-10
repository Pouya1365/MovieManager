#define MyAppName "MovieManager"
#define MyAppVersion "0.2.0"
#define MyAppPublisher "MovieManager"
#define MyAppExeName "MovieManager.Desktop.exe"
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

[Setup]
AppId={{A3F2B9D1-8E41-4B8A-9C6D-2F75A6C41026}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\MovieManager
DefaultGroupName=MovieManager
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=MovieManager-Setup-{#MyAppVersion}-win-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupLogging=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\MovieManager"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\MovieManager"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch MovieManager"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
; Deliberately do not delete %LOCALAPPDATA%\MovieManager: database, artwork, subtitles and backups are user data.
