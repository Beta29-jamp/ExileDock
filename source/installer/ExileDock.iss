; ExileDock installer (Inno Setup 6). Per-user by default: no administrator rights.
; Compile with: ISCC.exe /DAppVersion=3.2.0 /DSourceDir=<dist\ExileDock> /DOutputDir=<folder> ExileDock.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir (the published ExileDock folder) is required
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

[Setup]
AppId={{6E0C1F5B-3D6A-4C58-9E2B-7A41D0B0C0DE}
AppName=ExileDock
AppVersion={#AppVersion}
AppVerName=ExileDock {#AppVersion}
AppPublisher=Beta 29
DefaultDirName={autopf}\ExileDock
DefaultGroupName=ExileDock
UninstallDisplayIcon={app}\ExileDock.exe
UninstallDisplayName=ExileDock
OutputDir={#OutputDir}
OutputBaseFilename=ExileDock-Setup-x64
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
WizardStyle=modern
LicenseFile={#SourceDir}\LICENSE
; the program holds this mutex while it runs: the installer waits for it to be closed instead of replacing files in use
AppMutex=ExileDock.SingleInstance,PoE2HUB.SingleInstance,ExileCore.SingleInstance
CloseApplications=no
DisableProgramGroupPage=yes
VersionInfoVersion={#AppVersion}
VersionInfoProductName=ExileDock
VersionInfoDescription=ExileDock installer

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.DesktopIcon=Create a desktop shortcut
russian.DesktopIcon=Создать ярлык на рабочем столе
english.MigrationNote=If you used PoE 2 HUB, ExileCore or ExileLens (the former names), ExileDock copies your builds and settings from their folders in %LOCALAPPDATA% the first time it starts. The old folders are not changed or deleted.
russian.MigrationNote=Если вы пользовались PoE 2 HUB, ExileCore или ExileLens (прежние названия), ExileDock при первом запуске скопирует ваши билды и настройки из их папок в %LOCALAPPDATA%. Старые папки не изменяются и не удаляются.
english.KeepData=Remove your builds, settings and history in %LOCALAPPDATA%\ExileDock as well?%n%nChoose No to keep them (recommended).
russian.KeepData=Удалить также ваши билды, настройки и историю в %LOCALAPPDATA%\ExileDock?%n%nВыберите «Нет», чтобы сохранить их (рекомендуется).
english.LaunchExileCore=Start ExileDock
russian.LaunchExileCore=Запустить ExileDock

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

; An update over a former program (same AppId, same folder) removes its executable and shortcuts; its data folder is not touched.
[InstallDelete]
Type: files; Name: "{app}\PoE2HUB.exe"
Type: files; Name: "{autoprograms}\PoE 2 HUB.lnk"
Type: files; Name: "{autodesktop}\PoE 2 HUB.lnk"
Type: files; Name: "{app}\ExileCore.exe"
Type: files; Name: "{autoprograms}\ExileCore.lnk"
Type: files; Name: "{autodesktop}\ExileCore.lnk"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\ExileDock"; Filename: "{app}\ExileDock.exe"
Name: "{autodesktop}\ExileDock"; Filename: "{app}\ExileDock.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ExileDock.exe"; Description: "{cm:LaunchExileCore}"; Flags: nowait postinstall skipifsilent

[Code]
procedure InitializeWizard;
var
  Note: TNewStaticText;
begin
  Note := TNewStaticText.Create(WizardForm);
  Note.Parent := WizardForm.SelectDirPage;
  Note.WordWrap := True;
  Note.Caption := CustomMessage('MigrationNote');
  Note.Left := WizardForm.DirEdit.Left;
  Note.Width := WizardForm.DirEdit.Width + WizardForm.DirBrowseButton.Width + 8;
  Note.Top := WizardForm.DiskSpaceLabel.Top + WizardForm.DiskSpaceLabel.Height + ScaleY(12);
end;

// The user's data is never removed silently: the answer is No unless the user chooses Yes (silent uninstall keeps it).
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\ExileDock');
    // SuppressibleMsgBox: a silent uninstall shows nothing and answers No, so it never blocks and never removes data.
    if DirExists(DataDir) and (SuppressibleMsgBox(CustomMessage('KeepData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
      DelTree(DataDir, True, True, True);
  end;
end;
