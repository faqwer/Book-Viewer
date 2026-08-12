# 서재·북마크·읽던 위치 영구 저장 + 아이콘 + 슬림 타이틀바

> 작성일: 2026-08-11 · 구현 완료: 2026-08-12 · 상태: 구현 완료

## 진행 체크리스트

- [x] A. 데이터 저장 (서재 / 북마크 / 읽던 위치)
- [x] B. 앱 아이콘 (`Assets/app.ico`)
- [x] C. 타이틀바 슬림화 (40px → 28px)

### 계획 이후 추가된 작업 (2026-08-12)

- [x] 타이틀바 최소화 버튼 왼쪽에 창 불투명도 슬라이더
- [x] 설정 패널에 줄 간격(행간) 조절

> 줄 간격 구현 메모: WPF `TextBox`에는 `LineHeight`가 없고, 줄 높이를 정하는
> `FontFamily.LineSpacing`은 **이름으로 만든 `FontFamily`에서는 설정할 수 없다**
> (`NotSupportedException: 명명된 FontFamily 개체는 수정할 수 없습니다`).
> 그래서 기본 생성자로 이름 없는 합성 글꼴을 만들고 `FontFamilyMap`으로
> 실제 글꼴에 매핑한 뒤 `LineSpacing`·`Baseline`을 지정한다.
> 배율 1.0일 때는 합성 글꼴을 거치지 않고 원본 글꼴을 그대로 쓴다.

> 투명도 구현 메모: `Window.Opacity`는 `AllowsTransparency="False"`인 창에서
> 데스크톱과 합성되지 않아 "투명"이 아니라 "어두워지기만" 한다.
> `WS_EX_LAYERED` + `SetLayeredWindowAttributes` 우회는 통하지 않는다 —
> WPF의 `HwndTarget`이 그 비트를 관리하며 계속 지운다 (외부 프로세스에서 넣어도 안 붙음).
> 그래서 `AllowsTransparency="True"`로 해결했다.
> 대가로 ClearType이 꺼진다 (측정: 글자 가장자리 픽셀의 색 낌 54.8% → 0%).
> 최대화 시 작업표시줄을 덮는 동작은 이 변경 전후가 동일하다 (`WindowStyle="None"` 때문).

---

## Context

### 1. 데이터가 날아가는 문제 (핵심)

앱을 종료하면 **서재 목록, 북마크, 읽던 위치가 전부 사라진다.**

원인은 단순하다. `MainWindow.xaml.cs:16`의 `private readonly List<Book> _books = new();`가 서재 전체를 메모리에만 들고 있고, 디스크로 내려쓰는 코드가 없다. 북마크는 `Book.Bookmarks`, 읽던 위치는 `Book.LastPosition`에 중첩돼 있어 함께 날아간다.

저장 코드는 이미 하나 있다. `Services/SettingsService.cs`가 `%APPDATA%\Book-Viewer\settings.json`에 글꼴·투명도·테마만 저장한다. 서재도 **같은 폴더·같은 패턴**으로 저장하면 된다. `Book`/`Bookmark`는 이미 깔끔한 POCO라 모델을 갈아엎을 필요가 없고, `System.Text.Json`이 .NET 8 내장이라 **새 NuGet 패키지도 필요 없다** (현재 `PackageReference` 0개).

### 2. 같이 고쳐야 하는 선행 버그

`SaveCurrentPosition()` (`MainWindow.xaml.cs:468-489`)은 위치를 `NovelText.SelectionStart`(캐럿)에서 읽는다. 그런데 실제 페이지 이동은 전부 `NovelText.PageDown()` / `PageUp()` / `LineDown()`(`:1405`, `:1415`, `:1461-1507`)과 마우스 휠인데, 이들은 **스크롤만 하고 캐럿을 움직이지 않는다.** `NovelText`는 읽기 전용이라 캐럿이 0에 눌러앉는다.

