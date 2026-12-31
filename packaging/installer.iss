; 远程桌面中心（RdpManager）Inno Setup 安装脚本
; 由 package.ps1 调用并传入版本号、便携版 exe 路径等定义：
;   ISCC.exe /DAppVersion=1.5.0 /DSourceExe=... /DOutputDir=... /DIconFile=... packaging\installer.iss

#ifndef AppVersion
  #define AppVersion "1.5.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\.tmp\publish-portable\RdpManager.exe"
#endif
#ifndef OutputDir
  #define OutputDir "..\releases\v" + AppVersion
#endif
#ifndef IconFile
  #define IconFile "..\src\RdpManager.App\Assets\app.ico"
#endif

#define AppName "远程桌面中心"
#define AppPublisher "RdpManager"
#define AppExeName "RdpManager.exe"

[Setup]
; 固定 AppId，保证升级安装时沿用同一安装记录
AppId={{B7E4F0E5-9D1E-4A7B-8F2D-3C6A1D5E7F90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
VersionInfoTextVersion={#AppVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} {#AppVersion} 安装程序
VersionInfoCompany={#AppPublisher}
VersionInfoCopyright=Copyright (C) 2026 {#AppPublisher}

; 按用户安装（无需管理员权限），默认安装到 %LOCALAPPDATA%\Programs\RdpManager
PrivilegesRequired=lowest
DefaultDirName={autopf}\RdpManager
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes

OutputDir={#OutputDir}
OutputBaseFilename=RdpManager-v{#AppVersion}-setup
SetupIconFile={#IconFile}
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName} {#AppVersion}

Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "{#AppExeName}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "运行 {#AppName}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
