using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Data.Sqlite;
using Weave.Data;
using Weave.Dialogs;
using Weave.Services;
using Weave.ViewModels;

namespace Weave
{
    public partial class MainWindow : Window
    {
        private const string AllGenres = "Все жанры";
        private const long NoShelfId = 0; // служебный пункт «Без полки» (у настоящих полок id начинаются с 1)

        // Цвета интерфейса
        private static readonly Color Brown = Color.FromRgb(0x52, 0x43, 0x34);
        private static readonly Color Cream = Color.FromRgb(0xF7, 0xF2, 0xEA);
        private static readonly Color MenuHover = Color.FromRgb(0xE6, 0xDA, 0xCB);
        private static readonly Color MenuIdle = Color.FromArgb(0, 0xEF, 0xE7, 0xDC);

        // В списке слева: настоящие полки и в конце служебный пункт «Без полки»
        private readonly ObservableCollection<Shelf> _shelfItems = new();
        private readonly ShelfRepository _shelfRepo;
        private readonly BookRepository _bookRepo;

        private List<BookCardViewModel> _cards = new();

        private bool _isEditMode = false;
        private bool _isShelvesExpanded = true;
        private bool _booksViewActive = true;
        private string _notesTab = "All";   // выбранная вкладка раздела «Заметки и цитаты»: All / Notes / Quotes

        private long? _activeShelfId;   // выбранная полка (null = все книги, NoShelfId = «Без полки»)
        private string? _activeGenre;   // выбранный жанр (null = все жанры)
        private bool _ready;            // окно полностью создано, можно обновлять список по событиям
        private DateTime _genreClosedAt = DateTime.MinValue;

        private IEnumerable<Shelf> RealShelves => _shelfItems.Where(s => s.Id != NoShelfId);

        public MainWindow()
        {
            InitializeComponent();
            _shelfRepo = new ShelfRepository(App.Db);
            _bookRepo = new BookRepository(App.Db);
            ShelvesList.ItemsSource = _shelfItems;
            UpdateNotesTabs();
            // В WindowStyle=None стандартная максимизация может уводить нижние
            // 56px за рабочую область монитора. Уточняем размеры через Win32.
            SourceInitialized += MainWindow_SourceInitialized;
            StateChanged += (_, _) => UpdateWindowStateIcon();
            UpdateWindowStateIcon();

            // Список жанров открывается строго по центру под кнопкой фильтра
            GenrePopup.CustomPopupPlacementCallback = CenterUnderTarget;

            LoadShelves();
            RefreshBooks();
            _ready = true;

            // Окно чтения: «Библиотека» возвращает сюда, закладка сохраняется и при закрытии программы
            ReaderScreen.CloseRequested += ReaderScreen_CloseRequested;
            Closing += (_, _) => ReaderScreen.SaveProgress();

            // «К месту в книге» в разделе заметок открывает книгу сразу на выделении
            NotesScreen.OpenRequested += async (bookId, position) => await OpenBookAsync(bookId, position);
        }

        // Собственная верхняя панель без стандартной иконки. WindowChrome сохраняет
        // перетаскивание, рамку изменения размеров и системные сочетания клавиш.
        private const int WM_GETMINMAXINFO = 0x0024;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMinMaxInfo
        {
            public NativePoint Reserved;
            public NativePoint MaxSize;
            public NativePoint MaxPosition;
            public NativePoint MinTrackSize;
            public NativePoint MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct NativeMonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr handle, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr handle, ref NativeMonitorInfo info);

        private void MainWindow_SourceInitialized(object? sender, EventArgs e)
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(ConstrainMaximizedWindow);
        }

