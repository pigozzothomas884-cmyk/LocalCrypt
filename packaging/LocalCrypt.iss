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
#ifdef TestBuild
OutputBaseFilename=LocalCrypt-TEST-Setup-1.0.0
#else
OutputBaseFilename=LocalCrypt-Setup-1.0.0
#endif
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "installdokan"; Description: "Installa il driver Dokany (richiede approvazione UAC)"; GroupDescription: "Componenti opzionali"; Flags: unchecked

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\prerequisites\DokanSetup.exe"; Flags: dontcopy

[Icons]
Name: "{group}\LocalCrypt"; Filename: "{app}\LocalCrypt.exe"
Name: "{group}\{cm:UninstallProgram,LocalCrypt}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\LocalCrypt"; Filename: "{app}\LocalCrypt.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LocalCrypt.exe"; Description: "{cm:LaunchProgram,LocalCrypt}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DokanInstallAttempted: Boolean;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  if not WizardIsTaskSelected('installdokan') or DokanInstallAttempted then
    Exit;

  DokanInstallAttempted := True;
  ExtractTemporaryFile('DokanSetup.exe');
  if not ShellExec(
    'runas',
    ExpandConstant('{tmp}\DokanSetup.exe'),
    '',
    ExpandConstant('{tmp}'),
    SW_SHOWNORMAL,
    ewWaitUntilTerminated,
    ResultCode) then
  begin
    MsgBox(
      'Dokany non è stato avviato (ad esempio, l''approvazione UAC è stata annullata). LocalCrypt verrà installato comunque, ma non potrà montare vault finché Dokany non sarà installato.',
      mbInformation,
      MB_OK);
    Exit;
  end;

  if (ResultCode = 3010) or (ResultCode = 1641) then
  begin
    NeedsRestart := True;
    Exit;
  end;

  if ResultCode <> 0 then
    MsgBox(
      'Il setup Dokany è terminato con codice ' + IntToStr(ResultCode) + '. LocalCrypt verrà installato comunque; il montaggio richiede Dokany.',
      mbError,
      MB_OK);
end;
