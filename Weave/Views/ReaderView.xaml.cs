using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Weave.Data;

namespace Weave.Views;

/// Строка оглавления в боковой панели.
public record TocEntry(string Label, string Href, int Level)
{
    public Thickness Indent => new(30 + Math.Min(Level, 4) * 16, 9, 16, 9);
}

/// Найденное при поиске место в книге.
public record SearchHit(string Cfi, string Excerpt);

/// Экран 3 — «Окно чтения».
/// Текст книги показывает epub.js внутри WebView2 (файлы лежат в папке Reader рядом с программой).
/// Здесь: оглавление, поиск, нижняя панель прогресса, автозакладка и сохранение выделений.
public partial class ReaderView : UserControl
{
    private const string AppHost = "weave.reader";   // виртуальный адрес папки Reader
    private const string BookHost = "book.weave";    // виртуальный адрес открытой книги (файл отдаётся из кода)

    private static string ReaderFolder => Path.Combine(AppContext.BaseDirectory, "Reader");

    private readonly BookRepository _books;
    private readonly HighlightRepository _highlights;
    private readonly ObservableCollection<TocEntry> _toc = new();
    private readonly ObservableCollection<SearchHit> _hits = new();

    private Book? _book;
    private TaskCompletionSource<bool> _pageReady = new();
    private bool _webReady;

    // Автозакладка: последняя известная позиция
    private string? _lastCfi;
    private double _lastPercent;
    private string? _currentHref;

    private string _activeQuery = "";

    /// Пользователь нажал «Библиотека» (или книгу не удалось открыть).
    public event EventHandler? CloseRequested;

