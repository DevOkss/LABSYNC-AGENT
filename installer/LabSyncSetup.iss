; LabSync Agent - Inno Setup script
; Per-user install (no admin). Preserves an existing App.config on reinstall.
; Build: & "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\LabSyncSetup.iss

#define AppName "Labsync"
#define AppVersion "1.1.6"
#define AppExeName "labsync-desktop.exe"
#define SourceDir "..\labsync-desktop\bin\Release"

[Setup]
AppId={{2B8A10A4-93E7-4B3F-9A34-1C6E0D9F5A22}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Labsync
DefaultDirName={localappdata}\Programs\LabSync
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=Output
OutputBaseFilename=LabSyncSetup-{#AppVersion}
SetupIconFile=..\labsync-desktop\Resources\icon.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
RestartIfNeededByRun=no
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\labsync-lan.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\Newtonsoft.Json.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\ReaLTaiizor.dll"; DestDir: "{app}"; Flags: ignoreversion
; Keep any existing per-PC config (server IP, Reverb key, admin hash, GitHub token).
Source: "{#SourceDir}\labsync-desktop.exe.config"; DestDir: "{app}"; Flags: ignoreversion onlyifdoesntexist

[Icons]
Name: "{autoprograms}\Labsync"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\Labsync"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "schtasks"; Parameters: "/Delete /TN ""LabSync Watchdog"" /F"; Flags: runhidden; RunOnceId: "RemoveLabSyncTask"

[Code]
procedure KillLabSyncProcesses();
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM labsync-desktop.exe /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    KillLabSyncProcesses();
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'LABSYNC');
  end;
end;