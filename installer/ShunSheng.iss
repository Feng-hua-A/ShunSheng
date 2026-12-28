#define MyAppVersion "2.0.0"
#define MyAppPublisher "ShunSheng Contributors"
#define MyAppURL "https://github.com/Feng-hua-A/ShunSheng"
#define MyAppExeName "ShunSheng.exe"
#define StageDir "..\publish"
#define OutputDir "..\release"

[Setup]
AppId={{8F6C4B3A-7E21-4D9C-B1F2-9A4E5D3C2B10}
AppName={cm:DisplayAppName}
AppVersion={#MyAppVersion}
AppVerName={cm:DisplayAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
DefaultDirName={autopf}\ShunSheng
DefaultGroupName={cm:DisplayAppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=ShunSheng-v{#MyAppVersion}-win-x64-Setup
SetupIconFile=..\src\ShunSheng.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={cm:DisplayAppName}
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ShowLanguageDialog=auto
CloseApplications=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
chinesesimplified.DisplayAppName=瞬声同译
english.DisplayAppName=ShunSheng
chinesesimplified.LaunchApp=立即启动 瞬声同译
english.LaunchApp=Launch ShunSheng now
chinesesimplified.DesktopIcon=创建桌面快捷方式（瞬声同译）
english.DesktopIcon=Create a desktop shortcut (ShunSheng)

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{cm:DisplayAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{cm:DisplayAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent