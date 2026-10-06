using System.IO;
using System.Net;
using System.Net.Http;
using Book_Viewer.Models;

namespace Book_Viewer.Services;

public enum SyncState
{
    // SupabaseConfig가 비어 있음 — 동기화 기능 자체가 없는 것처럼 동작
    NotConfigured,

    SignedOut,

    Syncing,

    Synced,

    // 네트워크 실패 등. 로컬은 지금과 똑같이 동작하고 다음 기회에 다시 시도한다
    Offline,

    // 로그인은 됐지만 마스터 계정이 아직 가입을 승인하지 않았다 (또는 거절했다)
    PendingApproval
}


// 원칙 (docs/SYNC-PLAN.md 2-7)
// - library.json이 단일 진실 공급원이다. 클라우드는 복제본이다.
// - 네트워크 · 인증 실패는 전부 삼키고 상태만 바꾼다. MessageBox를 띄우지 않는다.
// - UI를 직접 만지지 않는다. 이벤트로만 알린다.
//
// 스레드: 모든 메서드는 UI 스레드에서 호출되고, await 뒤에도 UI 스레드로 돌아온다
// (WPF SynchronizationContext). 그래서 LibraryData를 잠금 없이 만진다.
// 파일 읽기 · 해시처럼 무거운 일만 Task.Run으로 보낸다.
public sealed class SyncService
{
    private readonly LibraryData _library;

    private readonly Action _saveLibrary;

    private readonly SupabaseService _api = new();

    private Task? _running;

    private bool _rerun;

    private bool _rerunWithPull;

    // 마지막 pull에서 받은 내 서재 (shelf.removed_at이 비어 있는 book_id)
    private readonly HashSet<string> _shelfLive = new();

    // pull을 한 번이라도 해서 _shelfLive를 믿을 수 있는지
    private bool _shelfKnown;

    private List<BookRow> _catalog = new();

    private string _catalogSignature = "";

    private readonly Dictionary<string, string> _memberEmails = new();


    public SyncService(
        LibraryData library,
        Action saveLibrary)
    {
        _library = library;
        _saveLibrary = saveLibrary;
    }


    public SyncState State { get; private set; } =
        SyncState.NotConfigured;

    public string StatusMessage { get; private set; } = "";

    public DateTime LastSyncedAt { get; private set; }

    public string Email =>
        _api.Session?.Email ?? "";

    public bool IsSignedIn =>
        _api.IsSignedIn;

    public string UserId =>
        _api.Session?.UserId ?? "";

    // 가입 승인 권한
    public bool IsMaster { get; private set; }

    // 도서관 — 공개된 책 (올라간 본문이 있는 것만)
    public IReadOnlyList<BookRow> Catalog =>
        _catalog;

    public static string DeviceName =>
        Environment.MachineName;


    public event Action? StateChanged;

    // 원격 위치가 로컬보다 새롭다. 적용할지(자동 / 배너)는 UI가 정한다
    public event Action<Book, ProgressRow>? RemoteProgressArrived;

    // 책이 추가 · 제거되었거나 북마크가 바뀌었다 → 목록을 다시 그려야 한다
    public event Action? LibraryChanged;

    // 도서관 목록이 바뀌었다
    public event Action? CatalogChanged;


    // Postgres timestamptz는 마이크로초까지만 저장한다.
    // 밀리초로 잘라 두면 왕복 후에도 값이 정확히 같아 에코를 판별할 수 있다.
    public static DateTime Now()
    {
        DateTime now = DateTime.UtcNow;

        return new DateTime(
            now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond,
            DateTimeKind.Utc);
    }


    private static readonly TimeSpan Tolerance =
        TimeSpan.FromMilliseconds(1);


    // =========================================================
    // LIFECYCLE
    // =========================================================

    public void Start()
    {
        Migrate();

        if (!SupabaseConfig.IsConfigured)
        {
            SetState(SyncState.NotConfigured, "");
            return;
        }

        if (_api.RestoreSession())
        {
            _ = SyncAsync();
        }
        else
        {
            SetState(SyncState.SignedOut, "");
        }
    }


    public async Task SignInAsync(
        string email,
        string password)
    {
        await _api.SignInAsync(email, password);

        OnSignedIn();
    }


