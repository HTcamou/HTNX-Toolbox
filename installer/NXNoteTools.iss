; HTNX工具箱安装包脚本
; 生成：ISCC.exe installer\NXNoteTools.iss
; 依赖：..\prebuilt_nx2306 下的运行时文件、installer\ChineseSimplified.isl

#define MyAppName "HTNX工具箱"
#define MyAppVersion "1.1.3"
#define MyAppPublisher "石家庄东普电子有限公司"
#define MyAppId "{{1F40C604-9456-4BCD-88BF-6A67599A6FCB}"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppCopyright=Copyright (C) 2026 石家庄东普电子有限公司
DefaultDirName=C:\NXNoteTool
DisableDirPage=yes
UsePreviousAppDir=no
UsePreviousGroup=no
DefaultGroupName=HTNX工具箱
DisableProgramGroupPage=yes
AllowNoIcons=yes
OutputDir=..\dist
OutputBaseFilename=HTNX工具箱_安装程序
SetupIconFile=app-icon.ico
UninstallDisplayIcon={app}\app-icon.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=no
RestartApplications=no
SetupLogging=yes
VersionInfoVersion=1.1.3.0
VersionInfoDescription=HTNX工具箱安装程序
VersionInfoProductName=HTNX工具箱
VersionInfoCompany=石家庄东普电子有限公司

[Languages]
Name: "chs"; MessagesFile: "ChineseSimplified.isl"

[Messages]
WelcomeLabel1=欢迎安装 [name]
WelcomeLabel2=安装程序会安装五个 NX 2306 制图插件：注释助手、公差快捷、视图排版、快速视图、尺寸检查，并附带「检查更新」入口；同时注册到 NX 顶部菜单和功能区顶栏的「HTNX工具箱」选项卡。%n%n安装前请先关闭 NX。安装目录固定为 C:\NXNoteTool，以保证菜单里的 DLL 路径正确。
FinishedHeadingLabel=安装完成
FinishedLabel=安装完成。请重启 NX 查看「HTNX工具箱」菜单、五个插件按钮、检查更新入口和功能区选项卡。%n%n如果功能区没有出现，请在功能区或工具条区域右键 → 定制，勾选「HTNX工具箱」。

[Tasks]
Name: "register"; Description: "注册到 NX 2306（写入 custom_dirs.dat）"; GroupDescription: "NX 集成："; Flags: checkedonce
Name: "startmenu"; Description: "创建开始菜单快捷方式"; GroupDescription: "其它："; Flags: checkedonce

[InstallDelete]
; 旧版开始菜单分组名叫「NX 注释助手」，升级时清理掉，避免留下两份入口
Type: filesandordirs; Name: "{commonprograms}\NX 注释助手"
; 旧版 32px 单帧窗口图标，升级时换成多帧 ICO
Type: files; Name: "{app}\application\nx_*_32.png"
; 1.1.0 的检查更新入口曾复用主图标，升级时清理旧位图/ICO
Type: files; Name: "{app}\application\nx_htnx_16.bmp"
Type: files; Name: "{app}\application\nx_htnx_24.bmp"
Type: files; Name: "{app}\application\nx_htnx.ico"
; 1.1.2 起改用 NX 多尺寸透明位图（nx_*.sc/lc/2s/2l/8s.bmp），清理旧单尺寸位图
Type: files; Name: "{app}\application\nx_*_16.bmp"
Type: files; Name: "{app}\application\nx_*_24.bmp"
Type: files; Name: "{app}\application\nx_*_32.bmp"
; 旧版功能区文件误放在 application 下不会被 NX 顶栏加载，升级时删掉，改由 startup 下的同名文件加载
Type: files; Name: "{app}\application\NXNoteTools.rtb"

[Files]
Source: "..\prebuilt_nx2306\application\*.dll"; DestDir: "{app}\application"; Flags: ignoreversion
Source: "..\prebuilt_nx2306\application\*.bmp"; DestDir: "{app}\application"; Flags: ignoreversion
Source: "..\prebuilt_nx2306\application\*.ico"; DestDir: "{app}\application"; Flags: ignoreversion
Source: "..\prebuilt_nx2306\startup\*"; DestDir: "{app}\startup"; Flags: ignoreversion
Source: "..\注释模板.txt"; DestDir: "{app}\application"; DestName: "注释模板.txt"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\公差预设.txt"; DestDir: "{app}\application"; DestName: "公差预设.txt"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\README.md"; DestDir: "{app}"; DestName: "README.md"; Flags: ignoreversion
Source: "安装说明.txt"; DestDir: "{app}"; DestName: "安装说明.txt"; Flags: ignoreversion
Source: "register-nx.ps1"; DestDir: "{app}\tools"; DestName: "register-nx.ps1"; Flags: ignoreversion
Source: "app-icon.ico"; DestDir: "{app}"; DestName: "app-icon.ico"; Flags: ignoreversion
Source: "..\assets\icons\icons-preview.png"; DestDir: "{app}"; DestName: "插件图标预览.png"; Flags: ignoreversion

[Icons]
Name: "{group}\安装说明"; Filename: "{app}\安装说明.txt"; Tasks: startmenu
Name: "{group}\插件图标预览"; Filename: "{app}\插件图标预览.png"; Tasks: startmenu
Name: "{group}\卸载 HTNX工具箱"; Filename: "{uninstallexe}"

[Run]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-nx.ps1"" -InstallDir ""{app}"""; StatusMsg: "正在注册到 NX 2306..."; Flags: runhidden waituntilterminated; Tasks: register

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\tools\register-nx.ps1"" -InstallDir ""{app}"" -Unregister"; Flags: runhidden waituntilterminated; RunOnceId: "UnregisterNXNoteTool"

[Code]
function InitializeSetup(): Boolean;
begin
  Result := True;
end;