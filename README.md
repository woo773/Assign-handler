# 공문 배부 도우미

K-에듀파인에서 접수 공문을 열면 **담당자를 추천**하고, 버튼 한 번으로 **결재선(부장 → 담당자)을 지정**하는 Windows 프로그램입니다. 관내 초등학교 교감이 주 사용자이며, 교육청·교육지원청 부서에서도 쓸 수 있습니다.

> 상태: **v0.1 시범판 (개발 중)**. 실제 에듀파인 공문으로 시험하기 전입니다. 진행 상황은 [docs/진행상황.md](docs/진행상황.md)를 보세요.
> 사용 방법은 [docs/설명서.md](docs/설명서.md), 전체 설계는 [설계서.md](설계서.md)에 있습니다.

## 주요 기능

| 기능 | 내용 |
|---|---|
| 공문 자동 감지 | 문서관리카드(WXSClient) 창이 뜨면 감지해서 도우미 패널을 창 오른쪽에 붙입니다 |
| 담당자 추천 | ① 교육청 부서 사전 ② 업무분장표 ③ 이 PC의 배부 기록 ④ 승인한 첨부 명단으로 1~3순위와 근거를 보여 줍니다 |
| 결재선 지정 | 결재경로설정 창에서 사람을 찾아(사용자ID가 없으면 이름으로, 동명이인이면 멈추고 ID를 물음) 부장 → 담당자 순서와 업무역할을 지정합니다. 이름으로 찾은 ID는 자동 저장 |
| 공람 추천 | 제목·첨부 이름·본문에서 학년을 찾아 해당 학년 선생님을, 본문·첨부 명단에 나온 선생님을 추천합니다 (자동 지정은 준비 중) |
| 업무분장표 불러오기 | 학교 또는 부서 업무분장표(.xlsx · .hwpx · .hwp · .pdf · .csv)에서 명단을 읽습니다 |
| 첨부 명단 읽기 | 명단·명부·대상자·결과 등의 첨부만, 사용자가 승인하면 열어서 선정된 사람을 찾습니다 |
| 역할별 동작 | 교감(부장 → 담당자 배부 또는 본인 접수) · 부장교사(우리 부서 안에서 담당자만 배부 또는 본인 접수) · 교사(배부 없이 내 업무 확인·접수) · 주무관(행정실 업무는 담당에게, 교무 업무는 교감에게 배부 또는 본인 접수·게시) |
| 직접 처리·게시 알림 | 학교 업무 사전(`data/duty-dictionary.json`)과 내 기록으로 교감이 직접 처리할 공문, 주무관이 게시·종결할 공문을 알려 줍니다 |
| 문서등록대장 배우기 | 에듀파인 문서등록대장(접수) CSV에서 지난 배부를 기록으로 한 번에 배웁니다 (제목 원문은 저장 안 함) |

## 안전 원칙

- **[결재올림]과 최종 결재 확인 창은 절대 누르지 않습니다.** 결재경로설정 [확인]도 기본값은 사람이 누릅니다.
- 허용 목록(`data/alerts.json`)에 없는 알림창이 뜨면 자동 처리하지 않고 그 자리에서 멈춥니다.
- 단계마다 사전조건 → 실행 → 사후 검증, 실패하면 화면을 그대로 두고 멈춥니다. 고정 대기 대신 조건 대기를 씁니다.
- 창 활성화·키보드 흉내를 쓰지 않습니다. 모달 창을 여는 클릭은 `setTimeout`으로 비동기 전송합니다.
- 외부 통신은 업데이트 확인(예정)만 허용합니다. 패널(WebView2)은 내부 주소 밖으로 나가지 못하게 막았습니다.
- 공문 본문·첨부 내용은 저장하지 않습니다. 로그에는 단계 코드와 숫자만 남기고 이름·사용자ID·제목을 남기지 않습니다.
- 담당자 명단·배부 기록·설정은 DPAPI(현재 Windows 사용자 범위)로 암호화합니다.

## 구조

```
공문배부도우미/
├─ src/
│  ├─ App/          WPF 본체: 트레이, 패널(WebView2), 창 감시 연결, 시연 모드
│  ├─ Automation/   공문 창 조작: 창 감지, DOM(COM) 접근, 결재선 시나리오, 알림창, 본문복사
│  └─ Data/         암호화 저장소, 업무분장표·첨부 표 읽기(.xlsx/.hwpx/.hwp/.pdf/.csv)
├─ ui/              패널 화면(Preact + TypeScript), 추천·공람·첨부 판단 로직
├─ data/            selectors.json(에듀파인 요소 ID), alerts.json(알림 허용 목록), dept-dictionary.json(부서 사전)
├─ tests/           C# 시험 (xUnit)
├─ tools/
│  ├─ Diag/         gh-diag 진단 도구
│  ├─ dept-dict/    부서 사전 만들기 스크립트
│  └─ edufine_check/ 읽기 전용 화면 점검 스크립트(오토핫키)
└─ docs/            설명서, 진행 상황
```

- 기술: C# · .NET Framework 4.8 · WPF, WebView2, Preact + TypeScript(Vite)
- 공문 창 조작: `WM_HTML_GETOBJECT` → `IHTMLDocument2`(COM). 요소 ID는 코드에 쓰지 않고 `data/selectors.json`에서만 읽습니다.
- 본체와 패널은 JSON 메시지로 주고받습니다. 형식은 `ui/src/types.ts`와 `src/Data/Models.cs`가 맞춰져 있어야 합니다.