    // false = 확인 메일 대기
    public async Task<bool> SignUpAsync(
        string email,
        string password)
    {
        bool signedIn =
            await _api.SignUpAsync(email, password);

        if (signedIn)
        {
            OnSignedIn();
        }

        return signedIn;
    }


    // 로그아웃해도 로컬 서재는 그대로 둔다
    public async Task SignOutAsync()
    {
        await _api.SignOutAsync();

        ForgetAccount();

        SetState(SyncState.SignedOut, "");
    }


    private void ForgetAccount()
    {
        IsMaster = false;

        _shelfLive.Clear();
        _shelfKnown = false;
        _memberEmails.Clear();

        SetCatalog(new List<BookRow>());
    }


    private void OnSignedIn()
    {
        string userId =
            _api.Session?.UserId ?? "";

        ForgetAccount();

        // 다른 계정으로 로그인했다면 이전 계정의 RemoteId는 의미가 없다
        if (!string.IsNullOrEmpty(_library.SyncUserId) &&
            _library.SyncUserId != userId)
        {
            Unlink();

            LibraryChanged?.Invoke();
        }

        _library.SyncUserId = userId;

        _saveLibrary();

        _ = SyncAsync();
    }


    // 이전 버전 데이터를 동기화 가능한 모양으로 채운다
    private void Migrate()
    {
        foreach (Book book in _library.Books)
        {
            if (book.PositionUpdatedAt == default &&
                book.LastReadTime != default)
            {
                book.PositionUpdatedAt =
                    book.LastReadTime.ToUniversalTime();
            }

            foreach (Bookmark bookmark in book.Bookmarks)
            {
                if (string.IsNullOrEmpty(bookmark.RemoteId))
                {
                    bookmark.RemoteId = Guid.NewGuid().ToString();
                    bookmark.PendingPush = true;
                }

                if (bookmark.UpdatedAt == default)
                {
                    bookmark.UpdatedAt =
                        bookmark.CreatedAt == default
                            ? Now()
                            : bookmark.CreatedAt.ToUniversalTime();
                }
            }
        }
    }


    // 이전 계정에서 받아 온 사본은 그 계정의 서재다 — 새 계정의 책으로 다시 올리지 않는다.
    // 이 PC에 원본이 있는 책만 남겨 새 계정에 연결한다.
    private void Unlink()
    {
        _library.PendingBookDeletions.Clear();

        _library.Books.RemoveAll(
            x => BookContentService.IsCloudCopy(x.FilePath));

        foreach (Book book in _library.Books)
        {
            book.RemoteId = "";
            book.UploadedHash = "";
            book.PositionPushedAt = default;
            book.OwnerId = "";
            book.IsPublic = false;

            book.Bookmarks.RemoveAll(x => x.Deleted);

            foreach (Bookmark bookmark in book.Bookmarks)
            {
                bookmark.RemoteId = Guid.NewGuid().ToString();
                bookmark.PendingPush = true;
            }
        }
    }


    // =========================================================
    // LOCAL CHANGE HOOKS (MainWindow가 호출)
    // =========================================================

    // 지금 화면에 띄운 문자열로 해시를 갱신한다. 파일이 바뀌었으면 다음 push에서 재업로드된다.
    // 로그인 전이라도 계산해 둔다 (수 ms). 앱 시작 직후 세션 복원보다
    // 책 복원이 먼저 일어나므로, 여기서 거르면 바뀐 파일을 놓친다.
    public void OnBookOpened(
        Book book,
        string text)
    {
        if (!SupabaseConfig.IsConfigured)
            return;

        book.ContentHash =
            BookContentService.Hash(text);
    }


    public void OnBookRemoved(Book book)
    {
        if (!string.IsNullOrEmpty(book.RemoteId))
        {
            _library.PendingBookDeletions.Add(book.RemoteId);
        }
    }


    public Bookmark CreateBookmark(
        string title,
        int position)
    {
        DateTime now = Now();

        return new Bookmark
        {
            Title = title,
            Position = position,
            CreatedAt = DateTime.Now,
            RemoteId = Guid.NewGuid().ToString(),
            UpdatedAt = now,
            PendingPush = true
        };
    }


    public void DeleteBookmark(
        Book book,
        Bookmark bookmark)
    {
        // 로그인하지 않은 상태에서 한 번도 올라간 적 없는 북마크라면
        // 클라우드가 모르는 존재이므로 그냥 지운다
        if (!IsSignedIn && bookmark.PendingPush)
        {
            book.Bookmarks.Remove(bookmark);
            return;
        }

        bookmark.Deleted = true;
        bookmark.UpdatedAt = Now();
        bookmark.PendingPush = true;
    }