→ 아무리 스크롤해도 `LastPosition`이 0에서 안 움직인다. 하단 진행률 `%`가 이상했다면 같은 원인이다.
→ **이걸 안 고치고 저장만 붙이면 매번 맨 앞으로 복원된다.** 저장 기능이 성립하려면 필수다.

정답 코드는 같은 파일에 이미 있다. `Bookmark_Click`(`:545-553`)이 `GetFirstVisibleLineIndex()` → `GetCharacterIndexFromLineIndex()`로 "화면 맨 위 글자"를 정확히 구한다. 공용 헬퍼로 빼서 양쪽이 함께 쓴다.

### 3. 아이콘 · 타이틀바

앱에 아이콘이 없어 작업표시줄에 기본 WPF 아이콘이 뜬다. WPF 데스크톱 앱이라 웹 favicon 개념은 없고, **`.ico` 하나로 exe 아이콘 · 작업표시줄 · Alt+Tab이 모두 해결된다.**

커스텀 타이틀바(`WindowStyle="None"` + `WindowChrome`)는 현재 40px로 두껍다. 28px로 줄인다.

---

## 결정 사항 (확정)

| 항목 | 결정 |
|---|---|
| 저장 위치 | `%APPDATA%\Book-Viewer\` — 기존 폴더 재사용 |
| 저장 시점 | 변경 즉시 + 종료 시. 스크롤 위치만 1초 디바운스 |
| 시작 동작 | 마지막 책 자동 열기 + 위치 복원 |
| 파일 유실 | 목록에 남기고 `⚠ (파일 없음)` 표시, 북마크·위치 보존 |
| 삭제 UI | 목록 우클릭 → "서재에서 제거" |
| 아이콘 | 무채색 펼친 책 + 앰버 책갈피 리본 |
| 타이틀바 | 40px → 28px, 제목 텍스트만 (아이콘 없음) |

---

# PART A — 데이터 저장

## A-1. `Models/LibraryData.cs` (신규)

```csharp
namespace Book_Viewer.Models;

public class LibraryData
{
    public int Version { get; set; } = 1;

    public string LastOpenedFilePath { get; set; } = "";

    public List<Book> Books { get; set; } = new();
}
```

"마지막에 보던 책" 포인터를 `ReaderSettings`가 아니라 여기에 두는 이유: 목록과 포인터가 **한 번의 쓰기로 함께** 저장돼 어긋나지 않고, `SettingsService`의 "예외 시 기본값 반환" 정책에 휩쓸리지 않는다.

## A-2. `Models/Book.cs` — 속성 3개 추가

기존 5개는 그대로 두고 뒤에 덧붙인다.

```csharp
    // 위치 검증용 스탬프 (파일이 바뀌었는지 판단)
    public long FileLength { get; set; }

    public DateTime FileWriteTimeUtc { get; set; }

    public int TextLength { get; set; }
