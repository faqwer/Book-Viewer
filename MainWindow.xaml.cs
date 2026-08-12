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

    // 테마 브러시는 교체하지 않고 Color만 바꿔 쓰기 위해 인스턴스를 보관한다
    private readonly Dictionary<string, SolidColorBrush> _themeBrushes = new();

    private WindowState _previousWindowState = WindowState.Normal;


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

        _isInitializing = false;

        Closing += MainWindow_Closing;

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


    private string ReadTextFile(string path)
    {
        try
        {
            return File.ReadAllText(
                path,
                System.Text.Encoding.UTF8);
        }
        catch
        {
            return File.ReadAllText(
                path,
                System.Text.Encoding.Default);
        }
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

        var item = new ListBoxItem
        {
            Content = fileExists
                ? book.Title
                : $"⚠ {book.Title} (파일 없음)",

            Tag = book,

            ToolTip = book.FilePath
        };

        if (!fileExists)
        {
            item.Opacity = 0.45;
        }

        var contextMenu =
            new ContextMenu();

        var removeMenuItem =
            new MenuItem
            {
                Header = "서재에서 제거"
            };

        removeMenuItem.Click +=
            RemoveBook_Click;

        contextMenu.Items.Add(
            removeMenuItem);

        item.ContextMenu =
            contextMenu;

        BookList.Items.Add(item);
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
                        NovelText.ScrollToLine(line);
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
        if (_currentBook == null)
            return;

        if (_isRestoringPosition)
            return;

        SaveCurrentPosition();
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

        _currentBook.LastPosition =
            position;

        _currentBook.LastReadTime =
            DateTime.Now;

        UpdateProgress();

        ScheduleLibrarySave();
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
                x => x.Position == position);

        if (existingBookmark != null)
        {
            _currentBook.Bookmarks.Remove(
                existingBookmark);

            RefreshBookmarkList();

            SaveLibraryNow();

            NovelText.Focus();

            return;
        }

        var bookmark = new Bookmark
        {
            Title =
                GetFirstVisibleSentence(position),

            Position =
                position,

            CreatedAt =
                DateTime.Now
        };

        _currentBook.Bookmarks.Add(
            bookmark);

        RefreshBookmarkList();

        SaveLibraryNow();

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
                     .OrderBy(x => x.Position))
        {
            var textBlock = new TextBlock
            {
                Text =
                    $"🔖 {bookmark.Title}",

                TextWrapping =
                    TextWrapping.NoWrap,

                TextTrimming =
                    TextTrimming.CharacterEllipsis,

                Foreground =
                    (Brush)FindResource(
                        "ThemeTextSecondaryBrush")
            };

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
            NovelText.ScrollToLine(targetLine);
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

        _currentBook.Bookmarks.Remove(
            bookmark);

        RefreshBookmarkList();

        SaveLibraryNow();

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
        // 책 제거는 그 책의 북마크 전부 + 읽던 위치를 함께 버린다.
        MessageBoxResult result =
            MessageBox.Show(
                $"'{book.Title}'을(를) 서재에서 제거할까요?\n\n" +
                "이 책의 북마크와 읽던 위치가 함께 삭제됩니다.\n" +
                "원본 파일은 삭제되지 않습니다.",
                "BOOK VIEWER",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

        if (result != MessageBoxResult.OK)
            return;

        _books.Remove(book);

        if (ReferenceEquals(book, _currentBook))
        {
            // ScrollChanged가 null 책에 쓰지 않도록 먼저 끊는다
            _currentBook = null;

            NovelText.Text = "";

            BookTitle.Text = "책을 열어주세요";

            BookProgress.Text = "";

            PositionText.Text = "0%";

            BookmarkList.Items.Clear();

            EmptyState.Visibility =
                Visibility.Visible;

            _library.LastOpenedFilePath = "";
        }

        BuildBookList();

        SelectCurrentBookInList();

        SaveLibraryNow();

        NovelText.Focus();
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


    // Resources[키] = 새 브러시 로 갈아끼우면 대입 한 번마다
    // WPF가 DynamicResource 참조(74개)를 다시 해석하려고 트리를 훑는다.
    // 21개 키를 교체하면 무효화 스윕이 21번 도는 셈.
    //
    // 대신 브러시 인스턴스는 최초 1회만 등록하고 이후에는 Color만 바꾼다.
    // 참조가 그대로라 재해석이 아예 일어나지 않고 다시 그리기만 한다.
    // (그래서 이 브러시들은 Freeze()할 수 없다 — 얼리면 Color를 못 바꾼다)
    private SolidColorBrush ThemeBrush(
        string key,
        string hex)
    {
        Color color =
            (Color)ColorConverter.ConvertFromString(hex);

        if (_themeBrushes.TryGetValue(
                key,
                out SolidColorBrush? existing))
        {
            if (existing.Color != color)
            {
                existing.Color = color;
            }

            return existing;
        }

        var brush = new SolidColorBrush(color);

        _themeBrushes[key] = brush;

        // 최초 1회만 대입 → 무효화 스윕도 이때 한 번뿐
        Resources[key] = brush;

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
        ThemeBrush("ThemeWindowBackgroundBrush", window);
        ThemeBrush("ThemePanelBackgroundBrush", panel);
        ThemeBrush("ThemePanelSecondaryBrush", panelSecondary);
        ThemeBrush("ThemeBorderBrush", border);
        ThemeBrush("ThemeBorderLightBrush", borderLight);
        ThemeBrush("ThemeTitleBarBackgroundBrush", window);
        ThemeBrush("ThemeTitleBarForegroundBrush", primary);
        ThemeBrush("ThemeTitleBarHoverBrush", hover);
        ThemeBrush("ThemeForegroundBrush", primary);
        ThemeBrush("ThemeTextPrimaryBrush", primary);
        ThemeBrush("ThemeTextSecondaryBrush", secondary);
        ThemeBrush("ThemeTextTertiaryBrush", tertiary);
        ThemeBrush("ThemeTextMutedBrush", muted);
        ThemeBrush("ThemeTextDisabledBrush", disabled);
        ThemeBrush("ThemeReaderBackgroundBrush", readerBackground);
        ThemeBrush("ThemeReaderTextBrush", readerText);
        ThemeBrush("ThemeButtonHoverBrush", hover);
        ThemeBrush("ThemeButtonForegroundBrush", primary);
        ThemeBrush("ThemeSelectedBrush", selected);
        ThemeBrush("ThemeCardBackgroundBrush", panelSecondary);
        ThemeBrush("ThemeBottomBarBackgroundBrush", panel);
        ThemeBrush("ThemeCaretBrush", caret);

        // 아래 요소들은 XAML의 DynamicResource 대신 로컬 값으로 칠해져 있다.
        // 같은 인스턴스를 다시 대입하므로 값이 안 바뀐 것으로 처리되어
        // 추가 무효화가 발생하지 않는다. 색은 위에서 이미 갱신됐다.
        Root.Background = _themeBrushes["ThemeWindowBackgroundBrush"];
        ReaderArea.Background = _themeBrushes["ThemeReaderBackgroundBrush"];
        TopBar.Background = _themeBrushes["ThemeReaderBackgroundBrush"];
        LibraryPanel.Background = _themeBrushes["ThemePanelBackgroundBrush"];
        SettingsPanel.Background = _themeBrushes["ThemePanelBackgroundBrush"];
        BottomBar.Background = _themeBrushes["ThemeBottomBarBackgroundBrush"];

        NovelText.Background = Brushes.Transparent;
        NovelText.Foreground = _themeBrushes["ThemeReaderTextBrush"];
        NovelText.CaretBrush = _themeBrushes["ThemeCaretBrush"];
    }


    private void ApplyTheme()
    {
        if (_darkMode)
        {
            SetTheme(
                window: "#181818",
                panel: "#202020",
                panelSecondary: "#292929",
                border: "#303030",
                borderLight: "#383838",
                primary: "#EEEEEE",
                secondary: "#CCCCCC",
                tertiary: "#999999",
                muted: "#777777",
                disabled: "#555555",
                readerBackground: "#181818",
                readerText: "#DADADA",
                hover: "#303030",
                selected: "#383838",
                caret: "#FFFFFF");
        }
        else
        {
            SetTheme(
                window: "#F5F5F5",
                panel: "#FFFFFF",
                panelSecondary: "#F0F0F0",
                border: "#DDDDDD",
                borderLight: "#CCCCCC",
                primary: "#222222",
                secondary: "#444444",
                tertiary: "#666666",
                muted: "#888888",
                disabled: "#AAAAAA",
                readerBackground: "#F5F5F5",
                readerText: "#303030",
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


    private void ToggleFocusMode()
    {
        _focusMode =
            !_focusMode;

        if (_focusMode)
        {
            LibraryColumn.Width =
                new GridLength(0);

            SettingsColumn.Width =
                new GridLength(0);

            TopBar.Visibility =
                Visibility.Collapsed;

            Grid.SetColumn(
                ReaderArea,
                0);

            Grid.SetColumnSpan(
                ReaderArea,
                3);

            NovelText.MaxWidth =
                double.PositiveInfinity;

            NovelText.HorizontalAlignment =
                HorizontalAlignment.Stretch;

            NovelText.VerticalAlignment =
                VerticalAlignment.Stretch;

            NovelText.Margin =
                new Thickness(0);

            NovelText.Padding =
                new Thickness(30, 30, 30, 30);

            BottomBar.Visibility =
                Visibility.Collapsed;
        }
        else
        {
            LibraryColumn.Width =
                new GridLength(250);

            SettingsColumn.Width =
                new GridLength(270);

            Grid.SetColumn(
                ReaderArea,
                1);

            Grid.SetColumnSpan(
                ReaderArea,
                1);

            TopBar.Visibility =
                Visibility.Visible;

            NovelText.MaxWidth =
                950;

            NovelText.HorizontalAlignment =
                HorizontalAlignment.Center;

            NovelText.VerticalAlignment =
                VerticalAlignment.Stretch;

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

            BottomBar.Visibility =
                Visibility.Visible;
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
    // SETTINGS PANEL
    // =========================================================

    private void Settings_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_focusMode)
            return;

        SettingsColumn.Width =
            SettingsColumn.Width.Value == 0
                ? new GridLength(270)
                : new GridLength(0);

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
        NovelText.PageUp();

        NovelText.Focus();
    }


    private void NextPage_Click(
        object sender,
        RoutedEventArgs e)
    {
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
            return;

        if (e.Delta > 0)
            ChangeFontSize(1);
        else
            ChangeFontSize(-1);

        e.Handled = true;
    }


    // =========================================================
    // KEYBOARD - PREVIEW
    // =========================================================

    private void Window_PreviewKeyDown(
        object sender,
        KeyEventArgs e)
    {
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
        if (e.Delta > 0)
        {
            LibraryScrollViewer.LineUp();
            LibraryScrollViewer.LineUp();
        }
        else if (e.Delta < 0)
        {
            LibraryScrollViewer.LineDown();
            LibraryScrollViewer.LineDown();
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
    // CLOSE
    // =========================================================

    private void MainWindow_Closing(
        object? sender,
        System.ComponentModel.CancelEventArgs e)
    {
        FlushPendingSaves();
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