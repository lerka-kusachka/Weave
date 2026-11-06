using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Weave.Services;

/// Хранение обложек: файлы лежат в %LocalAppData%\Weave\covers, имя файла = хеш книги.
public static class CoverStorage
{
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Weave", "covers");

    /// Сохраняет обложку и возвращает путь к файлу. Если файл уже есть, ничего не перезаписывает.
    public static string Save(string fileHash, byte[] bytes)
    {
        Directory.CreateDirectory(Folder);
        bool isPng = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50;
        var path = Path.Combine(Folder, fileHash + (isPng ? ".png" : ".jpg"));
        if (!File.Exists(path)) File.WriteAllBytes(path, bytes);
        return path;
    }

    /// Загружает картинку с диска. CacheOption.OnLoad не держит файл открытым, его можно удалять.
    public static ImageSource? Load(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 416;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }
    }

    public static ImageSource? FromBytes(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 416;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception) { /* не страшно, если обложка осталась на диске */ }
    }
}
