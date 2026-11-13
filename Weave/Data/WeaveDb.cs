using Microsoft.Data.Sqlite;
using System.IO;

namespace Weave.Data;

// ============ МОДЕЛИ ============

public class Shelf
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
}

public class Book
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Genre { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string FileHash { get; set; } = "";      // SHA-256 файла
    public string? CoverPath { get; set; }
    public long? ShelfId { get; set; }              // null = «Без полки»
    public string? LastPosition { get; set; }       // CFI из epub.js
    public double ProgressPercent { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

public class Highlight
{
    public long Id { get; set; }
    public long BookId { get; set; }
    public string Position { get; set; } = "";      // CFI-диапазон
    public string Text { get; set; } = "";
    public string Color { get; set; } = "yellow";
    public string? Note { get; set; }
    public bool IsQuote { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// ============ ПОДКЛЮЧЕНИЕ И СХЕМА ============

public class WeaveDb
{
    private readonly string _connectionString;

    public WeaveDb(string? dbPath = null)
    {
        dbPath ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Weave", "weave.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
    }

    /// Открывает соединение. Использовать через using.
    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();

        // Встроенные NOCASE и LIKE не понимают кириллицу в нижнем/верхнем регистре,
        // поэтому регистрируем свои сравнение и функцию поиска.
        conn.CreateCollation("RUNOCASE", (a, b) =>
            string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase));
        conn.CreateFunction("ci_contains", (string? text, string? q) =>
            text != null && q != null &&
            text.Contains(q, StringComparison.CurrentCultureIgnoreCase));

        // В SQLite внешние ключи по умолчанию выключены — включаем на каждом соединении.
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys = ON;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    /// Создаёт таблицы и индексы, если их ещё нет. Вызывать при старте приложения.
    public void Initialize()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS shelves (
    id   INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL COLLATE RUNOCASE UNIQUE
);

CREATE TABLE IF NOT EXISTS books (
    id                 INTEGER PRIMARY KEY AUTOINCREMENT,
    title              TEXT NOT NULL,
    author             TEXT NOT NULL DEFAULT '',
    genre              TEXT NOT NULL DEFAULT '',
    file_path          TEXT NOT NULL,
    file_hash          TEXT NOT NULL UNIQUE,
    cover_path         TEXT,
    shelf_id           INTEGER REFERENCES shelves(id) ON DELETE SET NULL,
    last_position      TEXT,
    progress_percent REAL NOT NULL DEFAULT 0,
    added_at           TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS highlights (
    id           INTEGER PRIMARY KEY AUTOINCREMENT,
    book_id      INTEGER NOT NULL REFERENCES books(id) ON DELETE CASCADE,
    position     TEXT NOT NULL,
    text         TEXT NOT NULL,
    color        TEXT NOT NULL DEFAULT 'yellow',
    note         TEXT,
    is_quote     INTEGER NOT NULL DEFAULT 0,
    created_at   TEXT NOT NULL,
    UNIQUE (book_id, position)
);

CREATE INDEX IF NOT EXISTS ix_books_shelf      ON books(shelf_id);
CREATE INDEX IF NOT EXISTS ix_highlights_book  ON highlights(book_id);
";
        cmd.ExecuteNonQuery();
    }

    /// Проверка, что базу можно открыть (для сообщения об ошибке пользователю).
    public bool IsAvailable()
    {
        try { using var c = Open(); return true; }
        catch (Exception) { return false; }
    }

    internal static bool IsDuplicate(SqliteException ex) =>
        ex.SqliteErrorCode == 19; // SQLITE_CONSTRAINT (нарушение UNIQUE)

    internal static string Iso(DateTime d) => d.ToString("o");
    internal static DateTime ParseDate(string s) =>
        DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind);
}

// ============ ИНТЕРФЕЙСЫ ============

public interface IShelfRepository
{
    bool Add(Shelf shelf);                     // false, если полка с таким названием уже есть
    List<Shelf> GetAll();
    bool Rename(long shelfId, string newName);
    void Delete(long shelfId);                 // книги остаются, shelf_id становится NULL
}

public interface IBookRepository
{
    bool Add(Book book);                       // false, если книга (по хешу) уже есть
    Book? GetById(long id);                    // поиск книги по идентификатору
    List<Book> Get(string? genre = null, long? shelfId = null, bool noShelf = false, string? search = null);
    List<string> GetGenres();                  // все жанры, которые есть в библиотеке
    void SetShelf(long bookId, long? shelfId);
    void SetGenre(long bookId, string genre);
    void UpdateProgress(long bookId, string position, double percent);
    void Delete(long bookId);                  // выделения удаляются каскадом
}

public interface IHighlightRepository
{
    bool Add(Highlight h);                     // false, если такое выделение уже есть
    List<Highlight> GetByBook(long bookId, bool? isQuote = null);
    List<Highlight> GetQuotes();
    void Delete(long highlightId);
}

// ============ ПОЛКИ ============

public class ShelfRepository : IShelfRepository
{
    private readonly WeaveDb _db;
    public ShelfRepository(WeaveDb db) => _db = db;

    public bool Add(Shelf shelf)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO shelves (name) VALUES ($name); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$name", shelf.Name);
        try { shelf.Id = (long)cmd.ExecuteScalar()!; return true; }
        catch (SqliteException ex) when (WeaveDb.IsDuplicate(ex)) { return false; }
    }

    public List<Shelf> GetAll()
    {
        var list = new List<Shelf>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name FROM shelves ORDER BY name COLLATE RUNOCASE";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new Shelf { Id = r.GetInt64(0), Name = r.GetString(1) });
        return list;
    }

    public bool Rename(long shelfId, string newName)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE shelves SET name = $name WHERE id = $id";
        cmd.Parameters.AddWithValue("$name", newName);
        cmd.Parameters.AddWithValue("$id", shelfId);
        try { cmd.ExecuteNonQuery(); return true; }
        catch (SqliteException ex) when (WeaveDb.IsDuplicate(ex)) { return false; }
    }

    public void Delete(long shelfId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM shelves WHERE id = $id"; // ON DELETE SET NULL сработает сам
        cmd.Parameters.AddWithValue("$id", shelfId);
        cmd.ExecuteNonQuery();
    }
}

