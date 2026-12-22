#define AppVersion "2.1-overl1te.2"
#define ReleaseDir "..\dist\release-v2.1-overl1te.2"
[Setup]
AppId={{91631021-A48E-4B3C-93D8-754ED87F69D1}
AppName=Liquid Dock
AppVersion={#AppVersion}
AppPublisher=Overl1te
DefaultDirName={localappdata}\Programs\Liquid Dock
DefaultGroupName=Liquid Dock
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
UsePreviousTasks=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
SetupMutex=Local\LiquidDock.Setup
CloseApplications=no
RestartApplications=no
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\dock.ico
UninstallDisplayIcon={app}\LiquidDock.exe
OutputDir=..\dist
OutputBaseFilename=LiquidDock-Setup-v{#AppVersion}
VersionInfoVersion=2.1.0.2
VersionInfoDescription=Liquid Dock Installer
[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
[CustomMessages]
english.StartMenuTask=Create a shortcut in the Start menu
russian.StartMenuTask=Создать ярлык в меню «Пуск»
english.StartupTask=Start Liquid Dock when signing in to Windows
russian.StartupTask=Запускать Liquid Dock при входе в Windows
english.LaunchDock=Launch Liquid Dock
russian.LaunchDock=Запустить Liquid Dock
english.CloseDockError=Liquid Dock is still running. Close it from its menu and try again. No forced termination or restart is performed.
russian.CloseDockError=Liquid Dock ещё запущен. Закройте его через меню и повторите попытку. Установщик не будет принудительно завершать программу или перезагружать Windows.
english.StartupError=Liquid Dock was installed, but startup could not be enabled safely. You can enable it later in Settings.
russian.StartupError=Liquid Dock установлен, но безопасно включить автозапуск не удалось. Его можно включить позже в настройках.
english.UninstallStartupError=Startup could not be checked safely. Uninstallation stopped without deleting program files.
russian.UninstallStartupError=Не удалось безопасно проверить автозапуск. Удаление остановлено, файлы программы не удалены.
english.InvalidFolder=Installation is supported only in the current user's Liquid Dock folder.
russian.InvalidFolder=Установка поддерживается только в папку Liquid Dock текущего пользователя.
[Tasks]
Name: "startmenu"; Description: "{cm:StartMenuTask}"
Name: "startup"; Description: "{cm:StartupTask}"; Flags: unchecked
[Files]
Source: "{#ReleaseDir}\LiquidDock.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseDir}\LiquidDock.exe.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseDir}\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Startup.ps1"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{userprograms}\Liquid Dock"; Filename: "{app}\LiquidDock.exe"; WorkingDir: "{app}"; Tasks: startmenu
[Run]
Filename: "{app}\LiquidDock.exe"; Parameters: "--startup"; Description: "{cm:LaunchDock}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent
[Code]
function SafeFolder(): Boolean;
begin
  Result := CompareText(ExpandConstant('{app}'), ExpandConstant('{localappdata}\Programs\Liquid Dock')) = 0;
end;
function StopDock(): Boolean;
var
  Code, I: Integer;
  Exe: String;
begin
  Result := False;
  if not CheckForMutexes('Local\LiquidDock') then begin
    Result := True;
    Exit;
  end;
  Exe := ExpandConstant('{app}\LiquidDock.exe');
  if not FileExists(Exe) then Exit;
  if not Exec(Exe, '--quit', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) then Exit;
  if Code <> 0 then Exit;
  for I := 1 to 80 do begin
    if not CheckForMutexes('Local\LiquidDock') then begin
      Result := True;
      Exit;
    end;
    Sleep(100);
  end;
end;
function RunStartupHelper(Mode: String): Boolean;
var
  Code: Integer;
  Params: String;
begin
  Code := -1;
  Params := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{app}\Startup.ps1') + '" -Mode ' + Mode + ' -TargetExe "' +
    ExpandConstant('{app}\LiquidDock.exe') + '"';
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params,
    ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  Log('Liquid Dock startup helper ' + Mode + ', exit code ' + IntToStr(Code));
end;
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  NeedsRestart := False;
  if not SafeFolder() then Result := CustomMessage('InvalidFolder')
  else if not StopDock() then Result := CustomMessage('CloseDockError');
end;
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('startup') then
    if not RunStartupHelper('Enable') then
      SuppressibleMsgBox(CustomMessage('StartupError'), mbError, MB_OK, IDOK);
end;
function InitializeUninstall(): Boolean;
begin
  Result := False;
  if not SafeFolder() then begin
    SuppressibleMsgBox(CustomMessage('InvalidFolder'), mbError, MB_OK, IDOK);
    Exit;
  end;
  if not StopDock() then begin
    SuppressibleMsgBox(CustomMessage('CloseDockError'), mbError, MB_OK, IDOK);
    Exit;
  end;
  if not RunStartupHelper('Remove') then begin
    SuppressibleMsgBox(CustomMessage('UninstallStartupError'), mbError, MB_OK, IDOK);
    Exit;
  end;
  Result := True;
end;
