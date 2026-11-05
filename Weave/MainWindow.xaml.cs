using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Weave.Data;

namespace Weave
{
    public partial class MainWindow : Window
    {
        private ObservableCollection<Shelf> _shelves = new();
        private ShelfRepository _shelfRepo;

        // Флаг: включен ли режим редактирования полок
        private bool _isEditMode = false;
        // Флаг: свернуты ли полки
        private bool _isShelvesExpanded = true;

        public MainWindow()
        {
            InitializeComponent();
            _shelfRepo = new ShelfRepository(App.Db);
            ShelvesList.ItemsSource = _shelves;
            LoadShelves();
        }

        // ============ МЕНЮ ============

        private void MenuBooks_Click(object sender, MouseButtonEventArgs e)
        {
            // Меняем цвета текста и иконок на светлые (#F7F2EA)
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
            menuIcon.Fill = activeColor; // Меняем цвет иконки!
        }

        private void SetInactiveMenu(Border menuBorder, TextBlock menuText, Rectangle menuIcon)
        {
            var inactiveColor = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#524334"));
            menuBorder.Background = Brushes.Transparent;
            menuText.Foreground = inactiveColor;
            menuText.FontWeight = FontWeights.Normal;
            menuIcon.Fill = inactiveColor; // Меняем цвет иконки!
        }

        // ============ СВОРАЧИВАНИЕ ПОЛОК ============

        private void ShelvesHeader_Click(object sender, MouseButtonEventArgs e)
        {
            _isShelvesExpanded = !_isShelvesExpanded;

            if (_isShelvesExpanded)
            {
                ShelvesContainer.Visibility = Visibility.Visible;
                ShelvesArrowRotation.Angle = 0; // Стрелочка вниз
            }
            else
            {
                ShelvesContainer.Visibility = Visibility.Collapsed;
                ShelvesArrowRotation.Angle = -90; // Стрелочка поворачивается вправо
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

        private void Shelf_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is StackPanel panel && panel.Tag is long shelfId)
            {
                var shelf = _shelves.FirstOrDefault(s => s.Id == shelfId);
                if (shelf == null) return;

                if (_isEditMode)
                {
                    // РЕЖИМ РЕДАКТИРОВАНИЯ: Спрашиваем новое имя или удаление
                    string newName = Microsoft.VisualBasic.Interaction.InputBox(
                        $"Введите новое название для полки «{shelf.Name}».\n(Или оставьте пустым, чтобы УДАЛИТЬ полку)",
                        "Редактирование полки", shelf.Name);

                    if (string.IsNullOrWhiteSpace(newName))
                    {
                        // Если поле пустое - удаляем
                        var result = MessageBox.Show($"Вы уверены, что хотите удалить полку «{shelf.Name}»?", "Удаление", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                        if (result == MessageBoxResult.Yes)
                        {
                            _shelfRepo.Delete(shelf.Id);
                            LoadShelves();
                        }
                    }
                    else if (newName != shelf.Name)
                    {
                        // Переименовываем
                        bool success = _shelfRepo.Rename(shelf.Id, newName);
                        if (success) LoadShelves();
                        else MessageBox.Show("Полка с таким названием уже существует!");
                    }
                }
                else
                {
                    // ОБЫЧНЫЙ РЕЖИМ: Открываем полку (в будущем тут будет загрузка книг)
                    MessageBox.Show($"Открываем полку: {shelf.Name}");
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
            _isEditMode = !_isEditMode; // Переключаем режим

            if (_isEditMode)
            {
                TextEdit.Text = "Готово";
                TextEdit.Foreground = Brushes.DarkRed; // Подсвечиваем, что режим включен
                MessageBox.Show("Режим редактирования включен.\nНажмите на любую полку, чтобы переименовать или удалить её.", "Подсказка");
            }
            else
            {
                TextEdit.Text = "Редактировать";
                TextEdit.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#524334"));
            }
        }
    }
}