using System.Windows;

namespace Weave.Dialogs;

public enum InputDialogResult { Cancel, Ok, Delete }

/// Маленькое окно с одним полем ввода. Нужно для создания и переименования полок и смены жанра.
/// Если передан deleteText, в окне появляется отдельная кнопка удаления.
public partial class InputDialog : Window
{
    private readonly bool _allowEmpty;

    public InputDialogResult Result { get; private set; } = InputDialogResult.Cancel;

    /// Введённый текст без пробелов по краям.
    public string Value => Input.Text.Trim();

    public InputDialog(string title, string label, string initialValue, string okText,
                       string? deleteText = null, bool allowEmpty = false)
    {
        InitializeComponent();
        _allowEmpty = allowEmpty;

        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        Input.Text = initialValue;
        OkButton.Content = okText;

        if (deleteText == null)
        {
            DeleteButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            DeleteButton.Content = deleteText;
        }

        Loaded += (_, _) =>
        {
            Input.Focus();
            Input.SelectAll();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!_allowEmpty && string.IsNullOrWhiteSpace(Input.Text))
        {
            Input.Focus(); // пустое название не принимаем, окно остаётся открытым
            return;
        }

        Result = InputDialogResult.Ok;
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        Result = InputDialogResult.Delete;
        DialogResult = true;
    }
}