```

`LastPosition`은 **디코딩된 문자열**의 인덱스이므로 `TextLength`가 1:1로 대응하는 유일한 기준값이다. 나머지 둘은 보조·진단용. 전부 기본값 0이라 기존 데이터는 "스탬프 없음 → 그대로 신뢰"로 자연스럽게 처리된다.

## A-3. `Services/LibraryService.cs` (신규)

`SettingsService`와 동일한 스타일의 `static` 클래스. 공개 API는 두 개뿐:

```csharp
public static LibraryData Load()
public static void Save(LibraryData data)
```

디바운스는 UI 관심사라 `MainWindow`에 둔다 (`static` 서비스에 `DispatcherTimer`를 두면 스레드가 꼬인다).

### 경로

`%APPDATA%\Book-Viewer\` 안에 `library.json` · `library.bak.json` · `library.tmp.json`.

### `Save()` — 원자적 쓰기

`File.WriteAllText` 도중 크래시하면 서재가 통째로 깨진다. 그래서:

1. `library.tmp.json`에 먼저 쓴다
2. 본 파일이 있으면 `File.Replace(tmp, main, bak)` — 교체가 원자적이고 직전 버전이 `.bak`으로 자동 보존된다 (같은 볼륨 필수 → 셋 다 같은 폴더)
3. 없으면 `File.Move(tmp, main)`
4. `catch`에서는 기존 스타일대로 무시하되, `TryDeleteTemp()`로 찌꺼기 temp를 지운다 (다음 `File.Replace`가 이걸 승격시키면 안 되므로)

`JsonSerializerOptions`에 `WriteIndented = true`와 **`Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping`** (`using System.Text.Encodings.Web;`). 후자가 없으면 한글 제목·북마크 문장이 전부 `\uXXXX`로 깨져 사람이 못 읽는다. `SettingsService`에는 문자열이 없어 불필요했던 부분이라, 이 차이는 주석으로 남긴다.

### `Load()` — 안전한 실패 (중요)

`SettingsService`처럼 "예외 → 기본값 반환"으로 하면 **JSON이 한 번 깨졌을 때 서재가 소리 없이 전멸한다.** 빈 서재를 반환 → 사용자가 한참 쓰다가 종료 → `Save()`가 멀쩡한 백업까지 덮어쓴다. 그래서 단계적으로 후퇴한다:

1. 본 파일 없음 → `.bak` 시도 → 둘 다 없으면 `new LibraryData()`
2. 본 파일 파싱 성공 → 정규화(`Books ??= new()`, `FilePath` 빈 항목 제거) 후 반환
3. 본 파일 실패 → `.bak` 시도. 성공하면 반환하고, 다음 저장 때 본 파일이 복구된다 (자가 치유)
4. **둘 다 실패** → 깨진 파일을 `library.corrupt-{yyyyMMdd-HHmmss}.json`으로 **이름만 바꿔 보존**하고 빈 서재 반환. 사용자 데이터는 디스크에 남고, 깨진 파일이 비켜나서 이후 저장이 막히지 않는다. **MessageBox는 띄우지 않는다** (시작이 조용해야 함)

읽기+역직렬화는 `private static LibraryData? TryRead(string path)`로 빼서 2·3단계를 한 줄씩 쓴다.

### JSON 형태

```json
{
  "Version": 1,
  "LastOpenedFilePath": "D:\\Novels\\달빛조각사.txt",
  "Books": [
    {
      "Title": "달빛조각사",
      "FilePath": "D:\\Novels\\달빛조각사.txt",
      "LastPosition": 128340,
      "LastReadTime": "2026-08-11T22:14:03+09:00",
      "Bookmarks": [
        { "Title": "그는 천천히 문을 열었다.", "Position": 128340, "CreatedAt": "..." }
      ],
      "FileLength": 5242880,
      "FileWriteTimeUtc": "2026-07-02T11:02:44Z",
      "TextLength": 2621440
    }
  ]
}
```

## A-4. `MainWindow.xaml.cs`

### 필드 (`:14-28`)

`using System.Windows.Threading;` 추가.

- **`:16`의 초기화자를 제거** → `private readonly List<Book> _books;`. 생성자에서 `_books = _library.Books;`로 **같은 List 인스턴스를 가리키게** 한다.
  이게 이번 작업에서 가장 중요한 한 줄이다. UI와 모델이 **객체 참조**로 묶여 있어서(`ListBoxItem.Tag` + `ReferenceEquals`, `:294`, `:320`), 별도 리스트에 `AddRange` 하면 선택 로직이 조용히 깨진다.
- 추가: `_library`(`LibraryData`), `_librarySaveTimer`(`DispatcherTimer`), `_isRestoringLibrary`(bool — 기존 `_isRestoringPosition` 관용구와 동일)

### 생성자 (`:35-55`) — 복원을 어디서 돌릴지

```
_settings = SettingsService.Load();
_library  = LibraryService.Load();
_books    = _library.Books;
... 기존 폰트/테마 ...
InitializeComponent();
ApplySettings();
BuildBookList();              // ← 목록 구성 (_isInitializing == true 인 동안)
타이머 Interval=1초, Tick 배선
_isInitializing = false;      // :50
Closing / Loaded 배선
```

- **목록 구성은 `:50` 이전, 생성자 안에서.** 레이아웃을 건드리지 않고, `_isInitializing`이 아직 `true`라 `SaveSettings()`가 새어나가지 않는다. `Loaded`에서 하면 사이드바가 한 프레임 늦게 튀어나온다.
- **`BookList_SelectionChanged` 맨 위에 `if (_isRestoringLibrary) return;` 추가.** `Items.Add`가 첫 항목을 current로 승격시켜 `SelectionChanged` → `OpenExistingBook` → 파일 I/O → MessageBox까지 갈 수 있는지는 버전/컬렉션뷰에 따라 다르다. 운에 맡기지 않는다.
- **본문 텍스트 + 스크롤 복원은 `MainWindow_Loaded`에서.** `RestoreBookPosition()`은 측정된 `TextBox`가 필요하다 (`GetLineIndexFromCharacterIndex`, `ScrollToLine`, `GetFirstVisibleLineIndex` 전부 최초 레이아웃 전에는 쓰레기값).

### `MainWindow_Loaded` (`:58-63`) + 신규 `RestoreLastOpenedBook()`

`_library.LastOpenedFilePath`로 `_books`에서 책을 찾는다 (`:188-193`의 `OrdinalIgnoreCase` 술어 그대로 재사용). 파일이 없으면 **조용히 포기**하고 포인터만 비운다. 있으면 `_isRestoringLibrary` 플래그로 감싸 `OpenExistingBook(book, silent: true)` + `SelectCurrentBookInList()`.

### `OpenExistingBook` (`:327-374`) — 무음 경로

시그니처를 `OpenExistingBook(Book book, bool silent = false)`로. 기본값 덕에 기존 호출부(`:323`)는 그대로 컴파일된다.

- `:331-340` 파일 없음 분기 → `MessageBox.Show`를 `if (!silent)`로 감싼다 (`return`은 유지)
- `:366-373` catch 분기 → **동일 처리.** 시작 복원은 "없음"뿐 아니라 접근 거부·잠김·네트워크 경로 타임아웃으로도 실패할 수 있고, 그러면 창이 뜨기도 전에 모달이 앞을 막는다
- 끝에 `if (!silent) SaveLibraryNow();`

### `OpenBookFromPath` (`:170-249`)

`ReadTextFile` 직후 `ValidateBookPosition(...)`, `RestoreBookPosition()` 뒤 `UpdateFileStamp(...)`, `SelectCurrentBookInList()` 뒤 `SaveLibraryNow()`. (새 책 추가 / 이미 있는 책 재열기 양쪽을 다 커버)

### 위치 검증 헬퍼 (신규)

`UpdateFileStamp(book, path, textLength)` — `FileInfo`로 스탬프 3개 갱신, catch 무시.

`ValidateBookPosition(book, currentTextLength)` — **원칙: 절대 0으로 되돌리지 않는다.**

- `TextLength <= 0` (구버전 데이터) → 검증 생략, 그대로 신뢰
- 길이 동일 → 그대로 복원
- 달라졌으면 `LastPosition`과 각 `Bookmark.Position`을 **범위 보정만** 한다

txt 소설의 현실적인 변화는 대부분 **뒤에 새 화가 붙는 것(append)** 이고, 그 경우 앞쪽 오프셋은 그대로 정확하다. 파일이 짧아졌을 때만 잘라낸다. 비례 재조정(rescale)은 일부러 안 한다 — 그럴듯하지만 틀린 위치가 정직한 clamp보다 더 헷갈린다. `FileLength`를 단독 트리거로 안 쓰는 이유는 재인코딩(EUC-KR→UTF-8)이 바이트 길이만 바꾸고 문자 인덱스는 안 바꾸기 때문이다.

### `SaveCurrentPosition()` (`:468-489`) — 캐럿 버그 수정

공용 헬퍼를 새로 만든다:

```csharp
    private int GetTopVisiblePosition()
    {
        // 빈 문자열 → 0
        // GetFirstVisibleLineIndex() → 음수면 0으로 보정
        // GetCharacterIndexFromLineIndex(firstLine)
        // Math.Clamp(0, Text.Length) 후 반환
    }
