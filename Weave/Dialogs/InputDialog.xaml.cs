using System.Windows;
using Weave.Services;

namespace Weave.Dialogs;

public enum InputDialogResult { Cancel, Ok, Delete }

/// Маленькое окно с одним полем ввода. Нужно для создания и переименования полок и смены жанра.
/// Если передан deleteText, в окне появляется отдельная кнопка удаления.
public partial class InputDialog : Window
{
    private readonly bool _allowEmpty;
    private readonly bool _emojiShortcuts;
    private bool _isReplacingEmoji;

    public InputDialogResult Result { get; private set; } = InputDialogResult.Cancel;

    /// Введённый текст без пробелов по краям.
    public string Value => (_emojiShortcuts ? EmojiShortcuts.Expand(Input.Text) : Input.Text).Trim();

    public InputDialog(string title, string label, string initialValue, string okText,
                       string? deleteText = null, bool allowEmpty = false, bool emojiShortcuts = false)
    {
        InitializeComponent();
        _allowEmpty = allowEmpty;
        _emojiShortcuts = emojiShortcuts;

        Title = title;
        TitleText.Text = title;
        LabelText.Text = label;
        Input.Text = initialValue;
        if (_emojiShortcuts) Input.TextChanged += Input_TextChanged;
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

    private void Input_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_isReplacingEmoji || Input.SelectionLength > 0) return;

        var original = Input.Text;
        var expanded = EmojiShortcuts.Expand(original);
        if (expanded == original) return;

        // Сохраняем позицию курсора, в том числе при вставке текста в середину названия.
        var previousCaret = Math.Clamp(Input.CaretIndex, 0, original.Length);
        var newCaret = EmojiShortcuts.Expand(original[..previousCaret]).Length;
        _isReplacingEmoji = true;
        try
        {
            Input.Text = expanded;
            Input.CaretIndex = Math.Min(newCaret, expanded.Length);
        }
        finally { _isReplacingEmoji = false; }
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