    public bool HasPendingPush =>
        IsSignedIn &&
        State != SyncState.PendingApproval &&
        (_library.PendingBookDeletions.Count > 0 ||
         _library.Books.Any(b =>
             string.IsNullOrEmpty(b.RemoteId) ||
             (IsMine(b) && b.ContentHash != b.UploadedHash) ||
             b.PositionUpdatedAt != b.PositionPushedAt ||
             b.Bookmarks.Any(x => x.PendingPush)));


    // =========================================================
    // SYNC
    // =========================================================

    // 겹쳐 호출되면 지금 도는 것이 끝난 뒤 한 번 더 돈다
    public Task SyncAsync(bool pull = true)
    {
        if (!IsSignedIn)
            return Task.CompletedTask;

        // RunAsync가 첫 await 전에 끝나 버려도 갇히지 않도록 IsCompleted로 판단한다
        if (_running is { IsCompleted: false })
        {
            _rerun = true;
            _rerunWithPull |= pull;
            return _running;
        }

        _running = RunAsync(pull);

        return _running;
    }


    private async Task RunAsync(bool pull)
    {
        try
        {
            do
            {
                _rerun = false;

                SetState(SyncState.Syncing, "동기화 중…");

                string? waiting =
                    await CheckMembershipAsync();

                if (waiting != null)
                {
                    SetState(SyncState.PendingApproval, waiting);
                    return;
                }

                if (pull)
                {
                    await PullAsync();
                }

                await PushAsync();

                pull = _rerunWithPull;
                _rerunWithPull = false;

                LastSyncedAt = DateTime.Now;
            }
            while (_rerun);

            SetState(
                SyncState.Synced,
                $"동기화됨 · {LastSyncedAt:HH:mm}");
        }
        catch (SessionExpiredException)
        {
            SetState(SyncState.SignedOut, "로그인이 만료되었습니다. 다시 로그인해 주세요.");
        }
        catch (Exception ex)
        {
            SetState(SyncState.Offline, Describe(ex));
        }
        finally
        {
            _rerun = false;
            _rerunWithPull = false;
        }
    }


    public static string Describe(Exception ex)
    {
        return ex switch
        {
            SupabaseException { Code: "invalid_credentials" } =>
                "이메일 또는 비밀번호가 올바르지 않습니다.",

            SupabaseException { Code: "email_not_confirmed" } =>
                "이메일 인증이 아직 완료되지 않았습니다. 받은 메일의 링크를 눌러 주세요.",

            SupabaseException { Code: "user_already_exists" } =>
                "이미 가입된 이메일입니다.",

            SupabaseException { Code: "weak_password" } =>
                "비밀번호가 너무 짧습니다 (6자 이상).",

            SupabaseException s =>
                $"서버 오류: {s.Message}",

            HttpRequestException or TaskCanceledException =>
                "오프라인 — 연결되면 다시 동기화합니다.",

            _ =>
                ex.Message
        };
    }


    private void SetState(
        SyncState state,
        string message)
    {
        State = state;
        StatusMessage = message;

        StateChanged?.Invoke();
    }


    // =========================================================
    // PULL
    // =========================================================

    // =========================================================
    // MEMBERSHIP
    // =========================================================

    // 승인되었으면 null, 아니면 보여 줄 문구
    private async Task<string?> CheckMembershipAsync()
    {
        List<MemberRow> rows =
            await _api.SelectAsync<MemberRow>(
                "members",
                "select=user_id,email,status,is_master");

        _memberEmails.Clear();

        foreach (MemberRow row in rows)
        {
            _memberEmails[row.UserId] = row.Email;
        }

        MemberRow? me =
            rows.FirstOrDefault(x => x.UserId == UserId);

        IsMaster =
            me is { IsMaster: true, Status: "approved" };

        return me?.Status switch
        {
            "approved" => null,
            "rejected" => "가입이 승인되지 않았습니다. 마스터 계정에 문의해 주세요.",
            _ => "가입 승인 대기 중 — 마스터 계정이 승인하면 서재와 도서관이 열립니다."
        };
    }


