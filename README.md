# Book Viewer - 빌드 및 실행 가이드

## 1. 개발 중 실행

개발할 때는 프로젝트 폴더에서 다음 명령어를 사용합니다.

```bash
dotnet run
```

소스 코드를 수정하면서 테스트할 때 사용하는 방법입니다.

---

## 2. Release 실행파일 만들기

배포용 실행파일을 만들려면 다음 명령어를 사용합니다.

```bash
dotnet publish -c Release -r win-x64 --self-contained true
```

빌드가 완료되면 다음 폴더에 배포 파일이 생성됩니다.

```text
bin/
└── Release/
    └── net8.0-windows/
        └── win-x64/
            └── publish/
```

`net8.0-windows` 부분은 프로젝트에서 사용하는 .NET 버전에 따라 달라질 수 있습니다.

---

## 3. 단일 EXE 파일로 만들기

다른 파일 없이 하나의 실행파일로 배포하고 싶다면 다음 명령어를 사용합니다.

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

빌드가 완료되면:

```text
bin/
└── Release/
    └── net8.0-windows/
        └── win-x64/
            └── publish/
                └── Book_Viewer.exe
```

형태로 생성됩니다.

> 프로젝트 이름에 따라 EXE 파일 이름은 달라질 수 있습니다.

---

## 4. .NET 설치가 없는 PC에서도 실행하기

다음 옵션을 사용하면 .NET Runtime이 설치되지 않은 Windows PC에서도 실행할 수 있습니다.

```bash
--self-contained true
```

따라서 배포용으로는 다음 명령어를 권장합니다.

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

일반적인 Intel/AMD 기반 Windows PC를 대상으로 하는 경우 `win-x64`를 사용합니다.

---

## 5. 다른 CPU 아키텍처

### 일반적인 Intel / AMD Windows

```bash
-r win-x64
```

### ARM64 Windows

```bash
-r win-arm64
```

ARM64용으로 빌드하려면:

```bash
dotnet publish -c Release -r win-arm64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

---

## 6. 배포할 파일

단일 EXE 방식으로 빌드했다면 다음 파일을 배포하면 됩니다.

```text
publish/
└── Book_Viewer.exe
```

다른 Windows PC로 EXE를 복사해서 실행할 수 있습니다.

---

## 7. 빌드 결과 삭제

빌드 결과를 깨끗하게 삭제하려면:

```bash
dotnet clean
```

필요하다면 `bin`과 `obj` 폴더를 직접 삭제해도 됩니다.

PowerShell:

```powershell
Remove-Item -Recurse -Force bin, obj
```

---

## 8. 권장 배포 명령어

현재 Book Viewer 프로젝트의 일반적인 Windows 배포에는 다음 명령어를 권장합니다.

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

### 옵션 설명

| 옵션                                          | 설명                      |
| ------------------------------------------- | ----------------------- |
| `-c Release`                                | Release 모드로 빌드          |
| `-r win-x64`                                | 64비트 Windows용           |
| `--self-contained true`                     | .NET Runtime 포함         |
| `PublishSingleFile=true`                    | 하나의 EXE로 패키징            |
| `IncludeNativeLibrariesForSelfExtract=true` | 필요한 네이티브 라이브러리도 EXE에 포함 |

---

## 9. Git에 빌드 파일 올리지 않기

빌드 결과물은 Git에 올릴 필요가 없습니다.

프로젝트 루트에 `.gitignore` 파일을 만들고 다음 내용을 사용합니다.

```gitignore
# ================================
# .NET / Visual Studio
# ================================

# Build output
[Bb]in/
[Oo]bj/

# Publish output
publish/
[Pp]ublish/

# Visual Studio
.vs/

# Visual Studio user-specific files
*.user
*.suo
*.userosscache
*.sln.docstates

# Visual Studio Code
.vscode/

# Rider
.idea/

# ReSharper
_ReSharper*/
*.[Rr]e[Ss]harper
*.DotSettings.user

# NuGet
*.nupkg
*.snupkg
packages/

# Test results
TestResults/
[Tt]est[Rr]esult*/

# Logs
*.log

# OS generated files
.DS_Store
Thumbs.db

# Temporary files
*.tmp
*.temp

# Generated files
GeneratedFiles/

# Deployment / installer output
[Oo]utput/
[Dd]ist/
[Release]/

