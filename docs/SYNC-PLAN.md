# Supabase 기반 PC ↔ 모바일 양방향 동기화 + 집중모드 위치 버그 수정

> 작성일: 2026-08-14 · 상태: 구현 완료 (2026-10-01) · 실사용 검증 후 버그 수정 (2026-10-06)
>
> 모바일 웹의 책 모드(쪽 넘기기 · 두 쪽 펼침)는 [`BOOK-MODE.md`](BOOK-MODE.md)에 따로 정리했다.

## 진행 체크리스트

- [x] **Phase 0** — 집중모드/전체화면 진입 시 읽던 위치가 틀어지는 버그 수정 (독립 · 선행)
- [x] **Phase 1** — 스키마 · RLS · Storage 버킷 (`supabase/schema.sql`). 프로젝트 생성 · 적용은 사용자 몫
- [x] **Phase 2** — PC(WPF) 인증 + 서재 / 북마크 / 읽던 위치 동기화
- [x] **Phase 3** — 본문 txt를 Storage에 업로드
- [x] **Phase 4** — 모바일 웹 리더 (PWA)
- [x] **Phase 5** — Vercel 배포(Root Directory `web`) · README 14장

## 구현하며 계획에서 바꾼 것

> 구현 메모: **Phase 0은 토글 세 곳을 감싸지 않고 `NovelText.SizeChanged` 한 곳에서 복원한다.**
> 타이틀바 더블클릭 최대화는 `WindowChrome`이 직접 처리해 `ToggleMaximize()`를 거치지 않으므로
> 토글을 감싸는 방식으로는 빠진다. WPF 레이아웃 패스는 `SizeChanged`를 `LayoutUpdated`(→ `ScrollChanged`)보다
> 먼저 발생시키므로, 여기서 `RestoreBookPosition()`을 부르면 플래그가 먼저 서서 틀어진 위치의 저장이 막힌다.
> 창 드래그 리사이즈까지 함께 덮인다. 그래서 0-1의 우선순위 파라미터도 필요 없어졌다.

> 구현 메모: **PC는 Supabase NuGet 대신 `HttpClient`로 REST를 직접 호출한다** (`Services/SupabaseService.cs`).
> Auth · PostgREST · Storage는 평범한 REST이고 쓰는 기능이 몇 개 안 된다. DPAPI(`ProtectedData`)도
> WindowsDesktop 런타임에 이미 들어 있어 **NuGet 패키지는 0개 그대로**다.

> 구현 메모: **PC는 Realtime 구독 대신 "창 활성화 시 + 활성 상태에서 30초마다" pull한다.**
> 폰으로 읽다가 PC 앞에 앉아 창을 누르는 순간이 실제 시나리오라 이걸로 충분하고,
> Phoenix WebSocket 프로토콜을 직접 구현하는 위험을 피했다. 모바일 웹은 `supabase-js` Realtime을 그대로 쓴다.

> 구현 메모: **`progress.updated_at`은 클라이언트가 정하고, 저장은 `save_progress` RPC로만 한다.**
> 이 함수는 더 새로운 값일 때만 덮어쓴다 — 오프라인이던 기기가 나중에 옛 위치를 올려도 최신을 덮지 못한다.
> 시각은 밀리초로 잘라 저장해 왕복 후에도 값이 같도록 했다 (자기 push의 메아리 판별).

> 구현 메모: **북마크 tombstone은 클라우드에만 남는다.** 로컬은 `Deleted` 표시로 push까지만 들고 있다가
> 올라가면 지운다. pull 때 "로컬에 없고 원격은 삭제됨"은 이미 반영된 삭제로 보고 되살리지 않는다.

> 구현 메모: **다른 PC에서 올린 책은 `%APPDATA%\Book-Viewer\cloud\{id}.txt`로 받아 서재에 ☁로 표시한다.**
> 새 PC에서도 로그인만 하면 서재가 통째로 돌아온다 (V-8).

> 구현 메모: **PC에서 추가한 책도 원본 파일이 사라지면 클라우드 사본으로 바꾼다.**
> pull 때 연결된 책의 원본이 없으면 올려 둔 본문을 `cloud\{id}.txt`로 받아 `FilePath`를 바꾸고 ☁가 된다.
> 원본이 없는 책을 열면 바로 동기화를 한 번 돌려 받아 온 뒤 연다. 같은 문자열이라 위치 · 북마크는 그대로다.
> 드라이브째 안 보이면(외장 · 네트워크 드라이브 분리) 곧 돌아올 수 있으므로 바꾸지 않는다.
> 서재에서 빼는 것은 파일 삭제가 아니라 "서재에서 제거"(→ `deleted_at`)다.