// ============ КНИГИ ============

public class BookRepository : IBookRepository
{
    private readonly WeaveDb _db;

    private const string Columns =
        "id, title, author, genre, file_path, file_hash, cover_path, shelf_id, last_position, progress_percent, added_at";

    public BookRepository(WeaveDb db) => _db = db;

    public Book? GetById(long id)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM books WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public bool Add(Book b)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO books (title, author, genre,file_path, file_hash, cover_path, shelf_id, last_position, progress_percent, added_at)
VALUES ($title, $author, $genre, $path, $hash, $cover, $shelf, $pos, $progress, $added);
SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$title", b.Title);
        cmd.Parameters.AddWithValue("$author", b.Author);
        cmd.Parameters.AddWithValue("$genre", b.Genre);
        cmd.Parameters.AddWithValue("$path", b.FilePath);
        cmd.Parameters.AddWithValue("$hash", b.FileHash);
        cmd.Parameters.AddWithValue("$cover", (object?)b.CoverPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$shelf", (object?)b.ShelfId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pos", (object?)b.LastPosition ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$progress", b.ProgressPercent);
        cmd.Parameters.AddWithValue("$added", WeaveDb.Iso(b.AddedAt));
        try { b.Id = (long)cmd.ExecuteScalar()!; return true; }
        catch (SqliteException ex) when (WeaveDb.IsDuplicate(ex)) { return false; }
    }