# Single-file executable generated in project root
*.exe
*.dll
```

> `*.dll`은 프로젝트 루트에 생성된 빌드 결과가 Git에 들어가는 것을 방지하기 위한 것입니다. NuGet 패키지나 소스 코드에 포함되어야 하는 DLL을 직접 관리하는 경우에는 이 규칙을 조정해야 합니다.

---

## 10. Git에서 이미 추적 중인 빌드 파일이 있다면

`.gitignore`를 추가해도 **이미 Git이 추적하고 있는 파일은 자동으로 제거되지 않습니다.**

이미 `bin`, `obj`, `publish` 등을 Git에 추가했다면 다음 명령어를 사용합니다.

```bash
git rm -r --cached bin obj publish
```

그 다음:

```bash
git add .gitignore
git commit -m "chore: ignore build outputs"
git push
```

이후부터는 빌드 결과물이 로컬에 생성되어도 Git에 올라가지 않습니다.

---

## 11. 기본 개발 → 배포 과정

### 개발

```bash
dotnet run
```

### 설치 파일 만들기 (권장)

```powershell
pwsh installer\build.ps1
```

`installer\Output\BookViewer-Setup-<버전>.exe`가 만들어집니다.

- .NET 런타임을 포함하므로 받는 PC에 .NET이 없어도 됩니다.
- 관리자 권한 없이 `%LOCALAPPDATA%\Programs\Book Viewer`에 설치되고, 시작 메뉴 · (선택) 바탕화면 바로가기 · 제거 항목이 생깁니다.
- 앱이 실행 중이면 닫고 설치합니다 (닫힐 때 읽던 위치를 저장하므로 안전).
- 제거해도 서재 · 설정 · 로그인 세션(`%APPDATA%\Book-Viewer`)은 남습니다.
- 버전은 `Book-Viewer.csproj`의 `<Version>`을 따릅니다. 새로 배포할 때마다 올리세요.
- 필요한 도구: Inno Setup 6 (`winget install JRSoftware.InnoSetup --scope user`)

### 배포용 EXE 하나만 생성 (설치 없이)

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

### EXE 위치

```text
bin/Release/<target-framework>/win-x64/publish/
```

### Git에는

```text
소스 코드
프로젝트 파일
설정 파일
README
.gitignore
```

등을 올리고,

```text
bin/
obj/
publish/
*.exe
*.dll
```

등의 빌드 결과물은 올리지 않습니다.

---

## 12. 단축키

| 단축키 | 기능 |
| --- | --- |
| `F9` | 집중 보기 |
| `F11` | 전체 화면 |
| `Esc` | 집중 보기 / 전체 화면 해제 |
| `Ctrl + B` | 북마크 추가 · 해제 |
| `Ctrl + +` / `Ctrl + −` | 글자 크게 / 작게 |
| `Ctrl + Shift + +` / `Ctrl + Shift + −` | **줄 간격 넓게 / 좁게** |
| `Ctrl + 마우스 휠` | 글자 크기 조절 |
| `↑` / `↓` | 한 줄 이동 |
| `←` / `→` | 페이지 이동 |
| `Space` / `Shift + Space` | 다음 / 이전 페이지 |
| `Home` / `End` | 처음 / 끝으로 |

`+` `−` 는 숫자 키패드와 일반 키 양쪽 다 동작합니다.

### 줄 간격 (행간)

줄 간격은 **0.8 ~ 2.5 배**를 0.1 단위로 조절합니다. `1.0`이 글꼴 기본값이며,
오른쪽 **설정 패널 → 줄 간격**의 `−` `+` 버튼으로도 같은 조절이 가능합니다.

값은 다른 설정과 함께 저장되어 다음 실행에 그대로 적용됩니다.

### 창 불투명도

타이틀바 최소화 버튼 왼쪽의 슬라이더, 또는 **설정 패널 → 창 불투명도**로
**40 % ~ 100 %** 범위에서 조절합니다. 두 슬라이더는 같은 값에 묶여 함께 움직입니다.

창 전체가 실제로 반투명해져 뒤에 있는 화면이 비쳐 보입니다.
이를 위해 `MainWindow.xaml`의 `Window`에 `AllowsTransparency="True"`가 설정되어 있습니다.

> **주의 — 이 값을 끄지 마세요.**
> `AllowsTransparency="False"`이면 WPF의 `Window.Opacity`가 데스크톱과 합성되지 않고,
> 창 내용이 창 자체의 검은 배경 쪽으로 섞입니다. 결과적으로 투명해지는 것이 아니라
> **어두워지기만 합니다.** `WS_EX_LAYERED`를 직접 붙이는 우회도 통하지 않습니다 —
> WPF의 `HwndTarget`이 그 스타일 비트를 직접 관리하며 계속 지웁니다.
>
> 대신 `AllowsTransparency="True"`인 창에서는 **ClearType(서브픽셀 안티앨리어싱)이
> 꺼지고** 글자가 회색조 안티앨리어싱으로 그려집니다. 불투명도가 100 %여도 마찬가지이며,
> 이는 WPF의 구조적 제약이라 우회할 수 없습니다. 기본 다크 테마에서는 차이가 크지 않습니다.

---

## 13. 설정과 서재가 저장되는 위치

앱이 종료돼도 서재 목록 · 북마크 · 읽던 위치가 유지됩니다.
데이터는 다음 폴더에 저장됩니다.

```text
%APPDATA%\Book-Viewer\
├── settings.json      글꼴 크기 · 줄 간격 · 투명도 · 테마 · 창 크기
├── library.json       서재 목록 · 북마크 · 읽던 위치
└── library.bak.json   library.json 의 직전 버전 (자동 백업)
```

`library.json`은 임시 파일에 먼저 쓴 뒤 원자적으로 교체되므로,
저장 도중 앱이 강제 종료돼도 서재가 통째로 깨지지 않습니다.
본 파일이 손상된 경우 `library.bak.json`에서 자동으로 복구하며,
둘 다 읽을 수 없으면 손상된 파일을 `library.corrupt-<시각>.json`으로
보존한 뒤 빈 서재로 시작합니다.

> 앱을 완전히 초기화하려면 위 폴더를 통째로 삭제하면 됩니다.
> 원본 소설 `.txt` 파일은 이 폴더에 복사되지 않으므로 영향을 받지 않습니다.

---

## 14. PC ↔ 모바일 동기화

로그인하면 **서재 · 북마크 · 읽던 위치**가 PC와 폰 사이에 동기화되고,
폰에서는 웹 리더(PWA)로 **본문까지** 읽을 수 있습니다. 백엔드는 Supabase입니다.
로그인하지 않으면 앱은 이전과 완전히 똑같이 동작합니다.

### 14-1. 최초 설정 (1회)

1. [supabase.com](https://supabase.com)에서 프로젝트를 만듭니다 (무료 티어로 충분).
2. 대시보드 → **SQL Editor**에 `supabase/schema.sql`을 통째로 붙여 넣고 **Run**.
   테이블 · RLS · 비공개 Storage 버킷이 한 번에 만들어집니다.
   이 파일을 고친 뒤에는 다시 통째로 붙여 넣고 Run하면 됩니다 (여러 번 실행해도 안전, 기존 데이터는 옮겨짐).
3. 대시보드 → **Project Settings → API**에서 **Project URL**과 **anon(publishable) key**를 복사해
   - `Services/SupabaseConfig.cs`의 `Url` · `AnonKey`
   - `web/config.js`의 `SUPABASE_URL` · `SUPABASE_ANON_KEY`

   두 곳에 같은 값을 넣습니다. **`service_role` 키는 절대 넣지 마세요.**
4. 웹 리더 배포 ([Vercel](https://vercel.com) 무료 Hobby 플랜 — 개인 계정의 비공개 저장소도 됨):
   **Add New → Project** → 이 저장소 **Import** →
   Framework Preset **Other**, Root Directory **`web`**, Build Command · Output Directory는 비워 둠 → **Deploy**.
   이후 `main`에 push될 때마다 자동 배포됩니다 (`https://<프로젝트>.vercel.app`).
