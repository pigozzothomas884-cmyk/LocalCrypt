[Setup]
AppId={{8F4C2A1E-7B3D-4E9A-9C1F-2D6E8A4B5C30}
AppName=LocalCrypt
AppVersion=1.0.0
AppPublisher=CiaoDev
DefaultDirName={localappdata}\Programs\LocalCrypt
DefaultGroupName=LocalCrypt
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\InstallerIcon.ico
UninstallDisplayIcon={app}\LocalCrypt.exe
OutputDir=..\dist
OutputBaseFilename=LocalCrypt-Setup-1.0.0
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\LocalCrypt"; Filename: "{app}\LocalCrypt.exe"
Name: "{group}\{cm:UninstallProgram,LocalCrypt}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\LocalCrypt"; Filename: "{app}\LocalCrypt.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LocalCrypt.exe"; Description: "{cm:LaunchProgram,LocalCrypt}"; Flags: nowait postinstall skipifsilent