    public List<Book> Get(string? genre = null, long? shelfId = null, bool noShelf = false, string? search = null)
    {
        var where = new List<string>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();

        if (!string.IsNullOrEmpty(genre))
        {
            where.Add("genre = $genre COLLATE RUNOCASE");
            cmd.Parameters.AddWithValue("$genre", genre);
        }
        if (noShelf) where.Add("shelf_id IS NULL");
        else if (shelfId != null)
        {
            where.Add("shelf_id = $shelf");
            cmd.Parameters.AddWithValue("$shelf", shelfId);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            where.Add("(ci_contains(title, $q) OR ci_contains(author, $q))");
            cmd.Parameters.AddWithValue("$q", search.Trim());
        }

        cmd.CommandText = $"SELECT {Columns} FROM books"
            + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
            + " ORDER BY shelf_id IS NULL, shelf_id, title COLLATE RUNOCASE"; // сортировка по полкам

        var list = new List<Book>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public List<string> GetGenres()
    {
        var list = new List<string>();
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT genre FROM books WHERE genre <> '' GROUP BY genre COLLATE RUNOCASE ORDER BY genre COLLATE RUNOCASE";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public void SetShelf(long bookId, long? shelfId) =>
        Exec("UPDATE books SET shelf_id = $v WHERE id = $id", bookId, (object?)shelfId ?? DBNull.Value);

    public void SetGenre(long bookId, string genre) =>
        Exec("UPDATE books SET genre = $v WHERE id = $id", bookId, genre);

    public void UpdateProgress(long bookId, string position, double percent)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE books SET last_position = $pos, progress_percent = $p WHERE id = $id";
        cmd.Parameters.AddWithValue("$pos", position);
        cmd.Parameters.AddWithValue("$p", percent);
        cmd.Parameters.AddWithValue("$id", bookId);
        cmd.ExecuteNonQuery();
    }

    public void Delete(long bookId)
    {
        // Выделения удалятся каскадом (ON DELETE CASCADE).
        // Файл обложки удаляйте в коде ПОСЛЕ этого вызова.
        Exec("DELETE FROM books WHERE id = $id", bookId, null);
    }

    private void Exec(string sql, long id, object? value)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$id", id);
        if (sql.Contains("$v")) cmd.Parameters.AddWithValue("$v", value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static Book Read(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Title = r.GetString(1),
        Author = r.GetString(2),
        Genre = r.GetString(3),
        FilePath = r.GetString(4),
        FileHash = r.GetString(5),
        CoverPath = r.IsDBNull(6) ? null : r.GetString(6),
        ShelfId = r.IsDBNull(7) ? null : r.GetInt64(7),
        LastPosition = r.IsDBNull(8) ? null : r.GetString(8),
        ProgressPercent = r.GetDouble(9),
        AddedAt = WeaveDb.ParseDate(r.GetString(10))
    };
}

// ============ ВЫДЕЛЕНИЯ, ЗАМЕТКИ, ЦИТАТЫ ============

public enum HighlightColorChange { Created, Updated, Unchanged }

public class HighlightRepository : IHighlightRepository
{
    private readonly WeaveDb _db;
    public HighlightRepository(WeaveDb db) => _db = db;

    private const string Columns = "id, book_id, position, text, color, note, is_quote, created_at";

    public bool Add(Highlight h)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO highlights (book_id, position, text, color, note, is_quote, created_at)
VALUES ($book, $pos, $text, $color, $note, $quote, $created);
SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$book", h.BookId);
        cmd.Parameters.AddWithValue("$pos", h.Position);
        cmd.Parameters.AddWithValue("$text", h.Text);
        cmd.Parameters.AddWithValue("$color", h.Color);
        cmd.Parameters.AddWithValue("$note", (object?)h.Note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$quote", h.IsQuote ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", WeaveDb.Iso(h.CreatedAt));
        try { h.Id = (long)cmd.ExecuteScalar()!; return true; }
        catch (SqliteException ex) when (WeaveDb.IsDuplicate(ex)) { return false; }
    }

    // Палитра: обновляем только цвет существующей записи, сохраняя её текст, заметку,
    // статус цитаты, дату и идентификатор. Для нового выделения создаём запись без заметки.
    public (HighlightColorChange Kind, bool IsQuote) SaveColor(long bookId, string position, string text, string color)
    {
        using var conn = _db.Open();
        using var tx = conn.BeginTransaction();
        string? oldColor = null;
        bool exists = false, isQuote = false;
        using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT color, is_quote FROM highlights WHERE book_id=$book AND position=$pos LIMIT 1";
            find.Parameters.AddWithValue("$book", bookId);
            find.Parameters.AddWithValue("$pos", position);
            using var row = find.ExecuteReader();
            if (row.Read())
            {
                exists = true;
                oldColor = row.GetString(0);
                isQuote = row.GetInt32(1) != 0;
            }
        }

        if (exists)
        {
            if (string.Equals(oldColor, color, StringComparison.Ordinal))
                return (HighlightColorChange.Unchanged, isQuote);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE highlights SET color=$color WHERE book_id=$book AND position=$pos";
            cmd.Parameters.AddWithValue("$color", color);
            cmd.Parameters.AddWithValue("$book", bookId);
            cmd.Parameters.AddWithValue("$pos", position);
            cmd.ExecuteNonQuery();
            tx.Commit();
            return (HighlightColorChange.Updated, isQuote);
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO highlights
                (book_id, position, text, color, note, is_quote, created_at)
                VALUES ($book, $pos, $text, $color, NULL, 0, $created)";
            cmd.Parameters.AddWithValue("$book", bookId);
            cmd.Parameters.AddWithValue("$pos", position);
            cmd.Parameters.AddWithValue("$text", text);
            cmd.Parameters.AddWithValue("$color", color);
            cmd.Parameters.AddWithValue("$created", WeaveDb.Iso(DateTime.UtcNow));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return (HighlightColorChange.Created, false);
    }

    // «Заметка» и «В цитаты»: дополняем ранее подсвеченный фрагмент без дубликата.
    // Отсутствующий текст заметки не удаляет ранее написанный комментарий.
    public void SaveDetails(Highlight h)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
INSERT INTO highlights (book_id, position, text, color, note, is_quote, created_at)
VALUES ($book, $pos, $text, $color, $note, $quote, $created)
ON CONFLICT(book_id, position) DO UPDATE SET
 color=excluded.color,
 note=CASE WHEN excluded.note IS NOT NULL AND trim(excluded.note) <> ''
           THEN excluded.note ELSE highlights.note END,
 is_quote=MAX(highlights.is_quote, excluded.is_quote)";
        cmd.Parameters.AddWithValue("$book", h.BookId);
        cmd.Parameters.AddWithValue("$pos", h.Position);
        cmd.Parameters.AddWithValue("$text", h.Text);
        cmd.Parameters.AddWithValue("$color", h.Color);
        cmd.Parameters.AddWithValue("$note", (object?)h.Note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$quote", h.IsQuote ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", WeaveDb.Iso(h.CreatedAt));
        cmd.ExecuteNonQuery();
    }