> 구현 메모: **웹의 위치는 문단 시작이 아니라 "문단 안 높이 비율"까지 환산한다.**
> PC 위치는 줄 단위라 긴 문단 중간을 가리킬 수 있다. 문단 시작으로 반올림하면 PC → 폰 → PC 왕복마다
> 위치가 문단 머리로 끌려 올라간다. 헤드리스 Edge에서 243만 자 테스트로 점프 → 재측정 오차 1글자 이내 확인.

## 실사용에서 고친 것 (2026-10-06)

증상: PC에서 읽은 위치는 폰에 오는데, 폰에서 읽은 위치는 PC에 오지 않았다.
실제 Supabase `progress` 행을 조회해 보니 폰이 올린 행이 한 번도 없었다 — 원인은 세 가지였다.

> 수정 메모: **웹 `flushProgress()`가 첫 호출 뒤 영원히 아무것도 올리지 않았다** (`web/sync.js`).
> 중복 실행을 막는 `flushing`을 async 본문 안의 `finally`에서 `null`로 돌렸는데, 올릴 것이 없으면 본문이
> `await` 없이 끝나 `finally`가 `flushing = (async …)()` 대입보다 **먼저** 실행된다. 이미 끝난 Promise가
> `flushing`에 남고, 이후 모든 호출이 그 Promise를 돌려주고 끝났다. 앱을 열자마자 이 상태가 되므로
> 폰 위치는 사실상 한 번도 올라가지 않았다. 해제를 `.finally()`로 옮겼다 (항상 대입 뒤 microtask에서 실행).
> 실패를 `catch {}`로 삼키는 코드는 이런 고장을 숨긴다 — 동기화 문제는 먼저 서버의 실제 행부터 본다.

> 수정 메모: **PC는 사용자가 직접 넘긴 스크롤만 "이 기기에서 읽었다"로 기록한다** (`MainWindow.xaml.cs`).
> 전에는 `ScrollChanged`가 오면 이유를 묻지 않고 `PositionUpdatedAt = Now`로 찍었다. 앱 시작 · 레이아웃 ·
> 복원이 일으킨 스크롤까지 최신으로 기록되어, 서버의 더 새로운 폰 위치를 PC의 옛 위치가 덮어썼다.
> 휠(Ctrl 없이) · 키보드 · 이전/다음 버튼 입력 후 1초 안의 스크롤만 기록한다 (`MarkUserScrollInput`).
> 그 외 스크롤은 `LastPosition`만 갱신하고 push하지 않는다.

> 수정 메모: **PC가 받은 위치에서 한 화면 앞이 보였다.** `TextBox.ScrollToLine()`은 `BringIntoView`라
> "보이게 할 만큼만" 스크롤한다 — 아래쪽 줄로 가면 그 줄이 화면 **맨 아래**에 놓인다.
> 위치의 정의는 "화면 맨 위 글자"이므로, 줄 사각형(`GetRectFromCharacterIndex`)과 `PART_ContentHost`의
> 위치로 오프셋을 계산해 그 줄을 정확히 맨 위에 두는 `ScrollLineToTop()`으로 바꿨다. 북마크 이동도 같은 함수를 쓴다.

---

## Context

### 1. 집중모드에서 읽던 위치가 달라지는 버그

`MainWindow.xaml.cs:1709`의 `ToggleFocusMode()`는 `NovelText`의 **세로** `Margin`(`0,65,0,58` → `0`)과
`Padding`(`10,20,10,20` → `10,30,10,30`)을 바꾼다. 코드 주석대로 폭에 관여하는 값은 아무것도 건드리지 않아
줄바꿈은 그대로 재사용되지만, **WPF의 스크롤 오프셋은 픽셀 단위로 유지된다.**
뷰포트가 세로로 123px 커지고 콘텐츠 시작점이 10px 내려가면서 **"화면 맨 위 글자"가 달라진다.**

그리고 그 레이아웃 변경이 유발한 `ScrollChanged`가 `NovelText_ScrollChanged`(`:765`)에 도착하는데,
`_isRestoringPosition` 가드가 걸려 있지 않으므로 `SaveCurrentPosition()`이 **틀어진 위치를 그대로
`LastPosition`에 써 넣고 디스크에까지 저장한다.** 그래서 `Esc`로 빠져나와도 원래 자리로 돌아오지 않는다.