## 빌드와 실행

필요한 것: .NET SDK(.NET Framework 4.8 대상 빌드 가능), Node.js, WebView2 런타임

```powershell
cd ui; npm install; cd ..          # 처음 한 번
dotnet build GongmunHelper.sln     # ui도 함께 빌드되어 실행 폴더의 ui\ 로 복사됨
```

```powershell
src\App\bin\Debug\net48\GongmunHelper.exe --demo   # 시연 모드: 가짜 공문·명단, 실제 공문 창은 건드리지 않음
src\App\bin\Debug\net48\GongmunHelper.exe          # 실제 모드: 트레이에 머물며 공문 창 감시
```

- `--devtools`: 패널 개발자 도구 허용
- `dotnet build -p:BuildUi=false`: ui 빌드 건너뛰기 (이미 `ui/dist`가 있을 때)

## 설치 파일 만들기

필요한 것: 위 빌드 도구 + Inno Setup 6 (`winget install JRSoftware.InnoSetup --scope user`)

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-installer.ps1
```

Release 빌드 → 시험(C#·UI) → `installer\GongmunHelper.iss` 컴파일 순서로 진행하고, 결과는 `installer\Output\공문배부도우미_설치_v(버전).exe`에 나옵니다(SHA-256도 출력). 버전은 `Directory.Build.props`의 `<Version>`을 따릅니다.

- 관리자 권한 없이 현재 사용자용 설치: `%LOCALAPPDATA%\Programs\공문배부도우미`
- 시작 메뉴(보통·시연 모드·설명서), 선택: 바탕 화면 바로가기, Windows 시작 시 실행
- .NET Framework 4.8 없으면 중단, WebView2 런타임 없으면 안내
- 제거할 때 명단·기록(`%LOCALAPPDATA%\GongmunHelper`)을 지울지 묻습니다 (기본: 남김)
- 진단·점검 도구는 넣지 않습니다. 아이콘은 `tools\make-icon.ps1`로 다시 만들 수 있습니다.
- 코드 서명 전이라 설치할 때 SmartScreen 경고가 뜹니다.

## 시험

```powershell
dotnet test GongmunHelper.sln      # 엔진·저장소·표 읽기 (C#)
cd ui; npm test                    # 추천·공람·첨부 판단 (TypeScript)
```

실제 결재선을 바꾸는 시험은 **시험해도 되는 공문으로만** 합니다.

## 진단 도구 (gh-diag)

```powershell
gh-diag check                      # selectors.json 요소가 열린 화면에 있는지 (읽기 전용)
gh-diag read [--show]              # 문서관리카드 정보 읽기 (기본은 글자 수만)
gh-diag watch                      # 공문 창 감지 시험
gh-diag alerts                     # 떠 있는 알림창과 허용 여부
gh-diag line --plan 파일 [--apply] # 결재선 지정 시험 (기본은 [확인] 직전에서 멈춤)
gh-diag tables 파일...             # 표 읽기 점검 (숫자만, --show 글자, --hwpinfo hwp 구조)
```

## 데이터 갱신

- **에듀파인 화면이 바뀌면**: `tools/edufine_check/`로 화면을 점검하고 `data/selectors.json`을 고칩니다.
- **교육청 조직이 바뀌면**: 서울시교육청 「부서별 업무검색」 전체 보기 페이지를 저장한 뒤 다시 만듭니다.
  ```powershell
  node tools/dept-dict/build.mjs 저장한.html data/dept-dictionary.json
  ```
  상위 조직(실·국)이 바뀌었으면 `build.mjs`의 `PARENT` 표도 고칩니다.
- **학교 업무 사전을 다시 만들 때**: 학교별 명단 JSON(업무분장표 + 문서등록대장 경로)을 `docs/eval/`에 두고 만듭니다. 여러 학교에 공통으로 나온 낱말만 남겨 학교·사람 이름이 빠집니다. 명단·대장은 실명이 있어 저장소에 올리지 않습니다(`.gitignore`).
  ```powershell
  node tools/duty-dict/build.ts docs/eval/sanggye.staff.json docs/eval/changdo.staff.json
  node tools/eval/eval.ts docs/eval/sanggye.staff.json docs/eval/changdo.staff.json   # 정확도 (숫자만 출력)
  ```
  분야 정의는 `tools/duty-dict/areas.json`에서 고칩니다.

## 저장 위치

| 내용 | 위치 |
|---|---|
| 명단·기록·설정 (암호화) | `%LOCALAPPDATA%\GongmunHelper\data\` |
| 시연 모드 자료 | `%LOCALAPPDATA%\GongmunHelper\demo\` |
| 로그 (코드·숫자만) | `%LOCALAPPDATA%\GongmunHelper\logs\` |
| 패널(WebView2) 자료 | `%LOCALAPPDATA%\GongmunHelper\webview\` |

## 남은 일

설치 파일·자동 업데이트, 공람 자동 지정, 첨부 자동 꺼내기, 실제 에듀파인 시험과 시범 운영. 자세한 목록은 [docs/진행상황.md](docs/진행상황.md)에 있습니다.

## 만든 곳

서울특별시북부교육지원청 초등교육지원과