```

- `SaveCurrentPosition()`의 `:473-480`을 `int position = GetTopVisiblePosition();`으로 교체 (뒤따르던 `Math.Clamp`는 헬퍼가 흡수하므로 제거). 끝에 `ScheduleLibrarySave();`
- **`Bookmark_Click`의 `:545-559`도 같은 헬퍼로 교체.** 단순 DRY가 아니다 — 북마크 토글 해제 비교(`x.Position == position`, `:561-563`)가 위치 추적기가 저장하는 **바로 그 숫자**와 맞아야 "Ctrl+B 두 번 = 해제"가 계속 동작한다

### `RestoreBookPosition()` (`:381-431`) — 복원이 덮어써지는 것 방지

**위 캐럿 수정과 반드시 함께 들어가야 한다.** 지금까지는 떠도는 `ScrollChanged`가 무해한 캐럿 0을 썼지만, 수정 후에는 진짜 "화면 맨 위 = 0"을 써서 방금 복원한 위치를 파괴하고 그대로 디스크에 저장해버린다.

`_isRestoringPosition`을 끄는 `finally`(`:426-429`)가 `DispatcherPriority.Normal`에서 실행되는데 이는 `Render`보다 **높다.** 즉 `ScrollToLine`이 유발한 배치 패스의 `ScrollChanged`가 플래그가 이미 false가 된 뒤에 도착할 수 있다. `finally`를 `Dispatcher.BeginInvoke(..., DispatcherPriority.Background)`로 감싸 렌더 아래로 미룬다.

### 저장 배선 (신규 `// ==== LIBRARY SAVE ====` 섹션)

