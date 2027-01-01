#define Marker ".corekin-install"
#define AppExe Product + ".App.exe"
#define AppVersion GetVersionNumbersString(Payload + "\" + AppExe)
#define NumericVersion RemoveFileExt(AppVersion)
#define ExeProductVersion Trim(GetStringFileInfo(Payload + "\" + AppExe, "ProductVersion"))
#if ExeProductVersion != ""
  #define DisplayVersion ExeProductVersion
#else
  #define DisplayVersion NumericVersion
#endif
#if Product == "KinBridge"
  #define AppPath "{localappdata}\Programs\KinBridge"
  #define LockName "Manager"
#else
  #define AppPath "{localappdata}\Programs\" + Product
  #define LockName "SingleInstance"
#endif

[Setup]
#ifdef SignRelease
SignTool=corekin
SignedUninstaller=yes
#endif
#ifndef Smoke
AppId=CoreKin.{#Product}
#endif
AppName={#Product}
AppVersion={#DisplayVersion}
AppPublisher=CoreKin Technologies
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#Product}
VersionInfoDescription={#Product} Setup
DefaultDirName={#AppPath}
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
WizardStyle=modern
SetupIconFile=..\src\{#Product}.App\Assets\{#Product}.ico
UninstallDisplayIcon={app}\{#AppExe}
#ifdef Smoke
AppMutex=Local\CoreKin.{#Product}.{#LockName}.TestOnly
#else
AppMutex=Local\CoreKin.{#Product}.{#LockName}
#endif
CloseApplications=no
RestartApplications=no
#ifdef Smoke
Compression=none
#else
Compression=zip/1
SolidCompression=yes
#endif
OutputBaseFilename={#Product}-Setup
OutputDir={#Destination}
#ifdef Smoke
AppId=CoreKin.{#Product}.TestOnly
CreateUninstallRegKey=no
UsePreviousLanguage=no
#endif

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"
#if Product != "KinBridge"
Source: "{#Destination}\{#Product}.marker"; DestDir: "{app}"; DestName: "{#Marker}"; Flags: ignoreversion
#endif

#if Product == "KinBridge"
#ifndef Smoke
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
#endif
#endif

[Icons]
#ifdef Smoke
Name: "{app}\TestStart\{#Product}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
#else
Name: "{userprograms}\{#Product}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
#if Product == "KinBridge"
Name: "{userdesktop}\{#Product}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon
#endif
#endif

#if Product == "KinBridge"
[Run]
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: ReopenFor('KinBridge')
Filename: "{app}\{#AppExe}"; Parameters: "--update-all"; Flags: nowait; Check: ReopenFor('All')
Filename: "{app}\{#AppExe}"; Parameters: "--update-KinBar"; Flags: nowait; Check: ReopenFor('KinBar')
Filename: "{app}\{#AppExe}"; Parameters: "--update-KinDeck"; Flags: nowait; Check: ReopenFor('KinDeck')
Filename: "{app}\{#AppExe}"; Parameters: "--update-KinPulse"; Flags: nowait; Check: ReopenFor('KinPulse')
Filename: "{app}\{#AppExe}"; Description: "Open KinBridge to choose your apps"; Flags: postinstall nowait skipifsilent
#else
[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#Product}"; Flags: postinstall nowait skipifsilent
#endif

[Code]
#if Product == "KinBridge"
function ReopenFor(ProductName: String): Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:REOPEN|}') = ProductName);
end;
#endif

#ifndef Smoke
#if Product != "KinBridge"
var
  HadLegacyStartup: Boolean;

procedure UninstallLegacyChannel(ChannelName: String);
var
  SubKey: String;
  UninstStr: String;
  ResultCode: Integer;
begin
  SubKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CoreKin.{#Product}.' + ChannelName + '_is1';
  if RegQueryStringValue(HKCU, SubKey, 'UninstallString', UninstStr) then
  begin
    UninstStr := RemoveQuotes(UninstStr);
    if FileExists(UninstStr) then
      Exec(UninstStr, '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  RunKey: String;
  RunCmd: String;
begin
  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if CurStep = ssInstall then
  begin
    HadLegacyStartup := RegQueryStringValue(HKCU, RunKey, '{#Product}', RunCmd) and
      (Pos(Lowercase('\{#AppExe}"'), Lowercase(RunCmd)) > 0);
    UninstallLegacyChannel('Managed');
    UninstallLegacyChannel('Standalone');
  end
  else if (CurStep = ssPostInstall) and HadLegacyStartup then
  begin
    RegWriteStringValue(HKCU, RunKey, '{#Product}', '"' + ExpandConstant('{app}\{#AppExe}') + '"');
  end;
end;
#endif

function InitializeSetup(): Boolean;
var
  Target: String;
begin
  Target := ExpandConstant('{#AppPath}');
  Result := True;
  if DirExists(Target) and not FileExists(Target + '\unins000.exe')
#if Product != "KinBridge"
     and not FileExists(Target + '\{#Marker}')
     and not FileExists(Target + '\.kinbridge-install')
     and not FileExists(Target + '\.standalone-install')
#endif
     and (FileExists(Target + '\{#AppExe}') or FileExists(Target + '\{#Product}.App.dll')) then
  begin
    SuppressibleMsgBox('The installation folder is already in use. Setup has left its contents untouched.', mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
  Key: String;
  AppCmd: String;
  ResultCode: Integer;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Run';
  AppCmd := '"' + ExpandConstant('{app}\{#AppExe}') + '"';
  if (CurUninstallStep = usUninstall) and RegQueryStringValue(HKCU, Key, '{#Product}', Command)
    and ((CompareText(Command, AppCmd) = 0) or (Pos(LowerCase(AppCmd + ' '), LowerCase(Command)) = 1)) then
      RegDeleteValue(HKCU, Key, '{#Product}');
#if Product == "KinPulse"
  if CurUninstallStep = usUninstall then
    Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "CoreKin\KinPulseSensor" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
#endif
end;
#endif
