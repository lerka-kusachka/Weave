using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Weave.ViewModels;

namespace Weave.Services;

/// Выгрузка заметок и цитат в файл. Формат выбирается по расширению: .md, .txt или .json.
public static class NotesExportService
{
    public static void Save(string path, IReadOnlyList<NoteCardViewModel> items)
    {
        var text = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".json" => ToJson(items),
            ".txt" => ToText(items),
            _ => ToMarkdown(items)
        };
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// Группы по книгам (книги по алфавиту), внутри книги записи в порядке создания.
    private static IEnumerable<IGrouping<long, NoteCardViewModel>> ByBook(IEnumerable<NoteCardViewModel> items) =>
        items.OrderBy(i => i.BookTitle, StringComparer.CurrentCultureIgnoreCase)
             .ThenBy(i => i.BookId)
             .ThenBy(i => i.CreatedAt)
             .GroupBy(i => i.BookId);

    private static string ToMarkdown(IReadOnlyList<NoteCardViewModel> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Заметки и цитаты");
        sb.AppendLine();
        sb.AppendLine($"Экспорт из Weave, {DateTime.Now:dd.MM.yyyy HH:mm}");

        foreach (var group in ByBook(items))
        {
            var first = group.First();
            sb.AppendLine();
            sb.AppendLine("## " + first.Source);

            foreach (var item in group)
            {
                sb.AppendLine();
                foreach (var line in item.Text.ReplaceLineEndings("\n").Split('\n'))
                    sb.AppendLine("> " + line);

                if (item.HasNote)
                {
                    sb.AppendLine();
                    sb.AppendLine("**Заметка:** " + item.Note!.ReplaceLineEndings(" "));
                }

                sb.AppendLine();
                sb.AppendLine($"*{item.DateText}{(item.IsQuote ? " · цитата" : "")}*");
            }
        }
        return sb.ToString();
    }

    private static string ToText(IReadOnlyList<NoteCardViewModel> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ЗАМЕТКИ И ЦИТАТЫ");
        sb.AppendLine($"Экспорт из Weave, {DateTime.Now:dd.MM.yyyy HH:mm}");

        foreach (var group in ByBook(items))
        {
            sb.AppendLine();
            sb.AppendLine("=== " + group.First().Source + " ===");

            foreach (var item in group)
            {
                sb.AppendLine();
                sb.AppendLine("«" + item.Text.ReplaceLineEndings(" ") + "»");
                if (item.HasNote)
                    sb.AppendLine("Заметка: " + item.Note!.ReplaceLineEndings(" "));
                sb.AppendLine($"({item.DateText}{(item.IsQuote ? ", цитата" : "")})");
            }
        }
        return sb.ToString();
    }

    private static string ToJson(IReadOnlyList<NoteCardViewModel> items)
    {
        var data = ByBook(items).SelectMany(g => g).Select(i => new
        {
            book = i.BookTitle,
            author = i.BookAuthor,
            type = i.IsQuote ? "quote" : "note",
            text = i.Text,
            note = i.Note,
            color = i.ColorName,
            createdAt = i.CreatedAt.ToUniversalTime().ToString("o")
        });

        return JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping // русские буквы остаются буквами, а не \u0410
        });
    }
}
