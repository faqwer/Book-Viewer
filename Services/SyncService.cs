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
    Offline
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

    public static string DeviceName =>
        Environment.MachineName;


    public event Action? StateChanged;

    // 원격 위치가 로컬보다 새롭다. 적용할지(자동 / 배너)는 UI가 정한다
    public event Action<Book, ProgressRow>? RemoteProgressArrived;

    // 책이 추가 · 제거되었거나 북마크가 바뀌었다 → 목록을 다시 그려야 한다
    public event Action? LibraryChanged;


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

        SetState(SyncState.SignedOut, "");
    }


    private void OnSignedIn()
    {
        string userId =
            _api.Session?.UserId ?? "";

        // 다른 계정으로 로그인했다면 이전 계정의 RemoteId는 의미가 없다
        if (!string.IsNullOrEmpty(_library.SyncUserId) &&
            _library.SyncUserId != userId)
        {
            Unlink();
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


    private void Unlink()
    {
        _library.PendingBookDeletions.Clear();

        foreach (Book book in _library.Books)
        {
            book.RemoteId = "";
            book.UploadedHash = "";
            book.PositionPushedAt = default;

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
        (_library.PendingBookDeletions.Count > 0 ||
         _library.Books.Any(b =>
             string.IsNullOrEmpty(b.RemoteId) ||
             b.ContentHash != b.UploadedHash ||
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

    private async Task PullAsync()
    {
        await EnsureHashesAsync();

        List<BookRow> books =
            await _api.SelectAsync<BookRow>(
                "books",
                "select=id,title,content_hash,text_length,storage_path,uploaded_hash,deleted_at");

        List<ProgressRow> progress =
            await _api.SelectAsync<ProgressRow>(
                "progress",
                "select=book_id,position,text_length,device,updated_at");

        List<BookmarkRow> bookmarks =
            await _api.SelectAsync<BookmarkRow>(
                "bookmarks",
                "select=id,book_id,title,position,deleted_at,created_at,updated_at");

        bool libraryChanged =
            await MergeBooksAsync(books);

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
        List<BookRow> rows)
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
                    // 대시보드에서 직접 지운 경우 등 — 다시 연결되도록 끊어 둔다
                    book.RemoteId = "";
                    book.UploadedHash = "";
                    book.PositionPushedAt = default;

                    book.Bookmarks.RemoveAll(x => x.Deleted);

                    foreach (Bookmark bookmark in book.Bookmarks)
                    {
                        bookmark.PendingPush = true;
                    }

                    continue;
                }

                if (row.DeletedAt != null)
                {
                    // 다른 기기에서 서재에서 제거함
                    _library.Books.Remove(book);
                    changed = true;
                    continue;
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
                rows.FirstOrDefault(x =>
                    x.DeletedAt == null &&
                    x.ContentHash == book.ContentHash &&
                    !_library.Books.Any(b => b.RemoteId == x.Id));

            if (match != null)
            {
                Link(book, match.Id);
                book.UploadedHash = match.UploadedHash ?? "";
            }
        }

        // 다른 기기에서 추가한 책을 이 PC에도 받아 둔다
        foreach (BookRow row in rows)
        {
            if (row.DeletedAt != null ||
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
                UploadedHash = row.UploadedHash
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

        await UploadContentAsync();

        await PushProgressAsync();

        await PushBookmarksAsync();

        _saveLibrary();
    }


    private async Task PushDeletionsAsync()
    {
        foreach (string id in _library.PendingBookDeletions.ToList())
        {
            await _api.UpdateAsync(
                "books",
                $"id=eq.{id}",
                new { deleted_at = Now(), updated_at = Now() });

            _library.PendingBookDeletions.Remove(id);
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

            string? existing =
                await FindRemoteByHashAsync(book.ContentHash);

            if (existing == null)
            {
                string id = Guid.NewGuid().ToString();

                try
                {
                    await _api.InsertAsync(
                        "books",
                        new BookRow
                        {
                            Id = id,
                            Title = book.Title,
                            ContentHash = book.ContentHash,
                            TextLength = book.TextLength
                        });

                    existing = id;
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


    private async Task<string?> FindRemoteByHashAsync(string hash)
    {
        List<BookRow> rows =
            await _api.SelectAsync<BookRow>(
                "books",
                $"select=id,uploaded_hash&content_hash=eq.{hash}&deleted_at=is.null");

        return rows.FirstOrDefault()?.Id;
    }


    // 새로 연결된 책은 위치 · 북마크를 전부 다시 올린다
    private static void Link(
        Book book,
        string remoteId)
    {
        book.RemoteId = remoteId;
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
            if (string.IsNullOrEmpty(book.RemoteId) ||
                string.IsNullOrEmpty(book.ContentHash) ||
                book.ContentHash == book.UploadedHash)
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
