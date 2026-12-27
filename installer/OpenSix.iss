; The OpenSix setup, built by .github/workflows/build.yml with Inno Setup 6:
;   ISCC /DAppVersion=1.2.0 /DSourceDir=<published app> /DOutputDir=<folder> installer\OpenSix.iss
; It installs for the current user, so neither installing nor updating asks for administrator rights. The app runs newer
; setups with /SILENT /RELAUNCH to update itself (MainViewModel.Updates.cs).

#ifndef AppVersion
  #error Pass the version: /DAppVersion=1.2.0
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\OpenSix"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\setup"
#endif
#ifndef WebsiteUrl
  #define WebsiteUrl ""
#endif
#define AppExe "OpenSix.App.exe"

[Setup]
; Windows and later setups know the installed OpenSix by this ID: never change it.
AppId={{93BF769C-D6A2-4F67-AB85-D70EEFD663F8}
AppName=OpenSix
AppVersion={#AppVersion}
AppVerName=OpenSix {#AppVersion}
AppPublisher=OpenSix
AppPublisherURL={#WebsiteUrl}
AppSupportURL={#WebsiteUrl}
AppUpdatesURL={#WebsiteUrl}
VersionInfoVersion={#AppVersion}
VersionInfoDescription=OpenSix Setup
VersionInfoProductName=OpenSix
PrivilegesRequired=lowest
DefaultDirName={autopf}\OpenSix
DefaultGroupName=OpenSix
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableWelcomePage=yes
ShowLanguageDialog=auto
UninstallDisplayName=OpenSix
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\OpenSix.App\Assets\App.ico
WizardStyle=modern dynamic
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
Compression=lzma2/max
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=OpenSix-{#AppVersion}-setup

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "hu"; MessagesFile: "compiler:Languages\Hungarian.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\OpenSix"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\OpenSix"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,OpenSix}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsUpdate

[Code]
{ The app updates itself with /RELAUNCH, and opens again when the update is in. }
function IsUpdate: Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
    if CompareText(ParamStr(Index), '/RELAUNCH') = 0 then
      Result := WizardSilent;
end;

{ Options > File associations registers OpenSix.<extension> types for the user. The ones that open this copy go with it. }
procedure RemoveFileAssociations;
var
  Types: TArrayOfString;
  Index: Integer;
  Command, Extension: String;
begin
  if not RegGetSubkeyNames(HKCU, 'Software\Classes', Types) then
    exit;
  for Index := 0 to GetArrayLength(Types) - 1 do
  begin
    if Pos('OpenSix.', Types[Index]) <> 1 then
      continue;
    if not RegQueryStringValue(HKCU, 'Software\Classes\' + Types[Index] + '\shell\open\command', '', Command) then
      continue;
    if Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Command)) = 0 then
      continue;
    Extension := Copy(Types[Index], Length('OpenSix') + 1, Length(Types[Index]));
    RegDeleteValue(HKCU, 'Software\Classes\' + Extension + '\OpenWithProgids', Types[Index]);
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\' + Types[Index]);
  end;
end;

{ Windows lets nobody write to the program of a running app. }
function IsRunning: Boolean;
var
  Exe: String;
  Stream: TFileStream;
begin
  Result := False;
  Exe := ExpandConstant('{app}\{#AppExe}');
  if not FileExists(Exe) then
    exit;
  try
    Stream := TFileStream.Create(Exe, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

{ An open OpenSix would keep its files. A silent uninstall stops, any other asks to close it. }
function InitializeUninstall: Boolean;
begin
  Result := True;
  while Result and IsRunning do
    Result := not UninstallSilent and
      (MsgBox(FmtMessage(SetupMessage(msgUninstallAppRunningError), ['OpenSix']), mbError, MB_OKCANCEL) = IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RemoveFileAssociations;
end;