    public ReaderView()
    {
        InitializeComponent();
        _books = new BookRepository(App.Db);
        _highlights = new HighlightRepository(App.Db);
        TocList.ItemsSource = _toc;
        SearchList.ItemsSource = _hits;

        // Данные браузерного движка храним в папке пользователя (рядом с exe может не быть прав на запись)
        Web.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Weave", "webview2")
        };
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xF7, 0xF2, 0xEA);
    }

    public bool IsOpen => _book != null;

    // ============ ОТКРЫТИЕ И ЗАКРЫТИЕ ============

    /// Открывает книгу. startCfi нужен для перехода к конкретному месту (например, из раздела «Заметки и цитаты»);
    /// если он не задан, книга открывается на последней сохранённой позиции.
    public async Task OpenAsync(Book book, string? startCfi = null)
    {
        SaveProgress();

        _book = book;
        _lastCfi = book.LastPosition;
        _lastPercent = book.ProgressPercent;
        _currentHref = null;

        BookTitleRun.Text = book.Title;
        BookAuthorRun.Text = string.IsNullOrWhiteSpace(book.Author) ? "" : "   " + book.Author;
        _toc.Clear();
        ResetSearchUi();
        ShowProgress(book.ProgressPercent, null, null);

        try
        {
            await EnsureWebViewAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this),
                "Не удалось запустить компонент отображения книги (Microsoft WebView2 Runtime).\n\n" +
                "Установите WebView2 Runtime с сайта Microsoft и запустите Weave ещё раз.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Error);
            CloseReader();
            return;
        }

        List<Highlight> saved;
        try { saved = _highlights.GetByBook(book.Id); }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            saved = new List<Highlight>();
        }

        _pageReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Web.CoreWebView2.Navigate($"https://{AppHost}/reader.html?v=weave-layout-20261112-v17");

        var finished = await Task.WhenAny(_pageReady.Task, Task.Delay(15000));
        if (finished != _pageReady.Task)
        {
            MessageBox.Show(Window.GetWindow(this), "Окно чтения не загрузилось. Попробуйте открыть книгу ещё раз.",
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
            CloseReader();
            return;
        }

        Post(new
        {
            type = "open",
            url = $"https://{BookHost}/book.epub?id={book.Id}",
            fileHash = book.FileHash,
            cfi = startCfi ?? book.LastPosition,
            // Переход из заметок закрепляет CFI как точный якорь на время перепагинации.
            jumpToNote = !string.IsNullOrWhiteSpace(startCfi),
            highlights = saved.Select(h => new { cfi = h.Position, color = h.Color }).ToList()
        });
        Web.Focus();
    }

    /// Автозакладка: записывает последнюю позицию и процент прочитанного.
    /// Вызывается при смене главы, при выходе в библиотеку и при закрытии программы.
    public void SaveProgress()
    {
        if (_book == null || string.IsNullOrEmpty(_lastCfi)) return;
        try { _books.UpdateProgress(_book.Id, _lastCfi, _lastPercent); }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            // Не мешаем закрытию книги: в худшем случае при следующем открытии позиция будет чуть старее
        }
    }

    private void CloseReader()
    {
        SaveProgress();
        _book = null;
        try { if (_webReady) Web.CoreWebView2.Navigate("about:blank"); } catch (Exception) { /* не критично */ }
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => CloseReader();

    // ============ WEBVIEW2 ============

    private async Task EnsureWebViewAsync()
    {
        if (_webReady) return;

        await Web.EnsureCoreWebView2Async();
        var core = Web.CoreWebView2;

        // Страница чтения и скрипты — из папки Reader. Файл книги отдаём сами (см. WebResourceRequested).
        core.SetVirtualHostNameToFolderMapping(AppHost, ReaderFolder, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter($"https://{BookHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Web_WebResourceRequested;
        core.WebMessageReceived += Web_WebMessageReceived;

        // Окно чтения не браузер: без внешних переходов, всплывающих окон и лишних меню
        core.NavigationStarting += (_, e) =>
        {
            if (!IsInternal(e.Uri)) e.Cancel = true;
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (!IsInternal(e.Uri)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;

        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;

        _webReady = true;
    }

    /// Разрешены только свои адреса и служебные about:/blob:/data: (внутри страницы книги).
    private static bool IsInternal(string uri)
    {
        if (uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return true;
        return Uri.TryCreate(uri, UriKind.Absolute, out var u) &&
               (u.Host == AppHost || u.Host == BookHost);
    }

    /// Отдаёт странице файл книги прямо с диска (копировать его никуда не нужно).
    private void Web_WebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Host != BookHost) return;

        var env = Web.CoreWebView2.Environment;
        const string headers = "Content-Type: application/epub+zip\r\nAccess-Control-Allow-Origin: *";
        try
        {
            if (_book == null) throw new FileNotFoundException();
            var stream = new FileStream(_book.FilePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            e.Response = env.CreateWebResourceResponse(stream, 200, "OK", headers);
        }
        catch (Exception)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Access-Control-Allow-Origin: *");
        }
    }

    private void Post(object message)
    {
        if (!_webReady) return;
        Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    // ============ СООБЩЕНИЯ ОТ СТРАНИЦЫ ЧТЕНИЯ ============

    private void Web_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "ready":
                    _pageReady.TrySetResult(true);
                    break;

                case "toc":
                    OnToc(root);
                    break;

                case "relocated":
                    OnRelocated(root);
                    break;

                case "search-results":
                    OnSearchResults(root);
                    break;

                case "save-highlight":
                    OnSaveHighlight(root);
                    break;

                case "apply-highlight-color":
                    OnApplyHighlightColor(root);
                    break;

                case "focus-search":
                    FocusSearch();
                    break;

                case "prefs":
                    OnPrefs(root);
                    break;

                case "escape":
                    if (SearchList.Visibility == Visibility.Visible) CloseSearch();
                    break;

                case "error":
                    OnReaderError(root.GetProperty("message").GetString());
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Некорректное сообщение от страницы игнорируем, чтобы не ронять программу
        }
    }

    private void OnReaderError(string? message)
    {
        MessageBox.Show(Window.GetWindow(this),
            "Не удалось открыть книгу. Файл повреждён или имеет неподдерживаемый формат.\n\n" + message,
            "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
        CloseReader();
    }

    // ---- оглавление ----

    private void OnToc(JsonElement root)
    {
        _toc.Clear();
        foreach (var item in root.GetProperty("items").EnumerateArray())
            _toc.Add(new TocEntry(
                item.GetProperty("label").GetString() ?? "",
                item.GetProperty("href").GetString() ?? "",
                item.GetProperty("level").GetInt32()));
    }

    private void TocItem_Click(object sender, MouseButtonEventArgs e)
    {
        // Разные подразделы могут вести в один XHTML с разными #якорями.
        // Сразу выбираем именно нажатую строку, не первую главу этого файла.
        if (sender is not FrameworkElement { DataContext: TocEntry entry }) return;
        int index = _toc.IndexOf(entry);
        if (index < 0) return;
        TocList.SelectedIndex = index;
        Post(new { type = "goto-href", href = entry.Href, tocIndex = index });
        Web.Focus(); // чтобы стрелки снова листали страницы
    }

    // ---- позиция и прогресс ----

    private void OnRelocated(JsonElement root)
    {
        _lastCfi = root.GetProperty("cfi").GetString();
        _lastPercent = root.GetProperty("percent").GetDouble();
        var href = root.GetProperty("href").GetString() ?? "";
        var tocIndex = root.GetProperty("tocIndex").GetInt32();

        int? page = root.GetProperty("page").ValueKind == JsonValueKind.Number ? root.GetProperty("page").GetInt32() : null;
        int? total = root.GetProperty("total").ValueKind == JsonValueKind.Number ? root.GetProperty("total").GetInt32() : null;
        ShowProgress(_lastPercent, page, total);
        if (page == null && root.TryGetProperty("chapterPage", out var cp) && cp.ValueKind == JsonValueKind.Number)
            PageText.Text = $"Стр. {cp.GetInt32()}";

        // Текущая глава в оглавлении подсвечивается цветом
        if (tocIndex >= 0 && tocIndex < _toc.Count)
        {
            TocList.SelectedIndex = tocIndex;
            TocList.ScrollIntoView(_toc[tocIndex]);
        }
        else
        {
            TocList.SelectedIndex = -1;
        }

        // Закладка сохраняется при переходе между главами (и при выходе из книги)
        if (_currentHref != null && href != _currentHref) SaveProgress();
        _currentHref = href;
    }

    private void ShowProgress(double percent, int? page, int? total)
    {
        var p = Math.Clamp(percent, 0, 100);
        if (!_seekDragging)
        {
            ReadProgress.Value = p;
            PercentText.Text = $"{(int)Math.Round(p)}%";
        }
        PageText.Text = page != null && total != null ? $"{page} из {total}" : "";
    }

    // ---- интерактивная шкала прогресса ----

    private bool _seekDragging;

    private double SeekPercent(MouseEventArgs e)
    {
        var width = SeekHitArea.ActualWidth;
        if (width <= 0) return Math.Clamp(_lastPercent, 0, 100);
        return Math.Clamp(e.GetPosition(SeekHitArea).X / width * 100.0, 0, 100);
    }

    private void PreviewSeek(double percent)
    {
        ReadProgress.Value = percent;
        PercentText.Text = $"{(int)Math.Round(percent)}%";
    }

    private void SeekBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_book == null) return;
        _seekDragging = SeekHitArea.CaptureMouse();
        PreviewSeek(SeekPercent(e));
        e.Handled = true;
    }

    private void SeekBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_seekDragging && e.LeftButton == MouseButtonState.Pressed)
            PreviewSeek(SeekPercent(e));
    }

    private void SeekBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seekDragging) return;
        var percent = SeekPercent(e);
        _seekDragging = false;
        SeekHitArea.ReleaseMouseCapture();
        PreviewSeek(percent);
        Post(new { type = "seek-percent", percent });
        e.Handled = true;
    }

    private void SeekBar_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_seekDragging) return;
        _seekDragging = false;
        PreviewSeek(_lastPercent);
    }

    private void SeekBar_KeyDown(object sender, KeyEventArgs e)
    {
        if (_book == null) return;
        double? target = e.Key switch
        {
            Key.Left or Key.Down => _lastPercent - 5,
            Key.Right or Key.Up => _lastPercent + 5,
            Key.Home => 0,
            Key.End => 100,
            _ => null
        };
        if (target == null) return;
        var percent = Math.Clamp(target.Value, 0, 100);
        PreviewSeek(percent);
        Post(new { type = "seek-percent", percent });
        e.Handled = true;
    }

    // ---- размер шрифта и режим страницы (кнопки A- / A+ и значки в нижней панели) ----

    private void FontSmaller_Click(object sender, RoutedEventArgs e)
    {
        Post(new { type = "font", delta = -2 });
        Web.Focus();
    }

    private void FontBigger_Click(object sender, RoutedEventArgs e)
    {
        Post(new { type = "font", delta = 2 });
        Web.Focus();
    }

    private void SinglePage_Click(object sender, RoutedEventArgs e) => SetSpread(false);

    private void DoublePage_Click(object sender, RoutedEventArgs e) => SetSpread(true);

    private void SetSpread(bool two)
    {
        ShowSpreadButtons(two);
        Post(new { type = "spread", value = two ? "always" : "none" });
        Web.Focus();
    }

    private void ShowSpreadButtons(bool two)
    {
        SinglePageButton.IsChecked = !two;
        DoublePageButton.IsChecked = two;
    }

    /// Страница чтения сообщает сохранённые настройки (режим страницы), чтобы значки в панели показывали верный режим.
    private void OnPrefs(JsonElement root)
    {
        ShowSpreadButtons(root.GetProperty("spread").GetString() == "always");
    }

    // ---- выделения, заметки, цитаты ----

    private void OnSaveHighlight(JsonElement root)
    {
        if (_book == null) return;

        var cfi = root.GetProperty("cfi").GetString() ?? "";
        var text = (root.GetProperty("text").GetString() ?? "").Trim();
        var color = root.GetProperty("color").GetString() ?? "yellow";
        var note = (root.GetProperty("note").GetString() ?? "").Trim();
        var isQuote = root.GetProperty("isQuote").GetBoolean();

        if (cfi.Length == 0 || text.Length == 0) return; // text и position обязательны (таблица highlights)

        var h = new Highlight
        {
            BookId = _book.Id,
            Position = cfi,
            Text = text,
            Color = color,
            Note = note.Length > 0 ? note : null,
            IsQuote = isQuote
        };

        try
        {
            // Цвет мог быть сохранён раньше простым нажатием на палитру.
            // Дополняем ЭТУ ЖЕ запись заметкой или признаком цитаты.
            _highlights.SaveDetails(h);
            Post(new { type = "highlight-saved", cfi, color, isQuote });
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            Post(new { type = "highlight-error" });
            MessageBox.Show(Window.GetWindow(this),
                "Не удалось сохранить выделение в базу данных.\n\n" + ex.Message,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Смена цвета выбранного выделения без создания дубликата заметки/цитаты.
    private void OnApplyHighlightColor(JsonElement root)
    {
        if (_book == null) return;
        var cfi = root.GetProperty("cfi").GetString() ?? "";
        var text = (root.GetProperty("text").GetString() ?? "").Trim();
        var color = root.GetProperty("color").GetString() ?? "yellow";
        var requestId = root.GetProperty("requestId").GetInt32();
        if (cfi.Length == 0 || text.Length == 0 ||
            color is not ("yellow" or "green" or "blue" or "pink")) return;

        try
        {
            var result = _highlights.SaveColor(_book.Id, cfi, text, color);
            Post(new
            {
                type = "highlight-color-result", cfi, color, requestId,
                status = result.Kind.ToString().ToLowerInvariant(),
                isQuote = result.IsQuote
            });
        }
        catch (Exception ex) when (ex is SqliteException or IOException)
        {
            Post(new { type = "highlight-color-result", cfi, color, requestId, status = "error", isQuote = false });
        }
    }

    // ============ ПОИСК ПО КНИГЕ (Ctrl + F) ============

    private void Reader_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FocusSearch();
            e.Handled = true;
        }
    }

    private void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            StartSearch();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSearch();
            Web.Focus();
            e.Handled = true;
        }
    }

    private void StartSearch()
    {
        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            CloseSearch();
            return;
        }

        _activeQuery = query;
        _hits.Clear();
        SideTitle.Text = "Результаты поиска";
        SideInfo.Text = "Идёт поиск…";
        SideInfo.Visibility = Visibility.Visible;
        CloseSearchButton.Visibility = Visibility.Visible;
        TocList.Visibility = Visibility.Collapsed;
        SearchList.Visibility = Visibility.Visible;

        Post(new { type = "search", query });
    }

    private void OnSearchResults(JsonElement root)
    {
        if (root.GetProperty("query").GetString() != _activeQuery) return; // пришёл ответ на устаревший запрос

        _hits.Clear();
        foreach (var r in root.GetProperty("results").EnumerateArray())
            _hits.Add(new SearchHit(r.GetProperty("cfi").GetString() ?? "", r.GetProperty("excerpt").GetString() ?? ""));

        SideInfo.Text = _hits.Count == 0
            ? "Ничего не найдено"
            : _hits.Count >= 300
                ? "Показаны первые 300 совпадений"
                : $"Найдено совпадений: {_hits.Count}";
    }

    private void SearchHit_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string cfi }) return;
        Post(new { type = "goto-cfi", cfi, mark = true });
        Web.Focus();
    }

    private void CloseSearch_Click(object sender, RoutedEventArgs e) => CloseSearch();

    private void CloseSearch()
    {
        SearchBox.Text = "";
        _activeQuery = "";
        ResetSearchUi();
        Post(new { type = "clear-search" });
    }

    private void ResetSearchUi()
    {
        _hits.Clear();
        SearchBox.Text = "";
        SideTitle.Text = "Оглавление";
        SideInfo.Visibility = Visibility.Collapsed;
        CloseSearchButton.Visibility = Visibility.Collapsed;
        SearchList.Visibility = Visibility.Collapsed;
        TocList.Visibility = Visibility.Visible;
    }
}
