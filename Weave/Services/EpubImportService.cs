using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using VersOne.Epub;

namespace Weave.Services;

/// Всё, что удалось прочитать из EPUB-файла.
public record ImportedBook(string Title, string Author, string? Genre, byte[]? CoverBytes, string Hash);

/// Ошибка импорта с готовым понятным текстом для пользователя.
public class EpubImportException : Exception
{
    public EpubImportException(string message, Exception? inner = null) : base(message, inner) { }
}

public static class EpubImportService
{
    /// Читает EPUB: считает SHA-256 файла, достаёт название, автора, обложку и жанр.
    /// Сначала используется библиотека VersOne.Epub. Она строгая и иногда падает на файлах с мелкими
    /// отклонениями от стандарта, поэтому данные дополнительно читаются напрямую из пакета EPUB.
    public static ImportedBook Read(string path)
    {
        string hash;
        using (var fs = File.OpenRead(path))
            hash = Convert.ToHexString(SHA256.HashData(fs));

        // Проверяем, что это вообще zip-архив (EPUB), и нет ли защиты DRM
        try
        {
            if (IsDrmProtected(path))
                throw new EpubImportException(
                    "Эта книга защищена DRM (цифровой защитой от копирования), поэтому Weave не может её открыть. " +
                    "Нужна версия файла без защиты.");
        }
        catch (InvalidDataException ex)
        {
            throw new EpubImportException("Файл не похож на EPUB: это не zip-архив или он повреждён.", ex);
        }

        // 1) Своё чтение метаданных (устойчивое к ошибкам в файле)
        OwnMeta? own = null;
        Exception? ownError = null;
        try { own = ReadMetadataDirectly(path); }
        catch (Exception ex) { ownError = ex; }

        // 2) Библиотека VersOne.Epub
        string? libTitle = null, libAuthor = null;
        byte[]? libCover = null;
        Exception? libError = null;
        try
        {
            var book = EpubReader.ReadBook(path);
            libTitle = book.Title;
            libAuthor = book.Author;
            libCover = book.CoverImage;
        }
        catch (Exception ex) { libError = ex; }

        if (own == null && libError != null)
        {
            throw new EpubImportException(
                "Не удалось прочитать данные книги.\n\n" + (ownError?.Message ?? libError.Message),
                libError);
        }

        var title = Pick(libTitle, own?.Title) ?? Path.GetFileNameWithoutExtension(path);
        var author = Pick(libAuthor, own?.Author) ?? "";
        var cover = libCover is { Length: > 0 } ? libCover : own?.Cover;

        return new ImportedBook(title, author, own?.Genre, cover, hash);
    }

    private static string? Pick(params string?[] values) =>
        values.Select(v => v?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    // ============ DRM ============

    /// DRM есть, если в файле лежит rights.xml (Adobe) или в encryption.xml указаны методы шифрования,
    /// отличные от обычной «обфускации» шрифтов (она DRM не является).
    private static bool IsDrmProtected(string path)
    {
        using var zip = ZipFile.OpenRead(path); // InvalidDataException, если это не zip

        if (zip.GetEntry("META-INF/rights.xml") != null) return true;

        var encryption = zip.GetEntry("META-INF/encryption.xml");
        if (encryption == null) return false;

        try
        {
            XDocument doc;
            using (var s = encryption.Open()) doc = XDocument.Load(s);

            foreach (var method in doc.Descendants().Where(e => e.Name.LocalName == "EncryptionMethod"))
            {
                var algorithm = method.Attribute("Algorithm")?.Value ?? "";
                bool isFontObfuscation =
                    algorithm == "http://www.idpf.org/2008/embedding" ||
                    algorithm == "http://ns.adobe.com/pdf/enc#RC";
                if (!isFontObfuscation) return true;
            }
        }
        catch (Exception)
        {
            return false; // не смогли разобрать encryption.xml, не считаем это защитой
        }

        return false;
    }

    // ============ ПРЯМОЕ ЧТЕНИЕ ПАКЕТА EPUB ============

    private sealed record OwnMeta(string? Title, string? Author, string? Genre, byte[]? Cover);

    /// Читает container.xml, находит файл .opf и берёт из него название, автора, жанр и обложку.
    private static OwnMeta ReadMetadataDirectly(string path)
    {
        using var zip = ZipFile.OpenRead(path);

        var container = zip.GetEntry("META-INF/container.xml")
            ?? throw new InvalidDataException("В файле нет META-INF/container.xml: это не EPUB.");

        XDocument containerDoc;
        using (var s = container.Open()) containerDoc = XDocument.Load(s);

        var opfPath = containerDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "rootfile")
            ?.Attribute("full-path")?.Value;
        if (string.IsNullOrEmpty(opfPath))
            throw new InvalidDataException("В container.xml не указан файл описания книги (.opf).");
        opfPath = Uri.UnescapeDataString(opfPath);

        var opfEntry = FindEntry(zip, opfPath)
            ?? throw new InvalidDataException("Файл описания книги (.opf) не найден внутри архива.");

        XDocument opf;
        using (var s = opfEntry.Open()) opf = XDocument.Load(s);

        var title = opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value;
        var authors = opf.Descendants().Where(e => e.Name.LocalName == "creator")
            .Select(e => e.Value.Trim()).Where(v => v.Length > 0).ToList();
        var genre = opf.Descendants().Where(e => e.Name.LocalName == "subject")
            .Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);

        // Обложка: EPUB 3 (properties="cover-image"), EPUB 2 (<meta name="cover">), запасной вариант: id содержит "cover"
        var items = opf.Descendants().Where(e => e.Name.LocalName == "item").ToList();

        var coverItem = items.FirstOrDefault(i =>
            ((string?)i.Attribute("properties") ?? "").Split(' ').Contains("cover-image"));

        if (coverItem == null)
        {
            var coverId = opf.Descendants()
                .Where(e => e.Name.LocalName == "meta" && (string?)e.Attribute("name") == "cover")
                .Select(e => (string?)e.Attribute("content"))
                .FirstOrDefault();
            if (coverId != null)
                coverItem = items.FirstOrDefault(i => (string?)i.Attribute("id") == coverId);
        }

        coverItem ??= items.FirstOrDefault(i =>
            ((string?)i.Attribute("id") ?? "").Contains("cover", StringComparison.OrdinalIgnoreCase) &&
            ((string?)i.Attribute("media-type") ?? "").StartsWith("image/", StringComparison.OrdinalIgnoreCase));

        byte[]? cover = null;
        var href = (string?)coverItem?.Attribute("href");
        if (!string.IsNullOrEmpty(href))
        {
            var slash = opfPath.LastIndexOf('/');
            var directory = slash >= 0 ? opfPath[..slash] : "";
            var coverEntry = FindEntry(zip, ResolvePath(directory, Uri.UnescapeDataString(href)));
            if (coverEntry != null)
            {
                using var s = coverEntry.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                cover = ms.ToArray();
            }
        }

        return new OwnMeta(title?.Trim(), authors.Count > 0 ? string.Join(", ", authors) : null, genre, cover);
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name) =>
        zip.GetEntry(name) ??
        zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase));

    /// Склеивает папку и относительный путь, учитывая «..» и «.».
    private static string ResolvePath(string directory, string relative)
    {
        var parts = new List<string>();
        foreach (var part in (directory + "/" + relative).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(part);
        }
        return string.Join("/", parts);
    }
}
