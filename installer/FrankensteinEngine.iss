; Windows installer for Frankenstein Engine (Inno Setup 6.6 or newer). Build it with tools\build-installer.ps1, which passes
; AppVersion and StageDir (a folder with app\, docs\, examples\ and README.md).

#ifndef AppVersion
  #error Build this with tools\build-installer.ps1
#endif

#define AppName "Frankenstein Engine"
#define AppExe "app\FrankensteinEngine.exe"
#define ProjectType "FrankensteinEngine.Project"

[Setup]
; Never change AppId: it is how a newer version finds and replaces the installed one.
AppId={{6E0B2C55-5B0A-4E0D-9C55-3F2C8D1A7E42}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} Setup
; For this user only, without administrator rights, unless the user chooses "all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; Asks to close the editor when it is running, so its files can be replaced. The editor still offers to save.
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes
SetupIconFile=..\src\Editor\Tessera.Editor\Assets\frankenstein.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern dark
; Made from src\Editor\Tessera.Editor\Assets\logo.png.
WizardImageFile=wizard.png
WizardSmallImageFile=wizard-small.png
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=FrankensteinEngine-Setup-{#AppVersion}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This installs [name/ver] on your computer.%n%nYour own projects and settings are never changed or removed, also not when you update or uninstall.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "projectfiles"; Description: "Open game projects (.gameproj) with {#AppName}"; GroupDescription: "Files:"

[InstallDelete]
; Files an older version had and this one hasn't. Only in a folder that holds the engine.
Type: filesandordirs; Name: "{app}\app"; Check: HasEngine
Type: filesandordirs; Name: "{app}\docs"; Check: HasEngine

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}\app"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Registry]
; Removed again on uninstall, if nothing else uses it.
Root: HKA; Subkey: "Software\Classes\.gameproj"; Flags: uninsdeletekeyifempty; Tasks: projectfiles
Root: HKA; Subkey: "Software\Classes\{#ProjectType}"; ValueType: string; ValueData: "{#AppName} project"; Flags: uninsdeletekey; Tasks: projectfiles
Root: HKA; Subkey: "Software\Classes\{#ProjectType}\DefaultIcon"; ValueType: string; ValueData: "{app}\{#AppExe},0"; Tasks: projectfiles
Root: HKA; Subkey: "Software\Classes\{#ProjectType}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: projectfiles
Root: HKA; Subkey: "Software\Classes\.gameproj\OpenWithProgids"; ValueType: string; ValueName: "{#ProjectType}"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty; Tasks: projectfiles

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
function HasEngine: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\{#AppExe}'));
end;
