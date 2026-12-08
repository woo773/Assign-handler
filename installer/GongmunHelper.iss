; 공문 배부 도우미 설치 파일 (Inno Setup 6)
; 만들기: tools\build-installer.ps1  (Release 빌드 → 시험 → 이 스크립트 컴파일)
;
; 원칙
;  - 관리자 권한 없이 현재 사용자용으로 설치: %LOCALAPPDATA%\Programs\공문배부도우미
;  - 명단·기록·설정(%LOCALAPPDATA%\GongmunHelper)은 설치 폴더 밖에 있어 업데이트해도 유지
;  - 제거할 때 명단·기록을 지울지 묻는다 (기본: 남김)
;  - 시험·진단 도구(gh-diag, 오토핫키 점검 스크립트)는 넣지 않는다

#ifndef AppVersion
  #define AppVersion "0.4.21"
#endif
#ifndef SourceDir
  #define SourceDir "..\src\App\bin\Release\net48"
#endif

#define AppName "공문 배부 도우미"
#define AppExe "GongmunHelper.exe"
#define AppPublisher "서울특별시북부교육지원청 초등교육지원과"

[Setup]
AppId={{7D3B2A41-6C1E-4F7A-9E5B-2B8C4D1F0A63}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}
VersionInfoDescription={#AppName} 설치
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
DefaultDirName={autopf}\공문배부도우미
DisableDirPage=auto
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
SetupIconFile=..\src\App\app.ico
OutputDir=Output
OutputBaseFilename=공문배부도우미_설치_v{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x86compatible x64compatible arm64
MinVersion=10.0
; 실행 중이면 끄고 설치 (프로그램의 단일 실행 잠금 이름)
AppMutex=Local\GongmunHelper.App
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕 화면에 바로가기 만들기"; GroupDescription: "바로가기:"
Name: "startup"; Description: "Windows를 시작할 때 자동으로 실행 (권장)"; GroupDescription: "실행:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml,*.config.bak"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\docs\설명서.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{#AppName} (시연 모드)"; Filename: "{app}\{#AppExe}"; Parameters: "--demo"
Name: "{autoprograms}\{#AppName} 설명서"; Filename: "{app}\docs\설명서.md"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon
Name: "{userstartup}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "공문 배부 도우미 실행하기"; Flags: nowait postinstall skipifsilent
; 프로그램 안의 자동 업데이트(/VERYSILENT /RELAUNCH)로 설치했으면 설치 뒤 다시 켠다
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsRelaunch

[UninstallDelete]
; 패널(WebView2) 임시 자료는 지운다 (명단·기록과 상관없음)
Type: filesandordirs; Name: "{localappdata}\GongmunHelper\webview"

[Code]
const
  WebView2Key = 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2Key32 = 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function HasWebView2(): Boolean;
var
  v: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, WebView2Key, 'pv', v) and (v <> '') and (v <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM, WebView2Key32, 'pv', v) and (v <> '') and (v <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, WebView2Key32, 'pv', v) and (v <> '') and (v <> '0.0.0.0'));
end;

function HasNet48(): Boolean;
var
  release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', release)
            and (release >= 528040);
end;

function IsRelaunch(): Boolean;
begin
  Result := WizardSilent() and (Pos('/RELAUNCH', UpperCase(GetCmdTail())) > 0);
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not HasNet48() then
  begin
    SuppressibleMsgBox('.NET Framework 4.8이 필요해요.' + #13#10 +
      'Windows 업데이트로 설치한 뒤 다시 설치해 주세요.', mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  if not HasWebView2() then
    SuppressibleMsgBox('이 PC에 Microsoft Edge WebView2 런타임이 없는 것 같아요.' + #13#10 +
      '설치는 계속하지만, 프로그램 화면이 뜨지 않으면 WebView2 런타임을 설치해 주세요.',
      mbInformation, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  dataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    dataDir := ExpandConstant('{localappdata}\GongmunHelper');
    if DirExists(dataDir) then
      if SuppressibleMsgBox('담당자 명단, 배부 기록, 설정도 지울까요?' + #13#10 +
           '(다시 설치해서 계속 쓰려면 [아니요]를 눌러 주세요)',
           mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
        DelTree(dataDir, True, True, True);
  end;
end;
