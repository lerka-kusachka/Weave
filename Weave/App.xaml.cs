using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using Weave.Data;
using Weave.Services;

namespace Weave;

public partial class App : Application
{
    public static WeaveDb Db { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Одинаковый вид заголовка у всех окон: без стандартного значка, в цвет интерфейса
        WindowStyler.Register();

        // Страховка: любая непойманная ошибка показывает сообщение, а не роняет программу.
        DispatcherUnhandledException += (_, args) =>
        {
            var text = "Произошла непредвиденная ошибка:\n\n" + args.Exception.Message;
            try
            {
                MessageBox.Show(text, "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception)
            {
                // Если не получилось показать своё окно, показываем стандартное
                System.Windows.MessageBox.Show(text, "Weave", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            args.Handled = true;
        };

        try
        {
            Db = new WeaveDb();
            Db.Initialize(); // создаёт файл базы и таблицы, если их ещё нет
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Weave");
            MessageBox.Show(
                "Не удалось открыть базу данных Weave.\n\n" + ex.Message +
                "\n\nПроверьте, что у программы есть доступ к папке:\n" + folder,
                "Weave", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        new MainWindow().Show();
    }
}