5. Supabase → **Authentication → URL Configuration**의 **Site URL**에 위 주소를 넣습니다
   (회원가입 확인 메일의 링크가 이 주소로 돌아옵니다).

### 14-2. 사용

- PC: **⚙ 설정 → 계정 · 동기화**에서 회원가입 / 로그인. 서재의 책 본문이 자동으로 올라갑니다.
- 폰: 위 주소를 열고 같은 계정으로 로그인 → 브라우저 메뉴의 **홈 화면에 추가**로 앱처럼 쓸 수 있습니다.
- 하단 바의 점: 🟢 동기화됨 · 🟠 동기화 중 · ⚪ 오프라인 (마우스를 올리면 상세 내용)
- 읽는 도중 다른 기기에서 더 읽은 위치가 오면 화면이 튀지 않고
  **"📱 폰에서 34%까지 읽었습니다 · [이어서 보기] [무시]"** 배너로 묻습니다.
  책을 막 열어 아직 스크롤하지 않았다면 조용히 그 위치로 갑니다.
- 폰에서도 서재 화면의 **＋** 버튼으로 txt를 올릴 수 있습니다 (EUC-KR 파일은 UTF-8로 바꿔 올립니다).
  같은 내용의 책은 PC에서 올렸든 폰에서 올렸든 한 권으로 취급합니다.