정답 패턴은 같은 파일에 이미 있다. `ChangeFontSize`(`:1337`)와 `ChangeLineSpacing`(`:1439`)은
`SaveCurrentPosition()` → 레이아웃 변경 → `RestoreBookPosition()` 순서로 감싼다.
**집중모드(F9) · 전체화면(F11) · 창 최대화에만 이 감싸기가 빠져 있다.**

- **전체화면** `ToggleFullscreen()`(`:2162`) — `TitleBar.Visibility`를 접는다. `docs/PLAN.md` PART C에서
  Row 0을 `Height="Auto"`로 바꿨기 때문에 28px 행이 통째로 접히고 `ReaderArea`가 그만큼 커진다 → 같은 증상.
- **최대화** `ToggleMaximize()`(`:1664`) — 창 크기가 바뀌므로 같은 증상.

### 2. PC ↔ 모바일 양방향 동기화

지금 데이터는 전부 `%APPDATA%\Book-Viewer\`의 로컬 JSON에만 있다 (`LibraryService`, `SettingsService`).
다른 기기에는 서재도, 북마크도, 읽던 위치도 존재하지 않는다.

---

## 결정 사항 (확정)

| 항목 | 결정 |
|---|---|
| 모바일 범위 | **본문까지 읽을 수 있게** — 소설 txt를 Storage에 올리고 모바일 웹 리더(PWA)를 새로 만든다 |
| 인증 | **Supabase Auth 이메일 + 비밀번호** |
| 실시간성 | **Supabase Realtime 구독** — 반대편 변경이 몇 초 안에 반영 |
| 위치 충돌 | LWW(`updated_at` 최신 우선). 단 **자동 점프 금지** — "이어서 보기" 배너로 사용자가 누를 때만 이동 |
| 진실 공급원 | `library.json`이 계속 단일 진실 공급원. 클라우드는 복제본 |
| 오프라인 | 로그인하지 않았거나 네트워크가 없으면 **지금과 100% 동일하게 동작** |
| 삭제 | 물리 삭제 없음. `deleted_at` tombstone |
| 책 동일성 | 불변 `RemoteId`(uuid) 우선, 최초 매칭에만 `ContentHash` 사용 |

---

## 설계의 핵심 제약 — 문자 인덱스 호환성

이 프로젝트의 위치·북마크는 전부 **디코딩된 문자열의 인덱스**다 (`Book.LastPosition`, `Bookmark.Position`).
PC와 웹이 **글자 하나까지 똑같은 문자열**을 봐야 위치가 맞는다.
이번 작업 전체에서 가장 깨지기 쉬운 지점이므로 먼저 못 박아 둔다.

| 항목 | 규칙 | 이유 |
|---|---|---|
| 인덱스 단위 | C# `string`은 UTF-16 코드 유닛 인덱스, JS `String`도 동일 | 서로게이트 페어(이모지 등)까지 우연히 일치한다. 파이썬처럼 코드포인트 기반이었다면 안 맞았을 것 |
| 업로드 대상 | `ReadTextFile(path)`(`:402`)가 **디코딩해서 돌려준 그 문자열**을 UTF-8로 인코딩해 올린다 | 원본이 EUC-KR이든 UTF-8이든 문자 인덱스는 디코딩 결과 기준이다. 원본 바이트를 그대로 올리면 인덱스가 어긋난다 |
| BOM | `new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)` — **BOM 금지** | BOM이 있으면 웹에서 모든 인덱스가 1씩 밀린다. 웹에서도 `text.charCodeAt(0) === 0xFEFF`면 잘라내는 방어를 둔다 |
| 줄바꿈 | `\r\n`을 **절대 정규화하지 않는다** | 웹에서 `.replace(/\r\n/g, '\n')`을 하는 순간 이후 모든 인덱스가 줄 수만큼 밀린다. 렌더링은 `white-space: pre-wrap`이 `\r`을 알아서 무시한다 |

이 네 줄이 무너지면 "위치가 조금씩 밀린다"는, 재현하기 어려운 버그로 나타난다. 검증 V-9로 별도 확인한다.

---

# Phase 0 — 집중모드 / 전체화면 위치 버그 수정

`MainWindow.xaml.cs`만 수정한다. 새 개념을 만들지 않고 **기존
`SaveCurrentPosition()` / `RestoreBookPosition()` 패턴을 레이아웃을 바꾸는 나머지 세 곳에
마저 적용**하는 것이 전부다.

## 0-1. `RestoreBookPosition()`에 우선순위 파라미터 추가 (`:684`)

```csharp
private void RestoreBookPosition(
    DispatcherPriority priority = DispatcherPriority.Normal)