    // 마스터만 쓴다. 마스터 자신을 뺀 가입자 전부
    public async Task<List<MemberRow>> GetMembersAsync()
    {
        return await _api.SelectAsync<MemberRow>(
            "members",
            "select=user_id,email,status,is_master,created_at&is_master=eq.false&order=created_at.desc");
    }


    public async Task SetMemberStatusAsync(
        string userId,
        string status)
    {
        await _api.RpcAsync(
            "set_member_status",
            new
            {
                p_user_id = userId,
                p_status = status
            });
    }


    // 도서관에 표시할 "올린 사람"
    public string OwnerName(string userId)
    {
        if (userId == UserId)
            return "나";

        return _memberEmails.TryGetValue(userId, out string? email) &&
               !string.IsNullOrEmpty(email)
            ? email.Split('@')[0]
            : "";
    }


    public bool IsMine(Book book)
    {
        // 올린 사람을 아직 모르는 책(연결 전 · 이전 버전 데이터)은 이 PC에서 추가한 내 책이다
        return string.IsNullOrEmpty(book.OwnerId) ||
               book.OwnerId == UserId;
    }


    // =========================================================
    // LIBRARY (도서관)
    // =========================================================

    // 도서관에서 내 서재로 가져온다. 본문은 이어지는 동기화가 받아 온다
    public async Task AddFromCatalogAsync(string bookId)
    {
        await _api.RpcAsync(
            "add_to_shelf",
            new { p_book_id = bookId });

        _library.PendingBookDeletions.Remove(bookId);

        _shelfLive.Add(bookId);

        await SyncAsync();
    }


    // 도서관에 공개 / 도서관에서 삭제 — 올린 사람만.
    // 내려도 이미 가져간 사람의 서재에는 남는다.
    public async Task SetPublicAsync(
        string bookId,
        bool isPublic)
    {
        string? orphan =
            await _api.RpcAsync<string>(
                "set_book_public",
                new
                {
                    p_book_id = bookId,
                    p_public = isPublic
                });

        await DeleteOrphanAsync(orphan);

        Book? book =
            FindByRemoteId(bookId);

        if (book != null)
        {
            book.IsPublic = isPublic;

            _saveLibrary();

            LibraryChanged?.Invoke();
        }

        await SyncAsync();
    }