- `SaveLibraryNow()` — `_isInitializing`이면 return, 타이머 `Stop()`, `_library.LastOpenedFilePath = _currentBook?.FilePath ?? ""` 갱신, `LibraryService.Save(_library)`.
  **포인터를 갱신하는 유일한 지점**이라 어떤 호출부도 빠뜨릴 수 없고, 안의 `Stop()` 덕에 즉시 저장이 대기 중인 디바운스도 함께 취소한다
- `ScheduleLibrarySave()` — 타이머 `Stop()` 후 `Start()` (트레일링 엣지 1초 디바운스)
- `LibrarySaveTimer_Tick` — `SaveLibraryNow()`

| 호출 지점 | 호출 |
|---|---|
| `OpenBookFromPath` (`SelectCurrentBookInList()` 뒤) | `SaveLibraryNow()` |
| `OpenExistingBook` (`RefreshBookmarkList()` 뒤) | `if (!silent) SaveLibraryNow()` |
| `Bookmark_Click` 토글 해제 분기 (`:570`) | `SaveLibraryNow()` |
| `Bookmark_Click` 추가 분기 (`:592`) | `SaveLibraryNow()` |
| `DeleteBookmark_Click` (`:849`) | `SaveLibraryNow()` |
| `MoveToBookmark` (`:808`) | `ScheduleLibrarySave()` |
| `SaveCurrentPosition` 끝 (`:488`) | `ScheduleLibrarySave()` |
| 신규 `RemoveBook_Click` | `SaveLibraryNow()` |

### `MainWindow_Closing` (`:1672-1679`)

```
SaveCurrentPosition();   // 최종 화면 위치를 모델에 반영
SaveLibraryNow();        // 타이머 정지 + 동기 쓰기 → 대기 중 디바운스 유실 방지
SaveSettings();          // 기존
```

**순서 중요 — 바꾸지 말 것.**

### `AddBookToList` (`:273-282`) — 파일 없음 표시 + 우클릭 메뉴

파일 존재 여부를 확인해 표시를 나눈다.

- 있음: `Content = book.Title`
- 없음: `Content = $"⚠ {book.Title} (파일 없음)"`, `Opacity = 0.45`

