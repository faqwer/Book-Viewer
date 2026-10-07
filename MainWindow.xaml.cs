using Book_Viewer.Models;
using Book_Viewer.Services;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Book_Viewer;

public partial class MainWindow : Window
{
    private const double MinLineSpacing = 0.8;
    private const double MaxLineSpacing = 2.5;
    private const double LineSpacingStep = 0.1;

    private readonly ReaderSettings _settings;

    private readonly LibraryData _library;

    // _library.Books와 같은 List 인스턴스를 가리킨다.
    // UI가 ListBoxItem.Tag + ReferenceEquals로 Book을 식별하므로
    // 별도 리스트로 복사하면 선택 로직이 조용히 깨진다.
    private readonly List<Book> _books;

    private Book? _currentBook;

    private bool _isInitializing = true;
    private bool _focusMode;
    private bool _darkMode;
    private bool _fullscreen;
    private bool _isRestoringPosition;
    private bool _isRestoringLibrary;

    private double _fontSize;
    private double _lineSpacing;

    private string _readerFontFamilySource = "Malgun Gothic";
    private double _baseLineSpacing = 1.0;
    private double _baseBaseline = 1.0;

    private readonly DispatcherTimer _librarySaveTimer = new();

    private readonly DispatcherTimer _settingsSaveTimer = new();

    private bool _themeReferencesBound;

    private WindowState _previousWindowState = WindowState.Normal;

    private readonly SyncService _sync;

    // 스크롤 · 북마크 이동 → 5초, 북마크 · 책 변경 → 1초 디바운스로 push
    private readonly DispatcherTimer _syncPushTimer = new();

    // 창이 활성 상태일 때 다른 기기의 변경을 주기적으로 받아 온다
    private readonly DispatcherTimer _syncPollTimer = new();

    // 책을 연 뒤 사용자가 직접 위치를 옮겼는지.
    // 옮기기 전이면 더 새로운 원격 위치로 조용히 복원하고,
    // 옮긴 뒤라면 화면을 튀게 하지 않고 배너로만 알린다.
    private bool _scrolledSinceOpen;

    // 마지막으로 사용자가 직접 페이지를 넘긴 시각.
    // ScrollChanged는 창 크기 · 레이아웃 · 복원으로도 발생하는데, 그런 스크롤까지
    // "이 기기에서 읽었다"로 기록하면 앱을 켜는 순간 다른 기기의 더 새로운 위치를
    // 옛 위치로 덮어쓴다. 이 시각 직후의 스크롤만 읽은 것으로 친다.
    private DateTime _lastUserScrollInput;

    private static readonly TimeSpan UserScrollWindow =
        TimeSpan.FromSeconds(1);

    private ProgressRow? _pendingRemoteProgress;

    private bool _closeAfterSync;

    // 시작할 때 이어 열 책의 원본이 없다. 로그인 세션이 살아난 뒤
    // 클라우드 사본을 받아 연다 (RestoreLastOpenedBook은 그보다 먼저 돈다)
    private Book? _restoreFromCloud;

    // 본문 찾기 결과. 책이 바뀌면 NovelText.Text 인스턴스가 바뀌므로
    // 결과를 만든 원문을 들고 있다가 다르면 다시 찾는다.
    private readonly List<int> _searchHits = new();
    private string _searchQuery = "";
    private string? _searchSource;
    private int _searchIndex = -1;

    // 결과 줄을 화면 위에서 이만큼 내려온 곳에 둔다 — 앞 문맥이 보이게
    private const double SearchRevealAt = 0.3;


    // =========================================================
    // CONSTRUCTOR
    // =========================================================

    public MainWindow()
    {
        _settings = SettingsService.Load();

        _library = LibraryService.Load();

        _books = _library.Books;

        _fontSize = Math.Clamp(
            _settings.FontSize,
            12,
            40);

        _lineSpacing = Math.Clamp(
            _settings.LineSpacing,
            MinLineSpacing,
            MaxLineSpacing);

        _darkMode = _settings.DarkMode;

        InitializeComponent();

        ApplySettings();

        // 목록 구성은 _isInitializing이 아직 true인 동안 생성자 안에서.
        // Loaded에서 하면 사이드바가 한 프레임 늦게 튀어나온다.
        BuildBookList();

        _librarySaveTimer.Interval =
            TimeSpan.FromSeconds(1);

        _librarySaveTimer.Tick +=
            LibrarySaveTimer_Tick;

        _settingsSaveTimer.Interval =
            TimeSpan.FromSeconds(1);

        _settingsSaveTimer.Tick +=
            SettingsSaveTimer_Tick;

        _sync = new SyncService(
            _library,
            SaveLibraryNow);

        _sync.StateChanged +=
            UpdateSyncUi;

        _sync.LibraryChanged +=
            Sync_LibraryChanged;

        _sync.CatalogChanged +=
            BuildCatalogList;

        _sync.RemoteProgressArrived +=
            Sync_RemoteProgressArrived;

        _syncPushTimer.Tick +=
            SyncPushTimer_Tick;

        _syncPollTimer.Interval =
            TimeSpan.FromSeconds(30);

        _syncPollTimer.Tick +=
            SyncPollTimer_Tick;

        _isInitializing = false;

        Closing += MainWindow_Closing;

        Activated += MainWindow_Activated;

        Loaded += MainWindow_Loaded;
    }


    private void MainWindow_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        // 본문 텍스트 + 스크롤 복원은 여기서.
        // RestoreBookPosition()은 측정이 끝난 TextBox를 필요로 한다.
        RestoreLastOpenedBook();

        NovelText.Focus();

        // 네트워크는 창이 뜬 뒤에 시작한다.
        // 생성자에서 하면 창이 뜨는 것 자체가 네트워크에 묶인다.
        _sync.Start();

        _syncPollTimer.Start();

        if (_restoreFromCloud != null)
        {
            _ = OpenFromCloudAsync(
                _restoreFromCloud,
                silent: true);

            _restoreFromCloud = null;
        }