    // 아무도 갖고 있지 않게 된 책의 본문. 실패해도 책 목록에는 영향이 없다
    private async Task DeleteOrphanAsync(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            await _api.DeleteObjectAsync(path);
        }
        catch (SupabaseException)
        {
        }
    }


    private void SetCatalog(List<BookRow> rows)
    {
        string signature =
            string.Join(
                "|",
                rows.Select(x => $"{x.Id}:{x.Title}:{x.UserId}"));

        _catalog = rows;

        if (signature == _catalogSignature)
            return;

        _catalogSignature = signature;

        CatalogChanged?.Invoke();
    }


    // =========================================================
    // PULL
    // =========================================================

    private async Task PullAsync()
    {
        await EnsureHashesAsync();

        // 내가 볼 수 있는 책 전부 — 내가 올린 것 · 도서관 · 내 서재
        List<BookRow> books =
            await _api.SelectAsync<BookRow>(
                "books",
                "select=id,user_id,is_public,title,content_hash,text_length,storage_path,uploaded_hash,deleted_at");

        List<ShelfRow> shelf =
            await _api.SelectAsync<ShelfRow>(
                "shelf",
                "select=book_id,removed_at");

        List<ProgressRow> progress =
            await _api.SelectAsync<ProgressRow>(
                "progress",
                "select=book_id,position,text_length,device,updated_at");

        List<BookmarkRow> bookmarks =
            await _api.SelectAsync<BookmarkRow>(
                "bookmarks",
                "select=id,book_id,title,position,deleted_at,created_at,updated_at");

        _shelfLive.Clear();

        foreach (ShelfRow row in shelf)
        {
            if (row.RemovedAt == null)
            {
                _shelfLive.Add(row.BookId);
            }
        }

        _shelfKnown = true;

        var removed =
            shelf
                .Where(x => x.RemovedAt != null)
                .Select(x => x.BookId)
                .ToHashSet();

        bool libraryChanged =
            await MergeBooksAsync(books, removed);

        SetCatalog(
            books
                .Where(x =>
                    x.IsPublic &&
                    x.DeletedAt == null &&
                    x.StoragePath != null &&
                    x.UploadedHash != null)
                .OrderBy(x => x.Title, StringComparer.CurrentCulture)
                .ToList());

        MergeProgress(progress);

        libraryChanged |=
            MergeBookmarks(bookmarks);

        _saveLibrary();

        if (libraryChanged)
        {
            LibraryChanged?.Invoke();
        }
    }


    private async Task<bool> MergeBooksAsync(
        List<BookRow> rows,
        HashSet<string> removedFromShelf)
    {
        bool changed = false;

        var byId =
            rows.ToDictionary(x => x.Id);

        foreach (Book book in _library.Books.ToList())
        {
            if (!string.IsNullOrEmpty(book.RemoteId))
            {
                if (!byId.TryGetValue(book.RemoteId, out BookRow? row))
                {
                    // 더는 볼 수 없는 책 (도서관에서 내려갔고 내 서재에도 없음 등).
                    // 받아 온 사본은 빼고, 이 PC에 원본이 있으면 내 책으로 다시 연결되게 끊어 둔다.
                    if (BookContentService.IsCloudCopy(book.FilePath))
                    {
                        _library.Books.Remove(book);
                        changed = true;
                        continue;
                    }

                    book.RemoteId = "";
                    book.OwnerId = "";
                    book.IsPublic = false;
                    book.UploadedHash = "";
                    book.PositionPushedAt = default;

                    book.Bookmarks.RemoveAll(x => x.Deleted);

                    foreach (Bookmark bookmark in book.Bookmarks)
                    {
                        bookmark.PendingPush = true;
                    }

                    continue;
                }

                // 다른 기기에서 서재에서 뺐다 (책이 아예 지워졌거나, 내 서재에서만 뺐거나)
                if (row.DeletedAt != null ||
                    removedFromShelf.Contains(row.Id) &&
                    !_shelfLive.Contains(row.Id))
                {
                    _library.Books.Remove(book);
                    changed = true;
                    continue;
                }

                if (book.OwnerId != row.UserId ||
                    book.IsPublic != row.IsPublic)
                {
                    book.OwnerId = row.UserId;
                    book.IsPublic = row.IsPublic;
                    changed = true;
                }

                // 원본 파일을 지웠거나 옮겼다 → 올려 둔 본문을 받아 클라우드 사본으로 바꾼다.
                // 위치 · 북마크는 같은 문자열의 인덱스라 그대로 맞는다.
                if (row.UploadedHash != null &&
                    row.StoragePath != null &&
                    await Task.Run(() => IsFileGone(book.FilePath)))
                {
                    string cloudPath =
                        BookContentService.CloudPath(row.Id);

                    if (await DownloadAsync(row, cloudPath))
                    {
                        book.FilePath = cloudPath;
                        book.ContentHash = row.UploadedHash;
                        book.UploadedHash = row.UploadedHash;
                        changed = true;
                    }

                    continue;
                }

                // 다른 기기가 새 화를 덧붙여 다시 올렸다 → 받아 둔 사본 갱신
                if (BookContentService.IsCloudCopy(book.FilePath) &&
                    row.UploadedHash != null &&
                    row.UploadedHash != book.ContentHash &&
                    row.StoragePath != null)
                {
                    if (await DownloadAsync(row, book.FilePath))
                    {
                        book.ContentHash = row.UploadedHash;
                        book.UploadedHash = row.UploadedHash;
                    }
                }

                continue;
            }

            // 아직 연결 안 된 책 — 같은 내용의 책이 클라우드에 있으면 그 id를 쓴다
            if (string.IsNullOrEmpty(book.ContentHash))
                continue;

            BookRow? match =
                PickByHash(
                    rows.Where(x =>
                        x.DeletedAt == null &&
                        x.ContentHash == book.ContentHash &&
                        !_library.Books.Any(b => b.RemoteId == x.Id)));

            if (match != null)
            {
                Link(book, match);
            }
        }

        // 다른 기기에서 추가했거나 도서관에서 가져온 책을 이 PC에도 받아 둔다
        foreach (BookRow row in rows)
        {
            if (row.DeletedAt != null ||
                !_shelfLive.Contains(row.Id) ||
                row.StoragePath == null ||
                row.UploadedHash == null ||
                _library.PendingBookDeletions.Contains(row.Id) ||
                _library.Books.Any(b => b.RemoteId == row.Id))
            {
                continue;
            }

            string path =
                BookContentService.CloudPath(row.Id);

            if (!await DownloadAsync(row, path))
                continue;

            _library.Books.Add(new Book
            {
                Title = row.Title,
                FilePath = path,
                LastReadTime = DateTime.Now,
                RemoteId = row.Id,
                ContentHash = row.UploadedHash,
                UploadedHash = row.UploadedHash,
                OwnerId = row.UserId,
                IsPublic = row.IsPublic
            });

            changed = true;
        }

        return changed;
    }


    private async Task<bool> DownloadAsync(
        BookRow row,
        string path)
    {
        try
        {
            byte[] bytes =
                await _api.DownloadAsync(row.StoragePath!);

            await Task.Run(() =>
            {
                Directory.CreateDirectory(
                    Path.GetDirectoryName(path)!);

                // 임시 파일 → 교체. 열려 있는 책을 반쯤 쓴 상태로 두지 않는다
                string temp = path + ".tmp";

                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, true);
            });

            return true;
        }
        catch (SupabaseException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }


    private void MergeProgress(
        List<ProgressRow> rows)
    {
        foreach (ProgressRow row in rows)
        {
            Book? book =
                FindByRemoteId(row.BookId);

            if (book == null)
                continue;

            if (row.UpdatedAt.UtcDateTime >
                book.PositionUpdatedAt + Tolerance)
            {
                RemoteProgressArrived?.Invoke(book, row);
            }
        }
    }


    // UI가 원격 위치를 받아들였을 때
    public static void AcceptRemoteProgress(
        Book book,
        ProgressRow row)
    {
        DateTime at = row.UpdatedAt.UtcDateTime;

        book.LastPosition = row.Position;
        book.PositionUpdatedAt = at;
        book.PositionPushedAt = at;
    }


    private bool MergeBookmarks(
        List<BookmarkRow> rows)
    {
        bool changed = false;

        foreach (BookmarkRow row in rows)
        {
            Book? book =
                FindByRemoteId(row.BookId);

            if (book == null)
                continue;

            Bookmark? local =
                book.Bookmarks.FirstOrDefault(x => x.RemoteId == row.Id);

            DateTime updatedAt = row.UpdatedAt.UtcDateTime;

            if (local == null)
            {
                // 로컬에 없고 삭제된 행 = 이미 반영된 삭제. 되살리지 않는다
                if (row.DeletedAt != null)
                    continue;

                book.Bookmarks.Add(new Bookmark
                {
                    Title = row.Title,
                    Position = row.Position,
                    CreatedAt = row.CreatedAt.LocalDateTime,
                    RemoteId = row.Id,
                    UpdatedAt = updatedAt
                });

                changed = true;
                continue;
            }

            // 로컬이 아직 못 올린 변경을 들고 있으면 그쪽이 이긴다 (곧 push된다)
            if (local.PendingPush ||
                updatedAt <= local.UpdatedAt + Tolerance)
            {
                continue;
            }

            if (row.DeletedAt != null)
            {
                book.Bookmarks.Remove(local);
            }
            else
            {
                local.Title = row.Title;
                local.Position = row.Position;
                local.UpdatedAt = updatedAt;
            }

            changed = true;
        }

        return changed;
    }


    // =========================================================
    // PUSH
    // =========================================================

    private async Task PushAsync()
    {
        await EnsureHashesAsync();

        await PushDeletionsAsync();

        await LinkNewBooksAsync();

        await EnsureShelfAsync();

        await UploadContentAsync();

        await PushProgressAsync();

        await PushBookmarksAsync();

        _saveLibrary();
    }


    private async Task PushDeletionsAsync()
    {
        // 내 서재에서만 뺀다. 아무도 갖고 있지 않게 되면 서버가 책을 지우고 본문 경로를 돌려준다
        foreach (string id in _library.PendingBookDeletions.ToList())
        {
            string? orphan =
                await _api.RpcAsync<string>(
                    "remove_from_shelf",
                    new { p_book_id = id });

            _library.PendingBookDeletions.Remove(id);

            _shelfLive.Remove(id);

            await DeleteOrphanAsync(orphan);
        }
    }


    private async Task LinkNewBooksAsync()
    {
        foreach (Book book in _library.Books.ToList())
        {
            if (!string.IsNullOrEmpty(book.RemoteId) ||
                string.IsNullOrEmpty(book.ContentHash))
            {
                continue;
            }

            BookRow? existing =
                await FindRemoteByHashAsync(book.ContentHash);

            if (existing == null)
            {
                string id = Guid.NewGuid().ToString();

                try
                {
                    // 올린 책은 서버 트리거가 내 서재에 넣는다. 공개는 사용자가 따로 고른다
                    await _api.InsertAsync(
                        "books",
                        new
                        {
                            id,
                            title = book.Title,
                            content_hash = book.ContentHash,
                            text_length = book.TextLength
                        });

                    existing = new BookRow
                    {
                        Id = id,
                        UserId = UserId
                    };

                    _shelfLive.Add(id);
                }
                catch (SupabaseException ex)
                    when (ex.Status == HttpStatusCode.Conflict)
                {
                    // 다른 기기가 같은 책을 방금 올렸다
                    existing =
                        await FindRemoteByHashAsync(book.ContentHash);

                    if (existing == null)
                        throw;
                }
            }

            Link(book, existing);
        }
    }


    private async Task<BookRow?> FindRemoteByHashAsync(string hash)
    {
        List<BookRow> rows =
            await _api.SelectAsync<BookRow>(
                "books",
                $"select=id,user_id,is_public,uploaded_hash&content_hash=eq.{hash}&deleted_at=is.null");

        return PickByHash(rows);
    }


    // 같은 내용이 여러 권이면 내가 올린 것 → 내 서재에 있는 것 → 도서관 순으로 고른다
    private BookRow? PickByHash(IEnumerable<BookRow> rows)
    {
        return rows
            .OrderBy(x =>
                x.UserId == UserId ? 0 :
                _shelfLive.Contains(x.Id) ? 1 : 2)
            .FirstOrDefault();
    }


    // 연결한 책이 내 서재에 없으면 넣는다 (도서관에 있는 책과 같은 파일을 이 PC에서 연 경우 등)
    private async Task EnsureShelfAsync()
    {
        if (!_shelfKnown)
            return;

        foreach (Book book in _library.Books.ToList())
        {
            if (string.IsNullOrEmpty(book.RemoteId) ||
                _shelfLive.Contains(book.RemoteId) ||
                _library.PendingBookDeletions.Contains(book.RemoteId))
            {
                continue;
            }

            try
            {
                await _api.RpcAsync(
                    "add_to_shelf",
                    new { p_book_id = book.RemoteId });

                _shelfLive.Add(book.RemoteId);
            }
            catch (SupabaseException)
            {
                // 그 사이 도서관에서 내려갔다 — 다음 pull이 연결을 정리한다.
                // 한 권 때문에 나머지 동기화를 멈추지 않는다.
            }
        }
    }


    // 새로 연결된 책은 위치 · 북마크를 전부 다시 올린다
    private static void Link(
        Book book,
        BookRow row)
    {
        book.RemoteId = row.Id;
        book.OwnerId = row.UserId;
        book.IsPublic = row.IsPublic;
        book.UploadedHash = row.UploadedHash ?? "";
        book.PositionPushedAt = default;

        foreach (Bookmark bookmark in book.Bookmarks)
        {
            bookmark.PendingPush = true;
        }
    }


    // 본문이 아직 안 올라갔거나 파일이 바뀐 책을 올린다.
    // 실패하면 재시도하지 않고 다음 동기화 때 다시 시도한다.
    private async Task UploadContentAsync()
    {
        string userId =
            _api.Session?.UserId ?? "";

        foreach (Book book in _library.Books.ToList())
        {
            // 다른 사람이 올린 책의 본문은 바꾸지 못한다
            if (string.IsNullOrEmpty(book.RemoteId) ||
                string.IsNullOrEmpty(book.ContentHash) ||
                book.ContentHash == book.UploadedHash ||
                !IsMine(book))
            {
                continue;
            }

            string filePath = book.FilePath;

            (string hash, int length, byte[] bytes)? content =
                await Task.Run(() =>
                {
                    try
                    {
                        if (!File.Exists(filePath))
                            return ((string, int, byte[])?)null;

                        string text =
                            BookContentService.ReadText(filePath);

                        return (BookContentService.Hash(text),
                                text.Length,
                                BookContentService.Encode(text));
                    }
                    catch
                    {
                        return null;
                    }
                });

            if (content == null)
                continue;

            (string hash, int length, byte[] bytes) = content.Value;

            string storagePath =
                $"{userId}/{book.RemoteId}.txt";

            await _api.UploadAsync(storagePath, bytes);

            await _api.UpdateAsync(
                "books",
                $"id=eq.{book.RemoteId}",
                new
                {
                    title = book.Title,
                    content_hash = hash,
                    text_length = length,
                    storage_path = storagePath,
                    uploaded_hash = hash,
                    updated_at = Now()
                });

            book.ContentHash = hash;
            book.UploadedHash = hash;
        }
    }


    private async Task PushProgressAsync()
    {
        foreach (Book book in _library.Books.ToList())
        {
            if (string.IsNullOrEmpty(book.RemoteId) ||
                book.PositionUpdatedAt == default ||
                book.PositionUpdatedAt == book.PositionPushedAt)
            {
                continue;
            }

            DateTime at = book.PositionUpdatedAt;

            await _api.RpcAsync(
                "save_progress",
                new
                {
                    p_book_id = book.RemoteId,
                    p_position = book.LastPosition,
                    p_text_length = book.TextLength,
                    p_device = DeviceName,
                    p_updated_at = at
                });

            book.PositionPushedAt = at;
        }
    }


    private async Task PushBookmarksAsync()
    {
        var pending =
            new List<(Book Book, Bookmark Bookmark, DateTime UpdatedAt)>();

        foreach (Book book in _library.Books)
        {
            if (string.IsNullOrEmpty(book.RemoteId))
                continue;

            foreach (Bookmark bookmark in book.Bookmarks)
            {
                if (bookmark.PendingPush)
                {
                    pending.Add((book, bookmark, bookmark.UpdatedAt));
                }
            }
        }

        if (pending.Count == 0)
            return;

        // 업서트는 모든 행이 같은 열을 가져야 하므로 deleted_at을 항상 보낸다
        var rows =
            pending
                .Select(x => new Dictionary<string, object?>
                {
                    ["id"] = x.Bookmark.RemoteId,
                    ["book_id"] = x.Book.RemoteId,
                    ["title"] = x.Bookmark.Title,
                    ["position"] = x.Bookmark.Position,
                    ["deleted_at"] = x.Bookmark.Deleted ? x.UpdatedAt : null,
                    ["created_at"] = x.Bookmark.CreatedAt.ToUniversalTime(),
                    ["updated_at"] = x.UpdatedAt
                })
                .ToList();

        await _api.UpsertAsync("bookmarks", rows);

        foreach ((Book book, Bookmark bookmark, DateTime updatedAt) in pending)
        {
            // 올리는 동안 또 바뀌었다면 다음 차례에 다시 올린다
            if (bookmark.UpdatedAt != updatedAt)
                continue;

            bookmark.PendingPush = false;

            // 클라우드에 tombstone이 남았으니 로컬 표시는 더 필요 없다
            if (bookmark.Deleted)
            {
                book.Bookmarks.Remove(bookmark);
            }
        }
    }


    // =========================================================
    // HELPERS
    // =========================================================

    // 열어 본 적 없는 책도 해시가 있어야 기기 간에 짝을 맞출 수 있다
    private async Task EnsureHashesAsync()
    {
        foreach (Book book in _library.Books.ToList())
        {
            if (!string.IsNullOrEmpty(book.ContentHash))
                continue;

            string filePath = book.FilePath;

            string? hash =
                await Task.Run(() =>
                {
                    try
                    {
                        return File.Exists(filePath)
                            ? BookContentService.Hash(
                                BookContentService.ReadText(filePath))
                            : null;
                    }
                    catch
                    {
                        return null;
                    }
                });

            if (hash != null)
            {
                book.ContentHash = hash;
            }
        }
    }


    // 원본이 정말 없어졌는지. 드라이브째 안 보이면(외장 드라이브를 뺐거나
    // 네트워크 드라이브가 끊김) 곧 돌아올 수 있으므로 없어진 것으로 치지 않는다.
    private static bool IsFileGone(string path)
    {
        try
        {
            string? root = Path.GetPathRoot(path);

            if (!string.IsNullOrEmpty(root) &&
                !Directory.Exists(root))
            {
                return false;
            }

            return !File.Exists(path);
        }
        catch
        {
            return false;
        }
    }


    private Book? FindByRemoteId(string remoteId)
    {
        return _library.Books.FirstOrDefault(
            x => x.RemoteId == remoteId);
    }
}
