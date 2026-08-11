using Book_Viewer.Models;
using Book_Viewer.Services;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Book_Viewer;

public partial class MainWindow : Window
{
    private readonly ReaderSettings _settings;

    private readonly List<Book> _books = new();

    private Book? _currentBook;

    private bool _isInitializing = true;
    private bool _focusMode;
    private bool _darkMode;
    private bool _fullscreen;
    private bool _isRestoringPosition;

    private double _fontSize;

    private WindowState _previousWindowState = WindowState.Normal;


    // =========================================================
    // CONSTRUCTOR
    // =========================================================

    public MainWindow()
    {
        _settings = SettingsService.Load();

        _fontSize = Math.Clamp(
            _settings.FontSize,
            12,
            40);

        _darkMode = _settings.DarkMode;

        InitializeComponent();

        ApplySettings();

        _isInitializing = false;

        Closing += MainWindow_Closing;

        Loaded += MainWindow_Loaded;
    }


    private void MainWindow_Loaded(
        object sender,
        RoutedEventArgs e)
    {
        NovelText.Focus();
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

        double opacity =
            Math.Clamp(
                _settings.Opacity,
                0.4,
                1.0);

        OpacitySlider.Value =
            opacity;

        Opacity =
            opacity;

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


    private void SaveSettings()
    {
        if (_isInitializing)
            return;

        _settings.FontSize =
            _fontSize;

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

            NovelText.Text =
                text;

            BookTitle.Text =
                _currentBook.Title;

            _currentBook.LastReadTime =
                DateTime.Now;

            EmptyState.Visibility =
                Visibility.Collapsed;

            RestoreBookPosition();

            RefreshBookmarkList();

            SelectCurrentBookInList();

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

    private void AddBookToList(Book book)
    {
        var item = new ListBoxItem
        {
            Content = book.Title,
            Tag = book
        };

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


    private void OpenExistingBook(Book book)
    {
        try
        {
            if (!File.Exists(book.FilePath))
            {
                MessageBox.Show(
                    "원본 파일을 찾을 수 없습니다.",
                    "BOOK VIEWER",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                return;
            }

            string text =
                ReadTextFile(book.FilePath);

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

            RefreshBookmarkList();

            NovelText.Focus();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"책을 열 수 없습니다.\n\n{ex.Message}",
                "BOOK VIEWER",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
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

                    NovelText.UpdateLayout();

                    UpdateProgress();
                }
                finally
                {
                    _isRestoringPosition = false;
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


    private void SaveCurrentPosition()
    {
        if (_currentBook == null)
            return;

        int position =
            NovelText.SelectionStart;

        position =
            Math.Clamp(
                position,
                0,
                NovelText.Text.Length);

        _currentBook.LastPosition =
            position;

        _currentBook.LastReadTime =
            DateTime.Now;

        UpdateProgress();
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

        int firstLine =
            NovelText.GetFirstVisibleLineIndex();

        if (firstLine < 0)
            firstLine = 0;

        int position =
            NovelText.GetCharacterIndexFromLineIndex(
                firstLine);

        position =
            Math.Clamp(
                position,
                0,
                NovelText.Text.Length);

        Bookmark? existingBookmark =
            _currentBook.Bookmarks.FirstOrDefault(
                x => x.Position == position);

        if (existingBookmark != null)
        {
            _currentBook.Bookmarks.Remove(
                existingBookmark);

            RefreshBookmarkList();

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

        NovelText.Focus();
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
        _fontSize =
            Math.Clamp(
                _fontSize + amount,
                12,
                40);

        NovelText.FontSize =
            _fontSize;

        FontSizeText.Text =
            _fontSize.ToString("0");

        SaveSettings();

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

        Opacity =
            Math.Clamp(
                e.NewValue,
                0.4,
                1.0);

        if (!_isInitializing)
        {
            SaveSettings();
        }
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
        string selected)
    {
        Resources["ThemeWindowBackgroundBrush"] =
            Brush(window);

        Resources["ThemePanelBackgroundBrush"] =
            Brush(panel);

        Resources["ThemePanelSecondaryBrush"] =
            Brush(panelSecondary);

        Resources["ThemeBorderBrush"] =
            Brush(border);

        Resources["ThemeBorderLightBrush"] =
            Brush(borderLight);

        Resources["ThemeTitleBarBackgroundBrush"] =
            Brush(window);

        Resources["ThemeTitleBarForegroundBrush"] =
            Brush(primary);

        Resources["ThemeTitleBarHoverBrush"] =
            Brush(hover);

        Resources["ThemeForegroundBrush"] =
            Brush(primary);

        Resources["ThemeTextPrimaryBrush"] =
            Brush(primary);

        Resources["ThemeTextSecondaryBrush"] =
            Brush(secondary);

        Resources["ThemeTextTertiaryBrush"] =
            Brush(tertiary);

        Resources["ThemeTextMutedBrush"] =
            Brush(muted);

        Resources["ThemeTextDisabledBrush"] =
            Brush(disabled);

        Resources["ThemeReaderBackgroundBrush"] =
            Brush(readerBackground);

        Resources["ThemeReaderTextBrush"] =
            Brush(readerText);

        Resources["ThemeButtonHoverBrush"] =
            Brush(hover);

        Resources["ThemeButtonForegroundBrush"] =
            Brush(primary);

        Resources["ThemeSelectedBrush"] =
            Brush(selected);

        Resources["ThemeCardBackgroundBrush"] =
            Brush(panelSecondary);

        Resources["ThemeBottomBarBackgroundBrush"] =
            Brush(panel);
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
                selected: "#383838");

            Root.Background =
                Brush("#181818");

            ReaderArea.Background =
                Brush("#181818");

            TopBar.Background =
                Brush("#181818");

            NovelText.Background =
                Brushes.Transparent;

            NovelText.Foreground =
                Brush("#DADADA");

            NovelText.CaretBrush =
                Brush("#FFFFFF");

            LibraryPanel.Background =
                Brush("#202020");

            SettingsPanel.Background =
                Brush("#202020");

            BottomBar.Background =
                Brush("#202020");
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
                selected: "#DCDCDC");

            Root.Background =
                Brush("#F5F5F5");

            ReaderArea.Background =
                Brush("#F5F5F5");

            TopBar.Background =
                Brush("#F5F5F5");

            NovelText.Background =
                Brushes.Transparent;

            NovelText.Foreground =
                Brush("#303030");

            NovelText.CaretBrush =
                Brush("#333333");

            LibraryPanel.Background =
                Brush("#FFFFFF");

            SettingsPanel.Background =
                Brush("#FFFFFF");

            BottomBar.Background =
                Brush("#FFFFFF");
        }

        UpdateBookListColors();
        UpdateBookmarkListColors();
    }


    private void UpdateBookListColors()
    {
        foreach (object obj in BookList.Items)
        {
            if (obj is ListBoxItem item)
            {
                item.Foreground =
                    (Brush)FindResource(
                        "ThemeTextSecondaryBrush");
            }
        }
    }


    private void UpdateBookmarkListColors()
    {
        foreach (object obj in BookmarkList.Items)
        {
            if (obj is ListBoxItem item &&
                item.Content is TextBlock textBlock)
            {
                textBlock.Foreground =
                    (Brush)FindResource(
                        "ThemeTextSecondaryBrush");
            }
        }
    }


    private SolidColorBrush Brush(
        string hex)
    {
        return new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(hex));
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
        SaveCurrentPosition();

        SaveSettings();
    }
}