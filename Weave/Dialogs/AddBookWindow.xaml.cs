using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Weave.Data;
using Weave.Services;
using Weave.ViewModels;

namespace Weave.Dialogs;

/// Окно «Добавление книги»: выбор EPUB, автоматическое распознавание данных, выбор жанра и полки.
public partial class AddBookWindow : Window
{
    private readonly IBookRepository _books;
    private readonly List<long?> _shelfIds = new(); // id полок в том же порядке, что и пункты списка

    private string? _filePath;
    private string? _fileHash;
    private byte[]? _coverBytes;

    public AddBookWindow(IBookRepository books, IEnumerable<Shelf> shelves, long? preselectedShelfId)
    {
        InitializeComponent();
        _books = books;

        // Первый пункт списка: книга без полки
        var names = new List<string> { "Без полки" };
        _shelfIds.Add(null);
        foreach (var shelf in shelves)
        {
            names.Add(shelf.Name);
            _shelfIds.Add(shelf.Id);
        }

        ShelfCombo.ItemsSource = names;
        var index = _shelfIds.IndexOf(preselectedShelfId);
        ShelfCombo.SelectedIndex = index >= 0 ? index : 0;

        // Плавное появление выпадающего списка
        ShelfCombo.DropDownOpened += (_, _) =>
        {
            if (ShelfCombo.Template.FindName("DropCard", ShelfCombo) is FrameworkElement card)
                UiAnimations.DropIn(card);
        };
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Книги EPUB (*.epub)|*.epub",
            Title = "Выберите книгу"
        };

        if (dialog.ShowDialog(this) == true)
            LoadFile(dialog.FileName);
    }

    private void LoadFile(string path)
    {
        ImportedBook info;
        try
        {
            info = EpubImportService.Read(path);
        }
        catch (EpubImportException ex)
        {
            // Готовое понятное сообщение (например, про DRM или не-EPUB файл)
            MessageBox.Show(this, ex.Message, "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (Exception ex)
        {
            // Любая другая причина: показываем её текст, чтобы было понятно, что именно не так
            MessageBox.Show(this,
                "Не удалось прочитать файл.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _filePath = path;
        _fileHash = info.Hash;
        _coverBytes = info.CoverBytes;

        FilePathBox.Text = path;
        TitleBox.Text = info.Title;
        AuthorBox.Text = info.Author;
        GenreBox.Text = info.Genre ?? "";

        Cover.Fill = BookCardViewModel.PickFill(info.Hash);
        Cover.ImageSource = CoverStorage.FromBytes(info.CoverBytes);

        bool allFound = info.Author.Length > 0 && info.Genre != null && info.CoverBytes != null;
        HintText.Text = allFound
            ? "Файл распознан: название, автор и обложка найдены автоматически."
            : "Файл распознан, но часть данных не найдена. Проверьте поля и заполните их вручную.";

        AddButton.IsEnabled = true;
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e) => Cover.Title = TitleBox.Text;

    private void AuthorBox_TextChanged(object sender, TextChangedEventArgs e) => Cover.Author = AuthorBox.Text;

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_filePath == null || _fileHash == null) return;

        var title = TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            MessageBox.Show(this, "Введите название книги.", "Weave", MessageBoxButton.OK, MessageBoxImage.Information);
            TitleBox.Focus();
            return;
        }

        try
        {
            string? coverPath = null;
            if (_coverBytes is { Length: > 0 })
                coverPath = CoverStorage.Save(_fileHash, _coverBytes);

            var shelfId = ShelfCombo.SelectedIndex >= 0 ? _shelfIds[ShelfCombo.SelectedIndex] : null;

            var book = new Book
            {
                Title = title,
                Author = AuthorBox.Text.Trim(),
                Genre = GenreBox.Text.Trim(),
                FilePath = _filePath,
                FileHash = _fileHash,
                CoverPath = coverPath,
                ShelfId = shelfId
            };

            if (!_books.Add(book))
            {
                // Уникальный индекс по хешу файла: такая книга уже есть
                MessageBox.Show(this, "Эта книга уже есть в вашей библиотеке.",
                    "Weave", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            DialogResult = true;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Не удалось сохранить книгу.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
