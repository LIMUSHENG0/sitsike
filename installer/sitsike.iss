; sitsike-oss 2.3.0 - Inno Setup 6. UTF-8 BOM.
#define ProductName "sitsike-oss"
#define ProductVersion "2.3.0"
#define ClientMutex "Local\sitsikeOpenDesktopSingle_v2"

[Setup]
AppId=sitsike.OpenSource.x64
AppName={#ProductName}
AppVersion={#ProductVersion}
AppVerName={#ProductName} {#ProductVersion}
AppPublisher={#ProductName}
VersionInfoVersion={#ProductVersion}.0
VersionInfoProductName={#ProductName}
VersionInfoDescription=sitsike-oss 安装程序
VersionInfoOriginalFileName=sitsike-Setup.exe
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\sitsike-oss
DefaultGroupName=sitsike-oss
AllowNoIcons=yes
DisableProgramGroupPage=yes
DisableDirPage=yes
UsePreviousAppDir=no
SetupIconFile=sitsike.ico
UninstallDisplayIcon={app}\sitsike.exe
UninstallDisplayName=sitsike-oss
OutputDir=..\dist
OutputBaseFilename=sitsike-Setup
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
DisableWelcomePage=no
ShowLanguageDialog=no
AppMutex={#ClientMutex}
CloseApplications=no
RestartApplications=no

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupAppTitle=安装程序
SetupWindowTitle=安装 %1
UninstallAppTitle=卸载程序
UninstallAppFullTitle=卸载 %1
ButtonBack=< 上一步(&B)
ButtonNext=下一步(&N) >
ButtonInstall=安装(&I)
ButtonOK=确定
ButtonCancel=取消
ButtonYes=是(&Y)
ButtonNo=否(&N)
ButtonFinish=完成(&F)
ClickNext=点击“下一步”继续，或点击“取消”退出安装。
WizardSelectTasks=快捷方式设置
SelectTasksDesc=选择要创建的快捷方式
SelectTasksLabel2=勾选所需的选项，然后点击“下一步”。
WizardReady=准备安装
ReadyLabel1=即将在当前用户账户下安装 [name]。
ReadyLabel2a=点击“安装”开始安装，或点击“上一步”修改设置。
ReadyLabel2b=点击“安装”继续。
WizardPreparing=准备安装
WizardInstalling=正在安装
InstallingLabel=正在安装 [name]，请稍候。
ClickFinish=点击“完成”退出安装程序。
StatusCreateDirs=正在创建文件夹…
StatusExtractFiles=正在解压文件…
StatusCreateIcons=正在创建快捷方式…
StatusSavingUninstall=正在保存卸载信息…
StatusRunProgram=正在完成安装…
StatusRollback=正在撤销更改…
WizardUninstalling=正在卸载
StatusUninstalling=正在卸载 %1…
WelcomeLabel1=安装 sitsike-oss 2.3.0 开源版
WelcomeLabel2=服务地址由构建者配置。请使用该服务的账号登录，或注册并等待管理员开通。%n%n如果电脑正在使用其他代理，选择本地代理即可保留现有系统设置。%n%n本次安装只对当前 Windows 账户生效。
FinishedHeadingLabel=sitsike-oss 2.3.0 开源版已安装
FinishedLabel=可从“开始”菜单打开 sitsike-oss。关闭窗口后，双击任务栏右侧的托盘图标可恢复窗口。
FinishedLabelNoIcons=点击“完成”结束安装。
SetupAppRunningError=sitsike-oss 正在运行。%n%n请右键点击任务栏右侧的 sitsike-oss 托盘图标，选择“退出”。等待连接断开后，点击“确定”继续安装。
UninstallAppRunningError=sitsike-oss 正在运行。%n%n请右键点击任务栏右侧的 sitsike-oss 托盘图标，选择“退出”。等待连接断开后，点击“确定”继续卸载。
ConfirmUninstall=确定卸载 sitsike-oss 吗？%n%n将移除程序、快捷方式、本机登录会话和分流设置。服务器上的账号和流量记录仍然保留。
UninstalledAll=sitsike-oss 已从这台电脑卸载。

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式（桌面不可用时自动跳过）(&D)"; GroupDescription: "快捷方式"

[Files]
Source: "..\payload\sitsike.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\xray.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\sing-box.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\geoip.dat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\geosite.dat"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\LICENSE-Xray.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\LICENSE-sing-box.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\SOURCE-sing-box.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\LICENSE-Rules.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\payload\使用说明.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\sitsike-oss"; Filename: "{app}\sitsike.exe"; WorkingDir: "{app}"
Name: "{group}\使用说明"; Filename: "{app}\使用说明.txt"; WorkingDir: "{app}"
Name: "{group}\卸载 sitsike-oss"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\sitsike.exe"; WorkingDir: "{app}"; Description: "打开 sitsike-oss(&L)"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\.sitsike-oss-desktop.sha256"
; Only known settings. Leave any WinINET recovery record or unknown user file intact.
Type: files; Name: "{localappdata}\sitsike-oss\State\session.bin"
Type: files; Name: "{localappdata}\sitsike-oss\State\routing.json"
Type: files; Name: "{localappdata}\sitsike-oss\State\privacy-consent.txt"
Type: dirifempty; Name: "{localappdata}\sitsike-oss\State"
Type: dirifempty; Name: "{localappdata}\sitsike-oss"

[Code]

function DesktopFolder(): String;
begin
  { CSIDL_DESKTOPDIRECTORY. Never create a missing or redirected desktop. }
  Result := GetShellFolderByCSIDL($0010, False);
end;

function DesktopLink(): String;
var
  Folder: String;
begin
  Result := '';
  Folder := DesktopFolder();
  if Folder = '' then Exit;
  if not DirExists(Folder) then Exit;
  Result := AddBackslash(Folder) + 'sitsike-oss.lnk';
end;

procedure InstallDesktopLink();
var
  LinkName, SavedLink, Marker: String;
begin
  if not WizardIsTaskSelected('desktopicon') then Exit;
  try
    LinkName := DesktopLink();
    if LinkName = '' then begin
      Log('Desktop unavailable. Skipping the optional desktop shortcut.');
      Exit;
    end;
    if FileExists(LinkName) or DirExists(LinkName) then begin
      Log('Existing desktop entry left untouched.');
      Exit;
    end;
    SavedLink := CreateShellLink(LinkName, 'sitsike-oss',
      ExpandConstant('{app}\sitsike.exe'), '', ExpandConstant('{app}'), '', 0, SW_SHOWNORMAL);
    if CompareText(SavedLink, LinkName) = 0 then begin
      Marker := ExpandConstant('{app}\.sitsike-oss-desktop.sha256');
      if not SaveStringToFile(Marker, AnsiString(GetSHA256OfFile(LinkName)), False) then
        Log('Could not record shortcut ownership.');
    end;
    Log('Desktop shortcut created.');
  except
    Log('Optional desktop shortcut skipped. ' + GetExceptionMessage);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then InstallDesktopLink();
end;

procedure RemoveOwnedDesktopLink();
var
  LinkName, Marker: String;
  Saved: AnsiString;
begin
  try
    Marker := ExpandConstant('{app}\.sitsike-oss-desktop.sha256');
    if not LoadStringFromFile(Marker, Saved) then Exit;
    if Length(Saved) <> 64 then Exit;
    LinkName := DesktopLink();
    if LinkName = '' then Exit;
    if not FileExists(LinkName) then Exit;
    if CompareText(GetSHA256OfFile(LinkName), String(Saved)) = 0 then
      DeleteFile(LinkName);
  except
    Log('Desktop shortcut left untouched. ' + GetExceptionMessage);
  end;
end;

function InitializeSetup(): Boolean;
var
  Attempts: Integer;
begin
  Result := True;
  Attempts := 0;
  while CheckForMutexes('{#ClientMutex}') and (Attempts < 40) do begin
    Sleep(100);
    Attempts := Attempts + 1;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if CheckForMutexes('{#ClientMutex}') then
    Result := '请右键点击 sitsike-oss 托盘图标，选择“退出”。连接断开后再继续安装。';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, Current, Expected: String;
begin
  if CurUninstallStep = usUninstall then RemoveOwnedDesktopLink();
  if CurUninstallStep = usPostUninstall then begin
    RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
    Expected := '"' + ExpandConstant('{app}\sitsike.exe') + '" --tray';
    if RegQueryStringValue(HKCU, RunKey, 'sitsike-oss', Current) then
      if CompareText(Trim(Current), Expected) = 0 then
        RegDeleteValue(HKCU, RunKey, 'sitsike-oss');
  end;
end;
