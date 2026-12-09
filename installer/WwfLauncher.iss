; WWF WrestleMania per-user setup. App state and games live outside {app}.
#ifndef AppVersion
  #define AppVersion "0.4.1"
#endif
#ifndef PublishDir
  #error Pass /DPublishDir=<self-contained publish directory>
#endif

[Setup]
AppId=WWFLauncher.Inno
AppName=WWF WrestleMania Launcher
AppVersion={#AppVersion}
AppPublisher=ArtyaEXE
AppPublisherURL=https://github.com/ArtyaEXE/wrestling-launcher
AppSupportURL=https://github.com/ArtyaEXE/wrestling-launcher/issues
AppUpdatesURL=https://github.com/ArtyaEXE/wrestling-launcher/releases
DefaultDirName={localappdata}\WWF\launcher-app
DefaultGroupName=WWF WrestleMania
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 version 1607 is the earliest Windows 10 build listed for .NET 10.
MinVersion=10.0.14393
UninstallFilesDir={code:UninstallDirectory}
UninstallDisplayName=WWF WrestleMania Launcher
UninstallDisplayIcon={app}\WwfLauncher.exe
SetupIconFile=..\src\WwfLauncher\Assets\launcher.ico
WizardStyle=modern
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
OutputDir=..\dist
OutputBaseFilename=WWF-Launcher-Setup-{#AppVersion}-x64

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,uninstall-launcher.ps1,install.cmd"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{app}\uninstall-launcher.ps1"
Type: files; Name: "{localappdata}\WWF\launcher\github-test-token.bin"; Check: IsDefaultInstall

[Icons]
Name: "{group}\WWF Launcher"; Filename: "{app}\WwfLauncher.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\WWF Launcher"; Filename: "{app}\WwfLauncher.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\WwfLauncher.exe"; Description: "{cm:LaunchProgram,WWF Launcher}"; Flags: nowait postinstall skipifsilent

[Code]
function IsDefaultInstall: Boolean;
begin
  Result := CompareText(ExpandConstant('{app}'), ExpandConstant('{localappdata}\WWF\launcher-app')) = 0;
end;

function UninstallDirectory(Param: String): String;
begin
  // Keep the native uninstaller available when the application directory is replaced.
  Result := AddBackslash(ExtractFileDir(ExpandConstant('{app}'))) + 'launcher-installer';
end;

procedure RemoveLegacyRegistration(RootKey: Integer);
var
  RecordedDirectory: String;
  LegacyKey: String;
begin
  LegacyKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\WWFLauncher';
  if RegQueryStringValue(RootKey, LegacyKey, 'InstallLocation', RecordedDirectory) and
     (CompareText(RemoveBackslashUnlessRoot(RecordedDirectory), ExpandConstant('{app}')) = 0) then
    RegDeleteKeyIncludingSubkeys(RootKey, LegacyKey);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RemoveLegacyRegistration(HKCU32);
    RemoveLegacyRegistration(HKCU64);
  end;
end;
