; Book Viewer 설치 프로그램 (Inno Setup 6)
; 직접 컴파일하지 말고 installer\build.ps1을 실행한다 — publish와 버전 주입을 함께 한다.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#define AppName "Book Viewer"
#define AppExe "Book-Viewer.exe"
#define PublishDir "..\bin\installer-publish"

[Setup]
; 업그레이드 · 제거가 같은 앱으로 인식되도록 절대 바꾸지 않는다
AppId={{E3C000AE-CDB6-4A17-9542-DA07DE9C68A6}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=LEE
VersionInfoVersion={#AppVersion}

; 관리자 권한 없이 사용자 폴더(%LOCALAPPDATA%\Programs)에 설치한다
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

OutputDir=Output
OutputBaseFilename=BookViewer-Setup-{#AppVersion}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

; 실행 중이면 닫고 설치한다. 앱은 닫힐 때 위치 · 서재를 저장하므로 읽던 곳을 잃지 않는다
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
; .NET 런타임 포함(self-contained) — 받는 PC에 .NET이 없어도 실행된다
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; 서재 · 설정 · 로그인 세션(%APPDATA%\Book-Viewer)은 제거해도 남긴다.
; 다시 설치하면 읽던 위치 그대로 이어서 볼 수 있다.