```

내부의 `Dispatcher.BeginInvoke(new Action(() => { ... }))`에 이 `priority`를 넘긴다.
기본값이 현재 동작(`Normal`)과 같으므로 기존 호출부 4곳(`:376`, `:587`, `:1347`, `:1445`)은 그대로 컴파일된다.

**이유**: 집중모드는 `Margin`/`Padding` 변경이라 안에서 부르는 `NovelText.UpdateLayout()`으로 충분하지만,
전체화면·최대화는 `WindowState` 변경이 Win32 `WM_SIZE`를 통해 **비동기로** 도착한다.
`Normal` 우선순위 항목이 창 크기 변경보다 먼저 실행되면 옛 크기 기준으로 복원하게 된다.
`DispatcherPriority.Loaded`는 `Render`보다 낮아 레이아웃 패스 뒤에 실행된다.

> 플래그 해제를 `DispatcherPriority.Background`로 미루는 기존 처리(`:736`)는 그대로 둔다.
> 그건 "복원이 유발한 `ScrollChanged`가 플래그 해제보다 늦게 도착하는" 별개의 문제를 막는 장치다.

## 0-2. `ToggleFocusMode()` (`:1709`)

```csharp
private void ToggleFocusMode()
{
    // 세로 여백이 바뀌면 뷰포트 높이와 콘텐츠 시작점이 함께 움직인다.
    // 스크롤 오프셋은 픽셀 단위로 유지되므로 "화면 맨 위 글자"가 달라진다.
    SaveCurrentPosition();

    _focusMode = !_focusMode;

    // ... 기존 Visibility / Margin / Padding 변경 그대로 ...

    RestoreBookPosition();

    NovelText.Focus();
}
```

## 0-3. `ToggleFullscreen()` (`:2162`) · `ToggleMaximize()` (`:1664`)

같은 방식으로 감싸되 복원은 `RestoreBookPosition(DispatcherPriority.Loaded)`.

> **fallback**: `Loaded` 우선순위로도 전체화면 복귀 위치가 한 박자 어긋나면,
> `SizeChanged`를 1회용으로 구독해 그 안에서 복원하는 방식으로 승격한다.
> 단 "이미 최대화된 상태에서 F11"처럼 `SizeChanged`가 아예 안 오는 경우가 있으므로,
> 그때는 `Loaded` 우선순위 호출을 **함께** 걸고 먼저 도착한 쪽만 실행되도록 `_pendingRestore` 플래그로 막는다.
> 단순한 쪽으로 먼저 구현하고 V-1 ~ V-3으로 확인한다.

## 0-4. 건드리지 않는 것

- `ToggleFocusBottomBar()`(`:1792`) — `BottomBar`는 `Panel.ZIndex="100"` + `VerticalAlignment="Bottom"`
  오버레이라 `NovelText`의 크기에 영향이 없다.
- `TogglePanel()`(`:1808`) — 사이드 패널도 오버레이(`ZIndex=50`). 커밋 `6953b30`에서 이미 정리된 부분이다.

---

# Phase 1 — Supabase 스키마

`supabase/schema.sql`을 **repo에 커밋한다.** 대시보드에서 손으로 만든 스키마는 재현이 안 된다.

## 1-1. 테이블

```sql
create table public.books (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null references auth.users(id) on delete cascade,
  title         text not null default '',
  content_hash  text not null,              -- SHA-256(디코딩 문자열의 UTF-8 바이트)
  text_length   integer not null default 0,
  storage_path  text,                       -- '{user_id}/{book_id}.txt'
  uploaded_hash text,                       -- Storage에 실제로 올라가 있는 버전의 해시
  deleted_at    timestamptz,
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);

create table public.progress (
  book_id     uuid primary key references public.books(id) on delete cascade,
  user_id     uuid not null references auth.users(id) on delete cascade,
  position    integer not null default 0,
  text_length integer not null default 0,
  device      text not null default '',     -- '이어서 보기' 배너 문구용
  updated_at  timestamptz not null default now()
);