- 다른 기기(폰 · 다른 PC)에서 올린 책은 서재에 `☁` 표시로 나타나며, 본문은 아래 `cloud\` 폴더에 받아 둡니다.
- 폰에서 한 번 연 책은 오프라인에서도 열립니다. 그동안 읽은 위치는 연결되면 올라갑니다.
- 리더 하단 바의 **📖** 버튼으로 **책 모드**(쪽 넘기기)를 켜고 끕니다. 화면 너비가 600px 이상이면
  (폴드를 펼친 화면 · 태블릿) 두 쪽을 펼쳐 보여 주고, 좁은 화면(폴드 커버 화면)은 한 쪽씩 보여 줍니다.
  폴드를 접고 펴도 보던 글자에서 이어집니다.
  - 넘기기: 좌우 스와이프, 화면 왼쪽 · 오른쪽 가장자리 탭. 가운데를 누르면 메뉴가 나옵니다.
  - 스와이프하면 잡은 모서리(위쪽을 잡으면 위 모서리)가 손가락을 따라 종이처럼 접혀 넘어갑니다.
    덜 끌고 놓으면 되돌아갑니다. 기기에서 "애니메이션 줄이기"를 켜 두면 바로 넘어갑니다.
  - 설계와 검증 기록: [`docs/BOOK-MODE.md`](docs/BOOK-MODE.md)

### 14-3. 도서관 · 가입 승인

여러 사람이 책을 함께 봅니다. 읽던 위치와 북마크는 사람마다 따로입니다.

- **내 서재**: 내가 올린 책과 도서관에서 가져온 책. 서재에서 빼도 도서관과 다른 사람의 서재에는 영향이 없습니다.
- **도서관**: 다른 사람이 공개한 책 목록. 눌러서 내 서재로 가져옵니다.
  - PC: 서재 패널 위쪽의 **내 서재 · 도서관**을 눌러 바꿉니다.
  - 폰: 서재 화면 위쪽의 **도서관** 탭.
- **공개**: 올린 책은 기본이 비공개입니다. 올린 사람만 공개하거나 도서관에서 삭제할 수 있습니다.
  - PC: 내 서재의 책을 오른쪽 클릭 → **도서관에 공개** / **도서관에서 삭제**
  - 폰: 책 옆의 🔒(비공개) / 🌐(공개) 버튼
  - 도서관에서 삭제해도 이미 가져간 사람은 계속 읽을 수 있습니다. 아무도 갖고 있지 않게 되면 클라우드에서도 지워집니다.
- **가입 승인**: 새로 가입한 계정은 **마스터 계정**(가장 먼저 가입한 계정)이 승인해야 서재와 도서관이 열립니다.
  - PC: **⚙ 설정 → 계정 · 동기화 → 가입 승인** (마스터 계정에만 보임)
  - 폰: 서재 화면 위쪽의 👥 버튼 (승인을 기다리는 사람 수가 표시됨)
  - 승인 대기 중인 계정은 아무 책도 보거나 올릴 수 없습니다. 승인을 해제하면 다시 막힙니다.

### 14-4. 추가되는 파일

```text
%APPDATA%\Book-Viewer\
├── session.dat        로그인 세션 (DPAPI로 암호화 — 이 Windows 계정에서만 풀림)
└── cloud\             다른 기기에서 올린 책의 본문 사본
```

로그아웃해도 로컬 서재와 북마크는 지워지지 않습니다.
