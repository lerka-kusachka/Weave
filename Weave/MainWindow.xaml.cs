using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Weave.Data;
using Microsoft.Win32;

namespace Weave
{
    public partial class MainWindow : Window
    {
        private ObservableCollection<Shelf> _shelves = new();
        private ShelfRepository _shelfRepo;
        private bool _isEditMode = false;
        private bool _isShelvesExpanded = true;

        public MainWindow()
        {
            InitializeComponent();
            _shelfRepo = new ShelfRepository(App.Db);
            ShelvesList.ItemsSource = _shelves;
            LoadShelves();
        }

        // ============ ВЕРХНЯЯ ПАНЕЛЬ ============

        // Срабатывает ДО клика. Если список открыт - закрываем его
        private void GenreButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (GenrePopup.IsOpen)
            {
                GenrePopup.IsOpen = false; // Закроется, стрелка вернется вниз через событие Closed
                e.Handled = true; // Блокируем клик, чтобы список не открылся снова
            }
        }

        // Срабатывает ПОСЛЕ клика (если мы его не заблокировали выше)
        private void GenreButton_Click(object sender, MouseButtonEventArgs e)
        {
            // Переключаем список (Открыт -> Закрыт, Закрыт -> Открыт)
            GenrePopup.IsOpen = !GenrePopup.IsOpen;

            // Крутим стрелочку. Как у полок: Открыто = Angle 0 (вниз), Закрыто = Angle 180 (вверх)
            // Если у тебя картинка перевернута, просто поменяй 0 и 180 местами.
            GenreArrowRotation.Angle = GenrePopup.IsOpen ? 0 : 180;

            // Блокируем клик, чтобы WPF не закрыл попап автоматически
            e.Handled = true;
        }

        // Когда меню закрывается (клик мимо или выбор жанра) - возвращаем стрелочку
        private void GenrePopup_Closed(object sender, EventArgs e)
        {
            GenreArrowRotation.Angle = 180; // Возвращаем в положение "закрыто"
        }

        // Выбор жанра
        private void GenreItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBlock textBlock)
            {
                SelectedGenreText.Text = textBlock.Text;
                GenrePopup.IsOpen = false;
                // Стрелочка сама вернется в нужное положение через событие Closed
            }
        }

        // Заглушка для поиска
        private void SearchTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (SearchTextBox.Text == "Найти книгу")
            {
                SearchTextBox.Text = "";
                SearchTextBox.Foreground = Brushes.Black;
            }
        }

        private void SearchTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SearchTextBox.Text))
            {
                SearchTextBox.Text = "Найти книгу";
                SearchTextBox.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#524334"));
            }
        }

        // Кнопка "Добавить книгу"
        private void AddBook_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog
            {
                Filter = "Книги EPUB (*.epub)|*.epub|Все файлы (*.*)|*.*",
                Title = "Выберите книгу для добавления"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                string filePath = openFileDialog.FileName;
                MessageBox.Show($"Вы выбрали файл:\n{filePath}\n\n(Здесь будет парсинг книги)", "В разработке");
            }
        }

        // ============ МЕНЮ (КНИГИ / ЗАМЕТКИ) ============

        private void MenuBooks_Click(object sender, MouseButtonEventArgs e)
        {
            SetActiveMenu(MenuBooks, TextBooks, IconBooks);
            SetInactiveMenu(MenuNotes, TextNotes, IconNotes);
        }

        private void MenuNotes_Click(object sender, MouseButtonEventArgs e)
        {
            SetActiveMenu(MenuNotes, TextNotes, IconNotes);
            SetInactiveMenu(MenuBooks, TextBooks, IconBooks);
        }

        private void SetActiveMenu(Border menuBorder, TextBlock menuText, Rectangle menuIcon)
        {
            var activeColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F7F2EA"));
            menuBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#524334"));
            menuText.Foreground = activeColor;
            menuText.FontWeight = FontWeights.SemiBold;
            menuIcon.Fill = activeColor;
        }

        private void SetInactiveMenu(Border menuBorder, TextBlock menuText, Rectangle menuIcon)
        {
            var inactiveColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#524334"));
            menuBorder.Background = Brushes.Transparent;
            menuText.Foreground = inactiveColor;
            menuText.FontWeight = FontWeights.Normal;
            menuIcon.Fill = inactiveColor;
        }

        // ============ СВОРАЧИВАНИЕ ПОЛОК ============

        private void ShelvesHeader_Click(object sender, MouseButtonEventArgs e)
        {
            _isShelvesExpanded = !_isShelvesExpanded;

            if (_isShelvesExpanded)
            {
                ShelvesContainer.Visibility = Visibility.Visible;
                ShelvesArrowRotation.Angle = 0; // Вниз
            }
            else
            {
                ShelvesContainer.Visibility = Visibility.Collapsed;
                ShelvesArrowRotation.Angle = 180; // ВВЕРХ
            }
        }

        // ============ РАБОТА С ПОЛКАМИ ============

        private void LoadShelves()
        {
            _shelves.Clear();
            foreach (var shelf in _shelfRepo.GetAll())
            {
                _shelves.Add(shelf);
            }
        }

        private void ShelvesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Подсветка работает автоматически через XAML
        }

        private void Shelf_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Grid grid && grid.Tag is long shelfId)
            {
                var shelf = _shelves.FirstOrDefault(s => s.Id == shelfId);
                if (shelf == null) return;

                if (_isEditMode)
                {
                    string newName = Microsoft.VisualBasic.Interaction.InputBox(
                        $"Введите новое название для полки «{shelf.Name}».\n(Или оставьте пустым, чтобы УДАЛИТЬ полку)",
                        "Редактирование полки", shelf.Name);

                    if (string.IsNullOrWhiteSpace(newName))
                    {
                        var result = MessageBox.Show($"Вы уверены, что хотите удалить полку «{shelf.Name}»?", "Удаление", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                        if (result == MessageBoxResult.Yes)
                        {
                            _shelfRepo.Delete(shelf.Id);
                            LoadShelves();
                        }
                    }
                    else if (newName != shelf.Name)
                    {
                        bool success = _shelfRepo.Rename(shelf.Id, newName);
                        if (success) LoadShelves();
                        else MessageBox.Show("Полка с таким названием уже существует!");
                    }
                }
            }
        }

        private void AddShelf_Click(object sender, MouseButtonEventArgs e)
        {
            string newShelfName = Microsoft.VisualBasic.Interaction.InputBox("Введите название новой полки:", "Новая полка", "");
            if (!string.IsNullOrWhiteSpace(newShelfName))
            {
                if (_shelfRepo.Add(new Shelf { Name = newShelfName }))
                    LoadShelves();
                else
                    MessageBox.Show("Полка с таким названием уже существует!");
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
                var normalColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#524334"));
                TextEdit.Foreground = normalColor;
                TextEdit.FontWeight = FontWeights.Normal;
                IconEdit.Fill = normalColor;
            }
        }
    }
}