        // В пикселях монитора (не DIP). Учитывает масштаб Windows и панель задач,
        // в том числе на втором экране. Восстанавливает стандартную видимую высоту
        // окна при WindowChrome + WindowStyle=None.
        private static IntPtr ConstrainMaximizedWindow(IntPtr hwnd, int msg, IntPtr wParam,
            IntPtr lParam, ref bool handled)
        {
            if (msg != WM_GETMINMAXINFO) return IntPtr.Zero;
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return IntPtr.Zero;
            var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
            var minMax = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
            minMax.MaxPosition.X = info.Work.Left - info.Monitor.Left;
            minMax.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
            minMax.MaxSize.X = info.Work.Right - info.Work.Left;
            minMax.MaxSize.Y = info.Work.Bottom - info.Work.Top;
            Marshal.StructureToPtr(minMax, lParam, false);
            handled = true;
            return IntPtr.Zero;
        }

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void ToggleWindowState_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

        private void UpdateWindowStateIcon() => MaximizeIcon.Data = Geometry.Parse(
            WindowState == WindowState.Maximized
                ? "M1,4 H9 V12 H1 Z M4,1 H12 V9"
                : "M1,1 H12 V12 H1 Z");

        private void ExportNotes_Click(object sender, RoutedEventArgs e) => NotesScreen.Export();

        // ============ ВКЛАДКИ «ВСЕ / ЗАМЕТКИ / ЦИТАТЫ» (в верхней панели) ============