`ToolTip = book.FilePath`를 붙여 어느 경로인지 바로 보이게 한다 (같은 제목의 다른 파일 구분에도 유용).

그리고 `RefreshBookmarkList`(`:711-727`)의 ContextMenu 패턴을 그대로 복제해 `MenuItem { Header = "서재에서 제거" }` → `RemoveBook_Click` 부착.

### 신규 `BuildBookList()`

`_isRestoringLibrary`로 감싸고 `BookList.Items.Clear()` 후 `_books`를 순회하며 `AddBookToList`. **정렬하지 않는다** — 재구성이 사용자가 보던 순서를 뒤섞으면 안 된다.

### 신규 `RemoveBook_Click` (`// ==== REMOVE BOOK ====`)

`DeleteBookmark_Click`(`:818-852`)과 구조적으로 동일하게 `sender` → `MenuItem` → `ContextMenu` → `PlacementTarget` → `ListBoxItem` → `Tag`로 `Book`을 꺼낸다.

북마크 삭제와 달리 **확인 대화상자를 넣는다.** 책 제거는 그 책의 북마크 전부 + 읽던 위치를 함께 버리기 때문이다. 문구에 "원본 파일은 삭제되지 않습니다"를 명시한다.

이후 `_books.Remove(book)` → 지운 게 현재 책이면 리더 비우기(`NovelText.Text`, `BookTitle`, `PositionText`, `BookProgress`, `BookmarkList.Items.Clear()`, `EmptyState` 표시, `_currentBook = null`, `LastOpenedFilePath = ""`) → `BuildBookList()` → `SelectCurrentBookInList()` → `SaveLibraryNow()`.

### `App.xaml.cs` — 선택 사항 (마지막 단계)

`Closing`은 정상 종료와 일반적인 윈도우 종료를 커버하므로 충분하다. 로그오프·강제 종료까지 방어하려면 `SessionEnding`을 `MainWindow`의 새 `public void FlushPendingSaves()`에 배선한다. **필수 아님 — 맨 마지막에 별도로.**

---

# PART B — 아이콘

## B-1. `Assets/app.ico` 생성

일회용 PowerShell 스크립트로 `System.Drawing`을 써서 그린다 (외부 도구·패키지 없이). 결과물만 `Assets/app.ico`로 저장하고 스크립트는 프로젝트에 남기지 않는다.

**디자인** (정규화 좌표, 각 크기로 스케일):

- 배경: 라운드 사각형 풀블리드, 반경 = 크기의 18.75%, `#202020`
- 펼친 책: 가운데에서 만나는 두 페이지 사각형, `#EEEEEE`
  - 왼쪽 `(0.14,0.30) (0.47,0.24) (0.47,0.76) (0.14,0.70)` / 오른쪽 대칭
- 책갈피 리본: 중앙 세로 띠 `x 0.44~0.56`, `y 0.16~0.62`, 아래 끝 V자 노치, `#E0A03C`

리본 폭을 12%로 잡아 16px에서도 약 2px로 살아남게 한다.

**포함 크기**: 16 / 24 / 32 / 48 / 64 / 128 / 256 — 각 크기를 PNG로 인코딩해 ICO 컨테이너에 담는다 (Windows 10은 전 크기 PNG 엔트리를 지원). 안티에일리어싱 켜고 각 크기를 **개별 렌더링**한다 (큰 걸 축소하면 16px에서 뭉갠다).

ICO 구조: `ICONDIR`(6B: reserved 0, type 1, count N) + 엔트리당 `ICONDIRENTRY`(16B: width/height는 256일 때 0, planes 1, bitCount 32, bytesInRes, imageOffset) + PNG 페이로드.

## B-2. `Book-Viewer.csproj`

```xml
  <PropertyGroup>
    ...
    <ApplicationIcon>Assets\app.ico</ApplicationIcon>
  </PropertyGroup>

  <ItemGroup>
    <Resource Include="Assets\app.ico" />
  </ItemGroup>
```

