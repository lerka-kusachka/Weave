using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Weave.Data;

namespace Weave.ViewModels;

/// Данные одной карточки в разделе «Заметки и цитаты».
public class NoteCardViewModel
{
    // Те же цвета, что у маркеров в окне чтения
    private static readonly Dictionary<string, Brush> Palette = new()
    {
        ["yellow"] = Make("#F2D45C"),
        ["green"] = Make("#8DC891"),
        ["blue"] = Make("#7DB4E0"),
        ["pink"] = Make("#EE9DBB")
    };

    private static readonly CultureInfo Ru = new("ru-RU");

    private static Brush Make(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    public NoteCardViewModel(Highlight h, Book book)
    {
        Id = h.Id;
        BookId = book.Id;
        Position = h.Position;
        Text = h.Text;
        Note = string.IsNullOrWhiteSpace(h.Note) ? null : h.Note.Trim();
        IsQuote = h.IsQuote;
        ColorName = h.Color;
        CreatedAt = h.CreatedAt.ToLocalTime();
        BookTitle = book.Title;
        BookAuthor = book.Author;
        ColorBrush = Palette.TryGetValue(h.Color, out var b) ? b : Palette["yellow"];
    }

    public long Id { get; }
    public long BookId { get; }
    public string Position { get; }          // CFI: по нему открываем книгу на этом месте
    public string Text { get; }
    public string? Note { get; }
    public bool IsQuote { get; }
    public string ColorName { get; }
    public DateTime CreatedAt { get; }
    public string BookTitle { get; }
    public string BookAuthor { get; }
    public Brush ColorBrush { get; }

    public bool HasNote => Note != null;

    public string Source => string.IsNullOrWhiteSpace(BookAuthor) ? BookTitle : $"{BookTitle} — {BookAuthor}";
    /// Строка под текстом, как на макете: «Книга · Автор · цитата».
    public string Meta
    {
        get
        {
            var kind = IsQuote ? "цитата" : HasNote ? "заметка" : "выделение";
            return string.IsNullOrWhiteSpace(BookAuthor)
                ? $"{BookTitle} · {kind}"
                : $"{BookTitle} · {BookAuthor} · {kind}";
        }
    }

    public string DateText => CreatedAt.ToString("d MMMM yyyy, HH:mm", Ru);

    public Visibility NoteVisibility => HasNote ? Visibility.Visible : Visibility.Collapsed;
    public Visibility QuoteBadgeVisibility => IsQuote ? Visibility.Visible : Visibility.Collapsed;
}
