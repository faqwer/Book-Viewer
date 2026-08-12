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

### 배포용 EXE 생성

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