`ApplicationIcon`은 **exe 파일 자체의 아이콘**(탐색기·바로가기)을, `Resource` 등록은 아래 `Window.Icon`이 pack URI로 찾을 수 있게 해준다. WPF SDK가 `.ico`를 자동 포함하지 않으므로 `Resource` 항목이 반드시 필요하다.

## B-3. `MainWindow.xaml`

`Window` 여는 태그에 `Icon="Assets/app.ico"` 추가 → **작업표시줄 · Alt+Tab** 아이콘. `WindowStyle="None"`이어도 이 둘에는 적용된다.

타이틀바 안에는 아이콘을 넣지 않는다 (제목 텍스트만 — 결정 사항).

---

# PART C — 슬림 타이틀바 (40px → 28px)

`MainWindow.xaml`만 수정한다. `.cs`에는 높이 하드코딩이 없다 (`TitleBar.Visibility` 토글만 `:1649`, `:1657`).

| 위치 | 현재 | 변경 |
|---|---|---|
| `:20` `WindowChrome CaptionHeight` | `40` | `28` |
| `:301` Row 0 `RowDefinition Height` | `"40"` | `"Auto"` ← 아래 설명 |
| `:326` `TitleBar` `Height` | `40` | `28` |
| `:342` 제목 `FontSize` | `13` | `11` |
| `:345` 제목 `Margin` | `16,0,0,0` | `12,0,0,0` |
| `:352,353` `MinimizeButton` `Width/Height` | `46/40` | `38/28` |
| `:355` Minimize `FontSize` | `14` | `11` |
| `:395,396` `MaximizeButton` `Width/Height` | `46/40` | `38/28` |
| `:398` Maximize `FontSize` | `13` | `10` |
| `:438,439` `CloseButton` `Width/Height` | `46/40` | `38/28` |
| `:441` Close `FontSize` | `18` | `14` |

### Row 0을 `Auto`로 바꾸는 이유 (덤으로 잡히는 버그)

Row 0 높이가 `"40"` 고정이라, 전체화면(F11)·집중모드(F9)에서 `TitleBar.Visibility = Collapsed`로 숨겨도 **행 자체는 그대로 남아 빈 띠가 생긴다.** `Height="Auto"`로 두고 높이는 `TitleBar` Grid의 `Height="28"`이 정하게 하면, 숨겼을 때 행이 0px로 접혀 이 문제가 함께 해결된다.

---

## 구현 순서

1. `Models/Book.cs` — 속성 3개 추가
2. `Models/LibraryData.cs` — 신규
3. `Services/LibraryService.cs` — 신규 (`TryRead` / `Load` / `Save` / `TryDeleteTemp`). 여기서 한 번 빌드해 `System.Text.Encodings.Web` using을 확인
4. `MainWindow.xaml.cs` — using, 신규 필드, `_books` 초기화자 제거
5. 생성자 — `_library`/`_books` 배선, `BuildBookList()`, 타이머 (전부 `_isInitializing = false` 이전)
6. `BuildBookList` + `AddBookToList`(파일 없음 표시 + ContextMenu) + `RemoveBook_Click` + `BookList_SelectionChanged` 가드
7. `OpenExistingBook`의 `silent` 파라미터 + MessageBox 억제
8. `MainWindow_Loaded` + `RestoreLastOpenedBook`
9. `GetTopVisiblePosition` 헬퍼 → `SaveCurrentPosition`**과** `Bookmark_Click` 양쪽 교체
10. `RestoreBookPosition`의 플래그 해제를 `DispatcherPriority.Background`로 지연
11. `UpdateFileStamp` / `ValidateBookPosition` + 양쪽 열기 경로에 호출
12. `SaveLibraryNow` / `ScheduleLibrarySave` / `Tick` + 8개 호출 지점
13. `MainWindow_Closing` flush
14. `Assets/app.ico` 생성 + csproj + `Window.Icon`
15. 타이틀바 28px (Row 0 `Auto` 포함)
16. (선택) `App.xaml.cs` `SessionEnding`

**9와 10은 반드시 함께 들어가야 한다.** 10 없이 9만 넣으면 복원이 지금보다 눈에 띄게 나빠진다.

