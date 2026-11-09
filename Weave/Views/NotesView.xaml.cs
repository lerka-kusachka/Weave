using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Weave.Data;
using Weave.Services;
using Weave.ViewModels;

namespace Weave.Views;

/// Экран 4 — «Заметки и цитаты».
/// Показывает все выделения из всех книг, фильтрует по вкладкам, выгружает в файл,
/// открывает книгу на нужном месте и удаляет записи.
public partial class NotesView : UserControl
{
    private enum Tab { All, Notes, Quotes }

    private readonly BookRepository _books;
    private readonly HighlightRepository _highlights;

    private List<NoteCardViewModel> _all = new();
    private List<NoteCardViewModel> _shown = new();
    private Tab _tab = Tab.All;

    /// Кнопка «К месту в книге»: id книги и позиция (CFI).
    public event Action<long, string>? OpenRequested;

    public NotesView()
    {
        InitializeComponent();
        _books = new BookRepository(App.Db);
        _highlights = new HighlightRepository(App.Db);
        UpdateTabs();
    }

    // ============ ДАННЫЕ ============

    /// Перечитывает выделения из базы. Вызывать при каждом показе раздела.
    public void Reload()
    {
        var cards = new List<NoteCardViewModel>();
        try
        {
            foreach (var book in _books.Get())
                foreach (var h in _highlights.GetByBook(book.Id))
                    cards.Add(new NoteCardViewModel(h, book));
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            MessageBox.Show(Window.GetWindow(this),
                "Не удалось прочитать заметки из базы данных.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        _all = cards.OrderByDescending(c => c.CreatedAt).ToList();
        ApplyFilter();
    }

    // «Заметки»: всё, что не помечено как цитата, плюс цитаты, к которым есть заметка. «Цитаты»: всё, что помечено «в цитаты».
    private static bool InNotes(NoteCardViewModel c) => !c.IsQuote || c.HasNote;

    private void ApplyFilter()
    {
        _shown = _tab switch
        {
            Tab.Notes => _all.Where(InNotes).ToList(),
            Tab.Quotes => _all.Where(c => c.IsQuote).ToList(),
            _ => _all.ToList()
        };
        NotesList.ItemsSource = _shown;
        UpdateTabs();

        EmptyText.Text = _shown.Count > 0
            ? ""
            : _all.Count == 0
                ? "Здесь пока пусто.\nВыделите текст в книге и нажмите «Заметка» или «В цитаты»."
                : "В этой вкладке пока ничего нет.";
    }

    // ============ ВКЛАДКИ ============

    private void UpdateTabs()
    {
        SetTab(TabAll, _tab == Tab.All);
        SetTab(TabNotes, _tab == Tab.Notes);
        SetTab(TabQuotes, _tab == Tab.Quotes);
    }

    private void SetTab(Button button, bool active) =>
        button.Style = (Style)FindResource(active ? "DarkPillButton" : "PillButton");

    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        _tab = Enum.Parse<Tab>(name);
        ApplyFilter();
    }

    // ============ КАРТОЧКИ ============

    private NoteCardViewModel? FindCard(object sender) =>
        sender is Button { Tag: long id } ? _shown.FirstOrDefault(c => c.Id == id) : null;

    private void GoTo_Click(object sender, RoutedEventArgs e)
    {
        var card = FindCard(sender);
        if (card != null) OpenRequested?.Invoke(card.BookId, card.Position);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var card = FindCard(sender);
        if (card == null) return;

        var answer = MessageBox.Show(Window.GetWindow(this),
            "Удалить эту запись?\n\nОна пропадёт из раздела и перестанет подсвечиваться в тексте книги. " +
            "Сама книга не изменится.",
            "Weave", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            _highlights.Delete(card.Id);
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            MessageBox.Show(Window.GetWindow(this),
                "Не удалось удалить запись.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Reload();
    }

    // ============ ЭКСПОРТ ============

    /// Кнопка «Экспорт в файл» в верхней панели: выгружает то, что показано на вкладке, в Markdown, TXT или JSON.
    public void Export()
    {
        var owner = Window.GetWindow(this);

        if (_shown.Count == 0)
        {
            MessageBox.Show(owner, "Выгружать пока нечего: на этой вкладке нет записей.",
                "Weave", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Экспорт заметок и цитат",
            Filter = "Markdown (*.md)|*.md|Текстовый файл (*.txt)|*.txt|JSON (*.json)|*.json",
            FilterIndex = 1,
            DefaultExt = ".md",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = _tab switch
            {
                Tab.Notes => "Заметки",
                Tab.Quotes => "Цитаты",
                _ => "Заметки и цитаты"
            }
        };
        if (dialog.ShowDialog(owner) != true) return;

        try
        {
            NotesExportService.Save(dialog.FileName, _shown);
            MessageBox.Show(owner, $"Готово. Записей выгружено: {_shown.Count}.\n\n{dialog.FileName}",
                "Weave", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, "Не удалось сохранить файл.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