        private void NotesTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string name }) return;
            _notesTab = name;
            UpdateNotesTabs();
            NotesScreen.SetFilter(name);
        }

        private void UpdateNotesTabs()
        {
            SetNotesTab(TabAll, _notesTab == "All");
            SetNotesTab(TabNotes, _notesTab == "Notes");
            SetNotesTab(TabQuotes, _notesTab == "Quotes");
        }

        private void SetNotesTab(Button button, bool active) =>
            button.Style = (Style)FindResource(active ? "DarkPillButton" : "PillButton");

        // ============ ОКНО ЧТЕНИЯ ============

        /// Щелчок по обложке книги: Экран 1 -> Экран 3.
        private async void BookCover_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: long bookId }) return;
            await OpenBookAsync(bookId);
        }

        /// Открывает книгу в окне чтения. startCfi нужен для перехода к месту из раздела «Заметки и цитаты».
        private async Task OpenBookAsync(long bookId, string? startCfi = null)
        {
            Book? book = null;
            if (!TryRun(() => book = _bookRepo.GetById(bookId))) return;
            if (book == null) return;

            // Файл книги лежит там, где был при добавлении. Если его убрали, сообщаем и остаёмся в библиотеке.
            if (!File.Exists(book.FilePath))
            {
                MessageBox.Show(this,
                    "Файл книги не найден по сохранённому пути:\n" + book.FilePath +
                    "\n\nВозможно, его переместили или удалили. Книга осталась в библиотеке, " +
                    "вернуть файл на место можно в любой момент.",
                    "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ReaderScreen.Visibility = Visibility.Visible;
            await ReaderScreen.OpenAsync(book, startCfi);
        }

        /// Кнопка «Библиотека»: Экран 3 -> Экран 1. Список обновляем, чтобы сразу видеть новый процент прочитанного.
        private void ReaderScreen_CloseRequested(object? sender, EventArgs e)
        {
            ReaderScreen.Visibility = Visibility.Collapsed;
            RefreshBooks();
            if (!_booksViewActive) NotesScreen.Reload(); // в книге могли появиться новые выделения
        }

        private static CustomPopupPlacement[] CenterUnderTarget(Size popupSize, Size targetSize, Point offset) =>
            new[]
            {
                new CustomPopupPlacement(
                    new Point((targetSize.Width - popupSize.Width) / 2, targetSize.Height),
                    PopupPrimaryAxis.None)
            };

        // ============ ОШИБКИ БАЗЫ И ФАЙЛОВ ============

        /// Выполняет действие и вместо падения программы показывает понятное сообщение.
        private bool TryRun(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this,
                    "Не удалось выполнить операцию с базой данных или файлом.\n\n" + ex.Message,
                    "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        // ============ СПИСОК КНИГ ============

        /// Перечитывает книги из базы с учётом выбранных полки, жанра и текста поиска.
        private void RefreshBooks()
        {
            var books = new List<Book>();
            var search = SearchTextBox.Text;

            // При временном сбое базы сохраняем предыдущий список. Ранее books
            // оставался пустым и интерфейс показывал, будто все книги исчезли.
            if (!TryRun(() =>
            {
                // Если выбранного жанра больше нет ни у одной книги, сбрасываем фильтр
                var genres = _bookRepo.GetGenres();
                if (_activeGenre != null && !genres.Contains(_activeGenre, StringComparer.CurrentCultureIgnoreCase))
                {
                    _activeGenre = null;
                    SelectedGenreText.Text = AllGenres;
                }

                bool noShelf = _activeShelfId == NoShelfId;
                long? shelfFilter = _activeShelfId is > 0 ? _activeShelfId : null;
                books = _bookRepo.Get(genre: _activeGenre, shelfId: shelfFilter, noShelf: noShelf, search: search);
            })) return;

            _cards = books.Select(b => new BookCardViewModel(b)).ToList();
            BooksList.ItemsSource = _cards;

            bool filtered = _activeGenre != null || _activeShelfId != null || !string.IsNullOrWhiteSpace(search);
            EmptyText.Text = filtered
                ? "Ничего не найдено"
                : "Библиотека пока пуста.\nНажмите «Добавить книгу», чтобы загрузить первую.";
            EmptyText.Visibility = _cards.Count == 0 && BooksArea.Visibility == Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        // ============ ВЕРХНЯЯ ПАНЕЛЬ: ЖАНРЫ ============

        // Срабатывает ДО клика. Если список открыт, закрываем его и гасим клик, чтобы он не открылся снова
        private void GenreButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (GenrePopup.IsOpen)
            {
                GenrePopup.IsOpen = false;
                e.Handled = true;
            }
        }

        private void GenreButton_Click(object sender, RoutedEventArgs e)
        {
            // Если список только что закрылся от этого же нажатия, заново не открываем
            if ((DateTime.UtcNow - _genreClosedAt).TotalMilliseconds < 250) return;

            BuildGenreList(); // жанры берём из базы, чтобы в списке были актуальные

            // Карточка чуть шире кнопки, чтобы список выглядел аккуратно по центру
            GenreCard.Width = Math.Max(GenreButton.ActualWidth, 240);
            GenrePopup.IsOpen = true;
        }

        private void GenrePopup_Opened(object? sender, EventArgs e)
        {
            UiAnimations.DropIn(GenreCard);
            UiAnimations.Rotate(GenreArrowRotation, 180);
        }

        private void GenrePopup_Closed(object? sender, EventArgs e)
        {
            _genreClosedAt = DateTime.UtcNow;
            UiAnimations.Rotate(GenreArrowRotation, 0);
        }

        private void BuildGenreList()
        {
            GenreList.Children.Clear();
            AddGenreItem(AllGenres, _activeGenre == null);

            var genres = new List<string>();
            TryRun(() => genres = _bookRepo.GetGenres());
            foreach (var genre in genres)
                AddGenreItem(genre, string.Equals(genre, _activeGenre, StringComparison.CurrentCultureIgnoreCase));
        }

        private void AddGenreItem(string text, bool isChecked)
        {
            var row = new Button
            {
                Content = text,
                Style = (Style)FindResource("DropRow"),
                Tag = isChecked ? "checked" : null // галочка справа у выбранного жанра
            };
            if (isChecked) row.FontWeight = FontWeights.SemiBold;
            row.Click += GenreItem_Click;
            GenreList.Children.Add(row);
        }

        // Выбор жанра
        private void GenreItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Content: string text })
            {
                _activeGenre = text == AllGenres ? null : text;
                SelectedGenreText.Text = text;
                GenrePopup.IsOpen = false;
                SetBooksView(true);
                RefreshBooks();
            }
        }

        // ============ ВЕРХНЯЯ ПАНЕЛЬ: ПОИСК И ДОБАВЛЕНИЕ ============

        // Поиск по названию и автору: список обновляется по мере ввода
        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchTextBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (!_ready) return;
            SetBooksView(true);
            RefreshBooks();
        }

        // Кнопка "Добавить книгу"
        private void AddBook_Click(object sender, RoutedEventArgs e)
        {
            long? preselected = _activeShelfId is > 0 ? _activeShelfId : null;
            var window = new AddBookWindow(_bookRepo, RealShelves.ToList(), preselected) { Owner = this };
            if (window.ShowDialog() == true)
            {
                SetBooksView(true);
                RefreshBooks();
            }
        }

        // ============ МЕНЮ КНИГИ («···» на плитке) ============

        private void BookMenu_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: long bookId } button) return;
            var card = _cards.FirstOrDefault(c => c.Id == bookId);
            if (card == null) return;

            ShowBookMenu(button, card);
        }

        /// Всплывающее меню книги в том же стиле, что и список жанров.
        /// Два «экрана»: основное меню и выбор полки.
        private void ShowBookMenu(Button anchor, BookCardViewModel card)
        {
            const double width = 236;

            var list = new StackPanel();
            var panel = new Border { Style = (Style)FindResource("DropCard"), Width = width, Child = list };
            var popup = new Popup
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.None,
                HorizontalOffset = anchor.ActualWidth - width - 14, // правый край меню по правому краю кнопки
                Child = panel
            };

            Button Row(string text, Action onClick, bool isChecked = false, Color? foreground = null)
            {
                var row = new Button { Content = text, Style = (Style)FindResource("DropRow"), Tag = isChecked ? "checked" : null };
                if (foreground != null) row.Foreground = new SolidColorBrush(foreground.Value);
                if (isChecked) row.FontWeight = FontWeights.SemiBold;
                row.Click += (_, _) => onClick();
                return row;
            }

            Border Divider() => new()
            {
                Height = 1,
                Margin = new Thickness(8, 6, 8, 6),
                Background = new SolidColorBrush(Color.FromRgb(0xE6, 0xDF, 0xD5))
            };

            void Move(long? shelfId)
            {
                popup.IsOpen = false;
                if (TryRun(() => _bookRepo.SetShelf(card.Id, shelfId)))
                    RefreshBooks();
            }

            void ShowMain()
            {
                list.Children.Clear();
                list.Children.Add(Row("Переместить на полку  ›", ShowShelves));
                list.Children.Add(Row("Изменить жанр…", () => { popup.IsOpen = false; ChangeGenre(card); }));
                list.Children.Add(Divider());
                list.Children.Add(Row("Удалить книгу", () => { popup.IsOpen = false; DeleteBook(card); },
                                      foreground: Color.FromRgb(0x9B, 0x2C, 0x2C)));
            }

            void ShowShelves()
            {
                list.Children.Clear();
                list.Children.Add(Row("‹  Назад", ShowMain));
                list.Children.Add(Divider());
                list.Children.Add(Row("Без полки", () => Move(null), isChecked: card.ShelfId == null));
                foreach (var shelf in RealShelves)
                {
                    var id = shelf.Id;
                    list.Children.Add(Row(shelf.Name, () => Move(id), isChecked: card.ShelfId == id));
                }
            }

            popup.Opened += (_, _) => UiAnimations.DropIn(panel);
            ShowMain();
            popup.IsOpen = true;
        }

        private void ChangeGenre(BookCardViewModel card)
        {
            var dialog = new InputDialog("Изменить жанр", $"Жанр книги «{card.Title}»", card.Genre,
                                         "Сохранить", allowEmpty: true) { Owner = this };
            if (dialog.ShowDialog() != true) return;

            if (TryRun(() => _bookRepo.SetGenre(card.Id, dialog.Value)))
                RefreshBooks();
        }

        private void DeleteBook(BookCardViewModel card)
        {
            var answer = MessageBox.Show(this,
                $"Удалить книгу «{card.Title}» из библиотеки?\n\nЕё выделения и заметки тоже будут удалены. Сам файл книги на диске останется.",
                "Удаление книги", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            // Выделения удаляются каскадом средствами базы. Файл обложки удаляем уже после записи в базе.
            if (TryRun(() => _bookRepo.Delete(card.Id)))
            {
                CoverStorage.TryDelete(card.CoverPath);
                RefreshBooks();
            }
        }

        // ============ МЕНЮ (КНИГИ / ЗАМЕТКИ) ============

        private void MenuBooks_Click(object sender, MouseButtonEventArgs e)
        {
            // «Книги» показывает ВСЮ библиотеку, включая книги после удаления
            // заметки. Скрытые фильтры (жанр/поиск) не должны оставаться активными.
            _activeShelfId = null;
            _activeGenre = null;
            SelectedGenreText.Text = AllGenres;
            SyncShelfSelection();
            if (!string.IsNullOrEmpty(SearchTextBox.Text)) SearchTextBox.Clear();
            SetBooksView(true);
            RefreshBooks();
        }

        private void MenuNotes_Click(object sender, MouseButtonEventArgs e)
        {
            SetBooksView(false);
        }

        private bool IsActiveMenu(Border border) => border == (_booksViewActive ? MenuBooks : MenuNotes);

        private void Menu_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is Border border && !IsActiveMenu(border))
                UiAnimations.AnimateBackground(border, MenuHover);
        }

        private void Menu_MouseLeave(object sender, MouseEventArgs e)
        {
            if (sender is Border border && !IsActiveMenu(border))
                UiAnimations.AnimateBackground(border, MenuIdle);
        }

        /// Переключает центральную часть: библиотека или раздел «Заметки и цитаты».
        private void SetBooksView(bool showBooks)
        {
            _booksViewActive = showBooks;
            SetMenuState(MenuBooks, TextBooks, IconBooks, showBooks);
            SetMenuState(MenuNotes, TextNotes, IconNotes, !showBooks);

            BooksArea.Visibility = showBooks ? Visibility.Visible : Visibility.Collapsed;
            NotesScreen.Visibility = showBooks ? Visibility.Collapsed : Visibility.Visible;
            if (!showBooks) NotesScreen.Reload();
            // В разделе заметок верхняя панель другая: вместо жанров, поиска и «Добавить книгу» кнопка «Экспорт в файл»
            NotesHeader.Visibility = showBooks ? Visibility.Collapsed : Visibility.Visible;
            GenreButton.Visibility = showBooks ? Visibility.Visible : Visibility.Collapsed;
            SearchBorder.Visibility = showBooks ? Visibility.Visible : Visibility.Collapsed;
            AddBookButton.Visibility = showBooks ? Visibility.Visible : Visibility.Collapsed;
            ExportButton.Visibility = showBooks ? Visibility.Collapsed : Visibility.Visible;
            EmptyText.Visibility = showBooks && _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetMenuState(Border border, TextBlock text, Shape icon, bool active)
        {
            UiAnimations.AnimateBackground(border, active ? Brown : MenuIdle);
            UiAnimations.AnimateForeground(text, active ? Cream : Brown);
            UiAnimations.AnimateFill(icon, active ? Cream : Brown);
            text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // ============ СВОРАЧИВАНИЕ ПОЛОК ============

        private void ShelvesHeader_Click(object sender, MouseButtonEventArgs e)
        {
            _isShelvesExpanded = !_isShelvesExpanded;
            ShelvesContainer.Visibility = _isShelvesExpanded ? Visibility.Visible : Visibility.Collapsed;
            UiAnimations.Rotate(ShelvesArrowRotation, _isShelvesExpanded ? 0 : 180);
        }

        // ============ РАБОТА С ПОЛКАМИ ============

        private void LoadShelves()
        {
            var shelves = new List<Shelf>();
            TryRun(() => shelves = _shelfRepo.GetAll());

            _shelfItems.Clear();
            foreach (var shelf in shelves)
                _shelfItems.Add(shelf);
            _shelfItems.Add(new Shelf { Id = NoShelfId, Name = "Без полки" });

            // Если выбранную полку удалили, сбрасываем выбор
            if (_activeShelfId != null && _shelfItems.All(s => s.Id != _activeShelfId))
                _activeShelfId = null;

            SyncShelfSelection();
        }

        /// Подсвечивает в списке ту полку, которая сейчас выбрана как фильтр (или никакую).
        private void SyncShelfSelection()
        {
            ShelvesList.SelectedItem = _shelfItems.FirstOrDefault(s => s.Id == _activeShelfId);
        }

        private void ShelvesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Подсветка работает автоматически через XAML
        }

        private void Shelf_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Grid { Tag: long shelfId }) return;

            var shelf = _shelfItems.FirstOrDefault(s => s.Id == shelfId);
            if (shelf == null) return;

            if (_isEditMode)
            {
                // «Без полки» служебная, её нельзя переименовать или удалить
                if (shelfId != NoShelfId) EditShelf(shelf);
                else SyncShelfSelection();
                return;
            }

            // Обычный режим: клик по полке показывает только её книги, повторный клик снимает фильтр
            _activeShelfId = _activeShelfId == shelfId ? null : shelfId;
            SyncShelfSelection();
            SetBooksView(true);
            RefreshBooks();
        }

        private void EditShelf(Shelf shelf)
        {
            var dialog = new InputDialog("Редактирование полки", "Название полки", shelf.Name,
                                         "Сохранить", deleteText: "Удалить полку", emojiShortcuts: true) { Owner = this };
            dialog.ShowDialog();

            switch (dialog.Result)
            {
                case InputDialogResult.Ok:
                    if (dialog.Value != shelf.Name)
                    {
                        bool renamed = false;
                        if (TryRun(() => renamed = _shelfRepo.Rename(shelf.Id, dialog.Value)))
                        {
                            if (renamed) LoadShelves();
                            else MessageBox.Show(this, "Полка с таким названием уже существует!", "Weave",
                                                 MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                    }
                    break;

                case InputDialogResult.Delete:
                    var answer = MessageBox.Show(this,
                        $"Удалить полку «{shelf.Name}»?\n\nКниги с этой полки не удаляются, они перейдут в «Без полки».",
                        "Удаление полки", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer == MessageBoxResult.Yes && TryRun(() => _shelfRepo.Delete(shelf.Id)))
                    {
                        LoadShelves();
                        RefreshBooks(); // книги удалённой полки теперь «Без полки»
                    }
                    break;
            }

            SyncShelfSelection(); // вернуть подсветку на ту полку, которая выбрана как фильтр
        }

        private void AddShelf_Click(object sender, MouseButtonEventArgs e)
        {
            var dialog = new InputDialog("Новая полка", "Название полки", "", "Создать", emojiShortcuts: true) { Owner = this };
            if (dialog.ShowDialog() != true) return;

            bool added = false;
            if (TryRun(() => added = _shelfRepo.Add(new Shelf { Name = dialog.Value })))
            {
                if (added) LoadShelves();
                else MessageBox.Show(this, "Полка с таким названием уже существует!", "Weave",
                                     MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        // ============ РЕЖИМ РЕДАКТИРОВАНИЯ ============

        private void MenuEdit_Click(object sender, MouseButtonEventArgs e)
        {
            _isEditMode = !_isEditMode;

            if (_isEditMode)
            {
                TextEdit.Foreground = Brushes.DarkRed;
                TextEdit.FontWeight = FontWeights.Bold;
                IconEdit.Fill = Brushes.DarkRed;
            }
            else
            {
                var normalColor = new SolidColorBrush(Brown);
                TextEdit.Foreground = normalColor;
                TextEdit.FontWeight = FontWeights.Normal;
                IconEdit.Fill = normalColor;
            }
        }
    }
}