    /// isQuote: null = все, true = только цитаты, false = только заметки/выделения
    public List<Highlight> GetByBook(long bookId, bool? isQuote = null)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM highlights WHERE book_id = $book"
            + (isQuote != null ? " AND is_quote = $quote" : "")
            + " ORDER BY created_at";
        cmd.Parameters.AddWithValue("$book", bookId);
        if (isQuote != null) cmd.Parameters.AddWithValue("$quote", isQuote.Value ? 1 : 0);
        return ReadAll(cmd);
    }

    public List<Highlight> GetQuotes()
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM highlights WHERE is_quote = 1 ORDER BY created_at";
        return ReadAll(cmd);
    }

    public void Delete(long highlightId)
    {
        using var conn = _db.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM highlights WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", highlightId);
        cmd.ExecuteNonQuery();
    }

    private static List<Highlight> ReadAll(SqliteCommand cmd)
    {
        var list = new List<Highlight>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Highlight
            {
                Id = r.GetInt64(0),
                BookId = r.GetInt64(1),
                Position = r.GetString(2),
                Text = r.GetString(3),
                Color = r.GetString(4),
                Note = r.IsDBNull(5) ? null : r.GetString(5),
                IsQuote = r.GetInt32(6) == 1,
                CreatedAt = WeaveDb.ParseDate(r.GetString(7))
            });
        return list;
    }
}