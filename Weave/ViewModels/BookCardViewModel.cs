using System.Windows.Media;
using Weave.Data;
using Weave.Services;

namespace Weave.ViewModels;

/// Данные одной плитки книги в библиотеке.
public class BookCardViewModel
{
    // Цвета «заглушек» обложек из макета. Цвет выбирается по хешу книги, поэтому он всегда один и тот же.
    private static readonly Brush[] Palette = new[]
    {
        "#4F8062", "#862B30", "#773D84", "#84634F",
        "#3A4F7A", "#BD5722", "#3F7D82", "#D6BA17"
    }.Select(hex =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return (Brush)brush;
    }).ToArray();

    public static Brush PickFill(string fileHash) =>
        Palette[fileHash.Sum(c => (int)c) % Palette.Length];

    public BookCardViewModel(Book book)
    {
        Id = book.Id;
        Title = book.Title;
        Author = book.Author;
        Genre = book.Genre;
        ShelfId = book.ShelfId;
        CoverPath = book.CoverPath;
        Progress = Math.Clamp(book.ProgressPercent, 0, 100);
        Cover = CoverStorage.Load(book.CoverPath);
        Fill = PickFill(book.FileHash);
    }

    public long Id { get; }
    public string Title { get; }
    public string Author { get; }
    public string Genre { get; }
    public long? ShelfId { get; }
    public string? CoverPath { get; }
    public double Progress { get; }
    public string ProgressText => $"{(int)Math.Round(Progress)}%";
    public ImageSource? Cover { get; }
    public Brush Fill { get; }
}
