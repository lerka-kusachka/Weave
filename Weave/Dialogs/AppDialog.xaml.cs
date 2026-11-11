using System.Windows;
using System.Windows.Media;

namespace Weave.Dialogs;

/// Сообщения и вопросы в стиле приложения (вместо стандартных серых окон Windows).
/// Используется через MessageBox.Show(...) из пространства имён Weave: вызовы в коде остались прежними.
public partial class AppDialog : Window
{
    private readonly MessageBoxResult _yesResult;
    private readonly MessageBoxResult _noResult;

    private AppDialog(string text, string caption, MessageBoxButton buttons, MessageBoxImage image)
    {
        InitializeComponent();

        HeadingText.Text = caption != "Weave" ? caption : DefaultHeading(image);
        Title = HeadingText.Text; // В системном заголовке тоже показываем назначение окна.
        MessageText.Text = text;
        IconPath.Data = Geometry.Parse(IconGeometry(image));

        switch (buttons)
        {
            case MessageBoxButton.YesNo:
                YesButton.Content = "Да";
                NoButton.Content = "Нет";
                _yesResult = MessageBoxResult.Yes;
                _noResult = MessageBoxResult.No;
                break;
            case MessageBoxButton.OKCancel:
                YesButton.Content = "Ок";
                NoButton.Content = "Отмена";
                _yesResult = MessageBoxResult.OK;
                _noResult = MessageBoxResult.Cancel;
                break;
            default:
                // Одна кнопка: Enter и Esc закрывают окно
                YesButton.Content = "Ок";
                YesButton.IsCancel = true;
                NoButton.IsCancel = false;
                NoButton.Visibility = Visibility.Collapsed;
                _yesResult = MessageBoxResult.OK;
                _noResult = MessageBoxResult.OK;
                break;
        }
    }

    private static string DefaultHeading(MessageBoxImage image) => image switch
    {
        MessageBoxImage.Question => "Подтверждение",
        MessageBoxImage.Warning => "Внимание",
        MessageBoxImage.Error => "Ошибка",
        _ => "Сообщение"
    };

    private static string IconGeometry(MessageBoxImage image) => image switch
    {
        MessageBoxImage.Question => "M0,4.5 C0,-1.5 9.5,-1.5 9.5,4.5 C9.5,8.5 4.75,8.5 4.75,12.5 M4.75,17 L4.75,17.1",
        MessageBoxImage.Warning => "M0,0 L0,11 M0,16 L0,16.1",
        MessageBoxImage.Error => "M0,0 L12,12 M12,0 L0,12",
        _ => "M0,0 L0,0.1 M0,6 L0,16"
    };

    private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    /// Показывает окно и возвращает нажатую кнопку (как стандартный MessageBox).
    public static MessageBoxResult Show(Window? owner, string text, string caption,
                                        MessageBoxButton buttons, MessageBoxImage image)
    {
        var dialog = new AppDialog(text, caption, buttons, image);
        if (owner != null && owner.IsLoaded)
            dialog.Owner = owner;
        else
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var accepted = dialog.ShowDialog() == true;
        return accepted ? dialog._yesResult : dialog._noResult;
    }
}