        UpdateSyncUi();
    }


    private void RestoreLastOpenedBook()
    {
        string path =
            _library.LastOpenedFilePath;

        if (string.IsNullOrWhiteSpace(path))
            return;

        Book? book =
            _books.FirstOrDefault(
                x => string.Equals(
                    x.FilePath,
                    path,
                    StringComparison.OrdinalIgnoreCase));

        if (book != null &&
            !File.Exists(book.FilePath) &&
            !string.IsNullOrEmpty(book.RemoteId))
        {
            _restoreFromCloud = book;
            return;
        }

        if (book == null ||
            !File.Exists(book.FilePath))
        {
            // 조용히 포기하고 포인터만 비운다
            _library.LastOpenedFilePath = "";
            return;
        }

        _isRestoringLibrary = true;

        try
        {
            OpenExistingBook(
                book,
                silent: true);

            SelectCurrentBookInList();
        }
        finally
        {
            _isRestoringLibrary = false;
        }
    }


    // =========================================================
    // SETTINGS
    // =========================================================

    private void ApplySettings()
    {
        FontSizeText.Text =
            _fontSize.ToString("0");

        NovelText.FontSize =
            _fontSize;

        // 글꼴 고유 줄 간격을 기준값으로 잡아 둔다.
        // 배율 1.0이 곧 "글꼴 기본 모양"이 되므로 기존 화면이 그대로 유지된다.
        _readerFontFamilySource =
            NovelText.FontFamily.Source;

        _baseLineSpacing =
            NovelText.FontFamily.LineSpacing;

        _baseBaseline =
            NovelText.FontFamily.Baseline;

        if (_baseLineSpacing <= 0)
        {
            _baseLineSpacing = 1.0;
        }

        if (_baseBaseline <= 0)
        {
            _baseBaseline = _baseLineSpacing * 0.8;
        }

        ApplyLineSpacing();

        double opacity =
            Math.Clamp(
                _settings.Opacity,
                0.4,
                1.0);

        OpacitySlider.Value =
            opacity;

        ApplyWindowOpacity(opacity);

        AlwaysOnTopCheck.IsChecked =
            _settings.AlwaysOnTop;

        Topmost =
            _settings.AlwaysOnTop;

        if (_settings.WindowWidth >= MinWidth)
        {
            Width = _settings.WindowWidth;
        }

        if (_settings.WindowHeight >= MinHeight)
        {
            Height = _settings.WindowHeight;
        }

        ApplyTheme();

        EmptyState.Visibility =
            Visibility.Visible;
    }


    // 슬라이더 드래그·키 반복처럼 연속으로 들어오는 변경용.
    // 매번 동기로 파일을 쓰면 UI 스레드가 계속 붙잡힌다.
    private void ScheduleSettingsSave()
    {
        if (_isInitializing)
            return;

        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }


    private void SettingsSaveTimer_Tick(
        object? sender,
        EventArgs e)
    {
        SaveSettings();
    }


    private void SaveSettings()
    {
        if (_isInitializing)
            return;

        // 대기 중인 디바운스도 함께 취소한다
        _settingsSaveTimer.Stop();

        _settings.FontSize =
            _fontSize;

        _settings.LineSpacing =
            _lineSpacing;

        _settings.Opacity =
            Math.Clamp(
                OpacitySlider.Value,
                0.4,
                1.0);

        _settings.DarkMode =
            _darkMode;

        _settings.AlwaysOnTop =
            AlwaysOnTopCheck.IsChecked == true;

        if (WindowState == WindowState.Normal)
        {
            if (Width >= MinWidth)
                _settings.WindowWidth = Width;

            if (Height >= MinHeight)
                _settings.WindowHeight = Height;
        }

        SettingsService.Save(_settings);
    }


    // =========================================================
    // OPEN BOOK
    // =========================================================

    private void OpenBook_Click(
        object sender,
        RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "소설 열기",
            Filter =
                "텍스트 파일 (*.txt)|*.txt|" +
                "모든 파일 (*.*)|*.*",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
            return;

        OpenBookFromPath(dialog.FileName);
    }


    private void OpenBookFromPath(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                MessageBox.Show(
                    "파일을 찾을 수 없습니다.",
                    "BOOK VIEWER",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            string text =
                ReadTextFile(path);

            Book? existingBook =
                _books.FirstOrDefault(
                    x => string.Equals(
                        x.FilePath,
                        path,
                        StringComparison.OrdinalIgnoreCase));

            if (existingBook != null)
            {
                _currentBook =
                    existingBook;
            }
            else
            {
                _currentBook = new Book
                {
                    Title =
                        Path.GetFileNameWithoutExtension(path),

                    FilePath =
                        path,

                    LastPosition = 0,

                    LastReadTime =
                        DateTime.Now
                };

                _books.Add(_currentBook);

                AddBookToList(_currentBook);
            }

            ValidateBookPosition(
                _currentBook,
                text.Length);

            NovelText.Text =
                text;

            BookTitle.Text =
                _currentBook.Title;

            _currentBook.LastReadTime =
                DateTime.Now;

            EmptyState.Visibility =
                Visibility.Collapsed;

            RestoreBookPosition();

            UpdateFileStamp(
                _currentBook,
                path,
                text.Length);

            OnBookOpened(
                _currentBook,
                text);

            RefreshBookmarkList();

            SelectCurrentBookInList();

            SaveLibraryNow();

            NovelText.Focus();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"파일을 열 수 없습니다.\n\n{ex.Message}",
                "BOOK VIEWER",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }


    // 클라우드에 올리는 문자열과 반드시 같아야 하므로 한 곳에서만 정의한다
    private static string ReadTextFile(string path)
    {
        return BookContentService.ReadText(path);
    }


    // =========================================================
    // BOOK LIST
    // =========================================================

    // 목록 재구성은 사용자가 보던 순서를 뒤섞지 않도록 정렬하지 않는다.
    private void BuildBookList()
    {
        _isRestoringLibrary = true;

        try
        {
            BookList.Items.Clear();

            foreach (Book book in _books)
            {
                AddBookToList(book);
            }
        }
        finally
        {
            _isRestoringLibrary = false;
        }
    }


    private void AddBookToList(Book book)
    {
        bool fileExists = false;

        try
        {
            fileExists =
                File.Exists(book.FilePath);
        }
        catch
        {
            // 네트워크 경로 등에서 실패하면 "없음"으로 표시
        }

        string title =
            book.IsPublic
                ? $"{book.Title}  🌐"
                : book.Title;

        var item = new ListBoxItem
        {
            Content = !fileExists
                ? $"⚠ {title} (파일 없음)"
                : BookContentService.IsCloudCopy(book.FilePath)
                    ? $"☁ {title}"
                    : title,

            Tag = book,

            ToolTip = book.IsPublic
                ? $"{book.FilePath}\n도서관에 공개됨"
                : book.FilePath
        };

        if (!fileExists)
        {
            item.Opacity = 0.45;
        }

        var contextMenu =
            new ContextMenu();

        FillBookMenu(
            contextMenu,
            book);

        // 로그인 · 공개 상태가 목록을 그린 뒤에 바뀌어도 맞는 메뉴가 나오게 열 때마다 다시 채운다
        contextMenu.Opened +=
            (_, _) => FillBookMenu(contextMenu, book);

        item.ContextMenu =
            contextMenu;

        BookList.Items.Add(item);
    }


    private void FillBookMenu(
        ContextMenu contextMenu,
        Book book)
    {
        contextMenu.Items.Clear();

        // 도서관 공개는 내가 올린 책만. 아직 클라우드에 연결되지 않은 책은 동기화 뒤에.
        // 생성자의 첫 BuildBookList는 _sync를 만들기 전에 돈다 — 메뉴는 열 때 다시 채운다.
        if (_sync is { IsSignedIn: true } &&
            _sync.State != SyncState.PendingApproval &&
            _sync.IsMine(book))
        {
            var publishMenuItem =
                new MenuItem
                {
                    Header = book.IsPublic
                        ? "도서관에서 삭제"
                        : string.IsNullOrEmpty(book.RemoteId)
                            ? "도서관에 공개 (동기화 후 가능)"
                            : "도서관에 공개",

                    IsEnabled = !string.IsNullOrEmpty(book.RemoteId)
                };

            publishMenuItem.Click +=
                PublishBook_Click;

            contextMenu.Items.Add(
                publishMenuItem);
        }

        var removeMenuItem =
            new MenuItem
            {
                Header = "서재에서 빼기"
            };

        removeMenuItem.Click +=
            RemoveBook_Click;

        contextMenu.Items.Add(
            removeMenuItem);
    }


    private void SelectCurrentBookInList()
    {
        if (_currentBook == null)
            return;

        foreach (object obj in BookList.Items)
        {
            if (obj is ListBoxItem item &&
                item.Tag is Book book &&
                ReferenceEquals(book, _currentBook))
            {
                BookList.SelectedItem = item;
                item.BringIntoView();
                break;
            }
        }
    }


    private void BookList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        // Items.Add가 첫 항목을 current로 승격시켜
        // 여기까지 흘러들어올 수 있다. 운에 맡기지 않는다.
        if (_isRestoringLibrary)
            return;

        if (BookList.SelectedItem
            is not ListBoxItem item)
        {
            return;
        }

        if (item.Tag
            is not Book book)
        {
            return;
        }

        if (ReferenceEquals(book, _currentBook))
            return;

        OpenExistingBook(book);
    }


    // silent: 시작 시 자동 복원 경로. 창이 뜨기도 전에 모달이
    // 앞을 막지 않도록 실패를 조용히 삼킨다.
    private void OpenExistingBook(
        Book book,
        bool silent = false)
    {
        try
        {
            if (!File.Exists(book.FilePath))
            {
                // 클라우드에 올라간 책이면 사본을 받아 와서 연다
                if (!string.IsNullOrEmpty(book.RemoteId) &&
                    _sync.IsSignedIn)
                {
                    _ = OpenFromCloudAsync(
                        book,
                        silent);

                    return;
                }

                if (!silent)
                {
                    MessageBox.Show(
                        "원본 파일을 찾을 수 없습니다.",
                        "BOOK VIEWER",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }

                return;
            }

            string text =
                ReadTextFile(book.FilePath);

            ValidateBookPosition(
                book,
                text.Length);

            _currentBook =
                book;

            NovelText.Text =
                text;

            BookTitle.Text =
                book.Title;

            book.LastReadTime =
                DateTime.Now;

            EmptyState.Visibility =
                Visibility.Collapsed;

            RestoreBookPosition();

            UpdateFileStamp(
                book,
                book.FilePath,
                text.Length);

            OnBookOpened(
                book,
                text);

            RefreshBookmarkList();

            if (!silent)
            {
                SaveLibraryNow();
            }

            NovelText.Focus();
        }
        catch (Exception ex)
        {
            // "없음"뿐 아니라 접근 거부·잠김·네트워크 타임아웃으로도
            // 실패할 수 있으므로 여기도 동일하게 억제한다.
            if (!silent)
            {
                MessageBox.Show(
                    $"책을 열 수 없습니다.\n\n{ex.Message}",
                    "BOOK VIEWER",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }


    // 원본이 사라진 책: 동기화가 올려 둔 본문을 cloud 폴더에 받아
    // FilePath를 바꿔 준다 (SyncService.MergeBooksAsync). 그 뒤에 연다.
    private async Task OpenFromCloudAsync(
        Book book,
        bool silent)
    {
        Cursor previous = Cursor;
        Cursor = Cursors.Wait;

        try
        {
            await _sync.SyncAsync();
        }
        finally
        {
            Cursor = previous;
        }

        // 받는 사이에 서재에서 빠졌거나, 시작 복원 중에 다른 책을 열었다
        if (!_books.Contains(book) ||
            silent && _currentBook != null)
        {
            return;
        }

        if (File.Exists(book.FilePath))
        {
            OpenExistingBook(
                book,
                silent);

            SelectCurrentBookInList();
            return;
        }

        if (!silent)
        {
            MessageBox.Show(
                "원본 파일을 찾을 수 없고, 클라우드에서도 받지 못했습니다.\n\n" +
                "오프라인이거나, 원본이 있던 드라이브가 연결되어 있지 않거나, " +
                "아직 클라우드에 올라가지 않은 책일 수 있습니다.",
                "BOOK VIEWER",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }


    // =========================================================
    // POSITION VALIDATION
    // =========================================================

    private void UpdateFileStamp(
        Book book,
        string path,
        int textLength)
    {
        try
        {
            var info = new FileInfo(path);

            book.FileLength =
                info.Length;

            book.FileWriteTimeUtc =
                info.LastWriteTimeUtc;
        }
        catch
        {
        }

        book.TextLength =
            textLength;
    }


    // 원칙: 절대 0으로 되돌리지 않는다.
    private void ValidateBookPosition(
        Book book,
        int currentTextLength)
    {
        // 스탬프 없는 구버전 데이터 → 검증 생략, 그대로 신뢰
        if (book.TextLength <= 0)
            return;

        if (book.TextLength == currentTextLength)
            return;

        // txt 소설의 현실적인 변화는 대부분 뒤에 새 화가 붙는 것(append)이고,
        // 그 경우 앞쪽 오프셋은 그대로 정확하다. 파일이 짧아졌을 때만 잘라낸다.
        // 비례 재조정은 일부러 하지 않는다 — 그럴듯하지만 틀린 위치가
        // 정직한 clamp보다 더 헷갈린다.
        book.LastPosition =
            Math.Clamp(
                book.LastPosition,
                0,
                currentTextLength);

        foreach (Bookmark bookmark in book.Bookmarks)
        {
            bookmark.Position =
                Math.Clamp(
                    bookmark.Position,
                    0,
                    currentTextLength);
        }
    }


    // =========================================================
    // POSITION
    // =========================================================

    private void RestoreBookPosition()
    {
        if (_currentBook == null)
            return;

        if (string.IsNullOrEmpty(NovelText.Text))
        {
            PositionText.Text = "0%";
            BookProgress.Text = "";
            return;
        }

        int position =
            Math.Clamp(
                _currentBook.LastPosition,
                0,
                NovelText.Text.Length);

        _isRestoringPosition = true;

        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                try
                {
                    NovelText.UpdateLayout();

                    NovelText.SelectionStart =
                        position;

                    NovelText.SelectionLength =
                        0;

                    int line =
                        GetLineFromPosition(position);

                    if (line >= 0)
                    {
                        ScrollLineToTop(line);
                    }

                    // 여기서 UpdateLayout()을 한 번 더 부르면
                    // 127만 자 전체가 다시 배치된다. UpdateProgress()는
                    // LastPosition과 Text.Length만 읽으므로 레이아웃이 필요 없다.
                    UpdateProgress();
                }
                finally
                {
                    // 이 finally는 DispatcherPriority.Normal에서 도는데
                    // 이는 Render보다 높다. ScrollToLine이 유발한 배치 패스의
                    // ScrollChanged가 플래그 해제 뒤에 도착하면 방금 복원한
                    // 위치를 0으로 파괴하므로, 해제를 렌더 아래로 미룬다.
                    Dispatcher.BeginInvoke(
                        new Action(() =>
                            _isRestoringPosition = false),
                        DispatcherPriority.Background);
                }
            }));
    }


    // TextBox.ScrollToLine은 BringIntoView라 "보이게 할 만큼만" 스크롤한다.
    // 지금 화면보다 아래 줄로 가면 그 줄이 화면 맨 아래에 놓여, 화면 맨 위 글자
    // (= 위치의 정의)가 한 화면만큼 앞선다. 다른 기기에서 받은 위치나
    // 북마크로 갈 때 엉뚱한 곳이 보이던 원인. 그 줄을 정확히 맨 위에 둔다.
    //
    // below만큼 아래에 둘 수도 있다. ScrollToVerticalOffset은 다음 배치 때
    // 반영되어 그 전까지 VerticalOffset이 옛 값이므로, 한 번 더 스크롤해
    // 내리면 옛 위치 기준으로 덮어쓴다. 반드시 한 번에 계산한다.
    private void ScrollLineToTop(
        int line,
        double below = 0)
    {
        Rect rect =
            NovelText.GetRectFromCharacterIndex(
                NovelText.GetCharacterIndexFromLineIndex(line));

        if (rect.IsEmpty ||
            NovelText.Template?.FindName("PART_ContentHost", NovelText)
                is not ScrollViewer host)
        {
            NovelText.ScrollToLine(line);
            return;
        }

        double viewportTop =
            host.TranslatePoint(new Point(0, 0), NovelText).Y;

        NovelText.ScrollToVerticalOffset(
            Math.Max(
                0,
                NovelText.VerticalOffset + rect.Top - viewportTop - below));
    }


    private int GetLineFromPosition(
        int position)
    {
        if (string.IsNullOrEmpty(
                NovelText.Text))
        {
            return 0;
        }

        position =
            Math.Clamp(
                position,
                0,
                NovelText.Text.Length);

        return NovelText.GetLineIndexFromCharacterIndex(
            position);
    }


    private void NovelText_ScrollChanged(
        object sender,
        ScrollChangedEventArgs e)
    {
        UpdateSearchMark();

        if (_currentBook == null)
            return;

        if (_isRestoringPosition)
            return;

        SaveCurrentPosition();
    }


    // 집중모드(세로 Margin) · 전체화면(타이틀바 접힘) · 최대화 · 창 크기 조절은
    // 전부 NovelText의 크기를 바꾼다. WPF는 스크롤 오프셋을 픽셀로 유지하므로
    // 그대로 두면 "화면 맨 위 글자"가 달라지고, 그 레이아웃이 일으킨
    // ScrollChanged가 틀어진 위치를 LastPosition에 덮어쓴다.
    //
    // 레이아웃 패스는 SizeChanged를 LayoutUpdated(→ ScrollChanged)보다 먼저
    // 발생시킨다. 여기서 복원을 걸면 플래그가 먼저 서서 덮어쓰기가 막히고,
    // LastPosition은 크기 변경 직전의 값 그대로 남는다.
    // 토글마다 감싸지 않고 여기 한 곳에서 처리해야 타이틀바 더블클릭처럼
    // WindowChrome이 직접 처리하는 경로까지 빠짐없이 덮는다.
    private void NovelText_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (_currentBook == null)
            return;

        RestoreBookPosition();
    }


    // 페이지 이동은 전부 PageDown/PageUp/LineDown과 마우스 휠인데
    // 이들은 스크롤만 하고 캐럿을 움직이지 않는다. NovelText는 읽기 전용이라
    // 캐럿이 0에 눌러앉으므로 SelectionStart를 읽으면 안 된다.
    // "화면 맨 위 글자"가 유일하게 올바른 기준이다.
    private int GetTopVisiblePosition()
    {
        if (string.IsNullOrEmpty(NovelText.Text))
            return 0;

        int firstLine =
            NovelText.GetFirstVisibleLineIndex();

        if (firstLine < 0)
            firstLine = 0;

        int position =
            NovelText.GetCharacterIndexFromLineIndex(
                firstLine);

        return Math.Clamp(
            position,
            0,
            NovelText.Text.Length);
    }


    private void SaveCurrentPosition()
    {
        if (_currentBook == null)
            return;

        int position =
            GetTopVisiblePosition();

        // 글꼴 변경 · 종료 · 창 크기 · 레이아웃 같은 경로도 여기를 지나간다.
        // 사용자가 직접 넘겨서 위치가 바뀐 경우만 "이 기기에서 읽었다"로 기록해야
        // 다른 기기의 더 새로운 위치를 괜히 덮어쓰지 않는다.
        if (position != _currentBook.LastPosition &&
            IsUserScrolling())
        {
            _currentBook.PositionUpdatedAt =
                SyncService.Now();

            _scrolledSinceOpen = true;

            ScheduleSyncPush(TimeSpan.FromSeconds(5));
        }

        _currentBook.LastPosition =
            position;

        _currentBook.LastReadTime =
            DateTime.Now;

        UpdateProgress();

        ScheduleLibrarySave();
    }


    private void MarkUserScrollInput()
    {
        _lastUserScrollInput =
            DateTime.UtcNow;
    }


    private bool IsUserScrolling()
    {
        return DateTime.UtcNow - _lastUserScrollInput <
               UserScrollWindow;
    }


    private void UpdateProgress()
    {
        if (_currentBook == null)
            return;

        int total =
            NovelText.Text.Length;

        if (total <= 0)
        {
            PositionText.Text = "0%";
            BookProgress.Text = "";
            return;
        }

        double percent =
            (double)_currentBook.LastPosition /
            total *
            100.0;

        percent =
            Math.Clamp(
                percent,
                0,
                100);

        PositionText.Text =
            $"{percent:0}%";

        BookProgress.Text =
            $"읽기 진행률 {percent:0}%";
    }


    // =========================================================
    // BOOKMARK
    // =========================================================

    private void Bookmark_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentBook == null)
        {
            MessageBox.Show(
                "먼저 소설을 열어주세요.",
                "BOOK VIEWER",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            return;
        }

        // 위치 추적기와 반드시 같은 헬퍼를 써야
        // 토글 해제 비교(x.Position == position)가 계속 맞는다.
        int position =
            GetTopVisiblePosition();

        Bookmark? existingBookmark =
            _currentBook.Bookmarks.FirstOrDefault(
                x => !x.Deleted &&
                     x.Position == position);

        if (existingBookmark != null)
        {
            _sync.DeleteBookmark(
                _currentBook,
                existingBookmark);

            RefreshBookmarkList();

            SaveLibraryNow();

            ScheduleSyncPush(TimeSpan.FromSeconds(1));

            NovelText.Focus();

            return;
        }

        Bookmark bookmark =
            _sync.CreateBookmark(
                GetFirstVisibleSentence(position),
                position);

        _currentBook.Bookmarks.Add(
            bookmark);

        RefreshBookmarkList();

        SaveLibraryNow();

        ScheduleSyncPush(TimeSpan.FromSeconds(1));

        NovelText.Focus();
    }


    private string GetFirstVisibleSentence(
        int position)
    {
        if (string.IsNullOrWhiteSpace(
                NovelText.Text))
        {
            return "현재 위치";
        }

        position =
            Math.Clamp(
                position,
                0,
                NovelText.Text.Length);

        string text =
            NovelText.Text.Substring(position);

        int end = -1;

        char[] endings =
        {
            '.',
            '!',
            '?',
            '。',
            '！',
            '？'
        };

        foreach (char ending in endings)
        {
            int index =
                text.IndexOf(ending);

            if (index >= 0 &&
                (end < 0 || index < end))
            {
                end = index;
            }
        }

        string sentence;

        if (end >= 0)
        {
            sentence =
                text.Substring(
                    0,
                    end + 1);
        }
        else
        {
            sentence =
                text.Length > 60
                    ? text.Substring(0, 60)
                    : text;
        }

        sentence =
            sentence
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();

        if (sentence.Length > 50)
        {
            sentence =
                sentence.Substring(0, 50) +
                "...";
        }

        return string.IsNullOrWhiteSpace(sentence)
            ? "현재 위치"
            : sentence;
    }


    private void RefreshBookmarkList()
    {
        BookmarkList.Items.Clear();

        if (_currentBook == null)
            return;

        foreach (Bookmark bookmark in
                 _currentBook.Bookmarks
                     .Where(x => !x.Deleted)
                     .OrderBy(x => x.Position))
        {
            var textBlock = new TextBlock
            {
                Text =
                    $"🔖 {bookmark.Title}",

                TextWrapping =
                    TextWrapping.NoWrap,

                TextTrimming =
                    TextTrimming.CharacterEllipsis
            };

            // FindResource로 브러시를 박아 넣으면 테마가 바뀌어도
            // 그 항목만 옛 색으로 남는다. 참조로 걸어 자동으로 따라가게 한다.
            textBlock.SetResourceReference(
                TextBlock.ForegroundProperty,
                "ThemeTextSecondaryBrush");

            var item = new ListBoxItem
            {
                Content = textBlock,
                Tag = bookmark,
                HorizontalContentAlignment =
                    HorizontalAlignment.Stretch
            };

            var contextMenu =
                new ContextMenu();

            var deleteMenuItem =
                new MenuItem
                {
                    Header = "북마크 삭제"
                };

            deleteMenuItem.Click +=
                DeleteBookmark_Click;

            contextMenu.Items.Add(
                deleteMenuItem);

            item.ContextMenu =
                contextMenu;

            BookmarkList.Items.Add(item);
        }
    }


    // =========================================================
    // BOOKMARK SELECT
    // =========================================================

    private void BookmarkList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (BookmarkList.SelectedItem
            is not ListBoxItem item)
        {
            return;
        }

        if (item.Tag
            is not Bookmark bookmark)
        {
            return;
        }

        MoveToBookmark(bookmark);

        BookmarkList.SelectedItem = null;
    }


    private void MoveToBookmark(
        Bookmark bookmark)
    {
        if (string.IsNullOrEmpty(
                NovelText.Text))
        {
            return;
        }

        int position =
            Math.Clamp(
                bookmark.Position,
                0,
                NovelText.Text.Length);

        NovelText.UpdateLayout();

        NovelText.SelectionStart =
            position;

        NovelText.SelectionLength =
            0;

        int targetLine =
            GetLineFromPosition(position);

        if (targetLine >= 0)
        {
            ScrollLineToTop(targetLine);
        }

        NovelText.UpdateLayout();

        NovelText.SelectionStart =
            position;

        NovelText.SelectionLength =
            0;

        if (_currentBook != null)
        {
            _currentBook.LastPosition =
                position;

            _currentBook.LastReadTime =
                DateTime.Now;

            _currentBook.PositionUpdatedAt =
                SyncService.Now();

            _scrolledSinceOpen = true;

            HideRemoteBanner();

            ScheduleSyncPush(TimeSpan.FromSeconds(5));
        }

        UpdateProgress();

        ScheduleLibrarySave();

        NovelText.Focus();
    }


    // =========================================================
    // DELETE BOOKMARK
    // =========================================================

    private void DeleteBookmark_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentBook == null)
            return;

        if (sender is not MenuItem menuItem)
            return;

        if (menuItem.Parent
            is not ContextMenu contextMenu)
        {
            return;
        }

        if (contextMenu.PlacementTarget
            is not ListBoxItem item)
        {
            return;
        }

        if (item.Tag
            is not Bookmark bookmark)
        {
            return;
        }

        _sync.DeleteBookmark(
            _currentBook,
            bookmark);

        RefreshBookmarkList();

        SaveLibraryNow();

        ScheduleSyncPush(TimeSpan.FromSeconds(1));

        NovelText.Focus();
    }


    // =========================================================
    // REMOVE BOOK
    // =========================================================

    private void RemoveBook_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuItem menuItem)
            return;

        if (menuItem.Parent
            is not ContextMenu contextMenu)
        {
            return;
        }

        if (contextMenu.PlacementTarget
            is not ListBoxItem item)
        {
            return;
        }

        if (item.Tag
            is not Book book)
        {
            return;
        }

        // 북마크 삭제와 달리 확인을 받는다.
        // 로그인 전이면 그 책의 북마크 전부 + 읽던 위치를 함께 버린다.
        string detail =
            _sync.IsSignedIn && !string.IsNullOrEmpty(book.RemoteId)
                ? "내 모든 기기의 서재에서 빠집니다.\n" +
                  "도서관과 다른 사람의 서재에는 영향이 없습니다.\n"
                : "이 책의 북마크와 읽던 위치가 함께 삭제됩니다.\n";

        MessageBoxResult result =
            MessageBox.Show(
                $"'{book.Title}'을(를) 서재에서 뺄까요?\n\n" +
                detail +
                "원본 파일은 삭제되지 않습니다.",
                "BOOK VIEWER",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

        if (result != MessageBoxResult.OK)
            return;

        _sync.OnBookRemoved(book);

        _books.Remove(book);

        if (ReferenceEquals(book, _currentBook))
        {
            CloseCurrentBook();
        }

        BuildBookList();

        SelectCurrentBookInList();

        SaveLibraryNow();

        ScheduleSyncPush(TimeSpan.FromSeconds(1));

        NovelText.Focus();
    }


    private void CloseCurrentBook()
    {
        // ScrollChanged가 null 책에 쓰지 않도록 먼저 끊는다
        _currentBook = null;

        HideRemoteBanner();

        CloseSearch();

        NovelText.Text = "";

        BookTitle.Text = "책을 열어주세요";

        BookProgress.Text = "";

        PositionText.Text = "0%";

        BookmarkList.Items.Clear();

        EmptyState.Visibility =
            Visibility.Visible;

        _library.LastOpenedFilePath = "";
    }


    // =========================================================
    // LIBRARY SAVE
    // =========================================================

    // LastOpenedFilePath를 갱신하는 유일한 지점이라
    // 어떤 호출부도 포인터 갱신을 빠뜨릴 수 없다.
    private void SaveLibraryNow()
    {
        if (_isInitializing)
            return;

        // 대기 중인 디바운스도 함께 취소된다
        _librarySaveTimer.Stop();

        _library.LastOpenedFilePath =
            _currentBook?.FilePath ?? "";

        LibraryService.Save(_library);
    }


    // 트레일링 엣지 1초 디바운스
    private void ScheduleLibrarySave()
    {
        if (_isInitializing)
            return;

        _librarySaveTimer.Stop();
        _librarySaveTimer.Start();
    }


    private void LibrarySaveTimer_Tick(
        object? sender,
        EventArgs e)
    {
        SaveLibraryNow();
    }


    // =========================================================
    // FONT
    // =========================================================

    private void FontPlus_Click(
        object sender,
        RoutedEventArgs e)
    {
        ChangeFontSize(1);
    }


    private void FontMinus_Click(
        object sender,
        RoutedEventArgs e)
    {
        ChangeFontSize(-1);
    }


    private void ChangeFontSize(
        double amount)
    {
        double next =
            Math.Clamp(
                _fontSize + amount,
                12,
                40);

        if (next == _fontSize)
            return;

        // 글자 크기가 바뀌면 줄 배치가 통째로 달라진다.
        // 지금 보던 위치를 잡아 두고 재배치 후 그 자리로 되돌린다.
        SaveCurrentPosition();

        _fontSize = next;

        NovelText.FontSize =
            _fontSize;

        FontSizeText.Text =
            _fontSize.ToString("0");

        RestoreBookPosition();

        // Ctrl+휠·키 반복으로 연속 호출된다 → 디바운스
        ScheduleSettingsSave();

        NovelText.Focus();
    }


    // =========================================================
    // LINE SPACING
    // =========================================================

    // WPF TextBox에는 LineHeight가 없다. 줄 높이를 정하는 것은
    // FontFamily.LineSpacing인데, 이름으로 만든 FontFamily는 불변이라
    // ("명명된 FontFamily 개체는 수정할 수 없습니다") 값을 못 바꾼다.
    // 그래서 이름 없는 합성 글꼴을 만들어 실제 글꼴로 매핑하고
    // 거기에 간격을 지정한다.
    private void ApplyLineSpacing()
    {
        NovelText.FontFamily =
            IsDefaultLineSpacing()
                ? new FontFamily(_readerFontFamilySource)
                : BuildSpacedFontFamily();

        LineSpacingText.Text =
            _lineSpacing.ToString("0.0");
    }


    // 배율이 기본값이면 합성 글꼴을 거치지 않고 원본을 그대로 쓴다
    private bool IsDefaultLineSpacing()
    {
        return Math.Abs(_lineSpacing - 1.0) < 0.001;
    }


    private FontFamily BuildSpacedFontFamily()
    {
        // 기본 생성자로 만든 이름 없는 FontFamily만 수정할 수 있다
        var family = new FontFamily();

        family.FamilyMaps.Add(
            new FontFamilyMap
            {
                Unicode = "0000-10FFFF",
                Target = _readerFontFamilySource,
                Scale = 1.0
            });

        family.LineSpacing =
            _baseLineSpacing * _lineSpacing;

        // 베이스라인을 함께 늘려야 넓어진 줄 상자 안에서
        // 글자가 위로 쏠리지 않는다
        family.Baseline =
            _baseBaseline * _lineSpacing;

        return family;
    }


    private void LineSpacingPlus_Click(
        object sender,
        RoutedEventArgs e)
    {
        ChangeLineSpacing(LineSpacingStep);
    }


    private void LineSpacingMinus_Click(
        object sender,
        RoutedEventArgs e)
    {
        ChangeLineSpacing(-LineSpacingStep);
    }


    private void ChangeLineSpacing(
        double amount)
    {
        double next =
            Math.Round(
                Math.Clamp(
                    _lineSpacing + amount,
                    MinLineSpacing,
                    MaxLineSpacing),
                1);

        if (next == _lineSpacing)
            return;

        SaveCurrentPosition();

        _lineSpacing = next;

        ApplyLineSpacing();

        RestoreBookPosition();

        ScheduleSettingsSave();

        NovelText.Focus();
    }


    // =========================================================
    // OPACITY
    // =========================================================

    private void OpacitySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacitySlider == null)
            return;

        ApplyWindowOpacity(e.NewValue);

        // 드래그 중에는 초당 수십 번 들어온다 → 디바운스
        ScheduleSettingsSave();
    }


    // Window.Opacity가 데스크톱과 실제로 합성되려면
    // AllowsTransparency="True"가 필요하다 (MainWindow.xaml).
    // 이 값이 False면 창 내용이 창 자체의 검은 배경 쪽으로 섞여서
    // "투명"이 아니라 "어두워지는" 것처럼 보인다.
    // WS_EX_LAYERED를 직접 붙이는 우회는 통하지 않는다 —
    // WPF의 HwndTarget이 그 비트를 직접 관리하며 계속 지운다.
    private void ApplyWindowOpacity(double value)
    {
        Opacity =
            Math.Clamp(
                value,
                0.4,
                1.0);
    }


    // =========================================================
    // THEME
    // =========================================================

    private void Theme_Click(
        object sender,
        RoutedEventArgs e)
    {
        _darkMode =
            !_darkMode;

        ApplyTheme();

        SaveSettings();

        NovelText.Focus();
    }


    // 브러시 인스턴스를 재사용하며 Color만 바꾸는 방식은 쓸 수 없다.
    // WPF가 템플릿·스타일에서 쓰인 브러시를 Freeze 해 버려서
    // "읽기 전용 상태이므로 속성을 설정할 수 없습니다" 예외로 앱이 죽는다.
    //
    // 그래서 매번 새 브러시를 만들되, Resources 대입을 BeginInit/EndInit로
    // 한 묶음으로 처리한다. 대입마다 DynamicResource 참조(74개)를 다시
    // 해석하던 것이 묶음 끝에서 한 번만 돌게 된다.
    private static SolidColorBrush Frozen(string hex)
    {
        var brush =
            new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(hex));

        // 이후 수정하지 않으므로 얼려서 렌더링 부기 비용을 줄인다
        brush.Freeze();

        return brush;
    }


    private void SetTheme(
        string window,
        string panel,
        string panelSecondary,
        string border,
        string borderLight,
        string primary,
        string secondary,
        string tertiary,
        string muted,
        string disabled,
        string readerBackground,
        string readerText,
        string hover,
        string selected,
        string caret)
    {
        Resources.BeginInit();

        try
        {
            Resources["ThemeWindowBackgroundBrush"] = Frozen(window);
            Resources["ThemePanelBackgroundBrush"] = Frozen(panel);
            Resources["ThemePanelSecondaryBrush"] = Frozen(panelSecondary);
            Resources["ThemeBorderBrush"] = Frozen(border);
            Resources["ThemeBorderLightBrush"] = Frozen(borderLight);
            Resources["ThemeTitleBarBackgroundBrush"] = Frozen(window);
            Resources["ThemeTitleBarForegroundBrush"] = Frozen(primary);
            Resources["ThemeTitleBarHoverBrush"] = Frozen(hover);
            Resources["ThemeForegroundBrush"] = Frozen(primary);
            Resources["ThemeTextPrimaryBrush"] = Frozen(primary);
            Resources["ThemeTextSecondaryBrush"] = Frozen(secondary);
            Resources["ThemeTextTertiaryBrush"] = Frozen(tertiary);
            Resources["ThemeTextMutedBrush"] = Frozen(muted);
            Resources["ThemeTextDisabledBrush"] = Frozen(disabled);
            Resources["ThemeReaderBackgroundBrush"] = Frozen(readerBackground);
            Resources["ThemeReaderTextBrush"] = Frozen(readerText);
            Resources["ThemeButtonHoverBrush"] = Frozen(hover);
            Resources["ThemeButtonForegroundBrush"] = Frozen(primary);
            Resources["ThemeSelectedBrush"] = Frozen(selected);
            Resources["ThemeCardBackgroundBrush"] = Frozen(panelSecondary);
            Resources["ThemeBottomBarBackgroundBrush"] = Frozen(panel);
            Resources["ThemeCaretBrush"] = Frozen(caret);
        }
        finally
        {
            Resources.EndInit();
        }

        // Root의 배경과 캐럿 색만 XAML에 DynamicResource가 없어
        // 코드에서 연결해 준다. 한 번만 걸어 두면 이후 테마 교체는
        // DynamicResource가 알아서 따라간다.
        if (!_themeReferencesBound)
        {
            Root.SetResourceReference(
                Panel.BackgroundProperty,
                "ThemeWindowBackgroundBrush");

            NovelText.SetResourceReference(
                System.Windows.Controls.Primitives
                    .TextBoxBase.CaretBrushProperty,
                "ThemeCaretBrush");

            _themeReferencesBound = true;
        }
    }


    private void ApplyTheme()
    {
        if (_darkMode)
        {
            SetTheme(
                // 본문은 순백 · 순흑을 피한 따뜻한 색 — 대비 약 9:1 (기존 13:1은 오래 읽으면 눈이 시리다)
                window: "#1B1A18",
                panel: "#202020",
                panelSecondary: "#292929",
                border: "#303030",
                borderLight: "#383838",
                primary: "#EEEEEE",
                secondary: "#CCCCCC",
                tertiary: "#999999",
                muted: "#777777",
                disabled: "#555555",
                readerBackground: "#1B1A18",
                readerText: "#C2BDB3",
                hover: "#303030",
                selected: "#383838",
                caret: "#FFFFFF");
        }
        else
        {
            SetTheme(
                // 흰 종이 대신 미색 종이 — 대비 약 10:1, 눈부심이 덜하다
                window: "#F1E9D8",
                panel: "#FFFFFF",
                panelSecondary: "#F0F0F0",
                border: "#DDDDDD",
                borderLight: "#CCCCCC",
                primary: "#222222",
                secondary: "#444444",
                tertiary: "#666666",
                muted: "#888888",
                disabled: "#AAAAAA",
                readerBackground: "#F1E9D8",
                readerText: "#3D362C",
                hover: "#E5E5E5",
                selected: "#DCDCDC",
                caret: "#333333");
        }

        // 목록 항목들은 같은 브러시 인스턴스를 참조하므로
        // 위에서 Color가 바뀌는 순간 함께 갱신된다.
        // 예전처럼 항목을 순회하며 다시 칠할 필요가 없다.
    }


    // =========================================================
    // WINDOW BUTTONS
    // =========================================================

    private void MinimizeButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        WindowState =
            WindowState.Minimized;
    }


    private void MaximizeButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        ToggleMaximize();

        NovelText.Focus();
    }


    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowState =
                WindowState.Normal;

            MaximizeButton.Content =
                "□";
        }
        else
        {
            WindowState =
                WindowState.Maximized;

            MaximizeButton.Content =
                "❐";
        }
    }


    private void CloseButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        Close();
    }


    // =========================================================
    // FOCUS MODE
    // =========================================================

    private void FocusMode_Click(
        object sender,
        RoutedEventArgs e)
    {
        ToggleFocusMode();
    }


    // 폭에 관여하는 건 아무것도 건드리지 않는다.
    // MaxWidth · HorizontalAlignment · 좌우 Margin · 좌우 Padding이
    // 하나라도 바뀌면 소설 전체가 다시 줄바꿈된다.
    // 세로 값만 바꾸므로 줄바꿈은 그대로 재사용된다.
    private void ToggleFocusMode()
    {
        _focusMode =
            !_focusMode;

        if (_focusMode)
        {
            // 오버레이 패널이 떠 있으면 함께 닫는다
            LibraryPanel.Visibility =
                Visibility.Collapsed;

            SettingsPanel.Visibility =
                Visibility.Collapsed;

            TopBar.Visibility =
                Visibility.Collapsed;

            BottomBar.Visibility =
                Visibility.Collapsed;

            NovelText.Margin =
                new Thickness(0);

            NovelText.Padding =
                new Thickness(10, 30, 10, 30);
        }
        else
        {
            TopBar.Visibility =
                Visibility.Visible;

            BottomBar.Visibility =
                Visibility.Visible;

            NovelText.Margin =
                new Thickness(
                    0,
                    65,
                    0,
                    58);

            NovelText.Padding =
                new Thickness(
                    10,
                    20,
                    10,
                    20);
        }

        NovelText.Focus();
    }


    // =========================================================
    // FOCUS MODE CLICK
    // =========================================================

    private void ReaderArea_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (!_focusMode)
            return;

        ToggleFocusBottomBar();

        NovelText.Focus();

        e.Handled = true;
    }


    private void NovelText_PreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (!_focusMode)
            return;

        ToggleFocusBottomBar();
    }


    private void ToggleFocusBottomBar()
    {
        BottomBar.Visibility =
            BottomBar.Visibility ==
            Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
    }


    // =========================================================
    // SIDE PANELS (OVERLAY)
    // =========================================================

    // 패널은 ReaderArea 위에 겹쳐 있으므로 Visibility만 바꾼다.
    // ReaderArea의 크기가 그대로라 WPF가 NovelText를 다시 측정하지 않는다.
    private static void TogglePanel(UIElement panel)
    {
        panel.Visibility =
            panel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
    }


    private void Settings_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_focusMode)
            return;

        TogglePanel(SettingsPanel);

        // 둘이 겹쳐 화면을 다 가리지 않도록 반대쪽은 닫는다
        if (SettingsPanel.Visibility == Visibility.Visible)
        {
            LibraryPanel.Visibility =
                Visibility.Collapsed;

            _ = RefreshMembersAsync();
        }

        NovelText.Focus();
    }


    private void Library_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_focusMode)
            return;

        TogglePanel(LibraryPanel);

        if (LibraryPanel.Visibility == Visibility.Visible)
        {
            SettingsPanel.Visibility =
                Visibility.Collapsed;
        }

        NovelText.Focus();
    }


    // =========================================================
    // ALWAYS ON TOP
    // =========================================================

    private void AlwaysOnTop_Checked(
        object sender,
        RoutedEventArgs e)
    {
        Topmost = true;

        if (!_isInitializing)
            SaveSettings();
    }


    private void AlwaysOnTop_Unchecked(
        object sender,
        RoutedEventArgs e)
    {
        Topmost = false;

        if (!_isInitializing)
            SaveSettings();
    }


    // =========================================================
    // PAGE
    // =========================================================

    private void PreviousPage_Click(
        object sender,
        RoutedEventArgs e)
    {
        MarkUserScrollInput();

        NovelText.PageUp();

        NovelText.Focus();
    }


    private void NextPage_Click(
        object sender,
        RoutedEventArgs e)
    {
        MarkUserScrollInput();

        NovelText.PageDown();

        NovelText.Focus();
    }


    // =========================================================
    // MOUSE WHEEL
    // =========================================================

    private void NovelText_MouseWheel(
        object sender,
        MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            MarkUserScrollInput();
            return;
        }

        if (e.Delta > 0)
            ChangeFontSize(1);
        else
            ChangeFontSize(-1);

        e.Handled = true;
    }


    // =========================================================
    // SEARCH
    // =========================================================

    private void Search_Click(
        object sender,
        RoutedEventArgs e)
    {
        OpenSearch();
    }


    private void SearchNext_Click(
        object sender,
        RoutedEventArgs e)
    {
        MoveToSearchHit(1);
    }


    private void SearchPrev_Click(
        object sender,
        RoutedEventArgs e)
    {
        MoveToSearchHit(-1);
    }


    private void SearchClose_Click(
        object sender,
        RoutedEventArgs e)
    {
        CloseSearch();
        NovelText.Focus();
    }


    private void OpenSearch()
    {
        if (_currentBook == null)
            return;

        SearchBar.Visibility =
            Visibility.Visible;

        // 본문에서 끌어 선택한 글이 있으면 그걸 찾는다
        if (NovelText.SelectionLength is > 0 and <= 100)
        {
            SearchBox.Text =
                NovelText.SelectedText.Trim();
        }

        SearchBox.Focus();
        SearchBox.SelectAll();
    }


    private void CloseSearch()
    {
        SearchBar.Visibility =
            Visibility.Collapsed;

        _searchHits.Clear();
        _searchQuery = "";
        _searchSource = null;
        _searchIndex = -1;

        SearchCountText.Text = "";

        UpdateSearchMark();
    }


    // 지금 결과 자리에 반투명 사각형을 칠한다. 줄이 바뀌면 줄마다 하나씩.
    // 스크롤 · 창 크기 · 글꼴이 바뀌면 ScrollChanged에서 다시 그린다.
    private void UpdateSearchMark()
    {
        SearchMarkLayer.Children.Clear();

        if (_searchIndex < 0 ||
            _searchIndex >= _searchHits.Count ||
            !ReferenceEquals(_searchSource, NovelText.Text) ||
            NovelText.Template?.FindName("PART_ContentHost", NovelText)
                is not ScrollViewer host)
        {
            return;
        }

        double viewTop =
            host.TranslatePoint(new Point(0, 0), NovelText).Y;

        double viewBottom =
            viewTop + host.ViewportHeight;

        int start =
            _searchHits[_searchIndex];

        Rect line = Rect.Empty;

        for (int k = 0; k < _searchQuery.Length; k++)
        {
            Rect lead =
                NovelText.GetRectFromCharacterIndex(start + k);

            Rect trail =
                NovelText.GetRectFromCharacterIndex(start + k, true);

            if (lead.IsEmpty)
                continue;

            Rect glyph =
                !trail.IsEmpty && Math.Abs(trail.Top - lead.Top) < 1
                    ? Rect.Union(lead, trail)
                    : lead;

            if (!line.IsEmpty &&
                Math.Abs(glyph.Top - line.Top) < 1)
            {
                line.Union(glyph);
                continue;
            }

            AddSearchMark(line, viewTop, viewBottom);

            line = glyph;
        }

        AddSearchMark(line, viewTop, viewBottom);
    }


    private void AddSearchMark(
        Rect rect,
        double viewTop,
        double viewBottom)
    {
        if (rect.IsEmpty ||
            rect.Bottom <= viewTop ||
            rect.Top >= viewBottom)
        {
            return;
        }

        Point at =
            NovelText.TranslatePoint(
                rect.TopLeft,
                SearchMarkLayer);

        var mark =
            new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(2, rect.Width + 2),
                Height = rect.Height,
                RadiusX = 2,
                RadiusY = 2,
                Fill = SearchMarkBrush,
            };

        Canvas.SetLeft(mark, at.X - 1);
        Canvas.SetTop(mark, at.Y);

        SearchMarkLayer.Children.Add(mark);
    }


    private static readonly Brush SearchMarkBrush =
        CreateSearchMarkBrush();


    private static Brush CreateSearchMarkBrush()
    {
        // 웹과 같은 강조색. 글자 위에 덮으므로 반투명
        var brush =
            new SolidColorBrush(
                Color.FromArgb(0x80, 0xE0, 0xA0, 0x30));

        brush.Freeze();

        return brush;
    }


    private void SearchBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        // 결과는 Enter에서 새로 찾는다. 지난 결과 수가 남아 헷갈리지 않게 비운다
        if (SearchBox.Text.Trim() != _searchQuery)
            SearchCountText.Text = "";
    }


    private void SearchBox_PreviewKeyDown(
        object sender,
        KeyEventArgs e)
    {
        bool shift =
            Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (e.Key == Key.Enter ||
            e.Key == Key.F3)
        {
            MoveToSearchHit(shift ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSearch();
            NovelText.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.F &&
                 Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }


    // 검색어나 책이 바뀌었으면 다시 찾고, 지금 읽는 곳 바로 다음
    // (이전 방향이면 바로 앞) 결과로 갈 수 있게 _searchIndex를 맞춘다.
    private void RefreshSearchHits(
        int direction)
    {
        string query =
            SearchBox.Text.Trim();

        string text =
            NovelText.Text;

        if (query == _searchQuery &&
            ReferenceEquals(text, _searchSource))
        {
            return;
        }

        _searchHits.Clear();
        _searchQuery = query;
        _searchSource = text;
        _searchIndex = -1;

        if (query.Length == 0)
            return;

        int i =
            text.IndexOf(query, StringComparison.OrdinalIgnoreCase);

        while (i >= 0)
        {
            _searchHits.Add(i);

            i = i + query.Length < text.Length
                ? text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase)
                : -1;
        }

        if (_searchHits.Count == 0)
            return;

        int top =
            _currentBook?.LastPosition ?? 0;

        int next =
            _searchHits.FindIndex(h => h >= top);

        if (next < 0)
            next = _searchHits.Count;

        // MoveToSearchHit이 direction을 더하므로 한 칸 물려 둔다
        _searchIndex =
            direction > 0 ? next - 1 : next;
    }


    private void MoveToSearchHit(
        int direction)
    {
        if (_currentBook == null)
            return;

        if (SearchBar.Visibility != Visibility.Visible)
        {
            OpenSearch();
            return;
        }

        RefreshSearchHits(direction);

        if (_searchQuery.Length == 0)
        {
            SearchCountText.Text = "";
            return;
        }

        if (_searchHits.Count == 0)
        {
            SearchCountText.Text = "없음";
            return;
        }

        // 끝에서 처음으로, 처음에서 끝으로 돈다
        _searchIndex =
            (_searchIndex + direction + _searchHits.Count) %
            _searchHits.Count;

        SearchCountText.Text =
            $"{_searchIndex + 1} / {_searchHits.Count}";

        RevealSearchHit(
            _searchHits[_searchIndex]);
    }


    // 결과 줄을 화면 위 1/3쯤에 두고 강조한다.
    // 위치 기록은 MoveToBookmark와 같다 — 사용자가 직접 옮긴 것으로 친다.
    private void RevealSearchHit(
        int position)
    {
        NovelText.UpdateLayout();

        int line =
            GetLineFromPosition(position);

        if (line >= 0)
        {
            ScrollLineToTop(
                line,
                NovelText.ViewportHeight * SearchRevealAt);
        }

        NovelText.UpdateLayout();

        UpdateSearchMark();

        if (_currentBook != null)
        {
            _currentBook.LastPosition =
                GetTopVisiblePosition();

            _currentBook.LastReadTime =
                DateTime.Now;

            _currentBook.PositionUpdatedAt =
                SyncService.Now();

            _scrolledSinceOpen = true;

            HideRemoteBanner();

            ScheduleSyncPush(TimeSpan.FromSeconds(5));
        }

        UpdateProgress();

        ScheduleLibrarySave();
    }


    // =========================================================
    // KEYBOARD - PREVIEW
    // =========================================================

    // 로그인 입력란에서 ← → Space가 페이지 넘김으로 새면 안 된다
    private bool IsTypingInInput()
    {
        return Keyboard.FocusedElement is PasswordBox ||
               (Keyboard.FocusedElement is TextBox box &&
                !ReferenceEquals(box, NovelText));
    }


    private void Window_PreviewKeyDown(
        object sender,
        KeyEventArgs e)
    {
        if (IsTypingInInput())
            return;

        // Home / End / Shift+Space는 Window_KeyDown이 처리하지만 여기를 먼저 지난다
        MarkUserScrollInput();

        if (Keyboard.Modifiers != ModifierKeys.None)
            return;

        switch (e.Key)
        {
            case Key.Up:

                NovelText.LineUp();

                e.Handled = true;
                break;


            case Key.Down:

                NovelText.LineDown();

                e.Handled = true;
                break;


            case Key.PageUp:

                NovelText.PageUp();

                e.Handled = true;
                break;


            case Key.PageDown:

                NovelText.PageDown();

                e.Handled = true;
                break;


            case Key.Space:

                NovelText.PageDown();

                e.Handled = true;
                break;


            case Key.Left:

                NovelText.PageUp();

                e.Handled = true;
                break;


            case Key.Right:

                NovelText.PageDown();

                e.Handled = true;
                break;
        }
    }


    // =========================================================
    // KEYBOARD
    // =========================================================

    private void Window_KeyDown(
        object sender,
        KeyEventArgs e)
    {
        if (IsTypingInInput() &&
            e.Key != Key.F9 &&
            e.Key != Key.F11)
        {
            return;
        }

        if (e.Key == Key.Home)
        {
            NovelText.ScrollToHome();
            NovelText.Focus();

            e.Handled = true;
            return;
        }


        if (e.Key == Key.End)
        {
            NovelText.ScrollToEnd();
            NovelText.Focus();

            e.Handled = true;
            return;
        }


        if (e.Key == Key.F9)
        {
            ToggleFocusMode();

            e.Handled = true;
            return;
        }


        if (e.Key == Key.F11)
        {
            ToggleFullscreen();

            e.Handled = true;
            return;
        }


        if (Keyboard.Modifiers ==
                ModifierKeys.Control &&
            e.Key == Key.F)
        {
            OpenSearch();

            e.Handled = true;
            return;
        }


        // 찾기 막대가 열려 있으면 본문을 보면서도 F3으로 넘긴다
        if (e.Key == Key.F3 &&
            SearchBar.Visibility == Visibility.Visible)
        {
            MoveToSearchHit(
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);

            e.Handled = true;
            return;
        }


        if (e.Key == Key.Escape &&
            SearchBar.Visibility == Visibility.Visible)
        {
            CloseSearch();
            NovelText.Focus();

            e.Handled = true;
            return;
        }


        if (e.Key == Key.Escape)
        {
            bool handled = false;

            if (_fullscreen)
            {
                ToggleFullscreen();
                handled = true;
            }

            if (_focusMode)
            {
                ToggleFocusMode();
                handled = true;
            }

            NovelText.Focus();

            e.Handled = handled;
            return;
        }


        if (Keyboard.Modifiers ==
                ModifierKeys.Control &&
            e.Key == Key.B)
        {
            Bookmark_Click(
                this,
                new RoutedEventArgs());

            e.Handled = true;
            return;
        }


        // 줄 간격은 글자 크기와 짝이 되도록 Shift를 더한 조합.
        // 아래 글자 크기 분기가 Modifiers를 정확히 비교하므로
        // Ctrl+Shift 조합이 그쪽으로 새지 않는다.
        if (Keyboard.Modifiers ==
                (ModifierKeys.Control | ModifierKeys.Shift) &&
            (e.Key == Key.Add ||
             e.Key == Key.OemPlus))
        {
            ChangeLineSpacing(LineSpacingStep);

            e.Handled = true;
            return;
        }


        if (Keyboard.Modifiers ==
                (ModifierKeys.Control | ModifierKeys.Shift) &&
            (e.Key == Key.Subtract ||
             e.Key == Key.OemMinus))
        {
            ChangeLineSpacing(-LineSpacingStep);

            e.Handled = true;
            return;
        }


        if (Keyboard.Modifiers ==
                ModifierKeys.Control &&
            (e.Key == Key.Add ||
             e.Key == Key.OemPlus))
        {
            ChangeFontSize(1);

            e.Handled = true;
            return;
        }


        if (Keyboard.Modifiers ==
                ModifierKeys.Control &&
            (e.Key == Key.Subtract ||
             e.Key == Key.OemMinus))
        {
            ChangeFontSize(-1);

            e.Handled = true;
            return;
        }


        if (Keyboard.Modifiers ==
                ModifierKeys.Shift &&
            e.Key == Key.Space)
        {
            NovelText.PageUp();

            e.Handled = true;
            return;
        }
    }

    private void LibraryList_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ScrollViewer viewer =
            ReferenceEquals(sender, CatalogList)
                ? CatalogScrollViewer
                : LibraryScrollViewer;

        if (e.Delta > 0)
        {
            viewer.LineUp();
            viewer.LineUp();
        }
        else if (e.Delta < 0)
        {
            viewer.LineDown();
            viewer.LineDown();
        }

        e.Handled = true;
    }


    // =========================================================
    // FULLSCREEN
    // =========================================================

    private void ToggleFullscreen()
    {
        _fullscreen =
            !_fullscreen;

        if (_fullscreen)
        {
            _previousWindowState =
                WindowState;

            TitleBar.Visibility =
                Visibility.Collapsed;

            WindowState =
                WindowState.Maximized;
        }
        else
        {
            TitleBar.Visibility =
                Visibility.Visible;

            WindowState =
                _previousWindowState;
        }

        NovelText.Focus();
    }


    // =========================================================
    // SYNC
    // =========================================================

    private void OnBookOpened(
        Book book,
        string text)
    {
        _scrolledSinceOpen = false;

        HideRemoteBanner();

        _sync.OnBookOpened(
            book,
            text);

        // 다른 기기에서 더 읽었는지 바로 확인한다.
        // 아직 스크롤 전이므로 더 새로운 위치가 오면 조용히 그리로 간다.
        _ = _sync.SyncAsync();
    }


    private void ScheduleSyncPush(TimeSpan delay)
    {
        if (!_sync.IsSignedIn)
            return;

        _syncPushTimer.Stop();

        _syncPushTimer.Interval = delay;

        _syncPushTimer.Start();
    }


    private void SyncPushTimer_Tick(
        object? sender,
        EventArgs e)
    {
        _syncPushTimer.Stop();

        _ = _sync.SyncAsync(pull: false);
    }


    private void SyncPollTimer_Tick(
        object? sender,
        EventArgs e)
    {
        if (IsActive)
        {
            _ = _sync.SyncAsync();
        }
    }


    // 폰으로 읽다가 PC 앞에 앉아 창을 누르는 순간이 가장 흔한 시나리오다
    private void MainWindow_Activated(
        object? sender,
        EventArgs e)
    {
        if (_sync.IsSignedIn &&
            DateTime.Now - _sync.LastSyncedAt > TimeSpan.FromSeconds(10))
        {
            _ = _sync.SyncAsync();
        }
    }


    private void Sync_LibraryChanged()
    {
        BuildBookList();

        // 다른 기기에서 지금 보던 책을 서재에서 제거했다
        if (_currentBook != null &&
            !_books.Contains(_currentBook))
        {
            CloseCurrentBook();
        }

        SelectCurrentBookInList();

        RefreshBookmarkList();

        BuildCatalogList();
    }


    private void Sync_RemoteProgressArrived(
        Book book,
        ProgressRow row)
    {
        bool isCurrent =
            ReferenceEquals(book, _currentBook);

        // 지금 보는 책이 아니거나, 열고 나서 아직 움직이지 않았다면 그대로 받는다
        if (!isCurrent ||
            !_scrolledSinceOpen ||
            row.Position == book.LastPosition)
        {
            SyncService.AcceptRemoteProgress(book, row);

            if (isCurrent)
            {
                RestoreBookPosition();
            }

            return;
        }

        // 읽고 있는 도중에 화면이 튀는 것은 동기화가 만들 수 있는 최악의 경험이다.
        // 자동으로 옮기지 않고 사용자가 누를 때만 이동한다.
        ShowRemoteBanner(row);
    }


    private void ShowRemoteBanner(ProgressRow row)
    {
        _pendingRemoteProgress = row;

        int total =
            Math.Max(1, NovelText.Text.Length);

        double percent =
            Math.Clamp(
                (double)row.Position / total * 100.0,
                0,
                100);

        bool isMobile =
            string.IsNullOrEmpty(row.Device) ||
            row.Device == "모바일";

        string device =
            isMobile
                ? "📱 폰"
                : $"💻 {row.Device}";

        RemoteBannerText.Text =
            $"{device}에서 {percent:0}%까지 읽었습니다";

        RemoteBanner.Visibility =
            Visibility.Visible;
    }


    private void HideRemoteBanner()
    {
        _pendingRemoteProgress = null;

        RemoteBanner.Visibility =
            Visibility.Collapsed;
    }


    private void RemoteBannerContinue_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentBook != null &&
            _pendingRemoteProgress != null)
        {
            SyncService.AcceptRemoteProgress(
                _currentBook,
                _pendingRemoteProgress);

            RestoreBookPosition();

            SaveLibraryNow();
        }

        HideRemoteBanner();

        NovelText.Focus();
    }


    // 무시 = "이 기기의 위치가 맞다". 지금 위치를 최신으로 올려
    // 같은 배너가 다음 동기화 때 다시 뜨지 않게 한다.
    private void RemoteBannerDismiss_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_currentBook != null)
        {
            _currentBook.PositionUpdatedAt =
                SyncService.Now();

            ScheduleSyncPush(TimeSpan.FromSeconds(1));
        }

        HideRemoteBanner();

        NovelText.Focus();
    }


    private void UpdateSyncUi()
    {
        SyncState state =
            _sync.State;

        bool signedIn =
            state is SyncState.Syncing
                  or SyncState.Synced
                  or SyncState.Offline
                  or SyncState.PendingApproval;

        bool wasMaster =
            MembersPanel.Visibility == Visibility.Visible;

        MembersPanel.Visibility =
            signedIn && _sync.IsMaster
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (!wasMaster &&
            MembersPanel.Visibility == Visibility.Visible)
        {
            _ = RefreshMembersAsync();
        }

        BuildCatalogList();

        AccountNotConfiguredText.Visibility =
            state == SyncState.NotConfigured
                ? Visibility.Visible
                : Visibility.Collapsed;

        SignedOutPanel.Visibility =
            state == SyncState.SignedOut
                ? Visibility.Visible
                : Visibility.Collapsed;

        SignedInPanel.Visibility =
            signedIn
                ? Visibility.Visible
                : Visibility.Collapsed;

        if (state == SyncState.SignedOut &&
            !string.IsNullOrEmpty(_sync.StatusMessage))
        {
            AccountMessage.Text =
                _sync.StatusMessage;
        }

        AccountEmail.Text =
            _sync.Email;

        SyncStatusText.Text =
            _sync.StatusMessage;

        SyncDot.Visibility =
            signedIn
                ? Visibility.Visible
                : Visibility.Collapsed;

        SyncDot.Fill =
            state switch
            {
                SyncState.Synced => Frozen("#4CAF50"),
                SyncState.Syncing => Frozen("#E0A030"),
                _ => Frozen("#888888")
            };

        SyncDot.ToolTip =
            _sync.StatusMessage;
    }


    private async void SignIn_Click(
        object sender,
        RoutedEventArgs e)
    {
        await RunAccountActionAsync(
            "로그인 중…",
            async () =>
            {
                await _sync.SignInAsync(
                    EmailBox.Text.Trim(),
                    PasswordBox.Password);

                return "";
            });
    }


    private async void SignUp_Click(
        object sender,
        RoutedEventArgs e)
    {
        await RunAccountActionAsync(
            "가입 중…",
            async () =>
            {
                bool signedIn =
                    await _sync.SignUpAsync(
                        EmailBox.Text.Trim(),
                        PasswordBox.Password);

                return signedIn
                    ? ""
                    : "확인 메일을 보냈습니다. 메일의 링크를 누른 뒤 로그인해 주세요.";
            });
    }


    private async Task RunAccountActionAsync(
        string progressMessage,
        Func<Task<string>> action)
    {
        if (string.IsNullOrWhiteSpace(EmailBox.Text) ||
            string.IsNullOrEmpty(PasswordBox.Password))
        {
            AccountMessage.Text =
                "이메일과 비밀번호를 입력해 주세요.";

            return;
        }

        SignedOutPanel.IsEnabled = false;

        AccountMessage.Text =
            progressMessage;

        try
        {
            AccountMessage.Text =
                await action();

            PasswordBox.Clear();
        }
        catch (Exception ex)
        {
            AccountMessage.Text =
                SyncService.Describe(ex);
        }
        finally
        {
            SignedOutPanel.IsEnabled = true;
        }
    }


    private async void SignOut_Click(
        object sender,
        RoutedEventArgs e)
    {
        AccountMessage.Text = "";

        await _sync.SignOutAsync();
    }


    private void SyncNow_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = _sync.SyncAsync();
    }


    // =========================================================
    // 도서관 · 가입 승인
    // =========================================================

    private bool _showingCatalog;


    private void ShelfTab_Click(
        object sender,
        MouseButtonEventArgs e)
    {
        ShowCatalog(false);
    }


    private void CatalogTab_Click(
        object sender,
        MouseButtonEventArgs e)
    {
        ShowCatalog(true);

        // 열 때 최신 목록을 받아 온다
        if (_sync.IsSignedIn)
        {
            _ = _sync.SyncAsync();
        }
    }


    private void ShowCatalog(bool show)
    {
        _showingCatalog = show;

        LibraryScrollViewer.Visibility =
            show ? Visibility.Collapsed : Visibility.Visible;

        CatalogScrollViewer.Visibility =
            show ? Visibility.Visible : Visibility.Collapsed;

        ShelfTab.SetResourceReference(
            TextBlock.ForegroundProperty,
            show ? "ThemeTextMutedBrush" : "ThemeTextPrimaryBrush");

        CatalogTab.SetResourceReference(
            TextBlock.ForegroundProperty,
            show ? "ThemeTextPrimaryBrush" : "ThemeTextMutedBrush");

        if (show)
        {
            BuildCatalogList();
        }
    }


    private void BuildCatalogList()
    {
        if (!_showingCatalog)
            return;

        CatalogList.Items.Clear();

        if (!_sync.IsSignedIn)
        {
            CatalogMessage.Text =
                "로그인하면 다른 사람이 공개한 책을 볼 수 있습니다. (⚙ 설정 → 계정 · 동기화)";
            return;
        }

        if (_sync.State == SyncState.PendingApproval)
        {
            CatalogMessage.Text =
                _sync.StatusMessage;
            return;
        }

        IReadOnlyList<BookRow> catalog =
            _sync.Catalog;

        CatalogMessage.Text =
            catalog.Count == 0
                ? "아직 도서관에 공개된 책이 없습니다.\n" +
                  "내 서재의 책을 오른쪽 클릭 → '도서관에 공개'로 올릴 수 있습니다."
                : "책을 눌러 내 서재로 가져오세요.";

        foreach (BookRow row in catalog)
        {
            Book? owned =
                _books.FirstOrDefault(x => x.RemoteId == row.Id);

            string owner =
                _sync.OwnerName(row.UserId);

            var title = new TextBlock
            {
                Text = owned != null ? $"✓ {row.Title}" : row.Title,
                TextTrimming = TextTrimming.CharacterEllipsis
            };

            var meta = new TextBlock
            {
                Text = owned != null
                    ? "내 서재에 있음"
                    : string.IsNullOrEmpty(owner)
                        ? "가져오기"
                        : $"{owner} · 가져오기",
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            };

            meta.SetResourceReference(
                TextBlock.ForegroundProperty,
                "ThemeTextMutedBrush");

            var panel = new StackPanel();
            panel.Children.Add(title);
            panel.Children.Add(meta);

            var item = new ListBoxItem
            {
                Content = panel,
                Tag = row,
                ToolTip = string.IsNullOrEmpty(owner)
                    ? row.Title
                    : $"{row.Title}\n올린 사람: {owner}"
            };

            item.PreviewMouseLeftButtonUp +=
                CatalogItem_Click;

            if (row.UserId == _sync.UserId)
            {
                var unpublish = new MenuItem
                {
                    Header = "도서관에서 삭제"
                };

                unpublish.Click += async (_, _) =>
                    await RunCatalogActionAsync(
                        () => ConfirmUnpublishAsync(row.Id, row.Title));

                item.ContextMenu = new ContextMenu();
                item.ContextMenu.Items.Add(unpublish);
            }

            CatalogList.Items.Add(item);
        }
    }


    private async void CatalogItem_Click(
        object sender,
        MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem { Tag: BookRow row })
            return;

        Book? owned =
            _books.FirstOrDefault(x => x.RemoteId == row.Id);

        // 이미 내 서재에 있으면 그 책을 연다
        if (owned != null)
        {
            ShowCatalog(false);

            OpenExistingBook(owned);

            SelectCurrentBookInList();
            return;
        }

        await RunCatalogActionAsync(async () =>
        {
            CatalogMessage.Text =
                $"'{row.Title}' 가져오는 중…";

            await _sync.AddFromCatalogAsync(row.Id);

            BuildCatalogList();

            CatalogMessage.Text =
                _books.Any(x => x.RemoteId == row.Id)
                    ? $"'{row.Title}'을(를) 내 서재로 가져왔습니다."
                    : $"'{row.Title}'을(를) 서재에 넣었습니다. 본문은 연결되면 받아 옵니다.";
        });
    }


    private async void PublishBook_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuItem { Parent: ContextMenu { PlacementTarget: ListBoxItem { Tag: Book book } } } ||
            string.IsNullOrEmpty(book.RemoteId))
        {
            return;
        }

        if (book.IsPublic)
        {
            await RunCatalogActionAsync(
                () => ConfirmUnpublishAsync(book.RemoteId, book.Title));
            return;
        }

        await RunCatalogActionAsync(
            () => _sync.SetPublicAsync(book.RemoteId, true));
    }


    private async Task ConfirmUnpublishAsync(
        string bookId,
        string title)
    {
        MessageBoxResult result =
            MessageBox.Show(
                $"'{title}'을(를) 도서관에서 삭제할까요?\n\n" +
                "더 이상 다른 사람이 가져갈 수 없습니다.\n" +
                "이미 자기 서재로 가져간 사람은 계속 읽을 수 있고, 내 서재에도 그대로 남습니다.",
                "BOOK VIEWER",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

        if (result != MessageBoxResult.OK)
            return;

        await _sync.SetPublicAsync(bookId, false);
    }


    private async Task RunCatalogActionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"도서관 작업을 하지 못했습니다.\n\n{SyncService.Describe(ex)}",
                "BOOK VIEWER",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }


    // 마스터 계정에서만 — 가입자 목록과 승인 / 거절
    private async Task RefreshMembersAsync()
    {
        if (!_sync.IsMaster ||
            SettingsPanel.Visibility != Visibility.Visible)
        {
            return;
        }

        List<MemberRow> members;

        try
        {
            members = await _sync.GetMembersAsync();
        }
        catch (Exception ex)
        {
            MembersMessage.Text = SyncService.Describe(ex);
            return;
        }

        MembersList.Children.Clear();

        int pending =
            members.Count(x => x.Status == "pending");

        MembersMessage.Text =
            members.Count == 0
                ? "아직 다른 가입자가 없습니다."
                : pending > 0
                    ? $"승인을 기다리는 가입자 {pending}명"
                    : "승인을 기다리는 가입자가 없습니다.";

        foreach (MemberRow member in members)
        {
            MembersList.Children.Add(
                BuildMemberRow(member));
        }
    }


    private UIElement BuildMemberRow(MemberRow member)
    {
        var grid = new Grid
        {
            Margin = new Thickness(0, 4, 0, 4)
        };

        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel();

        var email = new TextBlock
        {
            Text = member.Email,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        email.SetResourceReference(
            TextBlock.ForegroundProperty,
            "ThemeTextPrimaryBrush");

        var status = new TextBlock
        {
            Text = member.Status switch
            {
                "approved" => "승인됨",
                "rejected" => "거절됨",
                _ => "승인 대기"
            },
            FontSize = 11
        };

        status.SetResourceReference(
            TextBlock.ForegroundProperty,
            member.Status == "pending"
                ? "ThemeTextPrimaryBrush"
                : "ThemeTextMutedBrush");

        info.Children.Add(email);
        info.Children.Add(status);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (member.Status != "approved")
        {
            buttons.Children.Add(
                MemberButton("승인", member, "approved"));
        }

        if (member.Status != "rejected")
        {
            buttons.Children.Add(
                MemberButton(
                    member.Status == "approved" ? "해제" : "거절",
                    member,
                    "rejected"));
        }

        Grid.SetColumn(buttons, 1);

        grid.Children.Add(info);
        grid.Children.Add(buttons);

        return grid;
    }


    private Button MemberButton(
        string text,
        MemberRow member,
        string status)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(6, 0, 0, 0),
            BorderThickness = new Thickness(0)
        };

        button.SetResourceReference(
            BackgroundProperty,
            "ThemeButtonHoverBrush");

        button.SetResourceReference(
            ForegroundProperty,
            "ThemeTextPrimaryBrush");

        button.Click += async (_, _) =>
        {
            if (status == "rejected" &&
                member.Status == "approved" &&
                MessageBox.Show(
                    $"{member.Email}의 승인을 해제할까요?\n\n서재와 도서관에 더 이상 들어올 수 없게 됩니다.",
                    "BOOK VIEWER",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) != MessageBoxResult.OK)
            {
                return;
            }

            try
            {
                await _sync.SetMemberStatusAsync(member.UserId, status);
            }
            catch (Exception ex)
            {
                MembersMessage.Text = SyncService.Describe(ex);
                return;
            }

            await RefreshMembersAsync();
        };

        return button;
    }


    // =========================================================
    // CLOSE
    // =========================================================

    private async void MainWindow_Closing(
        object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        FlushPendingSaves();

        if (_closeAfterSync ||
            !_sync.HasPendingPush)
        {
            return;
        }

        // 아직 못 올린 위치 · 북마크가 있으면 창만 먼저 감추고
        // 최대 2초 동안 올려 본다. 실패해도 종료를 막지 않는다.
        // (UI 스레드를 Wait()로 막으면 await 복귀 지점이 없어 교착된다)
        e.Cancel = true;

        _closeAfterSync = true;

        Hide();

        try
        {
            await Task.WhenAny(
                _sync.SyncAsync(pull: false),
                Task.Delay(TimeSpan.FromSeconds(2)));
        }
        catch
        {
        }

        Close();
    }


    // 순서 중요 — 바꾸지 말 것.
    // 1) 최종 화면 위치를 모델에 반영
    // 2) 타이머 정지 + 동기 쓰기 → 대기 중 디바운스 유실 방지
    public void FlushPendingSaves()
    {
        SaveCurrentPosition();

        SaveLibraryNow();

        SaveSettings();
    }
}