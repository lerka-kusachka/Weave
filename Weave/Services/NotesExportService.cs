using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Weave.ViewModels;

namespace Weave.Services;

/// <summary>
/// Экспорт читательского дневника. DOCX не требует дополнительного NuGet-пакета:
/// документ формируется как стандартный Open XML ZIP-пакет.
/// </summary>
public static class NotesExportService
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Pkg = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static void Save(string path, IReadOnlyList<NoteCardViewModel> items, string title = "Заметки и цитаты")
    {
        if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            SaveWord(path, items, title);
            return;
        }

        var text = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".json" => ToJson(items),
            ".txt" => ToText(items, title),
            ".md" => ToMarkdown(items, title),
            _ => throw new NotSupportedException("Неподдерживаемый формат экспорта.")
        };
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// <summary>Книги в алфавитном порядке, записи — по дате создания.</summary>
    private static IEnumerable<IGrouping<long, NoteCardViewModel>> ByBook(IEnumerable<NoteCardViewModel> items) =>
        items.OrderBy(i => i.BookTitle, StringComparer.CurrentCultureIgnoreCase)
             .ThenBy(i => i.BookId)
             .ThenBy(i => i.CreatedAt)
             .GroupBy(i => i.BookId);

    private static string TypeLabel(NoteCardViewModel item) => item.IsQuote ? "Цитата" : "Заметка";
    private static string BookLabel(NoteCardViewModel item) => $"«{item.BookTitle}»";
    private static string Attribution(NoteCardViewModel item) =>
        string.IsNullOrWhiteSpace(item.BookAuthor)
            ? $"— {BookLabel(item)}"
            : $"— {item.BookAuthor}, {BookLabel(item)}";

    private static string SingleLine(string? value) =>
        (value ?? "").ReplaceLineEndings(" ").Trim();

    private static string ToMarkdown(IReadOnlyList<NoteCardViewModel> items, string title)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Читательский дневник");
        sb.AppendLine();
        sb.AppendLine($"**{title}** · Экспорт из Weave, {DateTime.Now:dd.MM.yyyy}");

        foreach (var group in ByBook(items))
        {
            var first = group.First();
            sb.AppendLine();
            sb.AppendLine("## " + BookLabel(first));
            if (!string.IsNullOrWhiteSpace(first.BookAuthor))
                sb.AppendLine("**Автор:** " + first.BookAuthor);

            foreach (var item in group)
            {
                sb.AppendLine();
                sb.AppendLine($"### {TypeLabel(item)} · {item.DateText}");
                foreach (var line in (item.Text ?? "").ReplaceLineEndings("\n").Split('\n'))
                    sb.AppendLine("> " + line);
                sb.AppendLine();
                sb.AppendLine("*" + Attribution(item) + "*");

                if (item.HasNote)
                {
                    sb.AppendLine();
                    sb.AppendLine("**Моя заметка**");
                    sb.AppendLine(item.Note);
                }
            }
        }
        return sb.ToString();
    }

    private static string ToText(IReadOnlyList<NoteCardViewModel> items, string title)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ЧИТАТЕЛЬСКИЙ ДНЕВНИК");
        sb.AppendLine(title);
        sb.AppendLine($"Экспорт из Weave · {DateTime.Now:dd.MM.yyyy}");

        foreach (var group in ByBook(items))
        {
            var first = group.First();
            sb.AppendLine();
            sb.AppendLine(new string('═', 48));
            sb.AppendLine(BookLabel(first));
            if (!string.IsNullOrWhiteSpace(first.BookAuthor))
                sb.AppendLine("Автор: " + first.BookAuthor);
            sb.AppendLine(new string('═', 48));

            foreach (var item in group)
            {
                sb.AppendLine();
                sb.AppendLine($"{TypeLabel(item).ToUpperInvariant()} · {item.DateText}");
                sb.AppendLine("«" + SingleLine(item.Text) + "»");
                sb.AppendLine(Attribution(item));
                if (item.HasNote)
                {
                    sb.AppendLine();
                    sb.AppendLine("Моя заметка:");
                    sb.AppendLine(item.Note);
                }
                sb.AppendLine(new string('─', 36));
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
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    // ─────────── Word (.docx) ───────────

    private static void SaveWord(string path, IReadOnlyList<NoteCardViewModel> items, string title)
    {
        // FileMode.Create безопасно заменяет файл после подтверждения SaveFileDialog.
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);

        WriteXml(zip, "[Content_Types].xml", new XDocument(
            new XElement(Types + "Types",
                new XElement(Types + "Default", new XAttribute("Extension", "rels"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(Types + "Default", new XAttribute("Extension", "xml"),
                    new XAttribute("ContentType", "application/xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/word/document.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
                new XElement(Types + "Override", new XAttribute("PartName", "/word/styles.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml")))));

        WriteXml(zip, "_rels/.rels", new XDocument(
            new XElement(Pkg + "Relationships",
                new XElement(Pkg + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "word/document.xml")))));

        WriteXml(zip, "word/_rels/document.xml.rels", new XDocument(
            new XElement(Pkg + "Relationships",
                new XElement(Pkg + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
                    new XAttribute("Target", "styles.xml")))));

        WriteXml(zip, "word/styles.xml", BuildStyles());
        WriteXml(zip, "word/document.xml", BuildDocument(items, title));
    }

    private static void WriteXml(ZipArchive zip, string entryName, XDocument document)
    {
        using var stream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            CloseOutput = false
        });
        document.Save(writer);
    }

    private static XDocument BuildDocument(IReadOnlyList<NoteCardViewModel> items, string title)
    {
        var body = new XElement(W + "body");
        body.Add(Paragraph("DiaryTitle", "Читательский дневник"));
        body.Add(Paragraph("DiarySubtitle", title + " · Weave · " + DateTime.Now.ToString("dd.MM.yyyy")));

        foreach (var group in ByBook(items))
        {
            var first = group.First();
            body.Add(Paragraph("BookTitle", BookLabel(first)));
            if (!string.IsNullOrWhiteSpace(first.BookAuthor))
                body.Add(Paragraph("BookAuthor", first.BookAuthor));

            foreach (var item in group)
            {
                body.Add(Paragraph("EntryLabel", TypeLabel(item).ToUpperInvariant() + "  ·  " + item.DateText));
                body.Add(Paragraph("QuoteText", "«" + SingleLine(item.Text) + "»", Accent(item.ColorName)));
                body.Add(Paragraph("QuoteSource", Attribution(item)));
                if (item.HasNote)
                {
                    body.Add(Paragraph("NoteLabel", "МОЯ ЗАМЕТКА"));
                    body.Add(Paragraph("NoteText", item.Note!));
                }
                body.Add(Paragraph("EntryDivider", ""));
            }
        }

        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar", new XAttribute(W + "top", "1250"),
                new XAttribute(W + "right", "1320"), new XAttribute(W + "bottom", "1250"),
                new XAttribute(W + "left", "1320"), new XAttribute(W + "header", "650"),
                new XAttribute(W + "footer", "650"), new XAttribute(W + "gutter", "0"))));

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(W + "document", body));
    }

    private static string Accent(string? colorName) => colorName switch
    {
        "yellow" => "D4B85B",
        "green" => "8DC891",
        "blue" => "7DB4E0",
        "pink" => "EE9DBB",
        _ => "C5A584"
    };

    private static XElement Paragraph(string styleId, string text, string? accent = null)
    {
        var props = new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", styleId)));
        if (accent != null)
            props.Add(new XElement(W + "pBdr",
                new XElement(W + "left", new XAttribute(W + "val", "single"),
                    new XAttribute(W + "sz", "20"), new XAttribute(W + "space", "10"),
                    new XAttribute(W + "color", accent))));

        var run = new XElement(W + "r");
        var lines = CleanXml(text).ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) run.Add(new XElement(W + "br"));
            run.Add(new XElement(W + "t",
                new XAttribute(XNamespace.Xml + "space", "preserve"), lines[i]));
        }
        return new XElement(W + "p", props, run);
    }

    private static string CleanXml(string text)
    {
        // EPUB может содержать управляющие символы, запрещённые в Word XML.
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                sb.Append(ch).Append(text[++i]);
            }
            else if (!char.IsSurrogate(ch) && XmlConvert.IsXmlChar(ch))
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static XDocument BuildStyles()
    {
        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), new XElement(W + "styles",
            Style("Normal", "Aptos", "4F4033", 22, 0, 140),
            Style("DiaryTitle", "Georgia", "4F4033", 44, 100, 110, bold: true),
            Style("DiarySubtitle", "Aptos", "877766", 19, 0, 360),
            Style("BookTitle", "Georgia", "4F4033", 34, 350, 65, bold: true, keepNext: true),
            Style("BookAuthor", "Aptos", "877766", 22, 0, 270, keepNext: true),
            Style("EntryLabel", "Aptos", "977B61", 18, 190, 90, bold: true, keepNext: true),
            Style("QuoteText", "Georgia", "403427", 26, 0, 100, fill: "F7F2EA"),
            Style("QuoteSource", "Aptos", "806E5D", 20, 0, 145, italic: true),
            Style("NoteLabel", "Aptos", "927457", 18, 135, 65, bold: true, keepNext: true),
            Style("NoteText", "Aptos", "4F4033", 22, 0, 125, fill: "EFE3D0"),
            Style("EntryDivider", "Aptos", "4F4033", 8, 15, 140, divider: true)
        ));
    }

    private static XElement Style(string id, string font, string color, int size,
        int before, int after, bool bold = false, bool italic = false,
        bool keepNext = false, string? fill = null, bool divider = false)
    {
        var pPr = new XElement(W + "pPr",
            new XElement(W + "spacing", new XAttribute(W + "before", before),
                new XAttribute(W + "after", after), new XAttribute(W + "line", "320"),
                new XAttribute(W + "lineRule", "auto")));
        if (keepNext) pPr.Add(new XElement(W + "keepNext"));
        if (fill != null)
        {
            pPr.Add(new XElement(W + "shd", new XAttribute(W + "val", "clear"),
                new XAttribute(W + "color", "auto"), new XAttribute(W + "fill", fill)));
            pPr.Add(new XElement(W + "ind", new XAttribute(W + "left", "200"),
                new XAttribute(W + "right", "160")));
        }
        if (divider)
            pPr.Add(new XElement(W + "pBdr", new XElement(W + "bottom",
                new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"),
                new XAttribute(W + "space", "1"), new XAttribute(W + "color", "E7DDCF"))));

        var rPr = new XElement(W + "rPr",
            new XElement(W + "rFonts", new XAttribute(W + "ascii", font),
                new XAttribute(W + "hAnsi", font), new XAttribute(W + "eastAsia", font)),
            new XElement(W + "color", new XAttribute(W + "val", color)),
            new XElement(W + "sz", new XAttribute(W + "val", size)));
        if (bold) rPr.Add(new XElement(W + "b"));
        if (italic) rPr.Add(new XElement(W + "i"));

        var style = new XElement(W + "style", new XAttribute(W + "type", "paragraph"),
            new XAttribute(W + "styleId", id),
            new XElement(W + "name", new XAttribute(W + "val", id)));
        if (id != "Normal")
            style.Add(new XElement(W + "basedOn", new XAttribute(W + "val", "Normal")));
        style.Add(pPr, rPr);
        return style;
    }
}