create table public.bookmarks (
  id         uuid primary key default gen_random_uuid(),
  book_id    uuid not null references public.books(id) on delete cascade,
  user_id    uuid not null references auth.users(id) on delete cascade,
  title      text not null default '',
  position   integer not null,
  deleted_at timestamptz,                   -- tombstone. 물리 삭제 금지
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create unique index books_user_hash_idx
  on public.books (user_id, content_hash) where deleted_at is null;
```

**북마크를 물리 삭제하지 않는 이유**: 오프라인이던 기기가 나중에 붙었을 때 행이 그냥 없으면
"저쪽에서 지운 것"과 "이쪽에서 새로 만든 것"을 구별할 수 없어 **지운 북마크가 되살아난다.**

**`progress`를 `books`에서 분리한 이유**: 읽던 위치는 스크롤할 때마다 갱신되는 가장 시끄러운 데이터다.
`books` 행에 섞으면 제목·해시 구독까지 그 소음을 함께 받는다.

## 1-2. RLS (모든 테이블 필수)

```sql
alter table public.books     enable row level security;
alter table public.progress  enable row level security;
alter table public.bookmarks enable row level security;

create policy "own rows" on public.books
  for all using (auth.uid() = user_id) with check (auth.uid() = user_id);
-- progress, bookmarks 동일
```

`updated_at` 자동 갱신은 `before update` 트리거 하나를 세 테이블에 공용으로 붙인다.

## 1-3. Realtime

```sql
alter publication supabase_realtime
  add table public.books, public.progress, public.bookmarks;
```

## 1-4. Storage

버킷 `book-content`, **private** (`public = false`). 경로는 `{user_id}/{book_id}.txt`.

- 경로에 `book_id`(불변 uuid)를 쓰고 `content_hash`를 쓰지 **않는다** — 소설에 새 화가 붙어 해시가 바뀌어도
  경로가 그대로라 고아 파일이 쌓이지 않는다.
- `storage.objects` 정책: `(storage.foldername(name))[1] = auth.uid()::text`.

> **주의 — 버킷을 public으로 바꾸지 말 것.**
> 개인이 소장한 파일을 **본인 계정의 비공개 버킷**에 올리는 용도다. 공유 링크 기능도 붙이지 않는다.

## 1-5. 키 관리

`anon key`는 클라이언트에 노출되어도 되는 키다 (RLS가 실제 방어선). PC 앱과 웹에 그대로 넣는다.
**`service_role` 키는 어느 클라이언트에도 절대 넣지 않는다.**

---

# Phase 2 — PC(WPF) 동기화

## 2-1. NuGet (현재 `PackageReference` 0개 → 2개)

| 패키지 | 버전 | 용도 |
|---|---|---|
| `Supabase` | 1.4.0 | 통합 클라이언트. 구 `supabase-csharp`가 이 이름으로 개명되었고 구 패키지는 deprecated. **네임스페이스가 `Postgrest` → `Supabase.Postgrest`로 바뀐 점 주의** (인터넷의 옛 예제가 그대로 안 붙는다). .NET Standard 2.0 타깃이라 `net8.0-windows`에서 동작 |
| `System.Security.Cryptography.ProtectedData` | 8.0.0 | refresh token DPAPI 암호화 |

## 2-2. 로컬 모델 확장

기존 필드는 건드리지 않고 **뒤에 덧붙인다.** `Book.cs`가 `FileLength` / `TextLength` 등을 덧붙였던 것과
같은 방식이며, 값이 비어 있으면 "아직 동기화 안 된 데이터"로 자연스럽게 처리된다.

- `Models/Book.cs` — `RemoteId`(string), `ContentHash`(string), `UploadedHash`(string)
- `Models/Bookmark.cs` — `RemoteId`(string), `Deleted`(bool), `UpdatedAt`(DateTime)
- `Models/LibraryData.cs` — `PendingBookDeletions`(List\<string\>), `LastSyncedAt`(DateTime), `DeviceName`(string)

## 2-3. 신규 서비스 (전부 `Services/`)

`MainWindow.xaml.cs`는 이미 2,213줄이다. **동기화 로직을 여기에 넣지 않는다.**

| 파일 | 역할 |
|---|---|
| `Services/SupabaseService.cs` | `Supabase.Client` 싱글턴 초기화, `SignUp` / `SignIn` / `SignOut`, 저장된 세션 복원 |
| `Services/SessionStore.cs` | `ProtectedData.Protect`(CurrentUser)로 세션을 `%APPDATA%\Book-Viewer\session.dat`에 암호화 저장. `LibraryService`의 원자적 쓰기 · 조용한 실패 관용구를 그대로 따른다 |
| `Services/SyncService.cs` | `PullAsync` / `PushAsync` / 병합 규칙 / Realtime 구독. **UI를 직접 만지지 않고 이벤트로만 알린다** (`RemoteProgressArrived`, `LibraryChanged`, `StatusChanged`) |
| `Services/BookContentService.cs` | SHA-256 계산, Storage 업로드 / 다운로드 |
| `Models/SyncRows.cs` | `Supabase.Postgrest.Models.BaseModel` 파생 3종 (`BookRow`, `ProgressRow`, `BookmarkRow`) |

## 2-4. 책 동일성 판정 (기기마다 파일 경로가 다르다)

로컬은 `FilePath` + `OrdinalIgnoreCase`로 책을 찾는다 (`:328`, `:126`). 기기 간에는 이 값이 아무 의미가 없다.

1. **`RemoteId`가 있으면 그것만 쓴다.** 불변 uuid이므로 소설에 새 화가 붙어 해시가 변해도 계속 같은 책이다.
2. `RemoteId`가 없으면(= 새 PC, 또는 마이그레이션 전 데이터) **`ContentHash`로 클라우드에서 찾는다.**
   - 찾으면 `RemoteId`를 연결한다.
   - 없으면 새 행을 만들고 돌려받은 `RemoteId`를 로컬에 저장한다.
3. 로컬 파일이 바뀌어 해시가 달라지면 → `books.content_hash` / `text_length`를 갱신하고 Storage에 재업로드한다.
   `UpdateFileStamp`(`:623`)가 이미 책을 열 때마다 호출되므로 그 옆에 해시 계산을 붙인다.

## 2-5. 위치 충돌 — "이어서 보기" 배너 (자동 점프 금지)

가장 중요한 UX 결정이다. **원격 위치가 도착했다고 화면을 자동으로 옮기지 않는다.**
읽고 있는 도중에 화면이 튀는 것은 동기화가 만들 수 있는 최악의 경험이다.

| 상황 | 동작 |
|---|---|
| 책을 막 열었고 로컬에서 아직 스크롤하지 않음 + 원격이 더 최신 | **조용히 원격 위치로 복원** |
| 이미 읽고 있는 중에 원격 위치가 도착 | 상단 배너 `📱 폰에서 34%까지 읽었습니다 · [이어서 보기] [무시]`. 누를 때만 이동 |
| 로컬이 더 최신 | 아무것도 안 함 (다음 push로 클라우드가 따라온다) |

비교 기준은 `progress.updated_at`. 배너 문구의 기기 이름은 `progress.device`
(PC는 `Environment.MachineName`, 웹은 `"모바일"`).

## 2-6. 동기화 트리거

기존 디바운스 타이머(`_librarySaveTimer`, 1초)와 **같은 관용구**로 네트워크용 타이머를 하나 더 둔다.

| 시점 | 동작 |
|---|---|
| 로그인 직후 / 앱 시작 | `PullAsync()` 전체 → 병합 → `PushAsync()` |
| 스크롤 (`SaveCurrentPosition`, `:805`) | `ScheduleRemoteSync()` — **5초** 디바운스. 로컬 1초 저장과 별개로 둔다. 스크롤마다 HTTP를 쏘면 안 된다 |
| 북마크 추가 / 삭제, 책 추가 / 삭제 | 즉시 push (`SaveLibraryNow()` 옆) |
| Realtime 수신 | `Dispatcher.InvokeAsync`로 UI 스레드에 마샬링한 뒤 병합 |
| 종료 (`FlushPendingSaves`, `:2206`) | **로컬 저장을 먼저 끝낸 뒤** 원격 push를 최대 2초 타임아웃으로 시도. 실패해도 종료를 막지 않는다 |

## 2-7. 절대 원칙 — 오프라인에서 지금과 100% 동일하게 동작할 것

- `library.json`이 계속 **단일 진실 공급원**이다. 클라우드는 복제본이다.
- 네트워크 · 인증 실패는 전부 삼키고 상태 표시만 바꾼다. `LibraryService` / `SettingsService`의
  "조용한 실패" 관용구를 그대로 따른다. **동기화 때문에 `MessageBox`가 뜨는 일은 없어야 한다.**
- 로그인하지 않은 사용자는 지금과 완전히 같은 앱을 쓴다.
- Supabase 초기화는 `MainWindow_Loaded`(`:105`)에서 비동기로 시작한다.
  생성자를 블로킹하면 **창이 뜨는 것 자체가 네트워크에 묶인다.**

## 2-8. UI (`MainWindow.xaml`)

- **설정 패널**에 `계정` 섹션 — 로그인 폼(이메일 / 비밀번호), 로그인 상태, 마지막 동기화 시각, 로그아웃.
  기존 `줄 간격` 섹션과 같은 마크업 패턴을 복제한다.
- **상단 배너** — 2-5의 "이어서 보기". `ReaderArea` 위에 `Panel.ZIndex` 오버레이로 띄운다.
  **`NovelText`의 `Margin`을 건드리지 않는다** — Phase 0에서 고친 바로 그 버그를 다시 만들게 된다.
- 하단 바에 동기화 상태 점 (동기화됨 / 동기화 중 / 오프라인).

---

# Phase 3 — 본문 업로드

- 업로드 시점: 책을 처음 열 때, 그리고 `ContentHash != UploadedHash`일 때.
- 백그라운드로 올리고 진행 상황은 상태 점에만 반영한다. **UI를 막지 않는다.**
- 인코딩은 위 "문자 인덱스 호환성" 표를 그대로 따른다 (BOM 없음, `\r\n` 유지).
- 실패하면 재시도하지 않고 다음에 책을 열 때 다시 시도한다.
  무료 티어 Storage 1GB면 개인 소설 서재에는 충분하다.

---

# Phase 4 — 모바일 웹 리더 (PWA)

`web/` 디렉터리에 **빌드 도구 없는 정적 파일**로 만든다. 이 repo에 npm / webpack을 들이지 않는다.

```text
web/
├── index.html
├── style.css
├── app.js                 로그인 · 서재 목록 · 라우팅
├── reader.js              본문 렌더링 + 위치 추적
├── sync.js                Supabase 호출 + Realtime
├── config.js              SUPABASE_URL / SUPABASE_ANON_KEY
├── vendor/supabase.js     supabase-js v2 vendoring (CDN 의존 없이 오프라인 동작)
├── manifest.webmanifest
└── sw.js                  앱셸 · 본문 캐시
```

## 4-1. 본문 렌더링 — 가상 스크롤

127만 자 소설을 통째로 DOM에 넣으면 문단 노드가 3만 개 가까이 되어 모바일에서 버겁다.

1. 받은 텍스트를 `\n` 기준으로 잘라 `{ start, text }` 배열을 만든다.
   `start`는 **원본 문자열 인덱스**다. `\r`은 제거하지 않고 `white-space: pre-wrap`으로 렌더링한다.
2. 현재 위치 앞뒤 **400문단만** DOM에 유지한다. 위 / 아래 끝에 가까워지면 확장한다.
3. 각 문단은 `<p data-start="12345">`. 스크롤 시 뷰포트 최상단 문단의 `data-start`가 곧 `position`이다
   — **PC의 `GetTopVisiblePosition()`(`:783`)과 정확히 같은 정의**로 맞춘다.
4. 위치 복원은 `start` 배열 이진 탐색 → 해당 문단이 포함되도록 윈도우 렌더 → `scrollIntoView`.

## 4-2. 오프라인

한 번 연 책의 본문을 Cache Storage에 저장한다. 지하철에서 네트워크가 끊겨도 읽던 책은 열린다.
읽은 위치는 로컬에 쌓아두고 온라인 복귀 시 push한다.

## 4-3. 웹에서도 같은 규칙

- 위치 저장은 스크롤 5초 디바운스 + `visibilitychange`(탭 전환 / 화면 끄기) 시 즉시.
  모바일은 앱을 그냥 닫는 경우가 많아 `visibilitychange`가 사실상 주된 저장 시점이다.
- PC에서 온 Realtime 위치도 자동 점프하지 않고 배너로 띄운다 (2-5와 동일).

---

# Phase 5 — 배포 · 문서

- `web/`을 **Vercel**(Root Directory `web`, 빌드 없음)에 올린다. GitHub Pages는 비공개 저장소에서 유료라 쓰지 않는다.
  Supabase Auth 대시보드의 `Site URL` / `Redirect URLs`에 그 도메인을 등록한다.
- 구현 중 알게 된 함정은 이 문서에 `> 구현 메모:` 인용문으로 남긴다 —
  `docs/PLAN.md`의 줄 간격 · 투명도 메모와 같은 형식.
- `README.md`에 **14장 "동기화"** 추가: 계정 만들기, 로그인, 폰에서 접속하는 주소,
  저장 폴더에 `session.dat`가 추가되는 점, 로그아웃해도 로컬 데이터는 지워지지 않는다는 점.

---

# 구현 순서

Phase 0은 나머지와 완전히 독립이므로 **먼저 끝내고 커밋한다.**
Phase 2 이후는 각 단계가 끝날 때마다 동작하는 상태로 커밋한다.

1. Phase 0 (0-1 → 0-2 → 0-3) · V-1 ~ V-6 · 커밋
2. Supabase 프로젝트 생성 + `supabase/schema.sql` 작성 · 적용 · V-16 일부
3. `Supabase` NuGet 추가 + `SupabaseService` / `SessionStore` + 설정 패널 로그인 UI · **로그인만 되는 상태로 커밋**
4. `SyncRows` + `SyncService`의 Pull / Push (Realtime 없이) · V-7, V-8
5. `BookContentService` + 업로드 · V-9 (PC 쪽 준비)
6. Realtime 구독 + "이어서 보기" 배너 · V-10
7. `web/` 리더 · V-9, V-11, V-14
8. PWA (manifest / sw) + 오프라인 · V-12
9. 배포 + README 14장

---

# 검증

## Phase 0 — 먼저 이것만 끝내고 확인

`dotnet run` 후 `%APPDATA%\Book-Viewer\library.json`을 열어두고 `LastPosition`을 본다.

1. **V-1 집중모드** — 소설 중간(예: 40%)까지 스크롤 → 화면 맨 윗줄 문장을 기억 → `F9` →
   **같은 문장이 맨 위에 있는지** → `Esc` → 다시 같은 문장인지. `LastPosition`이 널뛰지 않는지.
2. **V-2 전체화면** — 같은 절차를 `F11` / `Esc`로.
3. **V-3 최대화** — 타이틀바 더블클릭으로 최대화 / 복원 왕복.
4. **V-4 회귀** — 글꼴 크기(`Ctrl + +`) · 줄 간격(`Ctrl + Shift + +`) 변경 시 위치 유지가 **여전히** 되는지
   (`RestoreBookPosition`에 파라미터를 추가했으므로).
5. **V-5 조합** — 집중모드 상태에서 `F11` → `Esc` → `Esc`.
6. **V-6 빈 상태** — 책을 안 연 상태에서 `F9` / `F11` → 예외 없음.

## Phase 2 ~ 4

7. **V-7 최초 동기화** — PC에서 로그인 → Supabase 대시보드 Table Editor의
   `books` / `progress` / `bookmarks`가 로컬 `library.json`과 일치하는지.
8. **V-8 새 기기** — `%APPDATA%\Book-Viewer\`를 통째로 백업 후 삭제 → 실행 → 로그인 →
   서재 · 북마크 · 위치가 복원되는지. 원본 txt가 같은 경로에 있으면 해시로 다시 연결되는지.
9. **V-9 인덱스 정합성 (가장 중요)** — PC에서 정확히 50%까지 이동해 `LastPosition` 숫자를 기록 →
   폰에서 같은 책 열기 → **같은 문장**이 화면 맨 위에 오는지.
   `\r\n`이 섞인 파일과 EUC-KR 원본 파일 **양쪽 모두**로 확인한다.
   폰에서 저장된 `progress.position`이 PC의 값과 숫자까지 일치하는지 대시보드에서 직접 비교.
10. **V-10 양방향 실시간** — PC · 폰을 동시에 켜고 폰에서 스크롤 → 몇 초 안에 PC에 배너가 뜨는지.
    **자동으로 점프하지 않는지** (점프하면 설계 위반). 반대 방향도 동일.
11. **V-11 북마크** — 폰에서 추가 → PC에 나타남 → PC에서 삭제 → 폰에서도 사라짐 →
    폰을 껐다 켜도 **되살아나지 않는지** (tombstone 확인).
12. **V-12 오프라인** — 인터넷을 끊고 PC 앱 실행 → 지금과 똑같이 동작, **모달 없음**,
    스크롤 · 북마크 정상 → 다시 연결하면 그동안의 변경이 올라가는지.
13. **V-13 로그아웃 상태** — 로그인하지 않은 채로 전체 기능이 이전과 동일한지.
14. **V-14 큰 파일** — 100만 자 이상 소설을 폰에서 열기. 초기 렌더 시간, 스크롤이 끊기는지, 메모리.
15. **V-15 파일 변경** — PC에서 txt 뒤에 새 화 추가 → 다시 열기 → 해시 갱신 + 재업로드 →
    폰에서 **새 화가 보이고** 읽던 위치는 그대로인지 (같은 `RemoteId`를 유지했는지).
16. **V-16 보안** — 다른 계정으로 로그인해 남의 `book_id`를 직접 요청 → RLS로 차단되는지.
    Storage 파일 URL을 로그아웃 상태로 열어 → 접근 거부되는지.

---

## 참고

- [NuGet Gallery | Supabase](https://www.nuget.org/packages/Supabase)
- [GitHub | supabase-community/supabase-csharp](https://github.com/supabase-community/supabase-csharp)
- [C# API Reference | Supabase Docs](https://supabase.com/docs/reference/csharp)
