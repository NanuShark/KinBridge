#ifdef Standalone
  #define Channel "Standalone"
  #define OtherChannel "Managed"
  #define Marker ".standalone-install"
#else
  #define Channel "Managed"
  #define OtherChannel "Standalone"
  #define Marker ".kinbridge-install"
#endif
#define AppExe Product + ".App.exe"
#define AppVersion GetVersionNumbersString(Payload + "\" + AppExe)
#define NumericVersion RemoveFileExt(AppVersion)
#if Product == "KinBridge"
  #define ExeProductVersion Trim(GetStringFileInfo(Payload + "\" + AppExe, "ProductVersion"))
  #if ExeProductVersion != ""
    #define DisplayVersion ExeProductVersion
  #else
    #define DisplayVersion NumericVersion
  #endif
  #define AppPath "{localappdata}\Programs\KinBridge"
  #define LockName "Manager"
#else
  #define DisplayVersion NumericVersion
  #ifdef Standalone
    #define AppPath "{localappdata}\Programs\" + Product + "\Standalone"
  #else
    #define AppPath "{localappdata}\Programs\" + Product + "\KinBridge"
  #endif
  #define LockName "SingleInstance"
#endif

[Setup]
#ifdef SignRelease
SignTool=corekin
SignedUninstaller=yes
#endif
#ifndef Smoke
AppId=CoreKin.{#Product}.{#Channel}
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
AppMutex=Local\CoreKin.{#Product}.{#LockName}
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

[Icons]
#ifdef Smoke
Name: "{app}\TestStart\{#Product}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
#else
Name: "{userprograms}\{#Product}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
#endif

#if Product == "KinBridge"
[Run]
Filename: "{app}\{#AppExe}"; Description: "Open KinBridge to choose your apps"; Flags: postinstall nowait skipifsilent
#elif defined(Standalone)
[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch {#Product}"; Flags: postinstall nowait skipifsilent
#endif

[Code]
#ifndef Smoke
function InitializeSetup(): Boolean;
var
  Target: String;
begin
  Target := ExpandConstant('{#AppPath}');
  Result := True;
#if Product != "KinBridge"
  if RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CoreKin.{#Product}.{#OtherChannel}_is1') or
     (FileExists(ExpandConstant('{userprograms}\{#Product}.lnk')) and not FileExists(Target + '\{#Marker}')) then
  begin
    SuppressibleMsgBox('Another installation of {#Product} already exists. Uninstall it before switching installation types. Your settings will stay.', mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
#endif
  if DirExists(Target) and not FileExists(Target + '\unins000.exe')
#if Product != "KinBridge"
     and not FileExists(Target + '\{#Marker}')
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
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if (CurUninstallStep = usUninstall) and RegQueryStringValue(HKCU, Key, '{#Product}', Command)
    and (CompareText(Command, '"' + ExpandConstant('{app}\{#AppExe}') + '"') = 0) then
      RegDeleteValue(HKCU, Key, '{#Product}');
end;
#endif