---

## 검증

`dotnet run` (프로젝트 루트). `%APPDATA%\Book-Viewer\`를 열어두고 확인 (`library.json`, `library.bak.json`, `library.tmp.json`이 남지 않는지).

### 저장

1. **깨끗한 시작** — `library.json` 삭제 후 실행. 빈 서재, 대화상자 없음, 크래시 없음
2. **즉시 저장** — 큰 txt 열기 → **종료 전에** `library.json`이 바로 생기고 `LastOpenedFilePath`가 채워짐
3. **위치 버그 수정 확인** — PageDown/Space/휠로 20번쯤 내리기. `%`가 실제 위치에 맞게 단조 증가 (이것만으로 캐럿 버그 수정이 증명된다). 멈추고 약 1초 뒤 `LastPosition`이 **1회만** 갱신 (20회 아님)
4. **재시작 복원** — 종료 후 `dotnet run` → 같은 책이 같은 화면으로, 같은 %, 사이드바 선택됨, MessageBox 없음
5. **북마크** — 서로 다른 위치에 Ctrl+B 2개 (즉시 저장됨) → 재시작 → 둘 다 있고 클릭 시 정확한 화면으로 이동 → 우클릭 삭제 → 재시작해도 삭제 유지
6. **Ctrl+B 토글** — 같은 화면에서 Ctrl+B 두 번 = 추가 후 해제 (`GetTopVisiblePosition` 공유 확인)
7. **여러 책** — 두 번째 책 열고 스크롤 후 사이드바로 왕복 → 각자 위치 유지 → 재시작 시 **마지막** 책이 열림
8. **파일 유실 (무음)** — 원본 txt를 딴 데로 옮기고 재시작 → 사이드바에 `⚠ (파일 없음)`로 남고 **모달 없음** → 되돌리면 클릭 시 정상 열림, 북마크·위치 보존
9. **파일 유실 (대화형)** — 옮겨둔 상태에서 항목을 **클릭**하면 "원본 파일을 찾을 수 없습니다." 정상 표시 (무음 경로가 일반 사용까지 먹지 않았는지)
10. **세션 간 파일 변경** — txt 뒤에 한 화 덧붙이고 재시작 → 같은 위치 복원. 이어서 파일을 몇 KB로 잘라내고 재시작 → 끝으로 clamp, 예외 없음, **0으로 리셋 안 됨**
11. **책 제거** — 우클릭 → 서재에서 제거 → 확인 → 사라짐, 열려 있던 책이면 리더도 비워짐 → 재시작해도 안 돌아옴, **원본 txt는 그대로**
12. **원자성/복구** — 앱 종료 상태에서 `library.json` 끝 `}` 삭제 → 실행 → 서재가 **온전히** 복구됨(`.bak`에서), 대화상자 없음. 이어서 **둘 다** 깨뜨리고 실행 → 빈 서재로 시작하고 `library.corrupt-*.json`에 원본 바이트가 남아 있음
13. **종료 시 flush** — 한 페이지 넘기고 0.5초 안에 창 닫기 (타이머 tick 전) → 재시작 시 새 위치가 저장돼 있음
14. **설정 무간섭** — 글꼴/투명도/테마/항상 위 변경 → `settings.json`만 갱신되고 `library.json`은 안 건드림

### 아이콘 · 타이틀바

15. **아이콘** — 작업표시줄·Alt+Tab에 책 아이콘. `dotnet publish` 후 탐색기에서 `Book_Viewer.exe` 자체 아이콘도 확인. 작업표시줄(작은 크기)에서 앰버 리본이 구분되는지
16. **타이틀바** — 28px로 얇아짐, ─ □ ✕ 클릭 잘 됨, 빈 곳 드래그로 창 이동, 더블클릭 최대화
17. **전체화면/집중모드** — F11 / F9로 타이틀바가 사라질 때 **빈 띠가 남지 않는지** (Row `Auto` 수정 확인), Esc로 복귀
